using System.Net;
using Microsoft.EntityFrameworkCore;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.Picking;
using Wms.Application.Replenishment;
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
public sealed class ShippingExchangeSafetyTests(SqlDatabase database)
{
    private const string Operator = "exchange-operator";
    private const string Manager = "exchange-manager";

    [Fact]
    public async Task Partial_success_retries_only_failed_document_and_keeps_one_stock_issue()
    {
        var scenario = await CreateAsync(2);
        var failed = scenario.SourceIds[0];
        var completed = scenario.SourceIds[1];
        scenario.Transport.FailNextPost.Add(failed);

        var first = Value(await scenario.Command.ExecuteAsync(scenario.Request));
        Assert.False(first.AllConfirmed);
        Assert.Equal(ShippingExchangeStage.PatchConfirmed,
            first.Documents.Single(x => x.ShippingOrderId == failed).Stage);
        Assert.Equal(ShippingExchangeStage.PostConfirmed,
            first.Documents.Single(x => x.ShippingOrderId == completed).Stage);
        await AssertStockAndAllocationAsync(scenario, 2);
        string savedSnapshot;
        await using (var db = database.CreateDbContext())
            savedSnapshot = (await db.PickingClosures.SingleAsync(x => x.PickingAssemblyId == scenario.AssemblyId))
                .ShortagesSnapshotJson;

        var retry = scenario.Request with { RequestId = Guid.NewGuid() };
        Assert.True(Value(await scenario.Command.ExecuteAsync(retry)).AllConfirmed);
        Assert.True(Value(await scenario.Command.ExecuteAsync(retry)).AllConfirmed);
        Assert.Equal(1, scenario.Transport.Patches[failed]);
        Assert.Equal(2, scenario.Transport.Posts[failed]);
        Assert.Equal(1, scenario.Transport.Patches[completed]);
        Assert.Equal(1, scenario.Transport.Posts[completed]);
        await AssertStockAndAllocationAsync(scenario, 2);
        await using var verify = database.CreateDbContext();
        Assert.Equal(savedSnapshot, (await verify.PickingClosures.SingleAsync(x => x.PickingAssemblyId == scenario.AssemblyId))
            .ShortagesSnapshotJson);
    }

