using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wms.Application.Reports.EmployeePerformance;
using Wms.Application.WarehouseQueues;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;

namespace Wms.Tests.Reports;

[Collection(SqlDatabaseCollection.Name)]
public sealed class EmployeePerformancePickingTests(SqlDatabase database)
{
    [Fact]
    public async Task Report_combines_address_picks_and_confirmed_store_fact_by_badge()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Report warehouse" };
        var sku = new StockKeepingUnit
        {
            Id = Guid.NewGuid(), Name = "Report SKU", WeightKg = 1.5
        };
        var zone = Zone(warehouse.Id, "REPORT", ZoneType.Storage);
        var location = Location(warehouse.Id, zone, 1);
        var sourceId = Guid.NewGuid();
        var source = Value(ShippingOrder.Create(new ShippingOrderImportSnapshot(
            sourceId, false, true, "REPORT-1", DateTime.UtcNow,
            warehouse.Id, null, ShippingOrderStatus.Prepared,
            ShippingOrderQueue.Unknown, null, null,
            WarehouseOperation.CustomerShipment, Guid.NewGuid(),
            PartyType.Partner,
            [new ShippingOrderItemImportSnapshot(1, sku.Id, 5, 5,
                ShippingOrderAction.PickUp)], []), DateTimeOffset.UtcNow));
        var assembly = PickingAssembly(warehouse.Id, "worker-a");
        Value(assembly.AttachSource(sourceId, "{\"source\":1}",
            new Dictionary<Guid, decimal> { [sku.Id] = 5 },
            "worker-a", DateTimeOffset.UtcNow));
        var started = DateTimeOffset.UtcNow;
        var leaseId = Guid.NewGuid();
        Success(assembly.FreezeForStart("worker-a", started));
        Success(assembly.ClaimStart(leaseId, started, started.AddMinutes(10)));
        Success(assembly.RecordSourceStartResult(leaseId, sourceId, started, null));
        Success(assembly.CompleteStart(started));
        var first = Value(PickingEntry.Create(assembly.Id, warehouse.Id,
            location.Id, sku.Id, null, 2, "worker-a",
            started.AddMinutes(1)));
        var second = Value(PickingEntry.Create(assembly.Id, warehouse.Id,
            location.Id, sku.Id, null, 3, "worker-b",
            started.AddMinutes(2)));
        Success(assembly.Close("worker-a", assembly.OperationalRevision,
            started.AddMinutes(3)));

        await using (var db = database.CreateDbContext())
        {
            db.AddRange(warehouse, sku, zone, location, source, assembly,
                first, second);
            await db.SaveChangesAsync();
        }

        var report = new EmployeePerformanceReportService(database);
        var summary = await report.GetSummaryAsync(new EmployeePerformanceSummaryQuery
        {
            WarehouseId = warehouse.Id, Take = 10
        });
        Assert.Equal(2, summary.TotalItems);
        Assert.Equal(2, summary.Totals.DocumentCount);
        Assert.Equal(2, summary.Totals.PositiveLineCount);
        Assert.Equal(7.5, summary.Totals.KnownFactWeightKg);
        Assert.All(summary.Items, x => Assert.Equal(1, x.DocumentCount));

        var details = await report.GetDetailsAsync(new EmployeePerformanceDetailsQuery
        {
            WarehouseId = warehouse.Id, UserId = "worker-b", Take = 10
        });
        var item = Assert.Single(details.Items);
        Assert.Equal(assembly.Id, item.DocumentId);
        Assert.Equal(4.5, item.KnownFactWeightKg);
        Assert.Equal(started.AddMinutes(2), item.StartedAtUtc);
        Assert.Equal(started.AddMinutes(2), item.CompletedAtUtc);

