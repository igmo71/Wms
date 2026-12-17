using Microsoft.EntityFrameworkCore;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.Picking;
using Wms.Application.Replenishment;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;
using static Wms.Tests.Replenishment.ReplenishmentTestScenario;

namespace Wms.Tests.Replenishment;

[Collection(SqlDatabaseCollection.Name)]
public sealed class ReplenishmentLifecycleSafetyTests(SqlDatabase database)
{
    [Fact]
    public async Task Repeated_stock_facts_reconcile_one_order_and_exclude_receiving_and_expired_stock()
    {
        var seed = await SeedAsync();
        var first = await AddAssemblyAsync(seed, 4);
        var second = await AddAssemblyAsync(seed, 6);
        await using (var db = database.CreateDbContext())
        {
            db.AddRange(Balance(seed, seed.Receiving, 99, seed.Date),
                Balance(seed, seed.Source, 30, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2)));
            await db.SaveChangesAsync();
        }

        await RecheckAsync(await EnqueueAsync(seed));
        var empty = await ReadTasksAsync(seed);
        Assert.Empty(empty);
        var stock = new StockAvailabilityStore(database);
        var pickingWork = new GetPickingWork(new PickingAssemblyQueryStore(database), Permission());
        var query = new GetPickingReplenishments(pickingWork, new BuildPickingRoute(), stock,
            new ReplenishmentStore(database), TimeProvider.System, Dispatcher(database));
        var before = Value(await query.ExecuteAsync(first.Id, Worker));
        Assert.Equal(4m, Assert.Single(before.Deficits).Quantity);

        Guid placementFact;
        await using (var db = database.CreateDbContext())
        {
            var fact = NewFact(seed);
            db.AddRange(Balance(seed, seed.Source, 15, seed.Date), fact);
            placementFact = fact.Id;
            await db.SaveChangesAsync();
        }

        await RecheckAsync(placementFact);
        var original = Assert.Single(await ReadTasksAsync(seed));
        var sameWarehouseFact = await EnqueueAsync(seed);
        await RecheckAsync(sameWarehouseFact);

        var task = Assert.Single(await ReadTasksAsync(seed));
        Assert.Equal(original.Id, task.Id);
        Assert.Equal(10m, task.OrderedQuantity);
        Assert.Equal(seed.Source.Id, task.RecommendedSourceStorageLocationId);
        Assert.Equal(4m, task.Contributions.Single(x => x.PickingAssemblyId == first.Id).RemainingQuantity);
        Assert.Equal(6m, task.Contributions.Single(x => x.PickingAssemblyId == second.Id).RemainingQuantity);
        Assert.Empty(Value(await query.ExecuteAsync(second.Id, Worker)).Deficits);

