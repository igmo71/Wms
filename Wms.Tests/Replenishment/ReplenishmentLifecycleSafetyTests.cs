using Microsoft.EntityFrameworkCore;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.Picking;
using Wms.Application.Replenishment;
using Wms.Application.WarehouseEvents;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Infrastructure.Data;
using Wms.Domain.Enums;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;
using static Wms.Tests.Replenishment.ReplenishmentTestScenario;

namespace Wms.Tests.Replenishment;

[Collection(SqlDatabaseCollection.Name)]
public sealed class ReplenishmentLifecycleSafetyTests(SqlDatabase database)
{
    [Fact]
    public async Task Supply_reads_current_pallet_contents_before_reassigning_the_earliest_expiration()
    {
        var seed = await SeedAsync();
        var owner = await AddAssemblyAsync(seed, 2);
        var other = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Mixed pallet" };
        await using (var db = database.CreateDbContext())
        {
            db.AddRange(other, Balance(seed, seed.Source, 2, seed.Date),
                Balance(seed, seed.Later, 2, seed.Date.AddDays(1)));
            await db.SaveChangesAsync();
        }

        var reads = new PickingReads();
        var factory = database.WithInterceptor(reads);
        var supply = Supply(factory);
        var warehouse = seed.Warehouse.Id;
        var sku = seed.Sku.Id;
        var now = DateTimeOffset.UtcNow;
        await using var session = await new CommandExecutionStore(factory).OpenSessionAsync(default);
        Success(await supply.LockSkusAsync(session, warehouse, [sku, other.Id], default));
        var mixed = Value(InventoryBalance.Create(Guid.NewGuid(), warehouse, seed.Source.Id, other.Id, 1, now));
        session.Stage(mixed);
        Success(await supply.ReconcileAsync(session, warehouse, sku, Worker, now, default));
        var stock = new StockAvailabilityStore(factory);
        Assert.All(await stock.ReadSkuAsync(session, warehouse, sku, default), x => Assert.Empty(x.RouteReservations));
        var task = await new ReplenishmentStore(factory).LoadOpenTaskAsync(session, warehouse, sku, default);
        Assert.Equal(2m, task!.OrderedQuantity);

        reads.Commands.Clear();
        Value(mixed.Adjust(-1, now.AddMinutes(1)));
        Success(await supply.ReconcileAsync(session, warehouse, sku, Worker, now.AddMinutes(1), default));
        var current = await stock.ReadSkuAsync(session, warehouse, sku, default);
        Assert.Equal(2m, current.Single(x => x.Group.ExpirationDate == seed.Date).RouteReservedFor(owner.Id));
        Assert.Empty(current.Single(x => x.Group.ExpirationDate > seed.Date).RouteReservations);
        Assert.Equal(ReplenishmentTaskStatus.Cancelled, task.Status);
        Assert.DoesNotContain(reads.Commands, s => s.Contains("FROM [InventoryBalances]") && s.Contains("[ExpirationDate]"));
    }

    [Fact]
    public async Task Concurrent_start_fact_and_source_scan_allocate_stock_once_and_keep_one_task()
    {
        var seed = await SeedAsync();
        var active = await AddAssemblyAsync(seed, 12);
        await AddBalancesAsync(Balance(seed, seed.Source, 40, seed.Date));
        await RecheckAsync(await EnqueueAsync(seed));
        var order = Assert.Single(await ReadTasksAsync(seed));
        var (ready, readySource) = ReadyAssembly(seed.Warehouse.Id, seed.Sku.Id, 8, "next-picker");
        var fact = NewFact(seed, DateTimeOffset.UtcNow.AddDays(-1));
        await using (var db = database.CreateDbContext())
        {
            db.AddRange(ready, readySource, fact, Balance(seed, seed.Destination, 10, seed.Date));
            await db.SaveChangesAsync();
        }
        var assemblies = new PickingAssemblyStore(database);
        var stock = new StockAvailabilityStore(database);
        var allocator = new AllocatePickingStart(new CommandExecutor(new CommandExecutionStore(database)),
            assemblies, stock, new BuildPickingRoute(), TimeProvider.System, Supply(database));
        var startRequest = new StartPickingAssemblyRequest(Guid.NewGuid(), ready.Id, ready.ResponsibleUserId);
        var scanRequest = new StartReplenishmentSourceRequest(Guid.NewGuid(), order.Id, seed.Source.Code, Worker);
        var commands = Commands();
        var start = allocator.ExecuteAsync(startRequest, seed.Warehouse.Id, default);
        var scan = commands.Start.ExecuteAsync(scanRequest);
        var reconcile = EventProcessor(database).ExecuteAsync(default);
        await Task.WhenAll(start, scan, reconcile);
        if (!(await start).IsSuccess)
        {
            Error(await start, OperationErrorType.Conflict);
            Success(await allocator.ExecuteAsync(startRequest, seed.Warehouse.Id, default));
        }
        var scanned = await scan;
        if (!scanned.IsSuccess)
        {
            Error(scanned, OperationErrorType.Conflict);
            scanned = await commands.Start.ExecuteAsync(scanRequest);
        }
        if (!(await reconcile).IsSuccess)
            Error(await reconcile, OperationErrorType.Conflict);
        else
            Assert.True(Value(await reconcile));
        var cycleId = Value(scanned);
        Assert.NotEqual(order.Id, cycleId);
        Assert.Equal(cycleId, Value(await commands.Start.ExecuteAsync(scanRequest)));

        await using var verify = database.CreateDbContext();
        var reservation = await verify.PickingRouteReservations.SingleAsync(x => x.WarehouseId == seed.Warehouse.Id);
        Assert.Equal(active.Id, reservation.PickingAssemblyId);
        Assert.Equal(10m, reservation.Quantity);
        Assert.Equal(PickingAssemblyStatus.InProgress, (await verify.PickingAssemblies.SingleAsync(x => x.Id == ready.Id)).Status);
        var current = Assert.Single(await ReadTasksAsync(seed));
        Assert.Equal(order.Id, current.Id);
        Assert.Equal(ReplenishmentTaskStatus.InProgress, current.Status);
        Assert.Equal(cycleId, Assert.Single(current.SourceCycles).Id);
        Assert.Equal(2m, current.Contributions.Single(x => x.PickingAssemblyId == active.Id).RemainingQuantity);
        Assert.Contains(current.RemainingQuantity, new[] { 2m, 10m });
    }

