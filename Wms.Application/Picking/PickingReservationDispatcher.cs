using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.Replenishment;
using Wms.Common;

namespace Wms.Application.Picking;

public sealed class PickingReservationDispatcher(IReplenishmentDispatchStore demand,
    IPickingAssemblyStore assemblies, IStockAvailabilityStore stock, AdjustPickingRouteStock routeStock,
    TimeProvider clock)
{
    public async Task<OperationResult> ReconcileAsync(ICommandExecutionContext session, Guid warehouseId,
        Guid skuId, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var owners = PickingDemand.InPriorityOrder(await demand.LoadDemandAsync(session, warehouseId, skuId, ct))
            .ToArray();
        if (owners.Length == 0) return OperationResult.Success();
        var locations = await assemblies.LockRouteLocationsAsync(session, warehouseId, [skuId], ct);
        var availability = await stock.ReadSkuAsync(session, warehouseId, skuId, ct);
        foreach (var owner in owners)
        {
            var released = await routeStock.ReleaseInvalidAsync(session, owner, skuId, today, locations, availability, ct);
            if (!released.IsSuccess) return released;
        }

        // A whole pallet assigned later in the priority order may remove an earlier FEFO gap.
        bool changed;
        do
        {
            changed = false;
            foreach (var owner in owners)
            {
                var revision = owner.Assembly!.RouteRevision;
                var allocated = await routeStock.ReplaceAsync(session, owner, locations, skuId,
                    PickingDemand.RemainingQuantity(owner, skuId), today, ct);
                if (!allocated.IsSuccess) return allocated;
                changed |= owner.Assembly.RouteRevision != revision;
            }
        } while (changed);
        return OperationResult.Success();
    }
}