        var receipt = Guid.NewGuid();
        var shipment = Guid.NewGuid();
        var storeStart = started.AddMinutes(4);
        var storeEnd = storeStart.AddMinutes(6);
        var receiptFacts = new WarehouseQueueCompletionLine[]
        {
            new(1, sku.Id, Guid.Empty, 3, 4, Guid.NewGuid(), "Излишек"),
            new(2, sku.Id, Guid.NewGuid(), 2, 1, Guid.NewGuid(), "Недостача"),
            new(3, sku.Id, Guid.NewGuid(), 2, 0, Guid.NewGuid(), "Недостача")
        };
        await using (var db = database.CreateDbContext())
        {
            db.AddRange(
                StoreTransition(WarehouseQueueOrderKind.Receiving, receipt, warehouse.Id,
                    "worker-a", storeStart, "STORE-R"),
                StoreTransition(WarehouseQueueOrderKind.Receiving, receipt, warehouse.Id,
                    "worker-b", storeEnd, "STORE-R", receiptFacts),
                StoreTransition(WarehouseQueueOrderKind.Shipping, shipment, warehouse.Id,
                    "store-only", storeEnd.AddMinutes(1), "STORE-S",
                    [new WarehouseQueueCompletionLine(1, sku.Id, Guid.Empty, 1, 1, null, null)]),
                StoreTransition(WarehouseQueueOrderKind.Shipping, Guid.NewGuid(), warehouse.Id,
                    "worker-a", storeEnd.AddMinutes(2), "STORE-PENDING", receiptFacts, confirmed: false));
            await db.SaveChangesAsync();
        }

        var combined = await report.GetSummaryAsync(new EmployeePerformanceSummaryQuery
        {
            WarehouseId = warehouse.Id, Take = 10
        });
        Assert.Equal(3, combined.TotalItems);
        Assert.Equal(4, combined.Totals.DocumentCount);
        Assert.Equal(5, combined.Totals.PositiveLineCount);
        Assert.Equal(15, combined.Totals.KnownFactWeightKg);
        Assert.False(combined.Totals.IsFactWeightComplete);
        Assert.Equal(1, combined.Items.Single(row => row.UserId == "worker-a").DocumentCount);
        Assert.Equal(2, combined.Items.Single(row => row.UserId == "worker-b").DocumentCount);

        var limited = await report.GetDetailsAsync(new EmployeePerformanceDetailsQuery
        {
            WarehouseId = warehouse.Id, UserId = "worker-b", Take = 1
        });
        Assert.Equal(2, limited.TotalItems);
        var received = Assert.Single(limited.Items);
        Assert.Equal(receipt, received.DocumentId);
        Assert.Equal(EmployeePerformanceDocumentType.StoreReceiving, received.DocumentType);
        Assert.Equal(2, received.PositiveLineCount);
        Assert.Equal(6, received.KnownFactWeightKg);
        Assert.False(received.IsFactWeightComplete);
        Assert.Equal(storeStart, received.StartedAtUtc);
        Assert.Equal(storeEnd, received.CompletedAtUtc);
        Assert.Equal(6d, received.DurationMinutes);

        var shippingOnly = await report.GetDetailsAsync(new EmployeePerformanceDetailsQuery
        {
            WarehouseId = warehouse.Id, UserId = "store-only", SearchString = "store-s",
            DocumentType = EmployeePerformanceDocumentType.StoreShipping, Take = 10
        });
        var shipped = Assert.Single(shippingOnly.Items);
        Assert.Equal(shipment, shipped.DocumentId);
        Assert.Null(shipped.StartedAtUtc);
        Assert.Null(shipped.DurationMinutes);
        Assert.True(shipped.IsFactWeightComplete);

        var employee = Assert.Single(await report.SearchUsersAsync(new EmployeePerformanceUserSearchQuery
        {
            WarehouseId = warehouse.Id, SearchString = "store-only"
        }));
        Assert.Equal("store-only", employee.Id);
    }

    private static WarehouseQueueTransition StoreTransition(WarehouseQueueOrderKind kind, Guid refKey, Guid warehouseId,
        string operatorId, DateTimeOffset at, string number, WarehouseQueueCompletionLine[]? facts = null, bool confirmed = true)
    {
        var source = JsonSerializer.Serialize(new { Number = number, Date = at.DateTime });
        var target = facts is null ? "{}" : JsonSerializer.Serialize(new WarehouseQueueCompletionTarget(
            "{}", new WarehouseQueueCompletionPlan(new string('A', 64), facts)));
        var transition = Value(WarehouseQueueTransition.Create(new WarehouseQueueTransitionIntent(kind, refKey,
            warehouseId, facts is null ? WarehouseQueueTransitionAction.Start : WarehouseQueueTransitionAction.Complete,
            "shared-session", operatorId, Guid.NewGuid(), new string('A', 64), source, target), at));
        Success(transition.RequestPatch(at));
        Success(transition.ConfirmPatch(at));
        if (confirmed)
        {
            Success(transition.RequestPost(at));
            Success(transition.AcceptPost(204, at));
            Success(transition.Confirm(source, at));
        }
        return transition;
    }
}
