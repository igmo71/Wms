using System.Collections.Concurrent;
using System.Net;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Picking;
using Wms.Application.WarehouseEvents;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Infrastructure.Data;
using Wms.Domain.Enums;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;
using static Wms.Tests.Replenishment.ReplenishmentTestScenario;

namespace Wms.Tests.Picking;

[Collection(SqlDatabaseCollection.Name)]
public sealed class PickingAssemblySafetyTests(SqlDatabase database)
{
    [Theory]
    [InlineData(1, false, ShippingOrderQueue.OwnDelivery)]
    [InlineData(3, false, ShippingOrderQueue.LiveQueue)]
    [InlineData(3, true, ShippingOrderQueue.CollectByDate)]
    public async Task Physical_work_keeps_plan_fact_and_priority_without_loading_source_snapshots(
        int sourceCount, bool detachUrgent, ShippingOrderQueue expected)
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "Picking reads");
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Picking SKU" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var cell = Location(warehouse.Id, zone, 1);
        var assembly = PickingAssembly(warehouse.Id, Worker);
        var now = DateTimeOffset.UtcNow;
        var lease = Guid.NewGuid();
        ShippingOrderQueue[] queues = [ShippingOrderQueue.OwnDelivery, ShippingOrderQueue.CollectByDate,
            ShippingOrderQueue.LiveQueue];
        var sources = queues.Take(sourceCount).Select((queue, i) =>
            ShippingOrder(Guid.NewGuid(), warehouse.Id, sku.Id, i + 2, queue)).ToArray();
        for (var i = 0; i < sources.Length; i++)
            Value(assembly.AttachSource(sources[i].Id, $"{{\"version\":{i + 1}}}",
                new Dictionary<Guid, decimal> { [sku.Id] = i + 2 }, Worker, now));
        if (detachUrgent)
            Success(assembly.DetachSource(sources[^1].Id, Worker, now));
        Success(assembly.FreezeForStart(Worker, now));
        Success(assembly.ClaimStart(lease, now, now.AddMinutes(10)));
        foreach (var link in assembly.ActiveSources)
            Success(assembly.RecordSourceStartResult(lease, link.ShippingOrderId, now, null));
        Success(assembly.CompleteStart(now));
        var entry = Value(PickingEntry.Create(assembly.Id, warehouse.Id, cell.Id, sku.Id, null, 1, Worker, now));
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(sources);
            seed.AddRange(warehouse, zone, cell, sku, assembly, entry,
                Balance(warehouse.Id, cell.Id, sku.Id, 10),
                Value(PickingReservation.Create(entry.Id, assembly.Id, warehouse.Id, cell.Id, sku.Id, null, 1, Worker, now)));
            await seed.SaveChangesAsync();
        }

        var sql = new PickingReads();
        var factory = database.WithInterceptor(sql);
        var store = new PickingAssemblyStore(factory);
        var sessions = new CommandExecutionStore(factory);
        var scan = await store.ReadWorkAsync(assembly.Id, cell.Code, default);
        CheckWork(scan);
        Assert.Equal(sku.Id, Assert.Single(scan.CellSkus).Id);
        Assert.Equal(cell.Id, scan.Location!.Id);
        Assert.Empty(scan.Assembly!.SourceLinks);
        await using (var session = await sessions.OpenSessionAsync(default))
        {
            var change = Value(await store.LoadStockChangeAsync(session, assembly.Id, cell.Code, sku.Id, default));
            CheckWork(change.Work);
            Assert.Empty(change.Work.Assembly!.SourceLinks);
            var owners = await store.LoadRouteOwnersAsync(session, [assembly.Id], sku.Id, default);
            Assert.Equal(expected, Assert.Single(owners).PriorityQueue);
            var demand = await new ReplenishmentStore(factory).LoadDemandAsync(session, warehouse.Id, sku.Id, default);
            Assert.Equal(expected, Assert.Single(demand).PriorityQueue);
        }
        await using (var session = await sessions.OpenSessionAsync(default))
        {
            var returned = Value(await store.LoadReturnStockAsync(session, assembly.Id, entry.Id, cell.Code, default));
            CheckWork(returned.Work);
        }
        Assert.Contains(sql.Commands, s => s.Contains("[PickingAssemblyPlanLines]"));
        Assert.DoesNotContain(sql.Commands, s => s.Contains("[PlanSourceSnapshotJson]") || s.Contains("[CurrentSourceJson]"));

        sql.Commands.Clear();
        await using (var session = await sessions.OpenSessionAsync(default))
        {
            var closing = await store.LoadWorkAsync(session, assembly.Id, null, includeSources: true, ct: default);
            CheckWork(closing);
            Assert.Equal(assembly.SourceLinks.OrderBy(x => x.ShippingOrderId).Select(x => x.PlanSourceSnapshotJson),
                closing.Assembly!.SourceLinks.OrderBy(x => x.ShippingOrderId).Select(x => x.PlanSourceSnapshotJson));
            Assert.Equal(assembly.ActiveSources.Count, closing.Assembly.ActiveSources.Count);
        }
        Assert.Contains(sql.Commands, s => s.Contains("[PlanSourceSnapshotJson]"));
        Assert.DoesNotContain(sql.Commands, s => s.Contains("[PlanSourceSnapshotJson]") && s.Contains("[PickingAssemblyPlanLines]"));

        void CheckWork(PickingWorkState work)
        {
            Assert.Equal(assembly.OperationalRevision, work.Assembly!.OperationalRevision);
            Assert.Equal(assembly.PlanLines.OrderBy(x => x.ShippingOrderId).Select(x => (x.ShippingOrderId, x.Quantity)),
                work.Assembly.PlanLines.OrderBy(x => x.ShippingOrderId).Select(x => (x.ShippingOrderId, x.Quantity)));
            Assert.Equal(entry.Id, Assert.Single(work.Entries).Id);
        }
    }

    [Fact]
    public async Task Full_read_holds_assembly_revision_until_both_collections_are_read()
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "Split read");
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Picking SKU" };
        var (assembly, source) = ActiveAssembly(warehouse.Id, sku.Id, 5);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, assembly, source);
            await seed.SaveChangesAsync();
        }

        // Try a competing write from a different connection after the header has been read.
        var attempted = false;
        var sql = new PickingReads(async ct =>
        {
            await using var writer = database.CreateDbContext();
            var error = await Assert.ThrowsAsync<SqlException>(() => writer.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE [PickingAssemblies] WITH (NOWAIT) SET [OperationalRevision] = [OperationalRevision] + 1 WHERE [Id] = {assembly.Id}", ct));
            Assert.Equal(1222, error.Number);
            attempted = true;
        });
        var store = new PickingAssemblyStore(database.WithInterceptor(sql));
        var read = await store.ReadAssemblyAsync(assembly.Id, default);
        Assert.True(attempted);
        Assert.Equal(assembly.OperationalRevision, read!.OperationalRevision);
        Assert.Equal(source.Id, Assert.Single(read.ActiveSources).ShippingOrderId);
        Assert.Equal(5m, Assert.Single(read.PlanLines).Quantity);

        await using var after = database.CreateDbContext();
        var current = await after.PickingAssemblies.Include(x => x.SourceLinks).Include(x => x.PlanLines)
            .AsSplitQuery().SingleAsync(x => x.Id == assembly.Id);
        Success(current.ChangePlan(source.Id, new Dictionary<Guid, decimal> { [sku.Id] = 4 }, read.OperationalRevision));
        await after.SaveChangesAsync();
        var updated = await new PickingAssemblyStore(database).ReadAssemblyAsync(assembly.Id, default);
        Assert.True(updated!.OperationalRevision > read.OperationalRevision);
        Assert.Equal(4m, Assert.Single(updated.PlanLines).Quantity);
    }

    [Fact]
    public async Task Starting_before_stock_fact_delivery_first_reserves_for_active_assembly()
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "Pending stock fact at start");
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Picking SKU" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var cell = Location(warehouse.Id, zone, 1);
        var (active, activeSource) = ActiveAssembly(warehouse.Id, sku.Id, 8);
        var (ready, readySource) = ReadyAssembly(warehouse.Id, sku.Id, 8, "next-picker");
        var fact = new WarehouseEvent("test.stock.changed", warehouse.Id, sku.Id,
            "test.stock.changed", "stock-worker", Guid.NewGuid(), cell.Id, DateTimeOffset.UtcNow,
            [WarehouseEventPublisher.PickingSupplyHandler]);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, cell, active, activeSource, ready, readySource, fact,
                Balance(warehouse.Id, cell.Id, sku.Id, 10));
            await seed.SaveChangesAsync();
        }

        var reader = new MutableReader([]);
        var writer = new MutableWriter(reader, Guid.Empty);
        var request = new StartPickingAssemblyRequest(Guid.NewGuid(), ready.Id, ready.ResponsibleUserId);
        Assert.Equal(PickingAssemblyStatus.InProgress, Value(await Start(reader, writer).ExecuteAsync(request)).Status);
        Assert.Empty(writer.PatchCalls);

        await using var verify = database.CreateDbContext();
        Assert.False(await verify.WarehouseEventProcessings.AnyAsync(x => x.WarehouseEventId == fact.Id
            && x.ProcessedAtUtc != null));
        var reserves = await verify.PickingRouteReservations.AsNoTracking().Where(x => x.WarehouseId == warehouse.Id)
            .ToDictionaryAsync(x => x.PickingAssemblyId, x => x.Quantity);
        Assert.Equal(8m, reserves[active.Id]);
        Assert.Equal(2m, reserves[ready.Id]);
        var processor = EventProcessor(database);
        while (!await verify.WarehouseEventProcessings.AnyAsync(x => x.WarehouseEventId == fact.Id
                   && x.ProcessedAtUtc != null))
            Assert.True(Value(await processor.ExecuteAsync(default)));
        var after = await verify.PickingRouteReservations.AsNoTracking().Where(x => x.WarehouseId == warehouse.Id)
            .ToDictionaryAsync(x => x.PickingAssemblyId, x => x.Quantity);
        Assert.Equal(reserves.OrderBy(x => x.Key), after.OrderBy(x => x.Key));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task PickingRouteReservation_issues_concurrent_ready_starts_in_priority_order_once(
        bool laterStartHasPriority, bool useReplenishment)
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "Concurrent picking starts");
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Picking SKU" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var location = Location(warehouse.Id, zone, 1);
        var reserveZone = Zone(warehouse.Id, "RES", ZoneType.Reserve);
        var reserve = Location(warehouse.Id, reserveZone, 1);
        var first = PickingAssembly(warehouse.Id, "first-picker");
        var second = PickingAssembly(warehouse.Id, "second-picker");
        var now = DateTimeOffset.UtcNow;
        var firstSource = ShippingOrder(Guid.NewGuid(), warehouse.Id, sku.Id, 8, ShippingOrderQueue.CollectByDate);
        var secondSource = ShippingOrder(Guid.NewGuid(), warehouse.Id, sku.Id, 8,
            laterStartHasPriority ? ShippingOrderQueue.LiveQueue : ShippingOrderQueue.CollectByDate);

        MarkReady(first, firstSource.Id, now);
        MarkReady(second, secondSource.Id, now.AddMilliseconds(1));
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, location, firstSource, secondSource, first, second,
                Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, location.Id, sku.Id, useReplenishment ? 4 : 10, now)));
            if (useReplenishment)
                seed.AddRange(reserveZone, reserve,
                    Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, reserve.Id, sku.Id, 20, now)));
            await seed.SaveChangesAsync();
        }

        var reader = new MutableReader([]);
        var writer = new MutableWriter(reader, Guid.NewGuid());
        var start = Start(reader, writer);
        var firstRequest = new StartPickingAssemblyRequest(Guid.NewGuid(), first.Id, "first-picker");
        var secondRequest = new StartPickingAssemblyRequest(Guid.NewGuid(), second.Id, "second-picker");
        var completed = await Task.WhenAll(start.ExecuteAsync(firstRequest), start.ExecuteAsync(secondRequest));
        Assert.All(completed, result => Assert.Equal(PickingAssemblyStatus.InProgress, Value(result).Status));
        Assert.Equal(PickingAssemblyStatus.InProgress, Value(await start.ExecuteAsync(firstRequest)).Status);
        Assert.Equal(PickingAssemblyStatus.InProgress, Value(await start.ExecuteAsync(secondRequest)).Status);
        Assert.Empty(writer.PatchCalls);

        await using var verify = database.CreateDbContext();
        var reservations = await verify.PickingRouteReservations
            .Where(x => x.WarehouseId == warehouse.Id).ToDictionaryAsync(x => x.PickingAssemblyId);
        if (useReplenishment)
        {
            Assert.Equal(4m, Assert.Single(reservations).Value.Quantity);
            var order = await verify.ReplenishmentTasks.Include(x => x.Contributions)
                .SingleAsync(x => x.WarehouseId == warehouse.Id);
            Assert.Equal(ReplenishmentTaskStatus.Ordered, order.Status);
            Assert.Equal(12m, order.OrderedQuantity);
            Assert.Equal(4m, order.Contributions.Single(x => x.PickingAssemblyId == first.Id).RemainingQuantity);
            Assert.Equal(8m, order.Contributions.Single(x => x.PickingAssemblyId == second.Id).RemainingQuantity);
        }
        else
        {
            Assert.Equal(2, reservations.Count);
            Assert.Equal(laterStartHasPriority ? 2m : 8m, reservations[first.Id].Quantity);
            Assert.Equal(laterStartHasPriority ? 8m : 2m, reservations[second.Id].Quantity);
        }
        Assert.Equal(2, await verify.CommandReceipts.CountAsync(x =>
            x.CommandType == "picking.assembly.start.allocate"
            && (x.ResultResourceId == first.Id || x.ResultResourceId == second.Id)));
        Assert.False(await verify.PickingEntries.AnyAsync(x => x.WarehouseId == warehouse.Id));

        void MarkReady(PickingAssembly assembly, Guid sourceId, DateTimeOffset readyAt)
        {
            var lease = Guid.NewGuid();
            Value(assembly.AttachSource(sourceId, "{\"version\":1}",
                new Dictionary<Guid, decimal> { [sku.Id] = 8 }, assembly.ResponsibleUserId, now));
            Success(assembly.FreezeForStart(assembly.ResponsibleUserId, now));
            Success(assembly.ClaimStart(lease, now, now.AddMinutes(10)));
            Success(assembly.RecordSourceStartResult(lease, sourceId, readyAt, null));
        }
    }

    [Theory]
    [InlineData(true, WarehouseType.Store)]
    [InlineData(false, WarehouseType.Addressed)]
    public async Task Direct_assembly_creation_requires_active_addressed_source(bool active, WarehouseType type)
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid() };
        Success(warehouse.ConfigureOperations(active, type));
        var id = Guid.NewGuid();
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "SKU" };
        await using var db = database.CreateDbContext();
        db.AddRange(warehouse, sku, ShippingOrder(id, warehouse.Id, sku.Id, 1));
        await db.SaveChangesAsync();
        var reader = new MutableReader([Source(id, warehouse.Id, sku.Id, 1)]);
        var create = new CreatePickingAssembly(new CommandExecutor(new CommandExecutionStore(database)),
            new PickingAssemblyStore(database),
            new SynchronizeShippingSource(reader, new NoOpSourceStore(), TimeProvider.System),
            Permission(), TimeProvider.System);
        var request = new CreatePickingAssemblyRequest(Guid.NewGuid(), id, warehouse.Id, "operator");
        Assert.False((await create.ExecuteAsync(request)).IsSuccess);
        Assert.False(await db.PickingAssemblies.AnyAsync(x => x.WarehouseId == warehouse.Id));
        Assert.False(await db.CommandReceipts.AnyAsync(x => x.RequestId == request.RequestId));
    }

    [Fact]
    public async Task Concurrent_attach_never_duplicates_source_and_conflicted_request_can_retry()
    {
        var warehouseId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var sourceIds = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        var assemblies = new[] { PickingAssembly(warehouseId, "operator"),
            PickingAssembly(warehouseId, "operator") };
        var reader = new MutableReader(sourceIds.Select(id => Source(id, warehouseId, skuId, 2)));
        await using (var seed = database.CreateDbContext())
        {
            seed.Add(AddressedWarehouse(warehouseId, "Concurrent picking links"));
            seed.Add(new StockKeepingUnit { Id = skuId, Name = "Picking SKU" });
            foreach (var sourceId in sourceIds)
                seed.Add(ShippingOrder(sourceId, warehouseId, skuId, 2));
            for (var index = 0; index < assemblies.Length; index++)
            {
                Value(assemblies[index].AttachSource(sourceIds[index], "{\"version\":1}",
                    new Dictionary<Guid, decimal> { [skuId] = 2 }, "operator",
                    DateTimeOffset.UtcNow));
                seed.Add(assemblies[index]);
            }
            await seed.SaveChangesAsync();
        }

        var executor = new CommandExecutor(new CommandExecutionStore(
            database.WithInterceptor(new ReceiptSaveBarrier())));
        var attach = new AttachPickingSource(executor, new PickingAssemblyStore(database),
            new SynchronizeShippingSource(reader, new NoOpSourceStore(), TimeProvider.System),
            Permission(), TimeProvider.System);
        var requests = assemblies.Select(x => new AttachPickingSourceRequest(
            Guid.NewGuid(), x.Id, sourceIds[2], "operator")).ToArray();
        var results = await Task.WhenAll(requests.Select(x => attach.ExecuteAsync(x)));

        Assert.All(results, result => Assert.True(result.IsSuccess
            || result.Error?.Type == OperationErrorType.Conflict,
            result.Error?.Message));
        Assert.InRange(results.Count(x => x.IsSuccess), 0, 1);
        if (results.All(x => !x.IsSuccess))
            Value(await attach.ExecuteAsync(requests[0] with { RequestId = Guid.NewGuid() }));
        await using var verify = database.CreateDbContext();
        Assert.Equal(1, await verify.PickingAssemblySourceLinks.CountAsync(x =>
            x.ShippingOrderId == sourceIds[2] && x.DetachedAtUtc == null));
        Assert.Equal(1, await verify.CommandReceipts.CountAsync(x =>
            x.CommandType == "picking.assembly.source.attach"
            && (x.ResultResourceId == assemblies[0].Id
                || x.ResultResourceId == assemblies[1].Id)));
    }

    [Fact]
    public void Replayed_draft_import_preserves_plan_identity_and_revision_unless_projection_changes()
    {
        var orderId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var assembly = PickingAssembly(Guid.NewGuid(), "operator");
        var plan = new Dictionary<Guid, decimal> { [skuId] = 2m };
        Value(assembly.AttachSource(orderId, "{}", plan, "operator", DateTimeOffset.UtcNow));
        var revision = assembly.OperationalRevision;
        var line = Assert.Single(assembly.PlanLines);
        Success(assembly.RefreshDraftSourcePlan(orderId, "{}", plan));
        Assert.Equal(revision, assembly.OperationalRevision);
        Assert.Same(line, Assert.Single(assembly.PlanLines));

        plan[skuId] = 4m;
        Success(assembly.RefreshDraftSourcePlan(orderId, "{}", plan));
        Assert.NotEqual(revision, assembly.OperationalRevision);
        Assert.Equal(4m, Assert.Single(assembly.PlanLines).Quantity);
    }

    [Fact]
    public async Task Partial_start_replays_without_writes_then_resumes_only_failed_source_and_keeps_frozen_plan()
    {
        var warehouseId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var reader = new MutableReader([
            Source(firstId, warehouseId, skuId, 2),
            Source(secondId, warehouseId, skuId, 3)
        ]);
        var assembly = PickingAssembly(warehouseId, "operator");
        Value(assembly.AttachSource(firstId, "{\"version\":1}",
            new Dictionary<Guid, decimal> { [skuId] = 2 }, "operator",
            DateTimeOffset.UtcNow));
        Value(assembly.AttachSource(secondId, "{\"version\":1}",
            new Dictionary<Guid, decimal> { [skuId] = 3 }, "operator",
            DateTimeOffset.UtcNow));
        await using (var seed = database.CreateDbContext())
        {
            seed.Add(AddressedWarehouse(warehouseId, "Partial picking start"));
            seed.Add(new StockKeepingUnit { Id = skuId, Name = "Picking SKU" });
            seed.Add(ShippingOrder(firstId, warehouseId, skuId, 2));
            seed.Add(ShippingOrder(secondId, warehouseId, skuId, 3));
            seed.Add(assembly);
            await seed.SaveChangesAsync();
        }

        var synchronize = new SynchronizeShippingSource(reader,
            new ShippingSourceStore(database), TimeProvider.System);
        var writer = new MutableWriter(reader, secondId);
        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var start = Start(reader, writer);
        var request = new StartPickingAssemblyRequest(Guid.NewGuid(), assembly.Id, "operator");

        var partial = Value(await start.ExecuteAsync(request));
        Assert.Equal(PickingAssemblyStatus.Preparing, partial.Status);
        Assert.True(partial.Sources.Single(x => x.ShippingOrderId == firstId).Confirmed);
        Assert.False(partial.Sources.Single(x => x.ShippingOrderId == secondId).Confirmed);
        Assert.Equal(1, writer.PatchCalls[firstId]);
        Assert.Equal(1, writer.PatchCalls[secondId]);

        var replay = Value(await start.ExecuteAsync(request));
        Assert.Equal(PickingAssemblyStatus.Preparing, replay.Status);
        Assert.Equal(1, writer.PatchCalls[firstId]);
        Assert.Equal(1, writer.PatchCalls[secondId]);

        reader.Replace(Source(firstId, warehouseId, skuId, 9,
            ShippingOrderStatus.ReadyForPicking) with { RawDocumentJson = "{\"version\":2}" });
        Value(await synchronize.ExecuteAsync(firstId));
        var resumed = Value(await start.ExecuteAsync(request with { RequestId = Guid.NewGuid() }));
        Assert.Equal(PickingAssemblyStatus.InProgress, resumed.Status);
        Assert.Equal(1, writer.PatchCalls[firstId]);
        Assert.Equal(2, writer.PatchCalls[secondId]);

        await using (var verify = database.CreateDbContext())
        {
            Assert.Equal(2, await verify.PickingAssemblyPlanLines.CountAsync(x =>
                x.PickingAssemblyId == assembly.Id));
            Assert.Equal(2m, (await verify.PickingAssemblyPlanLines.SingleAsync(x =>
                x.PickingAssemblyId == assembly.Id && x.ShippingOrderId == firstId)).Quantity);
            Assert.Equal(9m, (await verify.ShippingOrderItems.SingleAsync(x =>
                x.ShippingOrderId == firstId)).PlanQuantity);
        }

        var store = new PickingAssemblyStore(database);
        var current = (await store.ReadAssemblyAsync(assembly.Id, default))!;
        var takeover = new TakeOverPickingAssembly(executor, store, Permission(), TimeProvider.System);
        Value(await takeover.ExecuteAsync(new TakeOverPickingAssemblyRequest(
            Guid.NewGuid(), assembly.Id, current.OperationalRevision, "next-operator")));
        Error(await takeover.ExecuteAsync(new TakeOverPickingAssemblyRequest(
            Guid.NewGuid(), assembly.Id, current.OperationalRevision, "third-operator")),
            OperationErrorType.Conflict);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task Parallel_start_does_not_repeat_a_post_with_an_ambiguous_gateway_response(
        HttpStatusCode gatewayStatus)
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "Parallel source exchange");
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Picking SKU" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var location = Location(warehouse.Id, zone, 1);
        var confirmedIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var ambiguousId = Guid.NewGuid();
        var assembly = PickingAssembly(warehouse.Id, "operator");
        var now = assembly.CreatedAtUtc;
        var sourceIds = confirmedIds.Append(ambiguousId).ToArray();
        foreach (var sourceId in sourceIds)
            Value(assembly.AttachSource(sourceId, "{\"version\":1}",
                new Dictionary<Guid, decimal> { [sku.Id] = 2 }, "operator", now));
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, location, assembly,
                Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, location.Id, sku.Id, 10, now)));
            seed.AddRange(sourceIds.Select(id => ShippingOrder(id, warehouse.Id, sku.Id, 2)));
            await seed.SaveChangesAsync();
        }

        var reader = new MutableReader(sourceIds.Select(id => Source(id, warehouse.Id, sku.Id, 2)));
        var postsStarted = 0;
        var allPosting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer = new MutableWriter(reader, Guid.Empty)
        {
            PostResponse = async (id, ct) =>
            {
                if (Interlocked.Increment(ref postsStarted) == sourceIds.Length)
                    allPosting.SetResult();
                await allPosting.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                return id == ambiguousId
                    ? new ShippingPostResponse(gatewayStatus, OperationError.Failure("Ответ потерян на шлюзе."))
                    : new ShippingPostResponse(HttpStatusCode.NoContent, null);
            }
        };
        var start = Start(reader, writer);
        var request = new StartPickingAssemblyRequest(Guid.NewGuid(), assembly.Id, "operator");

        var partial = Value(await start.ExecuteAsync(request));
        Assert.Equal(PickingAssemblyStatus.Preparing, partial.Status);
        Assert.All(confirmedIds, id => Assert.True(partial.Sources.Single(x => x.ShippingOrderId == id).Confirmed));
        var ambiguous = partial.Sources.Single(x => x.ShippingOrderId == ambiguousId);
        Assert.False(ambiguous.Confirmed);
        Assert.Contains("Результат POST неизвестен", ambiguous.Error!);

        var replay = Value(await start.ExecuteAsync(request));
        Assert.Equal(PickingAssemblyStatus.Preparing, replay.Status);
        var retry = Value(await start.ExecuteAsync(request with { RequestId = Guid.NewGuid() }));
        Assert.Equal(PickingAssemblyStatus.Preparing, retry.Status);
        Assert.Equal(sourceIds.Length, writer.PostCalls);
        Assert.All(sourceIds, id => Assert.Equal(1, writer.PatchCalls[id]));
        await using var verify = database.CreateDbContext();
        var link = await verify.PickingAssemblySourceLinks.SingleAsync(x => x.ShippingOrderId == ambiguousId);
        Assert.NotNull(link.StartPostRequestedAtUtc);
        Assert.Null(link.StartPostAcceptedAtUtc);
        Assert.True(link.StartRequiresReview);
        Assert.False(await verify.PickingRouteReservations.AnyAsync(x => x.PickingAssemblyId == assembly.Id));
    }

    public enum StartInterruption { None, UnpostedPatch, PatchResponseDiffers, SourceContentChanged, LostPostResponse }

    [Theory]
    [InlineData(StartInterruption.UnpostedPatch, "непроведенный ордер", 0)]
    [InlineData(StartInterruption.PatchResponseDiffers, null, 1)]
    [InlineData(StartInterruption.SourceContentChanged, "изменились после фиксации плана", 0)]
    [InlineData(StartInterruption.LostPostResponse, "Результат POST неизвестен", 1)]
    [InlineData(StartInterruption.None, null, 1)]
    public async Task Start_saves_post_evidence_and_does_not_repeat_post(
        StartInterruption interruption, string? expectedError, int expectedPosts)
    {
        var warehouseId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var assembly = PickingAssembly(warehouseId, "operator");
        Value(assembly.AttachSource(sourceId, "{\"version\":1}",
            new Dictionary<Guid, decimal> { [skuId] = 2 }, "operator", DateTimeOffset.UtcNow));
        await using (var seed = database.CreateDbContext())
        {
            seed.Add(AddressedWarehouse(warehouseId, "Interrupted picking start"));
            seed.Add(new StockKeepingUnit { Id = skuId, Name = "Picking SKU" });
            seed.Add(ShippingOrder(sourceId, warehouseId, skuId, 2));
            seed.Add(assembly);
            await seed.SaveChangesAsync();
        }

        var reader = new MutableReader([Source(sourceId, warehouseId, skuId, 2)]);
        var writer = new MutableWriter(reader, Guid.Empty) { Interruption = interruption };
        var start = Start(reader, writer);
        var request = new StartPickingAssemblyRequest(Guid.NewGuid(), assembly.Id, "operator");

        var started = Value(await start.ExecuteAsync(request));
        var first = Assert.Single(started.Sources);
        var confirmed = expectedError is null;
        Assert.Equal(confirmed, first.Confirmed);
        if (expectedError is not null)
            Assert.Contains(expectedError, first.Error);
        Assert.Equal(expectedPosts, writer.PostCalls);
        var rechecked = interruption is StartInterruption.PatchResponseDiffers or StartInterruption.SourceContentChanged;
        Assert.Equal(rechecked ? 1 : 0, reader.ReadsInReadyForPicking);

        await using (var db = database.CreateDbContext())
        {
            var link = await db.PickingAssemblySourceLinks.SingleAsync(x => x.PickingAssemblyId == assembly.Id);
            Assert.Equal(expectedPosts > 0, link.StartPatchConfirmedAtUtc is not null);
            Assert.Equal(expectedPosts > 0, link.StartPostRequestedAtUtc is not null);
            Assert.Equal(confirmed, link.StartPostAcceptedAtUtc is not null);
            if (confirmed || rechecked)
                Assert.Equal(ShippingOrderStatus.ReadyForPicking,
                    (await db.ShippingOrders.SingleAsync(x => x.Id == sourceId)).Status);
        }

        var retried = Value(await start.ExecuteAsync(request with { RequestId = Guid.NewGuid() }));
        var source = Assert.Single(retried.Sources);
        Assert.Equal(confirmed, source.Confirmed);
        if (confirmed)
            Assert.DoesNotContain(sourceId, reader.ReadsAfterPost);
        Assert.Equal(1, writer.PatchCalls[sourceId]);
        Assert.Equal(expectedPosts, writer.PostCalls);
    }

    private static WarehousePermission Permission() => new(new OperatorPermission());

    private StartPickingAssembly Start(IShippingSourceReader reader, IShippingSourceWriter writer)
    {
        var commandStore = new CommandExecutionStore(database);
        var executor = new CommandExecutor(commandStore);
        var store = new PickingAssemblyStore(database);
        return new StartPickingAssembly(executor, commandStore, store, new ShippingExchangeStore(database),
            new SynchronizeShippingSource(reader, new ShippingSourceStore(database), TimeProvider.System),
            new FrozenSourceParser(), writer, Permission(), new AllocatePickingStart(executor, store, new StockAvailabilityStore(database),
                new BuildPickingRoute(), TimeProvider.System, Supply(database)), TimeProvider.System);
    }

    private static ShippingOrder ShippingOrder(Guid id, Guid warehouseId,
        Guid skuId, decimal quantity, ShippingOrderQueue queue = ShippingOrderQueue.Unknown)
    {
        var order = Value(Wms.Domain.ShippingOrder.Create(new ShippingOrderImportSnapshot(
            id, false, true, "РО 1С", DateTime.UtcNow, warehouseId, null,
            ShippingOrderStatus.Prepared, queue, null, null,
            WarehouseOperation.CustomerShipment, Guid.NewGuid(), PartyType.Partner,
            [new ShippingOrderItemImportSnapshot(1, skuId, quantity, quantity,
                ShippingOrderAction.PickUp)], []), DateTimeOffset.UtcNow));
        Success(order.RecordSourceCheck("{\"version\":1}", null, DateTimeOffset.UtcNow));
        return order;
    }

    private static ShippingSourceSnapshot Source(Guid id, Guid warehouseId,
        Guid skuId, decimal quantity,
        ShippingOrderStatus status = ShippingOrderStatus.Prepared) => new(
            RefKey: id, RawDocumentJson: "{\"version\":1}", Posted: true,
            DeletionMark: false, Number: "РО 1С", Date: DateTime.UtcNow,
            WarehouseId: warehouseId, Comment: null, RawStatus: null,
            Status: status, RawWarehouseOperation: null,
            WarehouseOperation: WarehouseOperation.CustomerShipment,
            ReceiverId: Guid.Parse("11111111-1111-1111-1111-111111111111"),
            RawReceiverType: null, ReceiverType: PartyType.Partner,
            RawQueue: null, Queue: ShippingOrderQueue.Unknown,
            PlannedShippingDate: null, DeliveryDirectionId: null,
            Items: [new ShippingSourceItem(1, skuId, quantity.ToString(), quantity,
                quantity.ToString(), quantity, null, ShippingOrderAction.PickUp,
                false, false, "{}")], BasisItems: []);

    private sealed class MutableReader(IEnumerable<ShippingSourceSnapshot> sources)
        : IShippingSourceReader
    {
        private readonly ConcurrentDictionary<Guid, ShippingSourceSnapshot> _sources =
            new(sources.ToDictionary(x => x.RefKey));

        private int _readsInReadyForPicking;
        public ConcurrentBag<Guid> PostedSources { get; } = new();
        public ConcurrentBag<Guid> ReadsAfterPost { get; } = new();
        public int ReadsInReadyForPicking => _readsInReadyForPicking;

        public Task<OperationResult<ShippingSourceSnapshot>> ReadAsync(Guid refKey, CancellationToken ct)
        {
            if (PostedSources.Contains(refKey))
                ReadsAfterPost.Add(refKey);
            var source = _sources[refKey];
            if (source.Status == ShippingOrderStatus.ReadyForPicking)
                Interlocked.Increment(ref _readsInReadyForPicking);
            return Task.FromResult<OperationResult<ShippingSourceSnapshot>>(source);
        }

        public void Replace(ShippingSourceSnapshot source) => _sources[source.RefKey] = source;
    }

    private sealed class MutableWriter(MutableReader reader, Guid failOnceId)
        : IShippingSourceWriter
    {
        private int _failed;
        private int _postCalls;
        public ConcurrentDictionary<Guid, int> PatchCalls { get; } = new();
        public int PostCalls => _postCalls;
        public StartInterruption Interruption { get; init; }
        public Func<Guid, CancellationToken, Task<ShippingPostResponse>>? PostResponse { get; init; }

        public async Task<OperationResult<ShippingSourceSnapshot>> SetReadyForPickingAsync(Guid sourceId,
            CancellationToken ct)
        {
            PatchCalls.AddOrUpdate(sourceId, 1, (_, calls) => calls + 1);
            if (sourceId == failOnceId && Interlocked.Exchange(ref _failed, 1) == 0)
                return OperationError.Failure("1С временно не приняла PATCH.");
            var source = Value(await reader.ReadAsync(sourceId, ct));
            var patched = source with
            {
                Status = ShippingOrderStatus.ReadyForPicking,
                Posted = Interruption == StartInterruption.UnpostedPatch ? false : source.Posted
            };
            var response = Interruption is StartInterruption.PatchResponseDiffers or StartInterruption.SourceContentChanged
                ? patched with { RawDocumentJson = "{\"version\":2}" }
                : patched;
            reader.Replace(Interruption == StartInterruption.PatchResponseDiffers ? patched : response);
            return response;
        }

        public Task<ShippingPostResponse> PostAsync(Guid sourceId, CancellationToken ct)
        {
            Interlocked.Increment(ref _postCalls);
            reader.PostedSources.Add(sourceId);
            if (PostResponse is not null)
                return PostResponse(sourceId, ct);
            return Task.FromResult(Interruption == StartInterruption.LostPostResponse
                ? new ShippingPostResponse(null, OperationError.Failure("Ответ POST потерян."))
                : new ShippingPostResponse(HttpStatusCode.NoContent, null));
        }

        public Task<OperationResult<ShippingSourceSnapshot>> SetPreparedAsync(Guid sourceId,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<OperationResult<ShippingSourceSnapshot>> ApplyTargetAsync(ShippingExchangeTarget target,
            string planSourceSnapshotJson, ShippingSourceSnapshot current,
            CancellationToken ct) => throw new NotSupportedException();

        public OperationResult<bool> TargetMatches(ShippingExchangeTarget target,
            string planSourceSnapshotJson, ShippingSourceSnapshot current) =>
            throw new NotSupportedException();

        public OperationResult ValidateTarget(ShippingExchangeTarget target,
            string planSourceSnapshotJson) => throw new NotSupportedException();
    }

    private sealed class FrozenSourceParser : IShippingStoredSnapshotParser
    {
        public OperationResult<ShippingSourceSnapshot> Parse(Guid refKey, string storedDocumentJson) =>
            throw new NotSupportedException();

        public OperationResult<bool> UnchangedApartFromStatusAndPosting(Guid refKey,
            string originalDocumentJson, ShippingSourceSnapshot current) =>
            current.RefKey == refKey && current.RawDocumentJson == originalDocumentJson;
    }

    private sealed class NoOpSourceStore : IShippingSourceStore
    {
        public Task<OperationResult<IAsyncDisposable>> AcquireAsync(Guid refKey, CancellationToken ct) =>
            Task.FromResult(OperationResult<IAsyncDisposable>.Success(new MemoryStream()));

        public Task<OperationResult<Guid>> SaveAsync(ShippingOrderImportSnapshot source,
            string rawDocumentJson, IReadOnlyDictionary<Guid, decimal> planBySku,
            DateTimeOffset checkedAtUtc, CancellationToken ct) =>
            Task.FromResult<OperationResult<Guid>>(source.Id);

        public Task RecordFailureAsync(Guid refKey, string? rawDocumentJson,
            string error, DateTimeOffset checkedAtUtc, CancellationToken ct) =>
            Task.CompletedTask;
    }

    private sealed class OperatorPermission : IWarehousePermissionStore
    {
        public Task<bool> HasManagerRoleAsync(string userId, CancellationToken ct) =>
            Task.FromResult(false);
        public Task<bool> HasOperatorRoleAsync(string userId, CancellationToken ct) =>
            Task.FromResult(true);
    }
}
