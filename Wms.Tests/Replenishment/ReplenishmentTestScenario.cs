using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Picking;
using Wms.Application.Replenishment;
using Wms.Application.WarehouseEvents;
using Wms.Data;
using Wms.Tests.Infrastructure;
using Wms.Domain;
using Wms.Infrastructure.Data;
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
        var state = ReadyAssembly(warehouseId, skuId, quantity);
        Success(state.Assembly.CompleteStart(DateTimeOffset.UtcNow));
        return state;
    }

    public static (PickingAssembly Assembly, ShippingOrder Source) ReadyAssembly(
        Guid warehouseId, Guid skuId, decimal quantity, string picker = Worker)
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
        var assembly = PickingAssembly(warehouseId, picker);
        Value(assembly.AttachSource(sourceId, "{}",
            new Dictionary<Guid, decimal> { [skuId] = quantity }, picker,
            DateTimeOffset.UtcNow));
        var now = DateTimeOffset.UtcNow;
        var leaseId = Guid.NewGuid();
        Success(assembly.FreezeForStart(picker, now));
        Success(assembly.ClaimStart(leaseId, now, now.AddMinutes(10)));
        Success(assembly.RecordSourceStartResult(leaseId, sourceId, now, null));
        return (assembly, source);
    }

    public static ReplenishmentDispatcher Dispatcher(IDbContextFactory<ApplicationDbContext> database, TimeProvider? clock = null)
    {
        var store = new ReplenishmentStore(database);
        return new ReplenishmentDispatcher(store, store, new StockAvailabilityStore(database),
            new BuildPickingRoute(), clock ?? TimeProvider.System);
    }

    public static PickingSupplyCoordinator Supply(IDbContextFactory<ApplicationDbContext> database, TimeProvider? clock = null)
    {
        var store = new ReplenishmentStore(database);
        var assemblies = new PickingAssemblyStore(database);
        var stock = new StockAvailabilityStore(database);
        var routes = new AdjustPickingRouteStock(assemblies, stock, new BuildPickingRoute());
        return new PickingSupplyCoordinator(new PickingReservationDispatcher(store, assemblies, stock, routes,
            clock ?? TimeProvider.System), Dispatcher(database, clock));
    }

    public static ProcessWarehouseEvent EventProcessor(SqlDatabase database, TimeProvider? clock = null) =>
        new(new CommandExecutor(new CommandExecutionStore(database)), new WarehouseEventStore(database),
            [new PickingSupplyEventHandler(Supply(database, clock))], new WarehouseEventOptions(), clock ?? TimeProvider.System);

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