    [Fact]
    public async Task Repeated_stock_facts_reconcile_one_order_and_exclude_receiving_and_expired_stock()
    {
        var seed = await SeedAsync();
        var first = await AddAssemblyAsync(seed, 4);
        await using (var db = database.CreateDbContext())
        {
            db.AddRange(Balance(seed, seed.Receiving, 99, seed.Date),
                Balance(seed, seed.Source, 30, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2)));
            await db.SaveChangesAsync();
        }

        await RecheckAsync(await EnqueueAsync(seed));
        var empty = await ReadTasksAsync(seed);
        Assert.Empty(empty);
        var query = ReplenishmentQuery();
        var before = Value(await query.ExecuteAsync(first.Id, Worker));
        Assert.Equal(4m, Assert.Single(before.Deficits).Quantity);

        Guid placementFact;
        await using (var db = database.CreateDbContext())
        {
            var fact = NewFact(seed);
            db.AddRange(Balance(seed, seed.Source, 3, seed.Date),
                Balance(seed, seed.Source, 12, seed.Date.AddDays(1)),
                Balance(seed, seed.Later, 9, seed.Date), fact);
            placementFact = fact.Id;
            await db.SaveChangesAsync();
        }

        await RecheckAsync(placementFact);
        var original = Assert.Single(await ReadTasksAsync(seed));
        Assert.Equal(4m, original.OrderedQuantity);
        Assert.Matches(@"^\d{6}-\d{6}$", original.Number);
        var second = await AddAssemblyAsync(seed, 6);
        var sameWarehouseFact = await EnqueueAsync(seed);
        await RecheckAsync(sameWarehouseFact);

        var task = Assert.Single(await ReadTasksAsync(seed));
        Assert.Equal(original.Id, task.Id);
        Assert.Equal(original.Number, task.Number);
        Assert.Equal(10m, task.OrderedQuantity);
        Assert.Equal(seed.Later.Id, task.RecommendedSourceStorageLocationId);
        Assert.Equal(4m, task.Contributions.Single(x => x.PickingAssemblyId == first.Id).RemainingQuantity);
        Assert.Equal(6m, task.Contributions.Single(x => x.PickingAssemblyId == second.Id).RemainingQuantity);
        var secondView = Value(await query.ExecuteAsync(second.Id, Worker));
        Assert.Empty(secondView.Deficits);
        Assert.Equal(task.Number, Assert.Single(secondView.Tasks).Number);
        Assert.Equal(task.Number, secondView.ReplenishmentBySku[seed.Sku.Id].CurrentTask!.Number);
        var readStore = new ReplenishmentStore(database);
        Assert.Equal(task.Number, Assert.Single(await readStore.ReadQueueAsync(seed.Warehouse.Id, default)).Number);
        Assert.Equal(task.Number, (await readStore.ReadTaskAsync(task.Id, default))!.Number);