    [Fact]
    public async Task Closed_late_assembly_keeps_shared_and_covered_replenishment_snapshot()
    {
        var scenario = await CreateAsync(1, hasPickedStock: false);
        var now = DateTimeOffset.UtcNow;
        var coveredSku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Previously covered SKU" };
        Guid skuId;
        Guid warehouseId;
        ReplenishmentTask sharedTask;
        ReplenishmentTask coveredTask;
        StorageLocation source;
        StorageLocation destination;
        Guid cycleId;
        await using (var db = database.CreateDbContext())
        {
            var assembly = await db.PickingAssemblies.Include(x => x.PlanLines)
                .SingleAsync(x => x.Id == scenario.AssemblyId);
            skuId = Assert.Single(assembly.PlanLines).StockKeepingUnitId;
            warehouseId = assembly.WarehouseId;
            var balance = await db.InventoryBalances.SingleAsync(x => x.WarehouseId == warehouseId);
            Value(balance.Adjust(-5, now));
            destination = await db.StorageLocations.SingleAsync(x => x.Id == balance.StorageLocationId);
            var reserve = Zone(warehouseId, "RES", ZoneType.Reserve);
            source = Location(warehouseId, reserve, 1);
            var (original, originalSource) = ActiveAssembly(warehouseId, skuId, 5);
            sharedTask = Value(ReplenishmentTask.Order(Guid.NewGuid(), warehouseId, skuId,
                new Dictionary<Guid, decimal> { [original.Id] = 5 }, source.Id, destination.Id, Worker, now));
            AssignTestNumber(sharedTask);
            cycleId = Value(sharedTask.StartSource(Guid.NewGuid(), source.Id, Worker, now)).Id;

            coveredTask = Value(ReplenishmentTask.Order(Guid.NewGuid(), warehouseId, coveredSku.Id,
                new Dictionary<Guid, decimal> { [assembly.Id] = 2 }, source.Id, destination.Id, Worker, now));
            AssignTestNumber(coveredTask);
            var coveredCycle = Value(coveredTask.StartSource(Guid.NewGuid(), source.Id, Worker, now));
            coveredTask.ReduceStartedDemand(new Dictionary<Guid, decimal>(), now);
            Success(coveredTask.CompleteSource(coveredCycle.Id, source.Id, Worker, now));

            db.AddRange(reserve, source, coveredSku, original, originalSource, sharedTask, coveredTask,
                Balance(warehouseId, source.Id, skuId, 5),
                Value(StorageLocationLock.CreateForReplenishment(source.Id, sharedTask.Id, now, Worker)),
                new PickingReplenishmentResult(assembly.Id, coveredSku.Id, coveredTask.Id));
            await db.SaveChangesAsync();
        }

        var query = PickingReplenishments(database, scenario.Permission);
        var before = Value(await query.ExecuteAsync(scenario.AssemblyId, Operator));
        Error(await query.ExecuteAsync(scenario.AssemblyId, Worker), OperationErrorType.Conflict);
        var waiting = before.ReplenishmentBySku[skuId].CurrentTask!;
        Assert.Equal(sharedTask.Id, waiting.Id);
        Assert.Equal(ReplenishmentTaskStatus.InProgress, waiting.Status);
        Assert.DoesNotContain(before.Tasks, x => x.Id == sharedTask.Id);
        Assert.Equal(5m, Assert.Single(before.Deficits).Quantity);
        Assert.Equal(0m, before.StockBySku[skuId].FreeStorageQuantity);
        Assert.DoesNotContain(before.Work.Skus, x => x.SkuId == coveredSku.Id);
        Assert.Equal(coveredTask.Id, before.ReplenishmentBySku[coveredSku.Id].CoveredTask!.Id);

        var reviewed = Value(await scenario.Check.ExecuteAsync(scenario.AssemblyId, Manager));
        var closeRequest = scenario.Request with
        {
            UserId = Manager, ManagerOverride = true, DecisionReason = "Утверждён недобор",
            ExpectedRevision = reviewed.Revision, ReviewedCoverageHash = reviewed.CoverageHash,
            ReviewedSourcesById = new Dictionary<Guid, string> { [scenario.SourceIds[0]] = "{\"source\":1}" }
        };
        Assert.True(Value(await scenario.Command.ExecuteAsync(closeRequest)).AllConfirmed);
        Assert.True(Value(await scenario.Command.ExecuteAsync(closeRequest)).AllConfirmed);
        Error(await scenario.Command.ExecuteAsync(closeRequest with { ReviewedCoverageHash = new string('A', 64) }),
            OperationErrorType.Conflict);
        Assert.Equal(1, scenario.Transport.Patches[scenario.SourceIds[0]]);
        Assert.Equal(1, scenario.Transport.Posts[scenario.SourceIds[0]]);
        var closed = Value(await query.ExecuteAsync(scenario.AssemblyId, Worker));
        Error(await query.ExecuteAsync(scenario.AssemblyId, Manager), OperationErrorType.Conflict);
        Assert.NotNull(closed.SnapshotAtUtc);
        Assert.Equal(PickingAssemblyStatus.Closed, closed.Work.Status);
        Assert.Equal(waiting, closed.ReplenishmentBySku[skuId].CurrentTask);
        Assert.Equal(before.ReplenishmentBySku[coveredSku.Id], closed.ReplenishmentBySku[coveredSku.Id]);
        Assert.Equal(before.Work.Skus, closed.Work.Skus);
        Assert.Equal(before.Deficits, closed.Deficits);
        Assert.Equal(before.StockBySku[skuId], closed.StockBySku[skuId]);
        Assert.DoesNotContain(closed.Tasks, x => x.Id == sharedTask.Id);

        var replenishmentStore = new ReplenishmentStore(database);
        var stock = new StockAvailabilityStore(database);
        var dispatcher = Dispatcher(database);
        var routeStock = new AdjustPickingRouteStock(new PickingAssemblyStore(database), stock, new BuildPickingRoute());
        var transfer = new ConfirmReplenishmentTransfer(scenario.Executor, replenishmentStore, stock,
            new PostInventoryMovement.Handler(new InventoryPostingStore()), scenario.Permission, routeStock,
            TimeProvider.System, dispatcher, Supply(database));
        Value(await transfer.ExecuteAsync(new(Guid.NewGuid(), sharedTask.Id, cycleId, destination.Code,
            skuId, null, 5, Worker)));
        var complete = new CompleteReplenishmentSource(scenario.Executor, replenishmentStore,
            scenario.Permission, TimeProvider.System, Supply(database));
        Value(await complete.ExecuteAsync(new(Guid.NewGuid(), sharedTask.Id, cycleId, source.Code, Worker)));

        await using (var db = database.CreateDbContext())
        {
            Assert.Equal(ReplenishmentTaskStatus.Completed,
                (await db.ReplenishmentTasks.SingleAsync(x => x.Id == sharedTask.Id)).Status);
            var (nextAssembly, nextSource) = ActiveAssembly(warehouseId, skuId, 3);
            var successor = Value(ReplenishmentTask.Order(Guid.NewGuid(), warehouseId, skuId,
                new Dictionary<Guid, decimal> { [nextAssembly.Id] = 3 }, source.Id, destination.Id,
                Worker, DateTimeOffset.UtcNow));
            AssignTestNumber(successor);
            var sourceBalance = await db.InventoryBalances.SingleAsync(x => x.StorageLocationId == source.Id
                && x.StockKeepingUnitId == skuId);
            Value(sourceBalance.Adjust(3, DateTimeOffset.UtcNow));
            db.AddRange(nextAssembly, nextSource, successor);
            var sku = await db.StockKeepingUnits.SingleAsync(x => x.Id == coveredSku.Id);
            sku.Name = "Renamed SKU";
            await db.SaveChangesAsync();
        }

        var reopened = Value(await query.ExecuteAsync(scenario.AssemblyId, Worker));
        Assert.Equal(closed.SnapshotAtUtc, reopened.SnapshotAtUtc);
        Assert.Equal(closed.ReplenishmentBySku[skuId], reopened.ReplenishmentBySku[skuId]);
        Assert.Equal(closed.ReplenishmentBySku[coveredSku.Id], reopened.ReplenishmentBySku[coveredSku.Id]);
        Assert.Equal(closed.Deficits, reopened.Deficits);
        Assert.Equal(closed.StockBySku[skuId], reopened.StockBySku[skuId]);
    }

