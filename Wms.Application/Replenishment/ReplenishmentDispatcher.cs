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
    Task<IReadOnlyList<PickingWorkState>> ReadDemandAsync(ICommandExecutionContext session, Guid warehouseId,
        IReadOnlyCollection<Guid> skuIds, CancellationToken ct);
    Task<ReplenishmentTask?> LoadOpenTaskAsync(ICommandExecutionContext session, Guid warehouseId,
        Guid skuId, CancellationToken ct);
    Task<OperationResult> AssignNumberAsync(ICommandExecutionContext session, ReplenishmentTask task,
        CancellationToken ct);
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
        var openTask = await dispatch.LoadOpenTaskAsync(session, warehouseId, skuId, ct);
        var work = (await dispatch.LoadDemandAsync(session, warehouseId, skuId, ct)).ToList();
        if (starting is not null && work.All(x => x.Assembly?.Id != starting.Id))
            work.Add(new PickingWorkState(starting, [], null, []));

        var date = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var coverage = CalculateCoverage(warehouseId, skuId, date, work, availability, locationList, starting, startRoute);
        if (!coverage.IsSuccess) return coverage.Error!;
        var (reserve, needs, _) = coverage.Value!;

        if (openTask is { Status: ReplenishmentTaskStatus.InProgress })
        {
            var contribution = openTask.Contributions.ToDictionary(x => x.PickingAssemblyId,
                x => Math.Min(x.RemainingQuantity, needs.GetValueOrDefault(x.PickingAssemblyId)));
            openTask.ReduceStartedDemand(contribution, now);
            if (openTask.Status == ReplenishmentTaskStatus.Completed)
            {
                // Issue a successor only after this task's completion is committed.
                RecheckAfter(session, warehouseId, [skuId], "replenishment.task.completed",
                    actor, openTask.Id, openTask.Id, now);
                return OperationResult.Success();
            }
            return openTask.SourceCycles.Any(x => x.CompletedAtUtc is null)
                ? OperationResult.Success()
                : openTask.UpdateRecommendedSource(RecommendSource(reserve, openTask), now);
        }

        var source = RecommendSource(reserve, openTask);
        var desired = new Dictionary<Guid, decimal>();
        var remainingCapacity = WarehouseQuantity.Maximum;
        foreach (var (owner, quantity) in needs)
        {
            var covered = Take(reserve, Math.Min(quantity, remainingCapacity));
            if (covered > 0) desired.Add(owner, covered);
            remainingCapacity -= covered;
        }

        if (desired.Count == 0)
            return openTask is null ? OperationResult.Success() : openTask.Cancel(actor, now);

        var target = locationList.Where(x => x.IsActive && !x.IsHeld && x.ZoneType == ZoneType.Storage
                && x.RelevantSkuIds.Contains(skuId) && (x.AllowsMultipleSkus || x.DistinctSkuCount == 1))
            .OrderBy(x => x.Code, StringComparer.Ordinal).ThenBy(x => x.Id).FirstOrDefault()?.Id;
        if (openTask is not null)
            return openTask.UpdateOrder(desired, source, target, now);

        var created = ReplenishmentTask.Order(Guid.NewGuid(), warehouseId, skuId, desired, source, target, actor, now);
        if (!created.IsSuccess) return created.Error!;
        var task = created.Value!;
        var numbered = await dispatch.AssignNumberAsync(session, task, ct);
        if (!numbered.IsSuccess) return numbered;
        session.Stage(task);
        return OperationResult.Success();
    }

    internal async Task<OperationResult> RefreshSourceRecommendationAsync(ICommandExecutionContext session,
        ReplenishmentTask task, DateTimeOffset now, CancellationToken ct)
    {
        var availability = await stock.ReadSkuAsync(session, task.WarehouseId, task.StockKeepingUnitId, ct);
        var locations = await tasks.LoadLocationsAsync(session, task.WarehouseId, availability, ct);
        var date = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var supply = BuildEligibleSupply(task.StockKeepingUnitId, date, availability, locations.ToDictionary(x => x.Id));
        return task.UpdateRecommendedSource(RecommendSource(supply, task), now);
    }

    internal async Task<OperationResult<IReadOnlyDictionary<Guid, decimal>>> ReadActualShortagesAsync(
        ICommandExecutionContext session, ReplenishmentTask task, DateOnly date, CancellationToken ct)
    {
        var availability = await stock.ReadSkuAsync(session, task.WarehouseId, task.StockKeepingUnitId, ct);
        var locations = await tasks.LoadLocationsAsync(session, task.WarehouseId, availability, ct);
        var demand = await dispatch.LoadDemandAsync(session, task.WarehouseId, task.StockKeepingUnitId, ct);
        var coverage = CalculateCoverage(task.WarehouseId, task.StockKeepingUnitId, date, demand, availability, locations);
        if (!coverage.IsSuccess) return coverage.Error!;
        return OperationResult<IReadOnlyDictionary<Guid, decimal>>.Success(coverage.Value!.Needs);
    }

    internal async Task<OperationResult> RecordCoveredShortagesAsync(ICommandExecutionContext session,
        ReplenishmentTask task, DateOnly date, IReadOnlyDictionary<Guid, decimal> before, CancellationToken ct)
    {
        if (before.Count == 0) return OperationResult.Success();
        var after = await ReadActualShortagesAsync(session, task, date, ct);
        if (!after.IsSuccess) return after.Error!;
        var covered = before.Keys.Where(x => !after.Value!.ContainsKey(x)).ToArray();
        return covered.Length == 0 ? OperationResult.Success()
            : await tasks.RecordCoveredShortagesAsync(session, task, covered, ct);
    }

    internal async Task<OperationResult<IReadOnlyDictionary<Guid, decimal>>> ReadShelfCoverageAsync(Guid assemblyId,
        Guid warehouseId, DateOnly date, IReadOnlyCollection<Guid> skuIds, IReadOnlyList<StockAvailability> availability,
        IReadOnlyList<ReplenishmentLocation> locations, CancellationToken ct, ICommandExecutionContext? session = null)
    {
        if (skuIds.Count == 0) return new Dictionary<Guid, decimal>();
        var demand = session is null
            ? await dispatch.ReadDemandAsync(warehouseId, skuIds, ct)
            : await dispatch.ReadDemandAsync(session, warehouseId, skuIds, ct);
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
        var groups = BuildEligibleSupply(skuId, date, availability, locations, starting, startRoute);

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

    private static Supply[] BuildEligibleSupply(Guid skuId, DateOnly date,
        IReadOnlyList<StockAvailability> availability, IReadOnlyDictionary<Guid, ReplenishmentLocation> locations,
        PickingAssembly? starting = null, IReadOnlyList<PickingRouteStep>? startRoute = null)
    {
        var staged = startRoute?.Where(x => x.StockKeepingUnitId == skuId)
            .ToDictionary(x => (x.StorageLocationId, x.ExpirationDate), x => x.Quantity)
            ?? new Dictionary<(Guid, DateOnly?), decimal>();
        var palletLocations = startRoute?.Where(x => x.DirectPalletPick).Select(x => x.StorageLocationId)
            .ToHashSet() ?? [];
        return availability.Where(x => x.Group.StockKeepingUnitId == skuId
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
    }

    private static Guid? RecommendSource(IEnumerable<Supply> supply, ReplenishmentTask? task)
    {
        var completedSources = task?.SourceCycles.Where(x => x.CompletedAtUtc is not null)
            .Select(x => x.SourceStorageLocationId).ToHashSet() ?? [];
        return supply.Where(x => x.Location.ZoneType == ZoneType.Reserve && x.Quantity > 0)
            .GroupBy(x => x.Location.Id)
            .Select(cell => new
            {
                Location = cell.First().Location,
                EarliestExpiration = cell.Select(x => x.Group.ExpirationDate)
                    .OrderBy(x => x is null).ThenBy(x => x).First(),
                Quantity = cell.Sum(x => x.Quantity)
            })
            .OrderBy(cell => completedSources.Contains(cell.Location.Id))
            .ThenBy(cell => cell.EarliestExpiration is null).ThenBy(cell => cell.EarliestExpiration)
            .ThenBy(cell => cell.Quantity).ThenBy(cell => cell.Location.Code, StringComparer.Ordinal)
            .ThenBy(cell => cell.Location.Id)
            .Select(cell => (Guid?)cell.Location.Id).FirstOrDefault();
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
