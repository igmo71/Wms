using System.Globalization;
using Wms.Application.Authorization;
using Wms.Application.Picking;
using Wms.Application.Replenishment;
using Wms.Data;
using Wms.Tests.Infrastructure;
using Wms.Domain;
using Wms.Domain.Enums;
using static Wms.Tests.Infrastructure.TestSupport;

namespace Wms.Tests.Replenishment;

internal static class ReplenishmentTestScenario
{
    private static long _testNumberSequence;
    public const string Worker = "replenisher";
    public const string Manager = "manager";

    public static (PickingAssembly Assembly, ShippingOrder Source) ActiveAssembly(
        Guid warehouseId, Guid skuId, decimal quantity)
    {
        var sourceId = Guid.NewGuid();
        var source = Value(ShippingOrder.Create(new ShippingOrderImportSnapshot(
            sourceId, false, true, "РО Подпитки", DateTime.UtcNow,
            warehouseId, null, ShippingOrderStatus.Prepared,
            ShippingOrderQueue.LiveQueue, null, null,
            WarehouseOperation.CustomerShipment, Guid.NewGuid(),
            PartyType.Partner,
            [new ShippingOrderItemImportSnapshot(1, skuId, quantity,
                quantity, ShippingOrderAction.PickUp)], []),
            DateTimeOffset.UtcNow));
        var assembly = PickingAssembly(warehouseId, Worker);
        Value(assembly.AttachSource(sourceId, "{}",
            new Dictionary<Guid, decimal> { [skuId] = quantity }, Worker,
            DateTimeOffset.UtcNow));
        var now = DateTimeOffset.UtcNow;
        var leaseId = Guid.NewGuid();
        Success(assembly.FreezeForStart(Worker, now));
        Success(assembly.ClaimStart(leaseId, now, now.AddMinutes(10)));
        Success(assembly.RecordSourceStartResult(leaseId, sourceId, now, null));
        Success(assembly.CompleteStart(now));
        return (assembly, source);
    }

    public static ReplenishmentDispatcher Dispatcher(SqlDatabase database)
    {
        var store = new ReplenishmentStore(database);
        return new ReplenishmentDispatcher(store, store, new StockAvailabilityStore(database),
            new BuildPickingRoute(), TimeProvider.System);
    }

    public static GetPickingReplenishments PickingReplenishments(SqlDatabase database, WarehousePermission permission) =>
        new(new PickingAssemblyQueryStore(database), permission, new BuildPickingRoute(),
            new StockAvailabilityStore(database), new ReplenishmentStore(database), TimeProvider.System,
            Dispatcher(database));

    public static void AssignTestNumber(ReplenishmentTask task) =>
        Success(task.AssignNumber(new DateTime(2097, 1, 1)
            .AddSeconds(Interlocked.Increment(ref _testNumberSequence))
            .ToString("yyMMdd-HHmmss", CultureInfo.InvariantCulture)));

    public static WarehousePermission Permission() => new(new BothRoles());

    private sealed class BothRoles : IWarehousePermissionStore
    {
        public Task<bool> HasManagerRoleAsync(string userId, CancellationToken ct) =>
            Task.FromResult(true);

        public Task<bool> HasOperatorRoleAsync(string userId, CancellationToken ct) =>
            Task.FromResult(true);
    }
}
