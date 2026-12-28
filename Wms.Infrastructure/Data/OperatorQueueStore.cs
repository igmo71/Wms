using Microsoft.EntityFrameworkCore;
using Wms.Application.Queries;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class OperatorQueueStore(IDbContextFactory<ApplicationDbContext> factory) : IOperatorQueueStore
{
    internal static IQueryable<ReceivingOrder> Receiving(ApplicationDbContext db, Guid warehouseId, string userId)
    {
        var addressed = db.Warehouses.Addressed();
        return db.ReceivingOrders.Where(x => x.WarehouseId == warehouseId
            && addressed.Any(w => w.Id == x.WarehouseId)
            && x.Status == ReceivingOrderStatus.InReceiving
            && x.Participants.Any(p => p.UserId == userId && p.ReceivingCycle!.Number == x.ActiveCycleNumber));
    }

    internal static IQueryable<PickingAssembly> Picking(ApplicationDbContext db, Guid warehouseId, string userId)
    {
        var addressed = db.Warehouses.Addressed();
        return db.PickingAssemblies.Where(x => x.WarehouseId == warehouseId
            && addressed.Any(w => w.Id == x.WarehouseId)
            && x.Status != PickingAssemblyStatus.Cancelled
            && (x.Status == PickingAssemblyStatus.Closed
                ? x.SourceLinks.Any(link => link.DetachedAtUtc == null
                    && !db.ShippingExchangeTargets.Any(target => target.PickingAssemblyId == link.PickingAssemblyId
                        && target.ShippingOrderId == link.ShippingOrderId
                        && target.Stage == ShippingExchangeStage.PostConfirmed))
                : x.CreatedBy == userId || x.ResponsibleUserId == userId));
    }

    internal static IQueryable<ReplenishmentTask> Replenishment(ApplicationDbContext db, Guid warehouseId)
    {
        var addressed = db.Warehouses.Addressed();
        return db.ReplenishmentTasks.Where(x => x.WarehouseId == warehouseId
            && addressed.Any(w => w.Id == x.WarehouseId)
            && (x.Status == ReplenishmentTaskStatus.Ordered || x.Status == ReplenishmentTaskStatus.InProgress));
    }

    public async Task<OperatorQueueCounts> CountAsync(Guid warehouseId, string userId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var receiving = Receiving(db, warehouseId, userId);
        var picking = Picking(db, warehouseId, userId);
        var replenishment = Replenishment(db, warehouseId);
        return await db.Warehouses.Addressed().Where(x => x.Id == warehouseId)
            .Select(x => new OperatorQueueCounts(receiving.Count(), picking.Count(), replenishment.Count()))
            .SingleOrDefaultAsync(ct) ?? new OperatorQueueCounts(0, 0, 0);
    }
}
