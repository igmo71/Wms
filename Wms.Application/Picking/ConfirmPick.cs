using Wms.Application.WarehouseEvents;
using System.Text.Json;
using System.Globalization;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Common;
using Wms.Domain;

namespace Wms.Application.Picking;

public sealed record ConfirmPickRequest(Guid RequestId, Guid PickingAssemblyId,
    long ExpectedRevision, string ScannedLocationCode, Guid StockKeepingUnitId,
    DateOnly? ExpirationDate, decimal Quantity, string UserId,
    Guid? ScannedSkuId = null, Guid SelectionId = default);

public sealed class ConfirmPick(CommandExecutor executor, IPickingAssemblyStore assemblies,
    IStockAvailabilityStore stock, IStockReservationStore reservations,
    WarehousePermission permission,
    AdjustPickingRouteStock routeStock, TimeProvider clock)
{
    private const string CommandType = "picking.pick.confirm";

    public Task<OperationResult<Guid>> ExecuteAsync(ConfirmPickRequest request,
        CancellationToken ct = default)
    {
        if (request is null || request.RequestId == Guid.Empty
            || request.PickingAssemblyId == Guid.Empty || request.SelectionId == Guid.Empty
            || request.StockKeepingUnitId == Guid.Empty || request.ExpectedRevision < 0
            || !WarehouseQuantity.IsPositive(request.Quantity)
            || string.IsNullOrWhiteSpace(request.UserId))
            return Task.FromResult<OperationResult<Guid>>(
                OperationError.Invalid("Для Отбора нужен сохранённый выбор ячейки и положительное количество."));
        var normalized = StorageLocationAddress.Normalize(request.ScannedLocationCode);
        if (!normalized.IsSuccess)
            return Task.FromResult<OperationResult<Guid>>(normalized.Error!);
        var code = normalized.Value!;
        var hash = CommandExecutor.ComputeHash(
            $"{request.PickingAssemblyId:N}:{request.ExpectedRevision}:{code}:" +
            $"{request.StockKeepingUnitId:N}:{request.ExpirationDate:yyyy-MM-dd}:" +
            $"{request.Quantity.ToString(CultureInfo.InvariantCulture)}:{request.ScannedSkuId:N}:{request.SelectionId:N}");
        return executor.ExecuteAsync(CommandType, request.RequestId, hash, request.UserId,
            async (session, token) =>
            {
                var access = await permission.RequireOperatorAsync(request.UserId, token);
                if (!access.IsSuccess) return access.Error!;
                var loaded = await assemblies.LoadStockChangeAsync(session,
                    request.PickingAssemblyId, code, request.StockKeepingUnitId, token);
                if (!loaded.IsSuccess) return loaded.Error!;
                var stockChange = loaded.Value!;
                var state = stockChange.Work;
                var assembly = state.Assembly;
                if (assembly is null) return OperationError.NotFound("Сборка WMS не найдена.");
                var selection = await assemblies.LoadSelectionAsync(session, request.SelectionId, assembly.Id, token);
                var availability = await stock.ReadPickingSkuAsync(session, assembly.WarehouseId,
                    request.StockKeepingUnitId, token);
                var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
                var checkedSource = PickingSourceRules.CheckSelection(state, selection, request.UserId,
                    request.ExpectedRevision, request.StockKeepingUnitId, code, request.ScannedSkuId,
                    request.ExpirationDate, availability, today);
                if (!checkedSource.IsSuccess) return checkedSource.Error!;
                var source = checkedSource.Value!;
                if (request.Quantity != selection!.SelectedQuantity)
                    return OperationError.Conflict("Подтвердите выбранное количество или оформите недостачу.");
                var changed = assembly.RecordPhysicalWork(request.UserId, request.ExpectedRevision);
                if (!changed.IsSuccess) return changed.Error!;
                var now = clock.GetUtcNow();
                var finished = selection.Consume(now);
                if (!finished.IsSuccess) return finished.Error!;
                var entry = PickingEntry.Create(assembly.Id, assembly.WarehouseId,
                    source.StorageLocationId, request.StockKeepingUnitId,
                    request.ExpirationDate, request.Quantity, request.UserId, now);
                if (!entry.IsSuccess) return entry.Error!;
                var reservation = PickingReservation.Create(entry.Value!.Id,
                    assembly.Id, assembly.WarehouseId, source.StorageLocationId,
                    request.StockKeepingUnitId, request.ExpirationDate,
                    request.Quantity, request.UserId, now);
                if (!reservation.IsSuccess) return reservation.Error!;
                var consumed = routeStock.Consume(session, stockChange, source, request.Quantity);
                if (!consumed.IsSuccess) return consumed.Error!;
                var reserved = await reservations.ReserveAsync(session,
                    reservation.Value!, token);
                if (!reserved.IsSuccess) return reserved.Error!;
                session.Stage(entry.Value!);
                WarehouseEventPublisher.RecordStockChanged(session, assembly.WarehouseId, [request.StockKeepingUnitId],
                    CommandType, assembly.Id, now);
                var audit = WarehouseAuditEvent.Create("picking.pick.confirmed",
                    now, request.UserId, null, null, null,
                    request.StockKeepingUnitId, null, null,
                    JsonSerializer.Serialize(new { EntryId = entry.Value!.Id, request.SelectionId,
                        source.StorageLocationId, request.ExpirationDate, request.Quantity }),
                    commandUserId: request.UserId, commandType: CommandType,
                    requestId: request.RequestId, pickingAssemblyId: assembly.Id);
                if (!audit.IsSuccess) return audit.Error!;
                return new CommandExecutionResult(entry.Value!.Id, [audit.Value!]);
            }, ct);
    }
}
