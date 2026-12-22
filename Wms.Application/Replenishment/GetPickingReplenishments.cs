using System.Text.Json;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.Picking;
using Wms.Common;
using Wms.Domain.Enums;

namespace Wms.Application.Replenishment;

public sealed record PickingReplenishmentTaskView(Guid Id, string Number, Guid StockKeepingUnitId, decimal OrderedQuantity,
    decimal RemainingQuantity, ReplenishmentTaskStatus Status);

public sealed record ReplenishmentTaskReference(Guid Id, string Number, ReplenishmentTaskStatus Status);

public sealed record PickingSkuReplenishment(ReplenishmentTaskReference? CurrentTask,
    ReplenishmentTaskReference? CoveredTask, string? SkuCode = null, string? SkuName = null, string? Unit = null);

public sealed record ReplenishmentDeficit(Guid StockKeepingUnitId, decimal Quantity);

public sealed record PickingReplenishmentsView(
    Guid PickingAssemblyId, Guid WarehouseId, long Revision,
    IReadOnlyList<ReplenishmentDeficit> Deficits, IReadOnlyList<PickingReplenishmentTaskView> Tasks,
    PickingWorkView Work, IReadOnlyDictionary<Guid, decimal> PickableBySku,
    IReadOnlyDictionary<Guid, PickingSkuStock> StockBySku,
    IReadOnlyDictionary<Guid, PickingSkuReplenishment> ReplenishmentBySku)
{
    public DateTimeOffset? SnapshotAtUtc { get; init; }
}

public sealed record PickingSkuStock(PickingFreeStock Storage, PickingFreeStock Reserve, decimal FreeStorageQuantity);

