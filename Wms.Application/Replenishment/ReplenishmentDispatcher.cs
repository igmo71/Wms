using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.Picking;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Replenishment;

public interface IReplenishmentDispatchStore
{
    Task<OperationResult> LockSkusAsync(ICommandExecutionContext session, Guid warehouseId,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct);
    Task<IReadOnlyList<PickingWorkState>> LoadDemandAsync(ICommandExecutionContext session, Guid warehouseId,
        Guid skuId, CancellationToken ct);
    Task<IReadOnlyList<PickingWorkState>> ReadDemandAsync(Guid warehouseId,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct);
    Task<IReadOnlyList<ReplenishmentTask>> LoadActiveTasksAsync(ICommandExecutionContext session, Guid warehouseId,
        Guid skuId, CancellationToken ct);
    Task<ReplenishmentRecheck?> FindNextAsync(DateTimeOffset now, CancellationToken ct);
    Task<ReplenishmentRecheck?> LoadEventAsync(ICommandExecutionContext session, Guid id, CancellationToken ct);
    Task DeferEventAsync(Guid id, DateTimeOffset retryAt, CancellationToken ct);
}

public sealed class ReplenishmentDispatcher(IReplenishmentDispatchStore dispatch, IReplenishmentStore tasks,
    IStockAvailabilityStore stock, BuildPickingRoute routes, TimeProvider clock)
{
    public Task<OperationResult> LockSkusAsync(ICommandExecutionContext session, Guid warehouseId,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct) =>
        dispatch.LockSkusAsync(session, warehouseId, skuIds, ct);

    public static void RecheckAfter(ICommandExecutionContext session, Guid warehouseId,
        IEnumerable<Guid> skuIds, string fact, string userId, Guid requestId, Guid resourceId, DateTimeOffset now)
    {
        foreach (var skuId in skuIds.Distinct())
            session.Stage(new ReplenishmentRecheck(warehouseId, skuId, fact, userId, requestId, resourceId, now));
    }

    public async Task<OperationResult> ReconcileAsync(ICommandExecutionContext session, Guid warehouseId,
        Guid skuId, string actor, DateTimeOffset now, CancellationToken ct,
        PickingAssembly? starting = null, IReadOnlyList<PickingRouteStep>? startRoute = null)
    {
        var availability = await stock.ReadSkuAsync(session, warehouseId, skuId, ct);
        var locationList = await tasks.LoadLocationsAsync(session, warehouseId, availability, ct);
        var activeTasks = await dispatch.LoadActiveTasksAsync(session, warehouseId, skuId, ct);
        var work = (await dispatch.LoadDemandAsync(session, warehouseId, skuId, ct)).ToList();
        if (starting is not null && work.All(x => x.Assembly?.Id != starting.Id))
            work.Add(new PickingWorkState(starting, [], null, []));

        var date = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var coverage = CalculateCoverage(warehouseId, skuId, date, work, availability, locationList, starting, startRoute);
        if (!coverage.IsSuccess) return coverage.Error!;
        var (reserve, needs, _) = coverage.Value!;

        foreach (var task in activeTasks.Where(x => x.Status == ReplenishmentTaskStatus.InProgress)
            .OrderBy(x => x.OrderedAtUtc).ThenBy(x => x.Id))
        {
            var contribution = task.Contributions.ToDictionary(x => x.PickingAssemblyId,
                x => Math.Min(x.RemainingQuantity, needs.GetValueOrDefault(x.PickingAssemblyId)));
            task.ReduceStartedDemand(contribution, now);
            foreach (var (owner, quantity) in contribution)
                if (quantity > 0)
                    needs[owner] -= quantity;

            var held = availability.Where(x => x.Group.ExpirationDate is null || x.Group.ExpirationDate >= date)
                .Where(x => x.Hold is { OwnerType: StorageLocationLockOwnerType.ReplenishmentTask } hold && hold.OwnerId == task.Id)
                .Sum(x => x.AvailableForReplenishment(task.Id));
            Take(reserve, Math.Max(0, task.RemainingQuantity - held));
        }

        var source = reserve.FirstOrDefault(x => x.Quantity > 0)?.Location.Id;
        var desired = new Dictionary<Guid, decimal>();
        var remainingCapacity = WarehouseQuantity.Maximum;
        foreach (var (owner, quantity) in needs)
        {
            var covered = Take(reserve, Math.Min(quantity, remainingCapacity));
            if (covered > 0) desired.Add(owner, covered);
            remainingCapacity -= covered;
        }

        var waiting = activeTasks.SingleOrDefault(x => x.Status == ReplenishmentTaskStatus.Ordered);
        if (desired.Count == 0)
            return waiting is null ? OperationResult.Success() : waiting.Cancel(actor, now);

        var target = locationList.Where(x => x.IsActive && !x.IsHeld && x.ZoneType == ZoneType.Storage
                && x.RelevantSkuIds.Contains(skuId) && (x.AllowsMultipleSkus || x.DistinctSkuCount == 1))
            .OrderBy(x => x.Code, StringComparer.Ordinal).ThenBy(x => x.Id).FirstOrDefault()?.Id;
        if (waiting is not null)
            return waiting.UpdateOrder(desired, source, target, now);

        var created = ReplenishmentTask.Order(Guid.NewGuid(), warehouseId, skuId, desired, source, target, actor, now);
        if (!created.IsSuccess) return created.Error!;
        session.Stage(created.Value!);
        return OperationResult.Success();
    }

    internal async Task<OperationResult<IReadOnlyDictionary<Guid, decimal>>> ReadShelfCoverageAsync(Guid assemblyId,
        Guid warehouseId, DateOnly date, IReadOnlyCollection<Guid> skuIds, IReadOnlyList<StockAvailability> availability,
        IReadOnlyList<ReplenishmentLocation> locations, CancellationToken ct)
    {
        if (skuIds.Count == 0) return new Dictionary<Guid, decimal>();
        var demand = await dispatch.ReadDemandAsync(warehouseId, skuIds, ct);
        var result = new Dictionary<Guid, decimal>();
        var groups = availability.ToLookup(x => x.Group.StockKeepingUnitId);
        foreach (var skuId in skuIds)
        {
            var coverage = CalculateCoverage(warehouseId, skuId, date, demand, groups[skuId].ToArray(), locations);
            if (!coverage.IsSuccess) return coverage.Error!;
            result[skuId] = coverage.Value!.Shelf.GetValueOrDefault(assemblyId);
        }

        return result;
    }

    private OperationResult<(Supply[] Reserve, Dictionary<Guid, decimal> Needs, Dictionary<Guid, decimal> Shelf)>
        CalculateCoverage(Guid warehouseId, Guid skuId, DateOnly date, IReadOnlyList<PickingWorkState> work,
            IReadOnlyList<StockAvailability> availability, IReadOnlyList<ReplenishmentLocation> locationList,
            PickingAssembly? starting = null, IReadOnlyList<PickingRouteStep>? startRoute = null)
    {
        var locations = locationList.ToDictionary(x => x.Id);
        var routeLocations = locationList.Select(x => new PickingRouteLocation(x.Id, x.Code,
            x.ZoneType, x.IsActive, x.DistinctSkuCount)).ToArray();
        var staged = startRoute?.Where(x => x.StockKeepingUnitId == skuId)
            .ToDictionary(x => (x.StorageLocationId, x.ExpirationDate), x => x.Quantity)
            ?? new Dictionary<(Guid, DateOnly?), decimal>();
        var palletLocations = startRoute?.Where(x => x.DirectPalletPick).Select(x => x.StorageLocationId)
            .ToHashSet() ?? [];
        var groups = availability.Where(x => x.Group.StockKeepingUnitId == skuId
                && (x.Group.ExpirationDate is null || x.Group.ExpirationDate >= date)
                && x.Hold is null && locations.TryGetValue(x.Group.StorageLocationId, out var location)
                && location.IsActive && !location.IsHeld && !location.HasPickingCommitment
                && (location.ZoneType is ZoneType.Storage or ZoneType.Reserve)
                && !palletLocations.Contains(location.Id))
            .Select(x => new Supply(x.Group, locations[x.Group.StorageLocationId],
                Math.Max(0, x.AvailableQuantity
                    - Math.Max(0, staged.GetValueOrDefault((x.Group.StorageLocationId, x.Group.ExpirationDate))
                        - (starting is null ? 0 : x.RouteReservedFor(starting.Id))))))
            .Where(x => x.Quantity > 0)
            .OrderBy(x => x.Group.ExpirationDate is null).ThenBy(x => x.Group.ExpirationDate)
            .ThenBy(x => x.Location.ZoneType == ZoneType.Storage ? 0 : 1)
            .ThenByDescending(x => x.Quantity).ThenBy(x => x.Location.Code, StringComparer.Ordinal)
            .ThenBy(x => x.Location.Id).ToArray();

        var reserve = groups.Where(x => x.Location.ZoneType == ZoneType.Reserve)
            .Select(x => new Supply(x.Group, x.Location, x.Quantity)).ToArray();
        var needs = new Dictionary<Guid, decimal>();
        var shelf = new Dictionary<Guid, decimal>();
        foreach (var entry in work.OrderBy(x => Priority(x.Assembly!))
            .ThenBy(x => x.Assembly!.StartedAtUtc).ThenBy(x => x.Assembly!.Id))
        {
            var owner = entry.Assembly!;
            var remaining = Math.Max(0, owner.PlanLines.Where(x => x.StockKeepingUnitId == skuId).Sum(x => x.Quantity)
                - entry.Entries.Where(x => x.StockKeepingUnitId == skuId).Sum(x => x.Quantity));
            if (remaining == 0) continue;

            IReadOnlyList<PickingRouteStep> steps;
            if (owner.Id == starting?.Id && startRoute is not null)
                steps = startRoute;
            else
            {
                var route = routes.ExecuteReserved(new PickingRouteRequest(owner.Id, warehouseId, date,
                    new Dictionary<Guid, decimal> { [skuId] = remaining }, availability, routeLocations));
                if (!route.IsSuccess)
                    return route.Error!;
                steps = route.Value!.Steps;
            }

            var toCover = Math.Max(0, remaining - steps.Where(x => x.StockKeepingUnitId == skuId).Sum(x => x.Quantity));
            var requested = toCover;
            var shortage = toCover;
            foreach (var group in groups)
            {
                if (toCover == 0) break;
                var quantity = Math.Min(toCover, group.Quantity);
                group.Quantity -= quantity;
                toCover -= quantity;
                if (group.Location.ZoneType == ZoneType.Storage)
                    shortage -= quantity;
            }

            shelf[owner.Id] = requested - shortage;
            if (shortage > 0)
                needs[owner.Id] = shortage;
        }

        return (reserve, needs, shelf);
    }

    internal static int Priority(PickingAssembly assembly) => assembly.ActiveSources
        .Select(x => ShippingQueuePriority.Rank(x.ShippingOrder?.Queue ?? ShippingOrderQueue.Unknown))
        .DefaultIfEmpty(ShippingQueuePriority.Rank(ShippingOrderQueue.Unknown)).Min();

    private static decimal Take(IEnumerable<Supply> groups, decimal requested)
    {
        var remaining = requested;
        foreach (var group in groups)
        {
            if (remaining <= 0) break;
            var quantity = Math.Min(remaining, group.Quantity);
            group.Quantity -= quantity;
            remaining -= quantity;
        }
        return requested - remaining;
    }

    private sealed class Supply(StockGroupKey group, ReplenishmentLocation location, decimal quantity)
    {
        public StockGroupKey Group { get; } = group;
        public ReplenishmentLocation Location { get; } = location;
        public decimal Quantity { get; set; } = quantity;
    }
}
