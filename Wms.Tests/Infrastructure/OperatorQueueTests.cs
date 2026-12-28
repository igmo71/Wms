using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wms.Application.Authorization;
using Wms.Application.Picking;
using Wms.Application.Queries;
using Wms.Application.Replenishment;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using static Wms.Tests.Infrastructure.TestSupport;
using static Wms.Tests.Replenishment.ReplenishmentTestScenario;

namespace Wms.Tests.Infrastructure;

[Collection(SqlDatabaseCollection.Name)]
public sealed class OperatorQueueTests(SqlDatabase database)
{
    private const string Other = "second-operator";

    [Fact]
    public async Task Counts_match_operator_queues_across_warehouses_and_after_takeover()
    {
        var north = AddressedWarehouse(Guid.NewGuid(), "North");
        var south = AddressedWarehouse(Guid.NewGuid(), "South");
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Queue SKU" };
        var receiving = Zone(north.Id, "RC", ZoneType.Receiving);
        var dock = Location(north.Id, receiving, 1);
        var reserve = Zone(north.Id, "RS", ZoneType.Reserve);
        var pallet = Location(north.Id, reserve, 1);
        var (active, order) = ActiveAssembly(north.Id, sku.Id, 1);
        var cancelled = PickingAssembly(north.Id, Worker);
        var detached = Source(north.Id, sku.Id);
        var now = DateTimeOffset.UtcNow;
        Value(cancelled.AttachSource(detached.Id, "{}", new Dictionary<Guid, decimal> { [sku.Id] = 1 }, Worker, now));
        Success(cancelled.DetachSource(detached.Id, Worker, now));

        await using var seed = database.CreateDbContext();
        seed.AddRange(north, south, sku, receiving, dock, reserve, pallet, active, order, cancelled, detached,
            PickingAssembly(north.Id, Other), PickingAssembly(south.Id, Worker));
        foreach (var status in Enum.GetValues<ReceivingOrderStatus>())
        {
            var receipt = Value(ReceivingOrder.CreateNew(north.Id, now));
            AssignTestReceivingOrderNumber(receipt);
            if (status is ReceivingOrderStatus.InReceiving or ReceivingOrderStatus.Received)
            {
                Value(receipt.JoinCurrentCycle(dock.Id, Worker, now));
                Value(receipt.CompleteCurrentCycle(Worker, now, false, "{}", "{}", false, []));
            }
            if (status == ReceivingOrderStatus.InReceiving)
            {
                Value(receipt.ReopenForNextCycle(now));
                Value(receipt.JoinCurrentCycle(dock.Id, "first-operator", now));
                Value(receipt.JoinCurrentCycle(null, Other, now));
            }
            if (status == ReceivingOrderStatus.Deleted)
                Success(receipt.Delete(Worker, now));
            Assert.Equal(status, receipt.Status);
            seed.Add(receipt);
        }

        foreach (var status in Enum.GetValues<ReplenishmentTaskStatus>())
        {
            var product = new StockKeepingUnit { Id = Guid.NewGuid(), Name = status.ToString() };
            var task = Value(ReplenishmentTask.Order(Guid.NewGuid(), north.Id, product.Id,
                new Dictionary<Guid, decimal> { [active.Id] = 1 }, null, null, Worker, now));
            AssignTestNumber(task);
            if (status is ReplenishmentTaskStatus.InProgress or ReplenishmentTaskStatus.Completed)
            {
                var cycle = Value(task.StartSource(Guid.NewGuid(), pallet.Id, Other, now));
                if (status == ReplenishmentTaskStatus.Completed)
                {
                    task.ReduceStartedDemand(new Dictionary<Guid, decimal>(), now);
                    Success(task.CompleteSource(cycle.Id, pallet.Id, Other, now));
                }
            }
            if (status == ReplenishmentTaskStatus.Cancelled) Success(task.Cancel(Worker, now));
            Assert.Equal(status, task.Status);
            seed.AddRange(product, task);
        }
        await seed.SaveChangesAsync();

        await CheckCounts(north.Id, Worker, new(0, 1, 2));
        await CheckCounts(north.Id, Other, new(1, 1, 2));
        await CheckCounts(south.Id, Worker, new(0, 1, 0));
        await CheckCounts(south.Id, Other, new(0, 0, 0));
        Success(active.TakeOver(Other, active.OperationalRevision, DateTimeOffset.UtcNow));
        await seed.SaveChangesAsync();
        await CheckCounts(north.Id, Worker, new(0, 0, 2));
        await CheckCounts(north.Id, Other, new(1, 2, 2));

        var manager = await new PickingAssemblyQueryStore(database).ListForManagerAsync(default);
        Assert.Contains(manager, item => item.Id == cancelled.Id);
        Assert.Equal(3, manager.Count(x => x.WarehouseId == north.Id));
    }