public sealed class GetPickingReplenishments(IPickingAssemblyQueryStore assemblies, WarehousePermission permission,
    BuildPickingRoute routeBuilder, IStockAvailabilityStore stock, IReplenishmentStore store,
    TimeProvider clock, ReplenishmentDispatcher dispatcher)
{
    private sealed record ClosureSnapshot(int Version, PickingReplenishmentsView View);

    public async Task<OperationResult<PickingReplenishmentsView>> ExecuteAsync(
        Guid assemblyId, string userId, CancellationToken ct = default)
    {
        if (assemblyId == Guid.Empty || string.IsNullOrWhiteSpace(userId))
            return OperationError.Invalid("Укажите сборку и сотрудника.");
        var access = await permission.RequireOperatorAsync(userId, ct);
        if (!access.IsSuccess) return access.Error!;
        var header = await assemblies.GetReplenishmentReadStateAsync(assemblyId, ct);
        if (header is null) return OperationError.NotFound("Сборка WMS не найдена.");
        if (header.Status == PickingAssemblyStatus.Closed)
            return ReadClosedSnapshot(assemblyId, header);
        if (header.Status != PickingAssemblyStatus.InProgress || header.ResponsibleUserId != userId.Trim())
            return OperationError.Conflict("Статус подпитки доступен исполнителю начатой сборки.");

        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var work = await assemblies.GetWorkAsync(assemblyId, ct, today);
        if (work is null) return OperationError.NotFound("Сборка WMS не найдена.");
        if (work.Status != PickingAssemblyStatus.InProgress || work.ResponsibleUserId != userId.Trim())
            return OperationError.Conflict("Статус подпитки доступен исполнителю начатой сборки.");
        return await ReadViewAsync(work, today, ct);
    }

    internal async Task<OperationResult<string>> CaptureClosureSnapshotAsync(ICommandExecutionContext session,
        Guid assemblyId, DateTimeOffset closedAtUtc, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(closedAtUtc, clock.LocalTimeZone).DateTime);
        var work = await assemblies.GetWorkAsync(session, assemblyId, today, ct);
        if (work is null || work.Status != PickingAssemblyStatus.InProgress)
            return OperationError.Conflict("Не удалось сохранить недостачи начатой сборки.");
        var view = await ReadViewAsync(work, today, ct, session);
        if (!view.IsSuccess) return view.Error!;
        return JsonSerializer.Serialize(new ClosureSnapshot(1, view.Value!));
    }

    private static OperationResult<PickingReplenishmentsView> ReadClosedSnapshot(Guid assemblyId,
        PickingReplenishmentReadState header)
    {
        if (header.ClosedAtUtc is not { } closedAtUtc || string.IsNullOrWhiteSpace(header.ShortagesSnapshotJson))
            return OperationError.Conflict("Снимок недостач при закрытии сборки отсутствует.");
        try
        {
            var snapshot = JsonSerializer.Deserialize<ClosureSnapshot>(header.ShortagesSnapshotJson);
            var view = snapshot?.View;
            if (snapshot?.Version != 1 || view is null || view.PickingAssemblyId != assemblyId
                || view.WarehouseId != header.WarehouseId || view.Work is null || view.Work.Id != assemblyId
                || view.Work.WarehouseId != header.WarehouseId || view.Work.Status != PickingAssemblyStatus.InProgress
                || view.Work.Revision != view.Revision || view.Work.Skus is null || view.Work.Entries is null
                || view.Deficits is null || view.Tasks is null || view.PickableBySku is null
                || view.StockBySku is null || view.ReplenishmentBySku is null)
                return OperationError.Conflict("Не удалось прочитать снимок недостач при закрытии сборки.");
            return view with
            {
                Revision = header.Revision,
                Work = view.Work with { Status = PickingAssemblyStatus.Closed, Revision = header.Revision },
                SnapshotAtUtc = closedAtUtc
            };
        }
        catch (JsonException)
        {
            return OperationError.Conflict("Не удалось прочитать снимок недостач при закрытии сборки.");
        }
    }

    private async Task<OperationResult<PickingReplenishmentsView>> ReadViewAsync(PickingWorkView work,
        DateOnly today, CancellationToken ct, ICommandExecutionContext? session = null)
    {
        var assemblyId = work.Id;
        var remaining = work.Skus.Where(x => x.PlannedQuantity > x.ConfirmedQuantity)
            .ToDictionary(x => x.SkuId, x => x.PlannedQuantity - x.ConfirmedQuantity);
        var skuIds = work.Skus.Select(x => x.SkuId).ToArray();
        var availability = session is null
            ? await stock.ReadSkusAsync(work.WarehouseId, skuIds, ct)
            : await stock.ReadSkusAsync(session, work.WarehouseId, skuIds, ct);
        var tasks = session is null
            ? await store.ReadAssemblyTasksAsync(assemblyId, ct)
            : await store.ReadAssemblyTasksAsync(session, assemblyId, ct);
        var replenishments = session is null
            ? await store.ReadPickingReplenishmentsAsync(assemblyId, work.WarehouseId, skuIds, ct)
            : await store.ReadPickingReplenishmentsAsync(session, assemblyId, work.WarehouseId, skuIds, ct);
        var locations = session is null
            ? await store.ReadLocationsAsync(work.WarehouseId, availability, ct)
            : await store.LoadLocationsAsync(session, work.WarehouseId, availability, ct);
        var locationById = locations.ToDictionary(x => x.Id);
        var route = routeBuilder.ExecuteReserved(new PickingRouteRequest(assemblyId, work.WarehouseId, today,
            remaining, availability, locations.Select(x =>
                new PickingRouteLocation(x.Id, x.Code, x.ZoneType, x.IsActive, x.DistinctSkuCount)).ToArray()));
        if (!route.IsSuccess) return route.Error!;

        var stepsBySku = route.Value!.Steps.ToLookup(x => x.StockKeepingUnitId);
        var reserved = stepsBySku.ToDictionary(x => x.Key, x => x.Sum(step => step.Quantity));
        var expiredBySku = availability.Where(x => x.Group.ExpirationDate < today && x.RouteReservedFor(assemblyId) > 0)
            .ToLookup(x => x.Group.StockKeepingUnitId);
        var shelf = await dispatcher.ReadShelfCoverageAsync(assemblyId, work.WarehouseId, today,
            remaining.Keys, availability, locations, ct, session);
        if (!shelf.IsSuccess) return shelf.Error!;
        var stockBySku = work.Skus.ToDictionary(x => x.SkuId, x =>
        {
            var steps = stepsBySku[x.SkuId].ToLookup(step => step.DirectPalletPick);
            var expiredZones = expiredBySku[x.SkuId]
                .Select(group => locationById.GetValueOrDefault(group.Group.StorageLocationId)?.ZoneType).ToHashSet();
            return new PickingSkuStock(
                new PickingFreeStock(steps[false].Sum(step => step.Quantity), expiredZones.Contains(ZoneType.Storage)),
                new PickingFreeStock(steps[true].Sum(step => step.Quantity), expiredZones.Contains(ZoneType.Reserve)),
                shelf.Value!.GetValueOrDefault(x.SkuId));
        });

        var taskViews = tasks.Select(task =>
        {
            var contribution = task.Contributions.Single(x => x.PickingAssemblyId == assemblyId);
            return new PickingReplenishmentTaskView(task.Id, task.Number, task.StockKeepingUnitId, contribution.OrderedQuantity,
                contribution.RemainingQuantity, task.Status);
        }).ToArray();
        var ordered = taskViews.Where(x => x.Status is ReplenishmentTaskStatus.Ordered or ReplenishmentTaskStatus.InProgress)
            .ToLookup(x => x.StockKeepingUnitId, x => x.RemainingQuantity);
        var deficits = remaining.Select(x => new ReplenishmentDeficit(x.Key,
                Math.Max(0, x.Value - reserved.GetValueOrDefault(x.Key)
                    - stockBySku[x.Key].FreeStorageQuantity - ordered[x.Key].Sum())))
            .Where(x => x.Quantity > 0).ToArray();
        return new PickingReplenishmentsView(assemblyId, work.WarehouseId, work.Revision, deficits,
            taskViews, work, reserved, stockBySku, replenishments);
    }
}
