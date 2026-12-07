using System.Text.Json;
using Wms.Application.Reports;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;

namespace Wms.Tests.Reports;

[Collection(SqlDatabaseCollection.Name)]
public sealed class EmployeeMotivationReportTests(SqlDatabase database)
{
    [Fact]
    public async Task Reheld_pallet_counts_once_and_order_allocations_do_not_multiply_weight()
    {
        const string firstWorker = "worker-a";
        const string lastWorker = "worker-b";
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Motivation warehouse" };
        var zone = Zone(warehouse.Id, "MOTIVATION", ZoneType.Reserve);
        var location = Location(warehouse.Id, zone, 1);
        var unit = new UnitOfMeasure { Id = Guid.NewGuid(), Name = "Килограмм", Abbreviation = "кг" };
        var sku = new StockKeepingUnit
        {
            Id = Guid.NewGuid(), Name = "Motivation SKU", BaseUnitOfMeasureId = unit.Id, WeightKg = 1
        };
        var assembly = PickingAssembly(warehouse.Id, firstWorker);
        var started = assembly.CreatedAtUtc.AddMinutes(1);
        var firstExpiry = DateOnly.FromDateTime(started.UtcDateTime).AddDays(6);
        var firstOrder = ShippingOrderFor(warehouse.Id, sku.Id, "MOT-1", 2, started);
        var secondOrder = ShippingOrderFor(warehouse.Id, sku.Id, "MOT-2", 3, started);
        Value(assembly.AttachSource(firstOrder.Id, "{}", new Dictionary<Guid, decimal> { [sku.Id] = 2 }, firstWorker, started));
        Value(assembly.AttachSource(secondOrder.Id, "{}", new Dictionary<Guid, decimal> { [sku.Id] = 3 }, firstWorker, started));
        var lease = Guid.NewGuid();
        Success(assembly.FreezeForStart(firstWorker, started));
        Success(assembly.ClaimStart(lease, started, started.AddMinutes(10)));
        Success(assembly.RecordSourceStartResult(lease, firstOrder.Id, started, null));
        Success(assembly.RecordSourceStartResult(lease, secondOrder.Id, started, null));
        Success(assembly.CompleteStart(started));

        var firstHold = PalletEvent("picking.pallet.held", assembly.Id, location.Id, sku.Id, firstWorker, started.AddMinutes(1));
        var returnedPick = Value(PickingEntry.Create(assembly.Id, warehouse.Id, location.Id, sku.Id,
            firstExpiry, 2, firstWorker, started.AddMinutes(2)));
        Success(returnedPick.Reduce(2, firstWorker, started.AddMinutes(3)));
        var returnedHold = PalletEvent("picking.pallet.returned", assembly.Id, location.Id, null, firstWorker, started.AddMinutes(4));
        var secondHold = PalletEvent("picking.pallet.held", assembly.Id, location.Id, sku.Id, firstWorker, started.AddMinutes(5));
        var firstPick = Value(PickingEntry.Create(assembly.Id, warehouse.Id, location.Id, sku.Id,
            firstExpiry, 2, firstWorker, started.AddMinutes(6)));
        var lastPick = Value(PickingEntry.Create(assembly.Id, warehouse.Id, location.Id, sku.Id,
            firstExpiry.AddDays(1), 3, lastWorker, started.AddMinutes(7)));
        var firstAllocation = Value(PickingAllocation.Create(assembly.Id, firstOrder.Id, sku.Id, 2));
        var secondAllocation = Value(PickingAllocation.Create(assembly.Id, secondOrder.Id, sku.Id, 3));
        Success(assembly.Close(firstWorker, assembly.OperationalRevision, started.AddMinutes(8)));

        await using (var db = database.CreateDbContext())
        {
            db.AddRange(warehouse, zone, location, unit, sku, firstOrder, secondOrder, assembly,
                firstHold, returnedPick, returnedHold, secondHold, firstPick, lastPick, firstAllocation, secondAllocation);
            await db.SaveChangesAsync();
        }

        var store = new EmployeeMotivationReportStore(database);
        var filter = new EmployeeMotivationFilter(started, started.AddHours(1), warehouse.Id, null);
        var summary = await store.ReadSummaryAsync(filter, EmployeeMotivationSort.Total, true, 0, 10, default);
        Assert.Equal(1, summary.Totals.Total);
        Assert.Equal(1, summary.Totals.GetCount(EmployeeMotivationMetric.PalletPicking));
        Assert.Equal(0, summary.Totals.GetCount(EmployeeMotivationMetric.WeightPicking));
        Assert.Equal(5d, summary.Totals.KnownWeightKg);
        Assert.False(summary.Totals.HasIncompletePickingHistory);
        Assert.Equal(lastWorker, summary.Items[0].User.Id);

        filter = filter with { UserId = lastWorker };
        var viewer = new EmployeeMotivationViewer(lastWorker, true, false);
        var pallets = await store.ReadDetailsAsync(filter, EmployeeMotivationMetric.PalletPicking, viewer, 0, 10, default);
        var pallet = Assert.Single(pallets.Items);
        Assert.Equal(lastPick.ConfirmedAtUtc, pallet.OccurredAtUtc);
        Assert.Equal(2, pallet.Facts.Count);
        var weights = await store.ReadDetailsAsync(filter, EmployeeMotivationMetric.PickingKg, viewer, 0, 10, default);
        var weight = Assert.Single(weights.Items);
        Assert.Equal(3d, weight.KnownWeightKg);
        Assert.Equal(3d, weights.Totals.KnownWeightKg);
        Assert.True(weight.IsWeightComplete);
        Assert.Equal(new[] { firstOrder.Id, secondOrder.Id }, weight.ShippingOrders.Select(x => x.Id).ToArray());
    }

    private static ShippingOrder ShippingOrderFor(Guid warehouseId, Guid skuId, string number, decimal quantity,
        DateTimeOffset time) => Value(ShippingOrder.Create(new ShippingOrderImportSnapshot(
        Guid.NewGuid(), false, true, number, time.UtcDateTime, warehouseId, null, ShippingOrderStatus.Prepared,
        ShippingOrderQueue.Unknown, null, null, WarehouseOperation.CustomerShipment, Guid.NewGuid(), PartyType.Partner,
        [new ShippingOrderItemImportSnapshot(1, skuId, quantity, quantity, ShippingOrderAction.PickUp)], []), time));

    private static WarehouseAuditEvent PalletEvent(string type, Guid assemblyId, Guid locationId, Guid? skuId,
        string userId, DateTimeOffset time) => Value(WarehouseAuditEvent.Create(type, time, userId,
        null, null, null, skuId, null, null, JsonSerializer.Serialize(new { LocationId = locationId }),
        pickingAssemblyId: assemblyId));
}