        await using var verify = database.CreateDbContext();
        var processingCommand = ProcessWarehouseEvent.CommandTypeFor(WarehouseEventPublisher.PickingSupplyHandler);
        Assert.Equal(1, await verify.CommandReceipts.CountAsync(x =>
            x.CommandType == processingCommand && x.RequestId == placementFact));
    }

    [Theory]
    [InlineData(90, 0)]
    [InlineData(70, 20)]
    [InlineData(50, 40)]
    public async Task First_scan_freezes_contributors_and_successor_uses_actual_surplus(
        int transferred, int remainingShortage)
    {
        var seed = await SeedAsync();
        var first = await AddAssemblyAsync(seed, 20);
        await AddBalancesAsync(Balance(seed, seed.Source, 140, seed.Date),
            Balance(seed, seed.Later, 60, seed.Date.AddDays(1)));
        await RecheckAsync(await EnqueueAsync(seed));
        var firstOrder = Assert.Single(await ReadTasksAsync(seed));
        Assert.Equal(20m, firstOrder.OrderedQuantity);
        var second = await AddAssemblyAsync(seed, 30);
        await RecheckAsync(await EnqueueAsync(seed));
        var task = Assert.Single(await ReadTasksAsync(seed));
        Assert.Equal(firstOrder.Id, task.Id);
        Assert.Equal(50m, task.OrderedQuantity);
        var commands = Commands();

        Assert.Equal(seed.Source.Id, task.RecommendedSourceStorageLocationId);
        Assert.Equal(task.Id, Value(await commands.Start.ExecuteAsync(new(Guid.NewGuid(), task.Id, seed.Later.Code, Worker))));
        var scan = new StartReplenishmentSourceRequest(Guid.NewGuid(), task.Id, seed.Source.Code, Worker);
        var results = await Task.WhenAll(commands.Start.ExecuteAsync(scan),
            commands.Start.ExecuteAsync(scan with { RequestId = Guid.NewGuid() }));
        var cycleId = Value(Assert.Single(results, x => x.IsSuccess));
        Error(Assert.Single(results, x => !x.IsSuccess), OperationErrorType.Conflict);

        var late = await AddAssemblyAsync(seed, 40);
        await RecheckAsync(await EnqueueAsync(seed));
        var started = Assert.Single(await ReadTasksAsync(seed));
        Assert.Equal(task.Id, started.Id);
        Assert.Equal(task.Number, started.Number);
        Assert.Equal(ReplenishmentTaskStatus.InProgress, started.Status);
        Assert.Equal(50m, started.OrderedQuantity);
        Assert.Equal(2, started.Contributions.Count);
        Assert.DoesNotContain(started.Contributions, x => x.PickingAssemblyId == late.Id);

        var query = ReplenishmentQuery();
        if (remainingShortage > 0)
        {
            var waiting = Value(await query.ExecuteAsync(late.Id, Worker));
            Assert.Empty(waiting.Tasks);
            Assert.Equal(40m, Assert.Single(waiting.Deficits).Quantity);
            var reference = waiting.ReplenishmentBySku[seed.Sku.Id];
            Assert.Equal(task.Number, reference.CurrentTask!.Number);
            Assert.Equal(ReplenishmentTaskStatus.InProgress, reference.CurrentTask.Status);
            Assert.Null(reference.CoveredTask);
        }

        var request = new ConfirmReplenishmentTransferRequest(Guid.NewGuid(), task.Id, cycleId,
            seed.Destination.Code, seed.Sku.Id, seed.Date, transferred, Worker);
        var step = Value(await commands.Transfer.ExecuteAsync(request));
        Assert.Equal(step, Value(await commands.Transfer.ExecuteAsync(request)));
        await RecheckAsync(await EnqueueAsync(seed));
        var holding = Assert.Single(await ReadTasksAsync(seed));
        Assert.Equal(ReplenishmentTaskStatus.InProgress, holding.Status);
        Assert.Equal(0m, holding.RemainingQuantity);
        Assert.Null(Assert.Single(holding.SourceCycles).CompletedAtUtc);
        var coveredWhileHeld = Value(await query.ExecuteAsync(first.Id, Worker)).ReplenishmentBySku[seed.Sku.Id];
        Assert.Equal(task.Id, coveredWhileHeld.CoveredTask!.Id);
        Assert.Equal(task.Id, coveredWhileHeld.CurrentTask!.Id);
        var lateWhileHeld = Value(await query.ExecuteAsync(late.Id, Worker));
        Assert.Equal(40m - remainingShortage, lateWhileHeld.PickableBySku.GetValueOrDefault(seed.Sku.Id));
        Assert.Equal((decimal)remainingShortage, lateWhileHeld.ShortageBySku[seed.Sku.Id]);
        var revision = lateWhileHeld.RouteRevision;
        await RecheckAsync(await EnqueueAsync(seed));
        Assert.Equal(revision, Value(await query.ExecuteAsync(late.Id, Worker)).RouteRevision);

        var completion = new CompleteReplenishmentSourceRequest(Guid.NewGuid(), task.Id, cycleId,
            seed.Source.Code, Worker);
        Assert.Equal(cycleId, Value(await commands.Complete.ExecuteAsync(completion)));
        Assert.Equal(cycleId, Value(await commands.Complete.ExecuteAsync(completion)));
        Assert.Equal(ReplenishmentTaskStatus.Completed, Assert.Single(await ReadTasksAsync(seed)).Status);
        await RecheckAsync(await EnqueueAsync(seed));

        var finished = await ReadTasksAsync(seed);
        var posted = finished.Single(x => x.Id == task.Id);
        Assert.Equal(ReplenishmentTaskStatus.Completed, posted.Status);
        Assert.Equal(task.Number, posted.Number);
        Assert.Equal((decimal)transferred, posted.TransferredQuantity);
        if (remainingShortage == 0)
            Assert.Single(finished);
        else
        {
            Assert.Equal(2, finished.Length);
            var successor = Assert.Single(finished, x => x.Status == ReplenishmentTaskStatus.Ordered);
            Assert.Equal((decimal)remainingShortage, successor.OrderedQuantity);
            Assert.Equal(late.Id, Assert.Single(successor.Contributions).PickingAssemblyId);
            Assert.NotEqual(task.Number, successor.Number);
        }
        var allocations = Assert.Single(Assert.Single(posted.SourceCycles).Transfers).Allocations;
        Assert.Equal(20m, allocations.Single(x => x.PickingAssemblyId == first.Id).Quantity);
        Assert.Equal(30m, allocations.Single(x => x.PickingAssemblyId == second.Id).Quantity);
        Assert.Equal(50m, posted.OrderedQuantity);
        Assert.Equal(2, posted.Contributions.Count);
        Assert.Equal((decimal)transferred, allocations.Sum(x => x.Quantity));
        if (transferred > 50)
            Assert.Equal(transferred - 50m, allocations.Single(x => x.PickingAssemblyId == late.Id).Quantity);
        var stock = await new StockAvailabilityStore(database).ReadSkuAsync(seed.Warehouse.Id, seed.Sku.Id, default);
        Assert.Equal(0m, stock.Single(x => x.Group.StorageLocationId == seed.Destination.Id).AvailableQuantity);

        var lateView = Value(await ReplenishmentQuery().ExecuteAsync(late.Id, Worker));
        var lateReference = lateView.ReplenishmentBySku[seed.Sku.Id];
        var firstReference = Value(await query.ExecuteAsync(first.Id, Worker)).ReplenishmentBySku[seed.Sku.Id];
        Assert.Equal(task.Id, firstReference.CoveredTask!.Id);
        Assert.Equal(task.Number, firstReference.CoveredTask.Number);
        if (remainingShortage == 0)
        {
            Assert.Empty(lateView.Tasks);
            Assert.Empty(lateView.Deficits);
            Assert.Null(lateReference.CurrentTask);
            Assert.Equal(task.Id, lateReference.CoveredTask!.Id);
            Assert.Equal(ReplenishmentTaskStatus.Completed, lateReference.CoveredTask.Status);

            var pickingStock = new StockAvailabilityStore(database);
            var picking = new PickingAssemblyStore(database);
            var pick = new ConfirmPick(new CommandExecutor(new CommandExecutionStore(database)), picking,
                pickingStock, pickingStock, Permission(),
                new AdjustPickingRouteStock(picking, pickingStock, new BuildPickingRoute()), TimeProvider.System);
            var pickRequest = new ConfirmPickRequest(Guid.NewGuid(), late.Id, lateView.Revision,
                seed.Destination.Code, seed.Sku.Id, seed.Date, 40, Worker);
            Value(await pick.ExecuteAsync(pickRequest with
            {
                SelectionId = await Wms.Tests.Picking.PickingSourceSelectionSafetyTests.SelectAsync(database, pickRequest)
            }));
            var picked = Value(await ReplenishmentQuery().ExecuteAsync(late.Id, Worker));
            Assert.Equal(40m, Assert.Single(picked.Work.Skus).ConfirmedQuantity);
            Assert.Equal(task.Number, picked.ReplenishmentBySku[seed.Sku.Id].CoveredTask!.Number);

            var references = await new ReplenishmentStore(database).ReadPickingReplenishmentsAsync(
                late.Id, seed.Warehouse.Id, [], default);
            Assert.Equal(seed.Sku.Name, references[seed.Sku.Id].SkuName);
            Assert.Equal(task.Id, references[seed.Sku.Id].CoveredTask!.Id);
        }
        else
        {
            var successor = Assert.Single(finished, x => x.Status == ReplenishmentTaskStatus.Ordered);
            Assert.Equal(successor.Id, lateReference.CurrentTask!.Id);
            Assert.Equal(successor.Number, Assert.Single(lateView.Tasks).Number);
            Assert.Equal((decimal)remainingShortage, Assert.Single(lateView.Tasks).RemainingQuantity);
            Assert.Equal((decimal)remainingShortage, lateView.ShortageBySku[seed.Sku.Id]);
            Assert.Equal(40m - remainingShortage, lateView.PickableBySku.GetValueOrDefault(seed.Sku.Id));
            Assert.Equal(0m, lateView.StockBySku[seed.Sku.Id].FreeStorageQuantity);
            Assert.Empty(lateView.Deficits);
            Assert.Null(lateReference.CoveredTask);
            Assert.Equal(successor.Id, firstReference.CurrentTask!.Id);
            var nextCycle = Value(await commands.Start.ExecuteAsync(new(Guid.NewGuid(), successor.Id, seed.Source.Code, Worker)));
            Value(await commands.Transfer.ExecuteAsync(new(Guid.NewGuid(), successor.Id, nextCycle,
                seed.Destination.Code, seed.Sku.Id, seed.Date, remainingShortage, Worker)));
            Value(await commands.Complete.ExecuteAsync(new(Guid.NewGuid(), successor.Id, nextCycle, seed.Source.Code, Worker)));
            var finalView = Value(await query.ExecuteAsync(late.Id, Worker));
            Assert.Equal(40m, finalView.PickableBySku[seed.Sku.Id]);
            Assert.Equal(0m, finalView.ShortageBySku[seed.Sku.Id]);
            Assert.Equal(successor.Id, finalView.ReplenishmentBySku[seed.Sku.Id].CoveredTask!.Id);
        }
        await using var verify = database.CreateDbContext();
        var coverageResults = await verify.PickingReplenishmentResults.Where(x => x.ReplenishmentTaskId == task.Id)
            .ToArrayAsync();
        Assert.Equal(remainingShortage == 0 ? 3 : 2, coverageResults.Length);
    }

    [Fact]
    public async Task Demand_reduction_between_sources_commits_completion_before_successor()
    {
        var seed = await SeedAsync();
        await AddAssemblyAsync(seed, 10);
        await AddBalancesAsync(Balance(seed, seed.Source, 15, seed.Date));
        await RecheckAsync(await EnqueueAsync(seed));
        var task = Assert.Single(await ReadTasksAsync(seed));
        var commands = Commands();
        var cycle = Value(await commands.Start.ExecuteAsync(new(Guid.NewGuid(), task.Id, seed.Source.Code, Worker)));
        var late = await AddAssemblyAsync(seed, 4);
        await RecheckAsync(await EnqueueAsync(seed));

        Value(await commands.Transfer.ExecuteAsync(new(Guid.NewGuid(), task.Id, cycle,
            seed.Destination.Code, seed.Sku.Id, seed.Date, 8, Worker)));
        await AddBalancesAsync(Balance(seed, seed.Later, 5, seed.Date));
        Value(await commands.Complete.ExecuteAsync(new(Guid.NewGuid(), task.Id, cycle, seed.Source.Code, Worker)));
        var immediatelyReturned = Assert.Single(await ReadTasksAsync(seed));
        Assert.Equal(seed.Source.Id, immediatelyReturned.RecommendedSourceStorageLocationId);
        await RecheckAsync(await EnqueueAsync(seed));
        var betweenSources = Assert.Single(await ReadTasksAsync(seed));
        Assert.Equal(ReplenishmentTaskStatus.InProgress, betweenSources.Status);
        Assert.Equal(2m, betweenSources.RemainingQuantity);
        Assert.NotNull(Assert.Single(betweenSources.SourceCycles).CompletedAtUtc);

        await AddBalancesAsync(Balance(seed, seed.Later, 10, seed.Date.AddDays(-1)));
        await RecheckAsync(await EnqueueAsync(seed));
        var alternative = Assert.Single(await ReadTasksAsync(seed));
        Assert.Equal(seed.Later.Id, alternative.RecommendedSourceStorageLocationId);

        var fact = NewFact(seed);
        await using (var db = database.CreateDbContext())
        {
            db.AddRange(Balance(seed, seed.Destination, 2, seed.Date.AddDays(-1)), fact);
            await db.SaveChangesAsync();
        }
        await RecheckAsync(fact.Id);

        var completed = Assert.Single(await ReadTasksAsync(seed));
        Assert.Equal(task.Id, completed.Id);
        Assert.Equal(ReplenishmentTaskStatus.Completed, completed.Status);
        Assert.Null(completed.RecommendedSourceStorageLocationId);
        Guid completionFactId;
        await using (var db = database.CreateDbContext())
        {
            var completionFact = await db.WarehouseEvents.Include(x => x.Processings).SingleAsync(x =>
                x.EventType == "replenishment.task.completed" && x.ResourceId == task.Id);
            Assert.Null(Assert.Single(completionFact.Processings).ProcessedAtUtc);
            completionFactId = completionFact.Id;
        }

        await RecheckAsync(completionFactId);
        var tasks = await ReadTasksAsync(seed);
        Assert.Equal(2, tasks.Length);
        var successor = Assert.Single(tasks, x => x.Status == ReplenishmentTaskStatus.Ordered);
        Assert.Equal(4m, successor.OrderedQuantity);
        Assert.Equal(late.Id, Assert.Single(successor.Contributions).PickingAssemblyId);
        Assert.NotEqual(task.Number, successor.Number);
    }

    [Fact]
    public async Task Positive_correction_reserves_new_stock_and_negative_correction_protects_it()
    {
        var seed = await SeedAsync();
        await AddAssemblyAsync(seed, 10);
        await AddBalancesAsync(Balance(seed, seed.Source, 20, seed.Date));
        await RecheckAsync(await EnqueueAsync(seed));
        var original = Assert.Single(await ReadTasksAsync(seed));
        var commands = Commands();
        var cycle = Value(await commands.Start.ExecuteAsync(new(Guid.NewGuid(), original.Id, seed.Source.Code, Worker)));
        var late = await AddAssemblyAsync(seed, 4);
        var transferId = Value(await commands.Transfer.ExecuteAsync(new(Guid.NewGuid(), original.Id, cycle,
            seed.Destination.Code, seed.Sku.Id, seed.Date, 10, Worker)));
        Value(await commands.Complete.ExecuteAsync(new(Guid.NewGuid(), original.Id, cycle, seed.Source.Code, Worker)));
        await RecheckAsync(await EnqueueAsync(seed));
        var firstSuccessor = Assert.Single(await ReadTasksAsync(seed), x => x.Status == ReplenishmentTaskStatus.Ordered);
        Assert.Equal(4m, firstSuccessor.OrderedQuantity);

        var correction = new CorrectReplenishmentTransfer(new CommandExecutor(new CommandExecutionStore(database)),
            new ReplenishmentStore(database), new PostInventoryMovement.Handler(new InventoryPostingStore()),
            Permission(), TimeProvider.System, Dispatcher(database), Supply(database));
        var increase = new CorrectReplenishmentTransferRequest(Guid.NewGuid(), transferId, 10, 14,
            "Уточнение перенесенного количества", Manager);
        var correctionId = Value(await correction.ExecuteAsync(increase));
        Assert.Equal(correctionId, Value(await correction.ExecuteAsync(increase)));
        await RecheckAsync(await EnqueueAsync(seed));

        var query = ReplenishmentQuery();
        var covered = Value(await query.ExecuteAsync(late.Id, Worker));
        var coveredReference = covered.ReplenishmentBySku[seed.Sku.Id];
        Assert.Null(coveredReference.CurrentTask);
        Assert.Equal(original.Id, coveredReference.CoveredTask!.Id);
        Assert.Equal(0m, covered.StockBySku[seed.Sku.Id].FreeStorageQuantity);
        Assert.Equal(4m, covered.PickableBySku[seed.Sku.Id]);
        Assert.Equal(ReplenishmentTaskStatus.Cancelled,
            (await ReadTasksAsync(seed)).Single(x => x.Id == firstSuccessor.Id).Status);

        Error(await correction.ExecuteAsync(new(Guid.NewGuid(), transferId, 14, 12,
            "Уточнение остатка", Manager)), OperationErrorType.Conflict);
        var recovered = Value(await ReplenishmentQuery().ExecuteAsync(late.Id, Worker));
        Assert.Equal(original.Id, recovered.ReplenishmentBySku[seed.Sku.Id].CoveredTask!.Id);
        Assert.Equal(4m, recovered.PickableBySku[seed.Sku.Id]);
        var originalHistory = (await ReadTasksAsync(seed)).Single(x => x.Id == original.Id);
        Assert.Equal(10m, Assert.Single(Assert.Single(Assert.Single(originalHistory.SourceCycles).Transfers).Allocations).Quantity);

        await using var verify = database.CreateDbContext();
        var result = Assert.Single(await verify.PickingReplenishmentResults.Where(x =>
            x.PickingAssemblyId == late.Id && x.StockKeepingUnitId == seed.Sku.Id).ToArrayAsync());
        Assert.Equal(original.Id, result.ReplenishmentTaskId);
        Assert.Equal(1, await verify.InventoryMovements.CountAsync(x => x.Id == correctionId));
    }

    [Fact]
    public async Task Source_scan_commits_reconciliation_when_new_stock_covers_demand()
    {
        var seed = await SeedAsync();
        var owner = await AddAssemblyAsync(seed, 4);
        await AddBalancesAsync(Balance(seed, seed.Source, 15, seed.Date));
        await RecheckAsync(await EnqueueAsync(seed));
        var order = Assert.Single(await ReadTasksAsync(seed));
        await AddBalancesAsync(Balance(seed, seed.Destination, 4, seed.Date));

        var request = new StartReplenishmentSourceRequest(Guid.NewGuid(), order.Id, seed.Source.Code, Worker);
        var start = Commands().Start;
        Assert.Equal(order.Id, Value(await start.ExecuteAsync(request)));
        Assert.Equal(order.Id, Value(await start.ExecuteAsync(request)));
        var refreshed = Assert.Single(await ReadTasksAsync(seed));
        Assert.Equal(ReplenishmentTaskStatus.Cancelled, refreshed.Status);
        Assert.Empty(refreshed.SourceCycles);
        var view = Value(await ReplenishmentQuery().ExecuteAsync(owner.Id, Worker));
        Assert.Equal(4m, view.PickableBySku[seed.Sku.Id]);
        Assert.Equal(0m, view.ShortageBySku[seed.Sku.Id]);
        await using var verify = database.CreateDbContext();
        Assert.False(await verify.StorageLocationLocks.AnyAsync(x => x.OwnerId == order.Id));
    }

    [Fact]
    public async Task Batched_and_concurrent_reconciliations_allocate_unique_numbers_and_open_tasks()
    {
        var first = await SeedAsync();
        var secondSku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Second SKU" };
        await using (var db = database.CreateDbContext())
        {
            db.Add(secondSku);
            await db.SaveChangesAsync();
        }
        var second = first with { Sku = secondSku, Source = first.Later };
        var sameSkuOtherWarehouse = await SeedAsync(first.Sku);
        var independent = await SeedAsync();
        foreach (var seed in new[] { first, second, sameSkuOtherWarehouse, independent })
        {
            await AddAssemblyAsync(seed, 4);
            await AddBalancesAsync(Balance(seed, seed.Source, 10, seed.Date));
        }

        var now = DateTimeOffset.UtcNow;
        Value(await ReconcileBatchAsync(now, first, second));
        var competing = new[] { sameSkuOtherWarehouse, sameSkuOtherWarehouse, independent };
        var attempts = await Task.WhenAll(competing.Select(seed => ReconcileBatchAsync(now, seed)));
        Assert.Contains(attempts, x => x.IsSuccess);
        for (var i = 0; i < attempts.Length; i++)
        {
            if (attempts[i].IsSuccess) continue;
            Error(attempts[i], OperationErrorType.Conflict);
            Value(await ReconcileBatchAsync(now, competing[i]));
        }

        var orders = new List<ReplenishmentTask>();
        foreach (var seed in new[] { first, second, sameSkuOtherWarehouse, independent })
        {
            var order = Assert.Single(await ReadTasksAsync(seed));
            Assert.Equal(ReplenishmentTaskStatus.Ordered, order.Status);
            Assert.Equal(4m, order.OrderedQuantity);
            Assert.Matches(@"^\d{6}-\d{6}$", order.Number);
            orders.Add(order);
        }
        Assert.Equal(orders.Count, orders.Select(x => x.Number).Distinct().Count());
    }

    [Fact]
    public async Task Database_rejects_an_ordered_and_in_progress_task_for_the_same_warehouse_and_sku()
    {
        var seed = await SeedAsync();
        var assembly = await AddAssemblyAsync(seed, 4);
        var now = DateTimeOffset.UtcNow;
        var ordered = Value(ReplenishmentTask.Order(Guid.NewGuid(), seed.Warehouse.Id, seed.Sku.Id,
            new Dictionary<Guid, decimal> { [assembly.Id] = 4 }, seed.Source.Id, null, Worker, now));
        AssignTestNumber(ordered);
        await using (var db = database.CreateDbContext())
        {
            db.Add(ordered);
            await db.SaveChangesAsync();
        }

        var conflicting = Value(ReplenishmentTask.Order(Guid.NewGuid(), seed.Warehouse.Id, seed.Sku.Id,
            new Dictionary<Guid, decimal> { [assembly.Id] = 4 }, seed.Source.Id, null, Worker, now));
        AssignTestNumber(conflicting);
        Value(conflicting.StartSource(Guid.NewGuid(), seed.Source.Id, Worker, now));
        await using (var db = database.CreateDbContext())
        {
            db.Add(conflicting);
            var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Contains(DatabaseObjectNames.ReplenishmentOpenIndex, exception.InnerException!.Message);
        }

        await using (var db = database.CreateDbContext())
        {
            var persisted = await db.ReplenishmentTasks.Include(x => x.Contributions)
                .SingleAsync(x => x.Id == ordered.Id);
            Success(persisted.Cancel(Worker, now));
            await db.SaveChangesAsync();
            db.Add(conflicting);
            await db.SaveChangesAsync();
        }
        Assert.Equal(2, (await ReadTasksAsync(seed)).Length);
    }

    [Fact]
    public async Task Cancellation_waits_for_its_open_cycle_and_does_not_remove_other_contributors()
    {
        var seed = await SeedAsync();
        var first = await AddAssemblyAsync(seed, 4);
        var second = await AddAssemblyAsync(seed, 6);
        await AddBalancesAsync(Balance(seed, seed.Source, 20, seed.Date),
            Balance(seed, seed.Later, 11, seed.Date));
        await RecheckAsync(await EnqueueAsync(seed));
        var task = Assert.Single(await ReadTasksAsync(seed));
        var commands = Commands();
        Assert.Equal(seed.Later.Id, task.RecommendedSourceStorageLocationId);
        var cycle = Value(await commands.Start.ExecuteAsync(new(Guid.NewGuid(), task.Id, seed.Source.Code, Worker)));
        var cancel = new CancelPickingAssembly(new CommandExecutor(new CommandExecutionStore(database)),
            new PickingAssemblyStore(database), Permission(), TimeProvider.System);
        var request = new CancelPickingAssemblyRequest(Guid.NewGuid(), first.Id, first.OperationalRevision,
            Manager, "Сборка отменена после скана");
        Assert.Equal(first.Id, Value(await cancel.ExecuteAsync(request)));
        Assert.Equal(first.Id, Value(await cancel.ExecuteAsync(request)));

        await using (var verify = database.CreateDbContext())
        {
            var wait = Assert.Single(await verify.Set<ReplenishmentCancellationWait>()
                .Where(x => x.PickingAssemblyId == first.Id).ToArrayAsync());
            Assert.Equal(cycle, wait.ReplenishmentSourceCycleId);
            Assert.True(await verify.StorageLocationLocks.AnyAsync(x => x.OwnerId == task.Id));
        }

        Value(await commands.Transfer.ExecuteAsync(new(Guid.NewGuid(), task.Id, cycle, seed.Destination.Code,
            seed.Sku.Id, seed.Date, 7, Worker)));
        Value(await commands.Complete.ExecuteAsync(new(Guid.NewGuid(), task.Id, cycle, seed.Source.Code, Worker)));
        var finished = Assert.Single(await ReadTasksAsync(seed));
        var allocation = Assert.Single(Assert.Single(Assert.Single(finished.SourceCycles).Transfers).Allocations);
        Assert.Equal(second.Id, allocation.PickingAssemblyId);
        Assert.Equal(6m, allocation.Quantity);

        await using var final = database.CreateDbContext();
        Assert.False(await final.Set<ReplenishmentCancellationWait>().AnyAsync(x => x.PickingAssemblyId == first.Id));
        Assert.False(await final.StorageLocationLocks.AnyAsync(x => x.OwnerId == task.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_of_surplus_recipient_waits_for_the_open_source(bool removeSkuFromPlan)
    {
        var seed = await SeedAsync();
        await AddAssemblyAsync(seed, 10);
        await AddBalancesAsync(Balance(seed, seed.Source, 30, seed.Date));
        await RecheckAsync(await EnqueueAsync(seed));
        var order = Assert.Single(await ReadTasksAsync(seed));
        var commands = Commands();
        var cycle = Value(await commands.Start.ExecuteAsync(new(Guid.NewGuid(), order.Id, seed.Source.Code, Worker)));
        var late = await AddAssemblyAsync(seed, 4);
        Value(await commands.Transfer.ExecuteAsync(new(Guid.NewGuid(), order.Id, cycle,
            seed.Destination.Code, seed.Sku.Id, seed.Date, 14, Worker)));
        var waiting = await AddAssemblyAsync(seed, 4);
        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var assemblies = new PickingAssemblyStore(database);
        Guid? planRequestId = null;
        if (removeSkuFromPlan)
        {
            var sourceId = Assert.Single(late.ActiveSources).ShippingOrderId;
            await using (var db = database.CreateDbContext())
            {
                var source = await db.ShippingOrders.SingleAsync(x => x.Id == sourceId);
                Success(source.RecordSourceCheck("{}", null, DateTimeOffset.UtcNow));
                await db.SaveChangesAsync();
            }
            var stock = new StockAvailabilityStore(database);
            var change = new ChangePickingPlan(executor, assemblies, Permission(),
                new AdjustPickingRouteStock(assemblies, stock, new BuildPickingRoute()), TimeProvider.System);
            planRequestId = Guid.NewGuid();
            Value(await change.ExecuteAsync(new(planRequestId.Value, late.Id, sourceId, late.OperationalRevision,
                new Dictionary<Guid, decimal>(), "{}", "SKU снят с плана", Manager)));
            late = (await assemblies.ReadAssemblyAsync(late.Id, default))!;
            Assert.Empty(late.PlanLines);
        }
        var cancel = new CancelPickingAssembly(executor, assemblies, Permission(), TimeProvider.System);
        var request = new CancelPickingAssemblyRequest(Guid.NewGuid(), late.Id, late.OperationalRevision,
            Manager, "Возврат источника общей Подпитки");
        Value(await cancel.ExecuteAsync(request));
        Guid factId;
        await using (var verify = database.CreateDbContext())
        {
            var wait = Assert.Single(await verify.Set<ReplenishmentCancellationWait>()
                .Where(x => x.PickingAssemblyId == late.Id).ToArrayAsync());
            Assert.Equal(cycle, wait.ReplenishmentSourceCycleId);
            Assert.False(await verify.PickingRouteReservations.AnyAsync(x => x.PickingAssemblyId == late.Id));
            factId = await verify.WarehouseEvents.Where(x => x.SourceRequestId == (planRequestId ?? request.RequestId))
                .Select(x => x.Id).SingleAsync();
        }
        await RecheckAsync(factId);
        var reassigned = Value(await ReplenishmentQuery().ExecuteAsync(waiting.Id, Worker));
        Assert.Equal(4m, reassigned.PickableBySku[seed.Sku.Id]);
        Value(await commands.Complete.ExecuteAsync(new(Guid.NewGuid(), order.Id, cycle, seed.Source.Code, Worker)));
        await using var final = database.CreateDbContext();
        Assert.False(await final.Set<ReplenishmentCancellationWait>().AnyAsync(x => x.PickingAssemblyId == late.Id));
    }

    [Fact]
    public async Task Transfer_after_closure_before_event_delivery_leaves_inactive_share_free()
    {
        var seed = await SeedAsync();
        var closed = await AddAssemblyAsync(seed, 4);
        var active = await AddAssemblyAsync(seed, 6);
        await AddBalancesAsync(Balance(seed, seed.Source, 15, seed.Date));
        await RecheckAsync(await EnqueueAsync(seed));
        var order = Assert.Single(await ReadTasksAsync(seed));
        var commands = Commands();
        var cycle = Value(await commands.Start.ExecuteAsync(new(Guid.NewGuid(), order.Id, seed.Source.Code, Worker)));

        await using (var db = database.CreateDbContext())
        {
            var owner = await db.PickingAssemblies.SingleAsync(x => x.Id == closed.Id);
            Success(owner.Close(Worker, owner.OperationalRevision, DateTimeOffset.UtcNow));
            db.Add(NewFact(seed));
            await db.SaveChangesAsync();
        }

        Value(await commands.Transfer.ExecuteAsync(new(Guid.NewGuid(), order.Id, cycle, seed.Destination.Code,
            seed.Sku.Id, seed.Date, 10, Worker)));
        var posted = Assert.Single(await ReadTasksAsync(seed));
        var allocation = Assert.Single(Assert.Single(Assert.Single(posted.SourceCycles).Transfers).Allocations);
        Assert.Equal(active.Id, allocation.PickingAssemblyId);
        Assert.Equal(6m, allocation.Quantity);
        await using var verify = database.CreateDbContext();
        Assert.False(await verify.PickingRouteReservations.AnyAsync(x => x.PickingAssemblyId == closed.Id));
    }

    private (StartReplenishmentSource Start, ConfirmReplenishmentTransfer Transfer, CompleteReplenishmentSource Complete) Commands()
    {
        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var store = new ReplenishmentStore(database);
        var stock = new StockAvailabilityStore(database);
        var routeStock = new AdjustPickingRouteStock(new PickingAssemblyStore(database), stock, new BuildPickingRoute());
        var dispatcher = Dispatcher(database);
        var permission = Permission();
        return (new StartReplenishmentSource(executor, store, stock, stock, permission, TimeProvider.System, Supply(database)),
            new ConfirmReplenishmentTransfer(executor, store, stock,
                new PostInventoryMovement.Handler(new InventoryPostingStore()), permission, routeStock, TimeProvider.System, dispatcher, Supply(database)),
            new CompleteReplenishmentSource(executor, store, permission, TimeProvider.System, Supply(database)));
    }

    private GetPickingReplenishments ReplenishmentQuery() => PickingReplenishments(database, Permission());

    private async Task RecheckAsync(Guid factId)
    {
        var command = EventProcessor(database);
        while (true)
        {
            await using var db = database.CreateDbContext();
            if (await db.WarehouseEventProcessings.AnyAsync(x => x.WarehouseEventId == factId && x.ProcessedAtUtc != null))
                return;
            Assert.True(Value(await command.ExecuteAsync(default)));
        }
    }

    private Task<OperationResult<Guid>> ReconcileBatchAsync(DateTimeOffset now, params Seed[] seeds)
    {
        const string commandType = "test.replenishment.batch";
        var requestId = Guid.NewGuid();
        var warehouseId = seeds[0].Warehouse.Id;
        var dispatcher = Supply(database);
        return new CommandExecutor(new CommandExecutionStore(database)).ExecuteAsync(
            commandType, requestId, CommandExecutor.ComputeHash(requestId.ToString("N")), Worker,
            async (session, ct) =>
            {
                var locked = await dispatcher.LockSkusAsync(session, warehouseId,
                    seeds.Select(x => x.Sku.Id).ToArray(), ct);
                if (!locked.IsSuccess) return locked.Error!;
                foreach (var seed in seeds.OrderBy(x => x.Sku.Id))
                {
                    var reconciled = await dispatcher.ReconcileAsync(session, warehouseId, seed.Sku.Id, Worker, now, ct);
                    if (!reconciled.IsSuccess) return reconciled.Error!;
                }

                var audit = WarehouseAuditEvent.Create(commandType, now, Worker, null, null, null,
                    seeds[0].Sku.Id, null, null, "{}", commandUserId: Worker,
                    commandType: commandType, requestId: requestId);
                if (!audit.IsSuccess) return audit.Error!;
                return new CommandExecutionResult(requestId, [audit.Value!]);
            }, default);
    }

    private static WarehouseEvent NewFact(Seed seed, DateTimeOffset? occurredAtUtc = null) =>
        new("test.stock.changed", seed.Warehouse.Id, seed.Sku.Id, "test.stock.changed", Worker,
            Guid.NewGuid(), seed.Source.Id, occurredAtUtc ?? DateTimeOffset.UtcNow, [WarehouseEventPublisher.PickingSupplyHandler]);

    private async Task<Guid> EnqueueAsync(Seed seed)
    {
        var fact = NewFact(seed);
        await using var db = database.CreateDbContext();
        db.Add(fact);
        await db.SaveChangesAsync();
        return fact.Id;
    }

    private static InventoryBalance Balance(Seed seed, StorageLocation location, decimal quantity, DateOnly date) =>
        Value(InventoryBalance.Create(Guid.NewGuid(), seed.Warehouse.Id, location.Id, seed.Sku.Id,
            quantity, DateTimeOffset.UtcNow, date));

    private async Task AddBalancesAsync(params InventoryBalance[] balances)
    {
        await using var db = database.CreateDbContext();
        db.AddRange(balances);
        await db.SaveChangesAsync();
    }

    private async Task<PickingAssembly> AddAssemblyAsync(Seed seed, decimal quantity)
    {
        var (assembly, source) = ActiveAssembly(seed.Warehouse.Id, seed.Sku.Id, quantity);
        await using var db = database.CreateDbContext();
        db.AddRange(assembly, source);
        await db.SaveChangesAsync();
        return assembly;
    }

    private async Task<ReplenishmentTask[]> ReadTasksAsync(Seed seed)
    {
        await using var db = database.CreateDbContext();
        return await db.ReplenishmentTasks.AsNoTracking().Where(x => x.WarehouseId == seed.Warehouse.Id
                && x.StockKeepingUnitId == seed.Sku.Id)
            .Include(x => x.Contributions).Include(x => x.SourceCycles).ThenInclude(x => x.Transfers)
            .ThenInclude(x => x.Allocations).AsSplitQuery().ToArrayAsync();
    }

    private async Task<Seed> SeedAsync(StockKeepingUnit? existingSku = null)
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "Shared replenishment lifecycle");
        var sku = existingSku ?? new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Replenished SKU" };
        var reserve = Zone(warehouse.Id, "RES", ZoneType.Reserve);
        var storage = Zone(warehouse.Id, "CMP", ZoneType.Storage);
        var receiving = Zone(warehouse.Id, "REC", ZoneType.Receiving);
        var source = Location(warehouse.Id, reserve, 1);
        var later = Location(warehouse.Id, reserve, 2);
        var destination = Location(warehouse.Id, storage, 1);
        var inbound = Location(warehouse.Id, receiving, 1);
        var date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30);
        await using var db = database.CreateDbContext();
        db.AddRange(warehouse, reserve, storage, receiving, source, later, destination, inbound);
        if (existingSku is null)
            db.Add(sku);
        await db.SaveChangesAsync();
        return new Seed(warehouse, sku, source, later, destination, inbound, date);
    }

    private sealed record Seed(Warehouse Warehouse, StockKeepingUnit Sku, StorageLocation Source,
        StorageLocation Later, StorageLocation Destination, StorageLocation Receiving, DateOnly Date);
}