    [Fact]
    public async Task Lost_post_response_requires_review_even_when_the_target_is_already_posted()
    {
        var scenario = await CreateAsync(1);
        var sourceId = scenario.SourceIds[0];
        scenario.Transport.LoseNextPostResponse.Add(sourceId);

        var first = Value(await scenario.Command.ExecuteAsync(scenario.Request));
        Assert.False(first.AllConfirmed);
        Assert.Equal(ShippingExchangeStage.NeedsReview, first.Documents[0].Stage);
        Assert.Contains("Результат POST неизвестен", first.Documents[0].Error);
        var retry = Value(await scenario.Command.ExecuteAsync(
            scenario.Request with { RequestId = Guid.NewGuid() }));
        Assert.False(retry.AllConfirmed);
        Assert.Equal(ShippingExchangeStage.NeedsReview, retry.Documents[0].Stage);
        Assert.Equal(1, scenario.Transport.Patches[sourceId]);
        Assert.Equal(1, scenario.Transport.Posts[sourceId]);
        await AssertStockAndAllocationAsync(scenario, 1);
    }

    [Fact]
    public async Task Successful_post_confirms_shipping_without_another_get_or_post()
    {
        var scenario = await CreateAsync(1);
        var sourceId = scenario.SourceIds[0];
        var first = Value(await scenario.Command.ExecuteAsync(scenario.Request));
        Assert.True(first.AllConfirmed);
        await using (var db = database.CreateDbContext())
        {
            var target = await db.ShippingExchangeTargets.SingleAsync(x =>
                x.PickingAssemblyId == scenario.AssemblyId && x.ShippingOrderId == sourceId);
            Assert.NotNull(target.PostAcceptedAtUtc);
            Assert.NotNull(target.PostConfirmedAtUtc);
        }

        var retry = scenario.Request with { RequestId = Guid.NewGuid() };
        Assert.True(Value(await scenario.Command.ExecuteAsync(retry)).AllConfirmed);
        Assert.Equal(1, scenario.Transport.Patches[sourceId]);
        Assert.Equal(1, scenario.Transport.Posts[sourceId]);
        Assert.DoesNotContain(sourceId, scenario.Transport.ReadsAfterPost);
        await AssertStockAndAllocationAsync(scenario, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unposted_order_blocks_writes_from_get_and_post_from_patch(bool unpostedInPatch)
    {
        var scenario = await CreateAsync(1);
        var sourceId = scenario.SourceIds[0];
        Value(await scenario.Close.ExecuteAsync(scenario.Request));

        if (unpostedInPatch)
            scenario.Transport.UnpostOnPatch.Add(sourceId);
        else
            scenario.Transport.Unpost(sourceId);

        var first = Value(await scenario.Command.ExecuteAsync(scenario.Request));
        Assert.False(first.AllConfirmed);
        Assert.Contains("непроведенный ордер", first.Documents[0].Error);
        if (unpostedInPatch)
        {
            var retry = Value(await scenario.Command.ExecuteAsync(
                scenario.Request with { RequestId = Guid.NewGuid() }));
            Assert.False(retry.AllConfirmed);
            Assert.Contains("непроведенный ордер", retry.Documents[0].Error);
        }
        Assert.Equal(unpostedInPatch ? 1 : 0, scenario.Transport.Patches.GetValueOrDefault(sourceId));
        Assert.Empty(scenario.Transport.Posts);
        await AssertStockAndAllocationAsync(scenario, 1);
    }

    public enum ReturnInterruption { UnpostedGet, UnpostedPatch, LostPostResponse }

    [Theory]
    [InlineData(ReturnInterruption.UnpostedGet, "непроведенный ордер", 0, 0)]
    [InlineData(ReturnInterruption.UnpostedPatch, "непроведенный ордер", 1, 0)]
    [InlineData(ReturnInterruption.LostPostResponse, "Результат POST неизвестен", 1, 1)]
    public async Task Cancellation_releases_only_confirmed_sources_and_retries_without_repeating_writes(
        ReturnInterruption interruption, string expectedError, int expectedPatches, int expectedPosts)
    {
        var scenario = await CreateAsync(2, hasPickedStock: false);
        var interrupted = scenario.SourceIds[0];
        var completed = scenario.SourceIds[1];
        switch (interruption)
        {
            case ReturnInterruption.UnpostedGet:
                scenario.Transport.Unpost(interrupted);
                break;
            case ReturnInterruption.UnpostedPatch:
                scenario.Transport.UnpostOnPatch.Add(interrupted);
                break;
            case ReturnInterruption.LostPostResponse:
                scenario.Transport.LoseNextPostResponse.Add(interrupted);
                break;
        }

        var assemblies = new PickingAssemblyStore(database);
        var cancel = new CancelPickingAssembly(scenario.Executor, assemblies,
            scenario.Permission, TimeProvider.System);
        var restore = new RestoreShippingSourceStatus(assemblies, scenario.ExchangeStore,
            scenario.Transport, new FixedParser([]), scenario.Transport, scenario.Executor,
            scenario.Permission, TimeProvider.System);
        var request = new CancelPickingAssemblyRequest(Guid.NewGuid(), scenario.AssemblyId,
            scenario.Request.ExpectedRevision, Manager, "Товар возвращён");

        Value(await cancel.ExecuteAsync(request));
        var errors = Value(await restore.ExecuteAsync(scenario.AssemblyId, Manager));
        var error = Assert.Single(errors);
        Assert.Equal(interrupted, error.ShippingOrderId);
        Assert.Contains(expectedError, error.Error);
        var pending = (await assemblies.ReadAssemblyAsync(scenario.AssemblyId, default))!;
        Assert.Equal(PickingAssemblyStatus.CancellationPending, pending.Status);
        var link = Assert.Single(pending.ActiveSources);
        Assert.NotNull(link.LastReturnError);
        Assert.Equal(expectedPosts > 0, link.ReturnPostRequestedAtUtc is not null);
        Assert.Null(link.ReturnPostAcceptedAtUtc);
        Assert.Equal(interruption == ReturnInterruption.LostPostResponse, link.ReturnRequiresReview);
        Assert.Equal(scenario.AssemblyId, await assemblies.FindLinkedAssemblyIdAsync(interrupted, default));
        Assert.Null(await assemblies.FindLinkedAssemblyIdAsync(completed, default));
        Assert.Equal(ShippingOrderStatus.ReadyForPicking,
            (await assemblies.ReadSourceAsync(interrupted, default))!.Status);
        Assert.Equal(ShippingOrderStatus.Prepared,
            (await assemblies.ReadSourceAsync(completed, default))!.Status);

        Value(await cancel.ExecuteAsync(request));
        var retried = Value(await restore.ExecuteAsync(scenario.AssemblyId, Manager));
        Assert.Contains(expectedError, Assert.Single(retried).Error);
        Assert.Equal(scenario.AssemblyId, await assemblies.FindLinkedAssemblyIdAsync(interrupted, default));
        Assert.Equal(expectedPatches, scenario.Transport.Patches.GetValueOrDefault(interrupted));
        Assert.Equal(expectedPosts, scenario.Transport.Posts.GetValueOrDefault(interrupted));
        Assert.Equal(1, scenario.Transport.Patches[completed]);
        Assert.Equal(1, scenario.Transport.Posts[completed]);
        Assert.DoesNotContain(completed, scenario.Transport.ReadsAfterPost);
        await using var db = database.CreateDbContext();
        Assert.False(await db.InventoryMovements.AnyAsync(x => x.RecorderId == scenario.AssemblyId));
    }

    [Fact]
    public async Task Changed_source_requires_fresh_manager_decision_without_changing_allocation()
    {
        var scenario = await CreateAsync(1);
        var sourceId = scenario.SourceIds[0];
        scenario.Transport.FailNextPost.Add(sourceId);
        Assert.False(Value(await scenario.Command.ExecuteAsync(scenario.Request)).AllConfirmed);
        scenario.Transport.ChangeSource(sourceId, "{\"source\":2}");

        var blocked = Value(await scenario.Command.ExecuteAsync(
            scenario.Request with { RequestId = Guid.NewGuid() }));
        Assert.Equal(ShippingExchangeStage.NeedsReview, blocked.Documents[0].Stage);
        Assert.Equal(1, scenario.Transport.Patches[sourceId]);
        Assert.Equal(1, scenario.Transport.Posts[sourceId]);

        await using (var db = database.CreateDbContext())
        {
            var target = await db.ShippingExchangeTargets.SingleAsync(x =>
                x.PickingAssemblyId == scenario.AssemblyId
                && x.ShippingOrderId == sourceId);
            var approver = new ApproveShippingExchange(scenario.ExchangeStore,
                scenario.Transport, scenario.Receipts, scenario.Executor,
                scenario.Permission, TimeProvider.System);
            Value(await approver.ExecuteAsync(new ApproveShippingExchangeRequest(
                Guid.NewGuid(), scenario.AssemblyId, sourceId,
                target.OperationalRevision, "{\"source\":2}",
                "Проверен новый документ 1С", Manager)));
        }
        Assert.True(Value(await scenario.Command.ExecuteAsync(
            scenario.Request with { RequestId = Guid.NewGuid() })).AllConfirmed);
        Assert.Equal(2, scenario.Transport.Patches[sourceId]);
        await AssertStockAndAllocationAsync(scenario, 1);
    }

    [Fact]
    public async Task Deletion_mark_blocks_writes_and_keeps_closed_stock_fact()
    {
        var scenario = await CreateAsync(1);
        var sourceId = scenario.SourceIds[0];
        scenario.Transport.FailNextPost.Add(sourceId);
        Assert.False(Value(await scenario.Command.ExecuteAsync(scenario.Request)).AllConfirmed);
        scenario.Transport.ChangeDeletionMark(sourceId, true);

        var result = Value(await scenario.Command.ExecuteAsync(
            scenario.Request with { RequestId = Guid.NewGuid() }));
        Assert.Equal(ShippingExchangeStage.NeedsReview, result.Documents[0].Stage);
        Assert.Equal(1, scenario.Transport.Patches[sourceId]);
        Assert.Equal(1, scenario.Transport.Posts[sourceId]);
        await AssertStockAndAllocationAsync(scenario, 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Shipping_refresh_cannot_overtake_a_slow_read_or_its_failure(bool fails)
    {
        var scenario = await CreateAsync(2);
        var key = scenario.SourceIds[0];
        var reader = new DelayedReader();
        var background = new SynchronizeShippingSource(reader, new ShippingSourceStore(database), TimeProvider.System);
        var manual = new SynchronizeShippingSource(scenario.Transport,
            new ShippingSourceStore(database), TimeProvider.System);
        var old = await scenario.Transport.ReadAsync(key, default);
        var pending = background.ExecuteAsync(key);
        await reader.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        const string latest = """{"source":2}""";
        try
        {
            scenario.Transport.ChangeSource(key, latest);
            Assert.Equal(OperationErrorType.Conflict, (await manual.ExecuteAsync(key)).Error?.Type);
            Assert.True((await manual.ExecuteAsync(scenario.SourceIds[1])).IsSuccess);
        }
        finally
        {
            reader.Response.TrySetResult(fails
                ? OperationResult<ShippingSourceSnapshot>.Failure(OperationError.Failure("Сбой чтения"))
                : old);
        }
        Assert.Equal(!fails, (await pending).IsSuccess);
        Assert.True((await manual.ExecuteAsync(key)).IsSuccess);
        await using var verify = database.CreateDbContext();
        var saved = await verify.ShippingOrders.SingleAsync(x => x.Id == key);
        Assert.Equal(latest, saved.CurrentSourceJson);
        Assert.Null(saved.LastSourceCheckError);
    }

    private sealed class DelayedReader : IShippingSourceReader
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<OperationResult<ShippingSourceSnapshot>> Response { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<OperationResult<ShippingSourceSnapshot>> ReadAsync(Guid refKey, CancellationToken ct)
        {
            Entered.TrySetResult();
            return Response.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        }
    }

    [Fact]
    public async Task Concurrent_retry_does_not_write_one_document_twice()
    {
        var scenario = await CreateAsync(1);
        var sourceId = scenario.SourceIds[0];
        scenario.Transport.PausePatch();
        var firstTask = scenario.Command.ExecuteAsync(scenario.Request);
        await scenario.Transport.PatchEntered.WaitAsync(TimeSpan.FromSeconds(20));
        try
        {
            var sync = new SynchronizeShippingSource(scenario.Transport,
                new ShippingSourceStore(database), TimeProvider.System);
            var busy = await sync.ExecuteAsync(sourceId);
            Assert.Equal(OperationErrorType.Conflict, busy.Error?.Type);
            await using var db = database.CreateDbContext();
            var locked = await db.ShippingOrders.SingleAsync(x => x.Id == sourceId);
            Assert.Null(locked.LastSourceCheckError);

            var other = Value(await scenario.Command.ExecuteAsync(
                scenario.Request with { RequestId = Guid.NewGuid() }));
            Assert.False(other.AllConfirmed);
            Assert.NotNull(other.Documents[0].Error);
        }
        finally { scenario.Transport.ReleasePatch(); }
        Assert.True(Value(await firstTask).AllConfirmed);
        Assert.Equal(1, scenario.Transport.Patches[sourceId]);
        Assert.Equal(1, scenario.Transport.Posts[sourceId]);
        await AssertStockAndAllocationAsync(scenario, 1);
    }

    private async Task AssertStockAndAllocationAsync(Scenario scenario, int documentCount)
    {
        await using var db = database.CreateDbContext();
        Assert.Single(await db.InventoryMovements.Where(x =>
            x.RecorderId == scenario.AssemblyId).ToArrayAsync());
        Assert.Single(await db.PickingClosures.Where(x =>
            x.PickingAssemblyId == scenario.AssemblyId).ToArrayAsync());
        var allocations = await db.PickingAllocations.Where(x =>
            x.PickingAssemblyId == scenario.AssemblyId).ToArrayAsync();
        Assert.Equal(documentCount, allocations.Length);
        Assert.All(allocations, x => Assert.Equal(5m, x.Quantity));
        Assert.Equal(scenario.SourceIds.Order(), allocations.Select(x =>
            x.ShippingOrderId).Order());
    }

    private async Task<Scenario> CreateAsync(int documentCount, bool hasPickedStock = true)
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Exchange safety" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Exchange SKU" };
        var zone = Zone(warehouse.Id, "EXCHANGE", ZoneType.Storage);
        var location = Location(warehouse.Id, zone, 1);
        var sources = Enumerable.Range(0, documentCount).Select(_ =>
            Source(Guid.NewGuid(), warehouse.Id, sku.Id)).ToArray();
        var orders = sources.Select(source =>
        {
            var order = Value(ShippingOrder.Create(Import(source,
                ShippingOrderStatus.Prepared), DateTimeOffset.UtcNow));
            Success(order.ApplyCurrentSource(Import(source,
                ShippingOrderStatus.ReadyForPicking), DateTimeOffset.UtcNow));
            Success(order.RecordSourceCheck(source.RawDocumentJson, null,
                DateTimeOffset.UtcNow));
            return order;
        }).ToArray();
        var assembly = PickingAssembly(warehouse.Id, Operator);
        foreach (var source in sources)
            Value(assembly.AttachSource(source.RefKey, source.RawDocumentJson,
                new Dictionary<Guid, decimal> { [sku.Id] = 5m }, Operator,
                DateTimeOffset.UtcNow));
        var started = DateTimeOffset.UtcNow;
        var leaseId = Guid.NewGuid();
        Success(assembly.FreezeForStart(Operator, started));
        Success(assembly.ClaimStart(leaseId, started, started.AddMinutes(10)));
        foreach (var source in sources)
        {
            Success(assembly.RecordStartPatchIntent(leaseId, source.RefKey, started));
            Success(assembly.RecordSourceStartResult(leaseId, source.RefKey,
                started, null));
        }
        Success(assembly.CompleteStart(started));
        var quantity = 5m * documentCount;
        await using (var db = database.CreateDbContext())
        {
            db.AddRange(warehouse, sku, zone, location, assembly,
                Balance(warehouse.Id, location.Id, sku.Id, quantity));
            if (hasPickedStock)
            {
                var entry = Value(PickingEntry.Create(assembly.Id, warehouse.Id,
                    location.Id, sku.Id, null, quantity, Operator, DateTimeOffset.UtcNow));
                var reservation = Value(PickingReservation.Create(entry.Id, assembly.Id,
                    warehouse.Id, location.Id, sku.Id, null, quantity, Operator,
                    DateTimeOffset.UtcNow));
                db.AddRange(entry, reservation);
            }
            db.AddRange(orders);
            await db.SaveChangesAsync();
        }

        var transport = new MutableTransport(sources);
        var permission = new WarehousePermission(new BothPermission());
        var receipts = new CommandExecutionStore(database);
        var executor = new CommandExecutor(receipts);
        var assemblyStore = new PickingAssemblyStore(database);
        var preparation = new PreparePickingClosure(executor, assemblyStore, Supply(database), TimeProvider.System);
        var replenishments = PickingReplenishments(database, permission);
        var checker = new CheckPickingClosure(assemblyStore,
            new SynchronizeShippingSource(transport,
                new ShippingSourceStore(database), TimeProvider.System),
            new FixedParser(sources), new AllocatePickingFact(), permission,
            TimeProvider.System, preparation, replenishments);
        var close = new ClosePickingAssembly(executor, assemblyStore, checker,
            new AllocatePickingFact(),
            new PostInventoryMovement.Handler(new InventoryPostingStore()),
            transport, permission,
            TimeProvider.System, replenishments, preparation);
        var exchangeStore = new ShippingExchangeStore(database);
        var exchange = new ExchangeShippingDocument(exchangeStore, transport,
            transport, executor, permission, TimeProvider.System);
        var combined = new CloseAndShipPickingAssembly(close, exchange,
            assemblyStore, exchangeStore, receipts, executor, permission,
            TimeProvider.System);
        return new Scenario(assembly.Id, sources.Select(x => x.RefKey).Order().ToArray(),
            transport, checker, close, combined, exchangeStore, receipts, executor, permission,
            new ClosePickingAssemblyRequest(Guid.NewGuid(), assembly.Id,
                assembly.OperationalRevision, Operator));
    }

    private static ShippingSourceSnapshot Source(Guid sourceId, Guid warehouseId,
        Guid skuId) => new(sourceId, "{\"source\":1}", true, false,
        sourceId.ToString("N"), DateTime.UtcNow, warehouseId, null, null,
        ShippingOrderStatus.ReadyForPicking, null,
        WarehouseOperation.CustomerShipment, Guid.NewGuid(), null,
        PartyType.Partner, null, ShippingOrderQueue.Unknown, null, null,
        [new ShippingSourceItem(1, skuId, "5", 5, "5", 5, null,
            ShippingOrderAction.PickUp, false, false, "{}")], []);

    private static ShippingOrderImportSnapshot Import(ShippingSourceSnapshot source,
        ShippingOrderStatus status) => new(source.RefKey, false, true,
        source.Number, source.Date!.Value, source.WarehouseId!.Value,
        null, status, source.Queue, null, null, source.WarehouseOperation,
        source.ReceiverId!.Value, source.ReceiverType!.Value,
        [new ShippingOrderItemImportSnapshot(1,
            source.Items[0].StockKeepingUnitId!.Value, 5, 5,
            ShippingOrderAction.PickUp)], []);

    private sealed record Scenario(Guid AssemblyId, Guid[] SourceIds,
        MutableTransport Transport, CheckPickingClosure Check, ClosePickingAssembly Close, CloseAndShipPickingAssembly Command,
        ShippingExchangeStore ExchangeStore, CommandExecutionStore Receipts,
        CommandExecutor Executor, WarehousePermission Permission,
        ClosePickingAssemblyRequest Request);

    private sealed class FixedParser(ShippingSourceSnapshot[] sources)
        : IShippingStoredSnapshotParser
    {
        public OperationResult<ShippingSourceSnapshot> Parse(Guid refKey,
            string storedDocumentJson) => sources.Single(x => x.RefKey == refKey);

        public OperationResult<bool> UnchangedApartFromStatusAndPosting(
            Guid refKey, string originalDocumentJson,
            ShippingSourceSnapshot current) => true;
    }

    private sealed class BothPermission : IWarehousePermissionStore
    {
        public Task<bool> HasManagerRoleAsync(string userId, CancellationToken ct) =>
            Task.FromResult(userId == Manager || userId == Operator);

        public Task<bool> HasOperatorRoleAsync(string userId, CancellationToken ct) =>
            Task.FromResult(userId == Operator || userId == Worker);
    }

    private sealed class MutableTransport(ShippingSourceSnapshot[] sources)
        : IShippingSourceReader, IShippingSourceWriter
    {
        private readonly Dictionary<Guid, ShippingSourceSnapshot> _sources =
            sources.ToDictionary(x => x.RefKey);
        private TaskCompletionSource? _patchEntered;
        private TaskCompletionSource? _releasePatch;
        public Dictionary<Guid, int> Patches { get; } = [];
        public Dictionary<Guid, int> Posts { get; } = [];
        public HashSet<Guid> FailNextPost { get; } = [];
        public HashSet<Guid> LoseNextPostResponse { get; } = [];
        public HashSet<Guid> ReadsAfterPost { get; } = [];
        public HashSet<Guid> UnpostOnPatch { get; } = [];
        public Task PatchEntered => _patchEntered?.Task ?? Task.CompletedTask;

        public void PausePatch()
        {
            _patchEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _releasePatch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void ReleasePatch() => _releasePatch?.TrySetResult();

        public void ChangeSource(Guid sourceId, string json) =>
            _sources[sourceId] = _sources[sourceId] with { RawDocumentJson = json };

        public void ChangeDeletionMark(Guid sourceId, bool marked) =>
            _sources[sourceId] = _sources[sourceId] with { DeletionMark = marked };

        public void Unpost(Guid sourceId) =>
            _sources[sourceId] = _sources[sourceId] with { Posted = false };

        public Task<OperationResult<ShippingSourceSnapshot>> ReadAsync(
            Guid refKey, CancellationToken ct)
        {
            if (Posts.ContainsKey(refKey))
                ReadsAfterPost.Add(refKey);
            return Task.FromResult<OperationResult<ShippingSourceSnapshot>>(_sources[refKey]);
        }

        public Task<OperationResult<ShippingSourceSnapshot>> SetReadyForPickingAsync(Guid sourceId,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<OperationResult<ShippingSourceSnapshot>> SetPreparedAsync(Guid sourceId,
            CancellationToken ct)
        {
            Patches[sourceId] = Patches.GetValueOrDefault(sourceId) + 1;
            var current = _sources[sourceId];
            var saved = current with
            {
                Status = ShippingOrderStatus.Prepared,
                Posted = UnpostOnPatch.Remove(sourceId) ? false : current.Posted
            };
            _sources[sourceId] = saved;
            return Task.FromResult<OperationResult<ShippingSourceSnapshot>>(saved);
        }

        public OperationResult<bool> TargetMatches(ShippingExchangeTarget target,
            string planSourceSnapshotJson, ShippingSourceSnapshot current) =>
            current.RawDocumentJson == target.TargetDocumentJson;

        public OperationResult ValidateTarget(ShippingExchangeTarget target,
            string planSourceSnapshotJson) => OperationResult.Success();

        public async Task<OperationResult<ShippingSourceSnapshot>> ApplyTargetAsync(
            ShippingExchangeTarget target, string planSourceSnapshotJson,
            ShippingSourceSnapshot current, CancellationToken ct)
        {
            Patches[target.ShippingOrderId] = Patches.GetValueOrDefault(
                target.ShippingOrderId) + 1;
            _patchEntered?.TrySetResult();
            if (_releasePatch is not null)
                await _releasePatch.Task.WaitAsync(ct);
            var saved = current with
            {
                RawDocumentJson = target.TargetDocumentJson,
                Status = ShippingOrderStatus.Shipped,
                Posted = UnpostOnPatch.Remove(target.ShippingOrderId) ? false : current.Posted
            };
            _sources[target.ShippingOrderId] = saved;
            return saved;
        }

        public Task<ShippingPostResponse> PostAsync(Guid sourceId, CancellationToken ct)
        {
            Posts[sourceId] = Posts.GetValueOrDefault(sourceId) + 1;
            if (FailNextPost.Remove(sourceId))
                return Task.FromResult(new ShippingPostResponse(HttpStatusCode.InternalServerError,
                    OperationError.Failure("1С отклонила проведение.")));
            _sources[sourceId] = _sources[sourceId] with { Posted = true };
            return Task.FromResult(
                LoseNextPostResponse.Remove(sourceId)
                    ? new ShippingPostResponse(null, OperationError.Failure("Ответ POST потерян."))
                    : new ShippingPostResponse(HttpStatusCode.NoContent, null));
        }
    }
}