    [Fact]
    public async Task Only_responsible_operator_sees_pending_exchange_and_manager_keeps_full_history()
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "History");
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Picking history" };
        await using var db = database.CreateDbContext();
        db.AddRange(warehouse, sku);
        var missing = Closed(secondTarget: null);
        var partial = Closed(ShippingExchangeStage.PatchConfirmed);
        await db.SaveChangesAsync();
        var before = await CheckVisible();
        for (var i = 0; i < 20; i++) Closed(ShippingExchangeStage.PostConfirmed);
        await db.SaveChangesAsync();
        Assert.Equal(before, await CheckVisible());
        var manager = await new PickingAssemblyQueryStore(database).ListForManagerAsync(default);
        Assert.Equal(22, manager.Count(x => x.WarehouseId == warehouse.Id));

        async Task<long[]> CheckVisible()
        {
            var reads = new QueueReads();
            var queries = new PickingAssemblyQueryStore(database.WithInterceptor(reads));
            var items = await queries.ListForOperatorAsync(warehouse.Id, Other, default);
            Assert.Equal(2, items.Count);
            Assert.All(items, item => Assert.True(item.HasWarning));
            Assert.Contains(items.Single(x => x.Id == missing).Sources, s => s.ExchangeStage is null);
            Assert.Contains(items.Single(x => x.Id == partial).Sources,
                s => s.ExchangeStage == ShippingExchangeStage.PatchConfirmed);
            Assert.All(items, item => Assert.Equal(2, item.Sources.Count));
            var sql = reads.Commands[0].Sql;
            Assert.Contains("EXISTS", sql);
            Assert.Contains("ShippingExchangeTargets", sql);
            Assert.Contains("PickingAssemblySourceLinks", sql);
            Assert.DoesNotContain("PlanSourceSnapshotJson", sql);
            Assert.DoesNotContain("ReviewedSourceJson", sql);
            Assert.DoesNotContain("TargetDocumentJson", sql);
            Assert.DoesNotContain("CurrentSourceJson", sql);
            await CheckCounts(warehouse.Id, Other, new(0, 2, 0));
            await CheckCounts(warehouse.Id, Worker, new(0, 0, 0));
            return reads.Commands.Select(command => command.Reads).ToArray();
        }

        Guid Closed(ShippingExchangeStage? secondTarget)
        {
            var assembly = PickingAssembly(warehouse.Id, Worker);
            var first = Source(warehouse.Id, sku.Id);
            var second = Source(warehouse.Id, sku.Id);
            var detached = Source(warehouse.Id, sku.Id);
            var now = DateTimeOffset.UtcNow;
            foreach (var source in new[] { first, second, detached })
                Value(assembly.AttachSource(source.Id, "{}", new Dictionary<Guid, decimal> { [sku.Id] = 1 }, Worker, now));
            Success(assembly.DetachSource(detached.Id, Worker, now));
            Success(assembly.FreezeForStart(Worker, now));
            var lease = Guid.NewGuid();
            Success(assembly.ClaimStart(lease, now, now.AddMinutes(10)));
            foreach (var link in assembly.ActiveSources)
                Success(assembly.RecordSourceStartResult(lease, link.ShippingOrderId, now, null));
            Success(assembly.CompleteStart(now));
            Success(assembly.TakeOver(Other, assembly.OperationalRevision, now));
            Success(assembly.Close(Manager, assembly.OperationalRevision, now));
            db.AddRange(assembly, first, second, detached);
            AddTarget(first.Id, ShippingExchangeStage.PostConfirmed);
            if (secondTarget is { } stage) AddTarget(second.Id, stage);
            return assembly.Id;

            void AddTarget(Guid sourceId, ShippingExchangeStage stage)
            {
                var target = Value(ShippingExchangeTarget.Create(assembly.Id, sourceId,
                    assembly.OperationalRevision, "{}", "{}"));
                Success(target.RecordPatchRequest(target.OperationalRevision, now));
                Success(target.ConfirmPatch(target.OperationalRevision, now));
                if (stage == ShippingExchangeStage.PostConfirmed)
                {
                    Success(target.RecordPostRequest(target.OperationalRevision, now));
                    Success(target.AcceptPost(target.OperationalRevision, now));
                    Success(target.ConfirmPost(target.OperationalRevision, now));
                }
                db.Add(target);
            }
        }
    }

    [Fact]
    public async Task Invalid_or_manager_only_requests_do_not_read_queues()
    {
        var reads = new PickingReads();
        var counts = new GetOperatorQueueCounts(new OperatorQueueStore(database.WithInterceptor(reads)),
            new WarehousePermission(new ManagerOnly()));
        Error(await counts.ExecuteAsync(Guid.Empty, Worker), OperationErrorType.Invalid);
        Error(await counts.ExecuteAsync(Guid.NewGuid(), " "), OperationErrorType.Invalid);
        Error(await counts.ExecuteAsync(Guid.NewGuid(), Manager), OperationErrorType.Conflict);
        Assert.Empty(reads.Commands);
    }

    private async Task CheckCounts(Guid warehouseId, string user, OperatorQueueCounts expected)
    {
        var reads = new PickingReads();
        var query = new GetOperatorQueueCounts(new OperatorQueueStore(database.WithInterceptor(reads)), Permission());
        var counts = Value(await query.ExecuteAsync(warehouseId, user));
        Assert.Equal(expected, counts);
        var sql = Assert.Single(reads.Commands);
        Assert.Equal(3, sql.Split("COUNT(*)", StringSplitOptions.None).Length - 1);
        Assert.Contains("ShippingExchangeTargets", sql);
        Assert.DoesNotContain("ReviewedSourceJson", sql);
        Assert.DoesNotContain("TargetDocumentJson", sql);
        Assert.DoesNotContain("ReceivingOrderSourceLinks", sql);
        Assert.DoesNotContain("ReplenishmentContributions", sql);

        var receipts = await new ReceivingWorkQueryStore(database).ListQueueAsync(warehouseId, user, default);
        var picks = Value(await new GetPickingAssemblies(new PickingAssemblyQueryStore(database), Permission())
            .ExecuteAsync(warehouseId, user));
        var tasks = Value(await new GetReplenishmentTasks(new ReplenishmentStore(database), Permission())
            .ExecuteAsync(warehouseId, user));
        Assert.Equal(new OperatorQueueCounts(receipts.Count, picks.Count, tasks.Count), counts);
    }

    private static ShippingOrder Source(Guid warehouseId, Guid skuId) =>
        Value(ShippingOrder.Create(new ShippingOrderImportSnapshot(Guid.NewGuid(), false, true, "РО",
            DateTime.UtcNow, warehouseId, null, ShippingOrderStatus.Prepared, ShippingOrderQueue.LiveQueue,
            null, null, WarehouseOperation.CustomerShipment, Guid.NewGuid(), PartyType.Partner,
            [new ShippingOrderItemImportSnapshot(1, skuId, 1, 1, ShippingOrderAction.PickUp)], []),
            DateTimeOffset.UtcNow));

    private sealed class ManagerOnly : IWarehousePermissionStore
    {
        public Task<bool> HasManagerRoleAsync(string userId, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> HasOperatorRoleAsync(string userId, CancellationToken ct) => Task.FromResult(false);
    }

    private sealed class QueueReads : DbCommandInterceptor
    {
        public List<(string Sql, long Reads)> Commands { get; } = [];

        public override InterceptionResult DataReaderDisposing(DbCommand command,
            DataReaderDisposingEventData eventData, InterceptionResult result)
        {
            Commands.Add((command.CommandText, eventData.ReadCount));
            return result;
        }
    }
}
