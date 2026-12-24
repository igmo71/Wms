using Wms.Application.Inventory;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Picking;

public sealed record PickingDemand(decimal Remaining, decimal Committed, decimal Pickable)
{
    public decimal Shortage => Math.Max(0, Remaining - Pickable);
    public decimal Uncommitted => Math.Max(0, Remaining - Committed);

    public static decimal RemainingQuantity(PickingWorkState work, Guid skuId) =>
        Math.Max(0, work.Assembly!.PlanLines.Where(x => x.StockKeepingUnitId == skuId).Sum(x => x.Quantity)
            - work.Entries.Where(x => x.StockKeepingUnitId == skuId).Sum(x => x.Quantity));

    public static OperationResult<PickingDemand> Calculate(PickingWorkState work, Guid skuId,
        DateOnly date, IReadOnlyList<StockAvailability> availability,
        IReadOnlyList<PickingRouteLocation> locations, BuildPickingRoute routes)
    {
        var owner = work.Assembly!;
        var remaining = RemainingQuantity(work, skuId);
        var route = routes.ExecuteReserved(new PickingRouteRequest(owner.Id, owner.WarehouseId, date,
            new Dictionary<Guid, decimal> { [skuId] = remaining }, availability, locations));
        if (!route.IsSuccess) return route.Error!;
        return new PickingDemand(remaining,
            availability.Where(x => x.Group.StockKeepingUnitId == skuId).Sum(x => x.RouteReservedFor(owner.Id)),
            route.Value!.Steps.Sum(x => x.Quantity));
    }

    public static int Priority(PickingAssembly assembly) => assembly.ActiveSources
        .Select(x => ShippingQueuePriority.Rank(x.ShippingOrder?.Queue ?? ShippingOrderQueue.Unknown))
        .DefaultIfEmpty(ShippingQueuePriority.Rank(ShippingOrderQueue.Unknown)).Min();

    public static IOrderedEnumerable<PickingWorkState> InPriorityOrder(IEnumerable<PickingWorkState> work) =>
        work.OrderBy(x => Priority(x.Assembly!)).ThenBy(x => x.Assembly!.StartedAtUtc)
            .ThenBy(x => x.Assembly!.Id);
}
