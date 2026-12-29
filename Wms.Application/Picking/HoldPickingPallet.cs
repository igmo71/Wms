using System.Text.Json;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.WarehouseEvents;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Picking;

public sealed record HoldPickingPalletRequest(Guid RequestId, Guid PickingAssemblyId,
    long ExpectedRevision, string LocationCode, Guid StockKeepingUnitId, string UserId,
    bool FromRouteTap = false, DateOnly? ExpirationDate = null);

public sealed class HoldPickingPallet(CommandExecutor executor, IPickingAssemblyStore assemblies,
    IStockAvailabilityStore stock, IStockReservationStore reservations,
    WarehousePermission permission, AdjustPickingRouteStock routeStock, PickingSupplyCoordinator supply, TimeProvider clock)
{
    private const string CommandType = "picking.pallet.hold";

    public Task<OperationResult<Guid>> ExecuteAsync(HoldPickingPalletRequest request,
        CancellationToken ct = default)
    {
        if (request is null || request.RequestId == Guid.Empty
            || request.PickingAssemblyId == Guid.Empty || request.StockKeepingUnitId == Guid.Empty
            || request.ExpectedRevision < 0 || string.IsNullOrWhiteSpace(request.UserId))
            return Task.FromResult<OperationResult<Guid>>(
                OperationError.Invalid("Укажите сборку, ячейку, SKU, ревизию и сотрудника."));
        var normalized = StorageLocationAddress.Normalize(request.LocationCode);
        if (!normalized.IsSuccess)
            return Task.FromResult<OperationResult<Guid>>(normalized.Error!);
        var code = normalized.Value!;
        var tap = request.FromRouteTap
            ? FormattableString.Invariant($":route-tap:{request.ExpirationDate:yyyy-MM-dd}") : string.Empty;
        var hash = CommandExecutor.ComputeHash(
            $"{request.PickingAssemblyId:N}:{request.ExpectedRevision}:{code}:{request.StockKeepingUnitId:N}{tap}");
        return executor.ExecuteAsync(CommandType, request.RequestId, hash, request.UserId,
            async (session, token) =>
            {
                var access = await permission.RequireOperatorAsync(request.UserId, token);
                if (!access.IsSuccess) return access.Error!;
                var loaded = await assemblies.LoadStockChangeAsync(session, request.PickingAssemblyId,
                    code, request.StockKeepingUnitId, token);
                if (!loaded.IsSuccess) return loaded.Error!;
                var stockChange = loaded.Value!;
                var state = stockChange.Work;
                var assembly = state.Assembly;
                if (assembly is null) return OperationError.NotFound("Сборка WMS не найдена.");
                var changed = assembly.RecordPhysicalWork(request.UserId,
                    request.ExpectedRevision);
                if (!changed.IsSuccess) return changed.Error!;
                var location = state.Location;
                if (location is null || location.IsFolder || location.DeletionMark
                    || location.Warehouse?.IsAddressed != true
                    || location.Zone is null || location.Zone.DeletionMark
                    || location.Zone.WarehouseId != assembly.WarehouseId
                    || location.Zone.Type != ZoneType.Reserve)
                    return OperationError.Conflict("Для прямого палетного Отбора нужна активная ячейка Хранения.");
                if (state.CellSkus.Count != 1 || state.CellSkus[0].Id != request.StockKeepingUnitId)
                    return OperationError.Conflict("Прямой палетный Отбор допускает ровно один SKU в ячейке.");
                var reconciled = await supply.ReserveAsync(session, assembly.WarehouseId,
                    request.StockKeepingUnitId, token);
                if (!reconciled.IsSuccess) return reconciled.Error!;
                var available = await stock.ReadPickingSkuAsync(session, assembly.WarehouseId,
                    request.StockKeepingUnitId, token);
                var cell = available.Where(x => x.Group.StorageLocationId == location.Id
                    && x.AccountingQuantity > 0).ToArray();
                var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
                if (request.FromRouteTap)
                {
                    var routeError = BuildPickingRoute.CheckRecommendedPallet(state, request.StockKeepingUnitId,
                        request.ExpirationDate, today, available, stockChange.Locations.Select(x => x.Route).ToArray());
                    if (routeError is not null) return routeError;
                }
                var remaining = assembly.PlanLines.Where(x =>
                        x.StockKeepingUnitId == request.StockKeepingUnitId).Sum(x => x.Quantity)
                    - state.Entries.Where(x => x.StockKeepingUnitId == request.StockKeepingUnitId)
                        .Sum(x => x.Quantity);
                var palletError = CheckWholePallet(cell, available, location.Id,
                    assembly.Id, remaining, today);
                if (palletError is not null) return palletError;
                var quantities = cell.ToDictionary(x => x.Group, x => x.AccountingQuantity - x.RouteReservedFor(assembly.Id));
                var reserved = await routeStock.ReserveSelectionAsync(session, state, stockChange.Locations,
                    request.StockKeepingUnitId, location.Id, quantities, token);
                if (!reserved.IsSuccess) return reserved.Error!;
                var now = clock.GetUtcNow();
                var hold = StorageLocationLock.CreateForPicking(location.Id,
                    assembly.Id, now, request.UserId);
                if (!hold.IsSuccess) return hold.Error!;
                var held = await reservations.HoldAsync(session, assembly.WarehouseId,
                    hold.Value!, token);
                if (!held.IsSuccess) return held.Error!;
                reconciled = await supply.ReconcileAsync(session, assembly.WarehouseId,
                    request.StockKeepingUnitId, request.UserId, now, token);
                if (!reconciled.IsSuccess) return reconciled.Error!;
                WarehouseEventPublisher.RecordStockChanged(session, assembly.WarehouseId, [request.StockKeepingUnitId],
                    CommandType, location.Id, now, reconciled: true);
                var audit = WarehouseAuditEvent.Create("picking.pallet.held",
                    now, request.UserId, null, null, null,
                    request.StockKeepingUnitId, null, null,
                    JsonSerializer.Serialize(new { LocationId = location.Id,
                        Quantity = cell.Sum(x => x.AccountingQuantity), request.FromRouteTap }),
                    commandUserId: request.UserId, commandType: CommandType,
                    requestId: request.RequestId, pickingAssemblyId: assembly.Id);
                if (!audit.IsSuccess) return audit.Error!;
                return new CommandExecutionResult(location.Id, [audit.Value!]);
            }, ct);
    }

    internal static OperationError? CheckWholePallet(IReadOnlyList<StockAvailability> cell,
        IReadOnlyList<StockAvailability> availability, Guid locationId, Guid assemblyId,
        decimal remaining, DateOnly today)
    {
        decimal Available(StockAvailability row) => row.AvailableForAssemblyPick(assemblyId);
        if (cell.Count == 0 || cell.Any(x => x.Group.ExpirationDate < today
            || x.AccountingQuantity != Available(x)))
            return OperationError.Conflict("Поддон нельзя полностью отобрать: срок, резерв или блокировка.");
        if (cell.Sum(x => x.AccountingQuantity) > remaining
            - PickingSourceRules.HeldElsewhere(availability, assemblyId, locationId))
            return OperationError.Conflict("Остаток поддона превышает потребность сборки.");
        var latest = cell.OrderBy(x => x.Group.ExpirationDate is null)
            .ThenBy(x => x.Group.ExpirationDate).Last().Group.ExpirationDate;
        if (availability.Any(x => x.Group.StorageLocationId != locationId
            && Available(x) > 0
            && x.Group.ExpirationDate is DateOnly date && date >= today
            && (latest is null || date < latest)))
            return OperationError.Conflict("Прямой палетный Отбор нарушит очередность сроков.");
        return null;
    }
}
