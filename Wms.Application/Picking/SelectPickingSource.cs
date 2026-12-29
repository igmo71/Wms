using System.Globalization;
using System.Text.Json;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.WarehouseEvents;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Picking;

public sealed record SelectPickingSourceRequest(Guid RequestId, Guid PickingAssemblyId,
    long ExpectedRevision, string LocationCode, Guid StockKeepingUnitId, DateOnly? ExpirationDate,
    decimal? DesiredQuantity, string UserId, Guid? ScannedSkuId = null, bool DateGroupSelected = true,
    bool FromRouteTap = false);

public enum PickingSourceSelectionState { Active, Consumed, Superseded }

public sealed record PickingSourceSelectionView(Guid SelectionId, PickingSourceSelectionState State, long Revision,
    long RouteRevision, PickingSourceView Source, decimal SelectedQuantity);

public sealed class SelectPickingSource(CommandExecutor executor, IPickingAssemblyStore assemblies,
    IStockAvailabilityStore stock, WarehousePermission permission, AdjustPickingRouteStock routeStock,
    PickingSupplyCoordinator supply, TimeProvider clock)
{
    private const string CommandType = "picking.source.select";
    public const string SelectedEventType = "picking.source.selected";

    public async Task<OperationResult<PickingSourceSelectionView>> ExecuteAsync(SelectPickingSourceRequest request,
        CancellationToken ct = default)
    {
        if (request is null || request.RequestId == Guid.Empty || request.PickingAssemblyId == Guid.Empty
            || request.StockKeepingUnitId == Guid.Empty || request.ExpectedRevision < 0
            || string.IsNullOrWhiteSpace(request.UserId)
            || request.DesiredQuantity is decimal desired && !WarehouseQuantity.IsPositive(desired))
            return OperationError.Invalid("Укажите сборку, ячейку, SKU и допустимое количество.");
        var normalized = StorageLocationAddress.Normalize(request.LocationCode);
        if (!normalized.IsSuccess) return normalized.Error!;
        var code = normalized.Value!;
        var user = request.UserId.Trim();
        var access = await permission.RequireOperatorAsync(user, ct);
        if (!access.IsSuccess) return access.Error!;
        var dateMode = request.DateGroupSelected ? string.Empty : ":auto";
        var tap = request.FromRouteTap ? ":route-tap" : string.Empty;
        var hash = CommandExecutor.ComputeHash(FormattableString.Invariant(
            $"{request.PickingAssemblyId:N}:{request.ExpectedRevision}:{code}:{request.StockKeepingUnitId:N}:{request.ExpirationDate:yyyy-MM-dd}:{request.DesiredQuantity?.ToString("G29", CultureInfo.InvariantCulture)}:{request.ScannedSkuId:N}{dateMode}{tap}"));
        var recorded = await executor.ExecuteAsync(CommandType, request.RequestId, hash, user,
            async (session, token) =>
            {
                var loaded = await assemblies.LoadStockChangeAsync(session, request.PickingAssemblyId,
                    code, request.StockKeepingUnitId, token);
                if (!loaded.IsSuccess) return loaded.Error!;
                var state = loaded.Value!;
                var work = state.Work;
                var owner = work.Assembly;
                if (owner is null) return OperationError.NotFound("Сборка WMS не найдена.");
                if (owner.Status != PickingAssemblyStatus.InProgress || owner.ResponsibleUserId != user
                    || owner.OperationalRevision != request.ExpectedRevision)
                    return OperationError.Conflict("Сборка изменилась. Обновите данные перед выбором источника.");

                var sku = request.StockKeepingUnitId;
                var prepared = await supply.ReserveAsync(session, owner.WarehouseId, sku, token);
                if (!prepared.IsSuccess) return prepared.Error!;
                var availability = await stock.ReadPickingSkuAsync(session, owner.WarehouseId, sku, token);
                var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
                if (request.FromRouteTap)
                {
                    var routeError = BuildPickingRoute.CheckRecommendedPallet(work, sku, request.ExpirationDate,
                        today, availability, state.Locations.Select(x => x.Route).ToArray());
                    if (routeError is not null) return routeError;
                }
                var checkedSource = PickingSourceRules.Check(work, sku, code, request.ScannedSkuId,
                    request.ExpirationDate, request.DateGroupSelected || request.FromRouteTap, availability, today);
                if (!checkedSource.IsSuccess) return checkedSource.Error!;
                var source = checkedSource.Value!;
                if (source.FromReserve && !source.PalletHeld)
                    return OperationError.Conflict("Сначала удержите целый поддон Хранения.");
                var quantity = request.DesiredQuantity ?? source.SuggestedQuantity;
                if (quantity > source.MaximumQuantity || quantity < source.SuggestedQuantity)
                    return OperationError.Conflict("Допустимое количество изменилось. Обновите предложение Отбора.");
                if (source.FromReserve && quantity != source.ExpectedPhysicalQuantity)
                    return OperationError.Conflict("Для Отбора с поддона нужна полностью закреплённая группа срока.");
                var group = new StockGroupKey(owner.WarehouseId, source.StorageLocationId, sku, source.ExpirationDate);
                var ownReserve = availability.Single(x => x.Group == group).RouteReservedFor(owner.Id);
                var additional = Math.Max(0, quantity - ownReserve);
                var reserved = await routeStock.ReserveSelectionAsync(session, work, state.Locations, sku,
                    source.StorageLocationId, new Dictionary<StockGroupKey, decimal> { [group] = additional }, token);
                if (!reserved.IsSuccess) return reserved.Error!;

                var now = clock.GetUtcNow();
                var reconciled = await supply.ReconcileAsync(session, owner.WarehouseId, sku, user, now, token);
                if (!reconciled.IsSuccess) return reconciled.Error!;
                var accepted = (await stock.ReadPickingSkuAsync(session, owner.WarehouseId, sku, token))
                    .SingleOrDefault(x => x.Group == group);
                if (accepted is null || accepted.AvailableForRoute(owner.Id) < quantity)
                    return OperationError.Conflict("Не удалось закрепить выбранное количество. Обновите предложение Отбора.");
                var created = PickingSourceSelection.Create(owner.Id, user, owner.OperationalRevision,
                    source.StorageLocationId, sku, source.ExpirationDate, quantity, source.ExpectedPhysicalQuantity, now);
                if (!created.IsSuccess) return created.Error!;
                var selection = created.Value!;
                var assigned = owner.AssignSelection(selection);
                if (!assigned.IsSuccess) return assigned.Error!;
                session.Stage(selection);
                WarehouseEventPublisher.RecordStockChanged(session, owner.WarehouseId, [sku], CommandType,
                    selection.Id, now, reconciled: true);

                var audit = WarehouseAuditEvent.Create(SelectedEventType, now, user, null, null, null, sku, null, null,
                    JsonSerializer.Serialize(source with
                    {
                        FromRouteTap = request.FromRouteTap,
                        SuggestedQuantity = quantity,
                        AvailableQuantity = accepted.AvailableForRoute(owner.Id),
                        ReservedQuantity = accepted.ReservedQuantity
                    }),
                    commandUserId: user, commandType: CommandType, requestId: request.RequestId,
                    pickingAssemblyId: owner.Id, storageLocationId: source.StorageLocationId);
                return audit.IsSuccess ? new CommandExecutionResult(selection.Id, [audit.Value!]) : audit.Error!;
            }, ct);
        if (!recorded.IsSuccess) return recorded.Error!;

        var saved = await assemblies.ReadSelectionAsync(recorded.Value, request.PickingAssemblyId, request.RequestId, user, ct);
        if (saved?.SourceJson is not { } json)
            return OperationError.Failure("Не удалось прочитать сохранённый выбор источника Отбора.");
        PickingSourceView? original;
        try { original = JsonSerializer.Deserialize<PickingSourceView>(json); }
        catch (JsonException)
        {
            return OperationError.Failure("Не удалось прочитать сохранённый выбор источника Отбора.");
        }
        if (original is null)
            return OperationError.Failure("Не удалось прочитать сохранённый выбор источника Отбора.");
        var selectionState = saved.Selection.ConsumedAtUtc is not null ? PickingSourceSelectionState.Consumed
            : saved.Assembly.IsSelectionActive(saved.Selection) ? PickingSourceSelectionState.Active
            : PickingSourceSelectionState.Superseded;
        return new PickingSourceSelectionView(saved.Selection.Id, selectionState,
            saved.Assembly.OperationalRevision, saved.Assembly.RouteRevision, original, saved.Selection.SelectedQuantity);
    }
}
