using Microsoft.EntityFrameworkCore;
using Wms.Application.CommandExecution;
using Wms.Application.Picking;
using Wms.Common;
using Wms.Domain;

namespace Wms.Data;

public sealed class ShippingExchangeStore(
    IDbContextFactory<ApplicationDbContext> contextFactory) : IShippingExchangeStore
{
    public async Task<OperationResult<IAsyncDisposable>> AcquireAsync(
        Guid shippingOrderId, CancellationToken ct)
    {
        if (shippingOrderId == Guid.Empty)
            return OperationError.Invalid("Укажите РО 1С для обмена.");
        return await OneSDocumentExchangeLock.AcquireAsync(contextFactory, shippingOrderId,
            "Обмен этого РО 1С уже выполняется. Повторите позже.", ct);
    }

    public async Task<ShippingExchangeState> ReadAsync(Guid pickingAssemblyId,
        Guid shippingOrderId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var addressed = db.Warehouses.Addressed();
        var assembly = await db.PickingAssemblies.AsNoTracking()
            .Where(x => x.Id == pickingAssemblyId && addressed.Any(w => w.Id == x.WarehouseId))
            .Select(x => (int?)x.Status).SingleOrDefaultAsync(ct);
        if (assembly is null) return new ShippingExchangeState(null, null, null);
        var target = await db.ShippingExchangeTargets.AsNoTracking()
            .SingleOrDefaultAsync(x => x.PickingAssemblyId == pickingAssemblyId
                && x.ShippingOrderId == shippingOrderId, ct);
        var snapshot = await db.PickingAssemblySourceLinks.AsNoTracking()
            .Where(x => x.PickingAssemblyId == pickingAssemblyId
                && x.ShippingOrderId == shippingOrderId
                && x.DetachedAtUtc == null)
            .Select(x => x.PlanSourceSnapshotJson).SingleOrDefaultAsync(ct);
        return new ShippingExchangeState(target, snapshot,
            assembly is int status ? (Wms.Domain.Enums.PickingAssemblyStatus)status : null);
    }

    public async Task<ShippingExchangeTarget?> LoadTargetAsync(
        ICommandExecutionContext context, Guid pickingAssemblyId,
        Guid shippingOrderId, CancellationToken ct)
    {
        var session = context as CommandExecutionStore.Session
            ?? throw new InvalidOperationException("Обмен требует складскую сессию команды.");
        await session.BeginSerializableAsync(ct);
        return await session.Db.ShippingExchangeTargets.SingleOrDefaultAsync(
            x => x.PickingAssemblyId == pickingAssemblyId
                && x.ShippingOrderId == shippingOrderId, ct);
    }
}