        await using var verify = database.CreateDbContext();
        Assert.Equal(1, await verify.CommandReceipts.CountAsync(x =>
            x.CommandType == "replenishment.reconcile" && x.RequestId == placementFact));
    }

    [Fact]
    public async Task First_scan_freezes_contributors_and_surplus_reconciles_the_next_order()
    {
        var seed = await SeedAsync();
        var first = await AddAssemblyAsync(seed, 4);
        var second = await AddAssemblyAsync(seed, 6);
        await AddBalancesAsync(Balance(seed, seed.Source, 15, seed.Date),
            Balance(seed, seed.Later, 5, seed.Date.AddDays(1)));
        await RecheckAsync(await EnqueueAsync(seed));
        var task = Assert.Single(await ReadTasksAsync(seed));
        var commands = Commands();

        Error(await commands.Start.ExecuteAsync(new(Guid.NewGuid(), task.Id, seed.Later.Code, Worker)),
            OperationErrorType.Conflict);
        var scan = new StartReplenishmentSourceRequest(Guid.NewGuid(), task.Id, seed.Source.Code, Worker);
        var results = await Task.WhenAll(commands.Start.ExecuteAsync(scan),
            commands.Start.ExecuteAsync(scan with { RequestId = Guid.NewGuid() }));
        var cycleId = Value(Assert.Single(results, x => x.IsSuccess));
        Error(Assert.Single(results, x => !x.IsSuccess), OperationErrorType.Conflict);

        var late = await AddAssemblyAsync(seed, 4);
        await RecheckAsync(await EnqueueAsync(seed));
        var tasks = await ReadTasksAsync(seed);
        var waiting = Assert.Single(tasks, x => x.Status == ReplenishmentTaskStatus.Ordered);
        Assert.Equal(late.Id, Assert.Single(waiting.Contributions).PickingAssemblyId);
        Assert.Equal(4m, waiting.OrderedQuantity);
        Assert.Equal(2, tasks.Single(x => x.Id == task.Id).Contributions.Count);

        var request = new ConfirmReplenishmentTransferRequest(Guid.NewGuid(), task.Id, cycleId,
            seed.Destination.Code, seed.Sku.Id, seed.Date, 15, Worker);
        var step = Value(await commands.Transfer.ExecuteAsync(request));
        Assert.Equal(step, Value(await commands.Transfer.ExecuteAsync(request)));
        var completion = new CompleteReplenishmentSourceRequest(Guid.NewGuid(), task.Id, cycleId,
            seed.Source.Code, Worker);
        Assert.Equal(cycleId, Value(await commands.Complete.ExecuteAsync(completion)));
        Assert.Equal(cycleId, Value(await commands.Complete.ExecuteAsync(completion)));
        await RecheckAsync(await EnqueueAsync(seed));

        var finished = await ReadTasksAsync(seed);
        Assert.Equal(ReplenishmentTaskStatus.Cancelled, finished.Single(x => x.Id == waiting.Id).Status);
        var posted = finished.Single(x => x.Id == task.Id);
        Assert.Equal(ReplenishmentTaskStatus.Completed, posted.Status);
        Assert.Equal(15m, posted.TransferredQuantity);
        var allocations = Assert.Single(Assert.Single(posted.SourceCycles).Transfers).Allocations;
        Assert.Equal(4m, allocations.Single(x => x.PickingAssemblyId == first.Id).Quantity);
        Assert.Equal(6m, allocations.Single(x => x.PickingAssemblyId == second.Id).Quantity);
        var stock = await new StockAvailabilityStore(database).ReadSkuAsync(seed.Warehouse.Id, seed.Sku.Id, default);
        Assert.Equal(5m, stock.Single(x => x.Group.StorageLocationId == seed.Destination.Id).AvailableQuantity);
    }

    [Fact]
    public async Task Cancellation_waits_for_its_open_cycle_and_does_not_remove_other_contributors()
    {
        var seed = await SeedAsync();
        var first = await AddAssemblyAsync(seed, 4);
        var second = await AddAssemblyAsync(seed, 6);
        await AddBalancesAsync(Balance(seed, seed.Source, 20, seed.Date));
        await RecheckAsync(await EnqueueAsync(seed));
        var task = Assert.Single(await ReadTasksAsync(seed));
        var commands = Commands();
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
        return (new StartReplenishmentSource(executor, store, stock, stock, permission, TimeProvider.System, dispatcher),
            new ConfirmReplenishmentTransfer(executor, store, stock,
                new PostInventoryMovement.Handler(new InventoryPostingStore()), permission, routeStock, TimeProvider.System, dispatcher),
            new CompleteReplenishmentSource(executor, store, permission, TimeProvider.System, dispatcher));
    }

    private async Task RecheckAsync(Guid factId)
    {
        var command = new ProcessReplenishmentRecheck(new CommandExecutor(new CommandExecutionStore(database)),
            new ReplenishmentStore(database), Dispatcher(database), TimeProvider.System);
        while (true)
        {
            await using var db = database.CreateDbContext();
            if (await db.Set<ReplenishmentRecheck>().AnyAsync(x => x.Id == factId && x.ProcessedAtUtc != null))
                return;
            Assert.True(Value(await command.ExecuteAsync(default)));
        }
    }

    private static ReplenishmentRecheck NewFact(Seed seed) =>
        new(seed.Warehouse.Id, seed.Sku.Id, "test.stock.changed", Worker, Guid.NewGuid(), seed.Source.Id,
            DateTimeOffset.UtcNow);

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
        return await db.ReplenishmentTasks.AsNoTracking().Where(x => x.WarehouseId == seed.Warehouse.Id)
            .Include(x => x.Contributions).Include(x => x.SourceCycles).ThenInclude(x => x.Transfers)
            .ThenInclude(x => x.Allocations).AsSplitQuery().ToArrayAsync();
    }

    private async Task<Seed> SeedAsync()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Shared replenishment lifecycle" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Replenished SKU" };
        var reserve = Zone(warehouse.Id, "RES", ZoneType.Reserve);
        var storage = Zone(warehouse.Id, "CMP", ZoneType.Storage);
        var receiving = Zone(warehouse.Id, "REC", ZoneType.Receiving);
        var source = Location(warehouse.Id, reserve, 1);
        var later = Location(warehouse.Id, reserve, 2);
        var destination = Location(warehouse.Id, storage, 1);
        var inbound = Location(warehouse.Id, receiving, 1);
        var date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30);
        await using var db = database.CreateDbContext();
        db.AddRange(warehouse, sku, reserve, storage, receiving, source, later, destination, inbound);
        await db.SaveChangesAsync();
        return new Seed(warehouse, sku, source, later, destination, inbound, date);
    }

    private sealed record Seed(Warehouse Warehouse, StockKeepingUnit Sku, StorageLocation Source,
        StorageLocation Later, StorageLocation Destination, StorageLocation Receiving, DateOnly Date);
}
