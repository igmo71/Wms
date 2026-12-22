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
    IReadOnlyDictionary<Guid, PickingSkuReplenishment> ReplenishmentBySku);

public sealed record PickingSkuStock(PickingFreeStock Storage, PickingFreeStock Reserve, decimal FreeStorageQuantity);

public sealed class GetPickingReplenishments(GetPickingWork workQuery, BuildPickingRoute routeBuilder,
    IStockAvailabilityStore stock, IReplenishmentStore store, TimeProvider clock, ReplenishmentDispatcher dispatcher)
{
    public async Task<OperationResult<PickingReplenishmentsView>> ExecuteAsync(
        Guid assemblyId, string userId, CancellationToken ct = default)
    {
        var loaded = await workQuery.ExecuteAsync(assemblyId, userId, ct);
        if (!loaded.IsSuccess) return loaded.Error!;
        var work = loaded.Value!;
        if (work.Status != PickingAssemblyStatus.InProgress || work.ResponsibleUserId != userId.Trim())
            return OperationError.Conflict("Статус подпитки доступен исполнителю начатой сборки.");

        var remaining = work.Skus.Where(x => x.PlannedQuantity > x.ConfirmedQuantity)
            .ToDictionary(x => x.SkuId, x => x.PlannedQuantity - x.ConfirmedQuantity);
        var skuIds = work.Skus.Select(x => x.SkuId).ToArray();
        var availability = await stock.ReadSkusAsync(work.WarehouseId, skuIds, ct);
        var tasks = await store.ReadAssemblyTasksAsync(assemblyId, ct);
        var replenishments = await store.ReadPickingReplenishmentsAsync(assemblyId, work.WarehouseId, skuIds, ct);
        var locations = await store.ReadLocationsAsync(work.WarehouseId, availability, ct);
        var locationById = locations.ToDictionary(x => x.Id);
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var route = routeBuilder.ExecuteReserved(new PickingRouteRequest(assemblyId, work.WarehouseId, today,
            remaining, availability, locations.Select(x =>
                new PickingRouteLocation(x.Id, x.Code, x.ZoneType, x.IsActive, x.DistinctSkuCount)).ToArray()));
        if (!route.IsSuccess) return route.Error!;

        var stepsBySku = route.Value!.Steps.ToLookup(x => x.StockKeepingUnitId);
        var reserved = stepsBySku.ToDictionary(x => x.Key, x => x.Sum(step => step.Quantity));
        var expiredBySku = availability.Where(x => x.Group.ExpirationDate < today && x.RouteReservedFor(assemblyId) > 0)
            .ToLookup(x => x.Group.StockKeepingUnitId);
        var shelf = await dispatcher.ReadShelfCoverageAsync(assemblyId, work.WarehouseId, today,
            remaining.Keys, availability, locations, ct);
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
