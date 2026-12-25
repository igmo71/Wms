using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wms.Application.CommandExecution;
using Wms.Application.Picking;
using static Wms.Tests.Picking.PickingSourceSelectionSafetyTests;
using Wms.Application.WarehouseEvents;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;
using static Wms.Tests.Replenishment.ReplenishmentTestScenario;

namespace Wms.Tests.WarehouseEvents;

[Collection(SqlDatabaseCollection.Name)]
public sealed class WarehouseEventSafetyTests : IAsyncLifetime
{
    private readonly SqlDatabase _database = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));

    public Task InitializeAsync() => _database.InitializeAsync();
    public Task DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task Last_unit_is_reserved_once_when_two_pickers_race_the_supply_worker()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Last unit" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "SKU" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var shelf = Location(warehouse.Id, zone, 1);
        var reserve = Zone(warehouse.Id, "RES", ZoneType.Reserve);
        var pallet = Location(warehouse.Id, reserve, 1);
        var (first, source) = ActiveAssembly(warehouse.Id, sku.Id, 1);
        var (second, otherSource) = ReadyAssembly(warehouse.Id, sku.Id, 1, "other-picker");
        Success(second.CompleteStart(DateTimeOffset.UtcNow.AddMinutes(1)));
        var fact = new WarehouseEvent("test.stock.changed", warehouse.Id, sku.Id,
            "test.stock.changed", Worker, Guid.NewGuid(), shelf.Id, _clock.GetUtcNow(),
            [WarehouseEventPublisher.PickingSupplyHandler]);
        await using (var seed = _database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, shelf, reserve, pallet, first, source, second, otherSource, fact,
                Balance(warehouse.Id, shelf.Id, sku.Id, 1), Balance(warehouse.Id, pallet.Id, sku.Id, 10));
            await seed.SaveChangesAsync();
        }

        var select = SelectionCommand(_database);
        SelectPickingSourceRequest Request(PickingAssembly owner) => new(Guid.NewGuid(), owner.Id,
            owner.OperationalRevision, shelf.Code, sku.Id, null, 1, owner.ResponsibleUserId);
        var winningRequest = Request(first);
        var winner = select.ExecuteAsync(winningRequest);
        var loser = select.ExecuteAsync(Request(second));
        var background = Processor(new PickingSupplyEventHandler(Supply(_database, _clock))).ExecuteAsync(default);
        await Task.WhenAll(winner, loser, background);
        Assert.True(Value(await background));
        Error(await loser, OperationErrorType.Conflict);
        Assert.Equal(Value(await winner).SelectionId, Value(await select.ExecuteAsync(winningRequest)).SelectionId);
        await using var verify = _database.CreateDbContext();
        var row = await verify.PickingRouteReservations.SingleAsync();
        Assert.Equal(first.Id, row.PickingAssemblyId);
        Assert.Equal(1m, row.Quantity);
        Assert.Equal(first.Id, (await verify.PickingSourceSelections.SingleAsync()).PickingAssemblyId);
        var task = await verify.ReplenishmentTasks.Include(x => x.Contributions).SingleAsync();
        Assert.Equal(1m, task.OrderedQuantity);
        Assert.Equal(second.Id, Assert.Single(task.Contributions).PickingAssemblyId);
        Assert.NotNull((await ReadProcessingAsync(fact.Id, WarehouseEventPublisher.PickingSupplyHandler)).ProcessedAtUtc);
    }

    [Fact]
    public async Task Failure_after_prepared_reserve_rolls_back_supply_and_retries_with_current_stock()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Atomic picking supply" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Picking supply SKU" };
        var storage = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var reserve = Zone(warehouse.Id, "RES", ZoneType.Reserve);
        var shelf = Location(warehouse.Id, storage, 1);
        var pallet = Location(warehouse.Id, reserve, 1);
        var (owner, source) = ActiveAssembly(warehouse.Id, sku.Id, 8);
        var now = _clock.GetUtcNow();
        const string independentKey = "test.independent";
        var fact = new WarehouseEvent("test.stock.changed", warehouse.Id, sku.Id,
            "test.stock.changed", "stock-worker", Guid.NewGuid(), shelf.Id, now,
            [WarehouseEventPublisher.PickingSupplyHandler, independentKey]);
        var shelfBalance = Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, shelf.Id, sku.Id, 3, now));
        await using (var seed = _database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, storage, reserve, shelf, pallet, owner, source, fact, shelfBalance,
                Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, pallet.Id, sku.Id, 20, now)));
            await seed.SaveChangesAsync();
        }

        var intercepted = _database.WithInterceptor(new FailPlanningAfterReserve(owner.Id));
        var independentCalls = 0;
        var independent = new TestHandler(independentKey, _ =>
        {
            independentCalls++;
            return Task.FromResult(OperationResult.Success());
        });
        var failed = new ProcessWarehouseEvent(new CommandExecutor(new CommandExecutionStore(intercepted)),
            new WarehouseEventStore(intercepted), [new PickingSupplyEventHandler(Supply(intercepted, _clock)), independent],
            new WarehouseEventOptions(), _clock);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => failed.ExecuteAsync(default));
        Assert.Equal(FailPlanningAfterReserve.Message, failure.Message);
        var supplyCommand = ProcessWarehouseEvent.CommandTypeFor(WarehouseEventPublisher.PickingSupplyHandler);
        await using (var verify = _database.CreateDbContext())
        {
            Assert.False(await verify.PickingRouteReservations.AnyAsync(x => x.PickingAssemblyId == owner.Id));
            Assert.False(await verify.ReplenishmentTasks.AnyAsync(x => x.WarehouseId == warehouse.Id));
            Assert.Equal(0L, (await verify.PickingAssemblies.SingleAsync(x => x.Id == owner.Id)).RouteRevision);
            Assert.False(await verify.CommandReceipts.AnyAsync(x => x.RequestId == fact.Id));
            Assert.False(await verify.WarehouseAuditEvents.AnyAsync(x => x.RequestId == fact.Id));
        }
        var delivery = await ReadProcessingAsync(fact.Id, WarehouseEventPublisher.PickingSupplyHandler);
        Assert.Null(delivery.ProcessedAtUtc);
        Assert.Equal(1L, delivery.FailedAttempts);
        Assert.Equal(now.AddSeconds(5), delivery.AvailableAtUtc);

        var other = NewEvent(now, independentKey);
        await SeedAsync(other);
        var restarted = Processor(new PickingSupplyEventHandler(Supply(_database, _clock)), independent);
        Assert.True(Value(await restarted.ExecuteAsync(default)));
        Assert.True(Value(await restarted.ExecuteAsync(default)));
        Assert.False(Value(await restarted.ExecuteAsync(default)));
        Assert.Equal(2, independentCalls);

        await using (var change = _database.CreateDbContext())
        {
            var balance = await change.InventoryBalances.SingleAsync(x => x.Id == shelfBalance.Id);
            Value(balance.Adjust(1, _clock.GetUtcNow()));
            await change.SaveChangesAsync();
        }
        _clock.Advance(TimeSpan.FromSeconds(5));
        Assert.True(Value(await restarted.ExecuteAsync(default)));
        Assert.False(Value(await restarted.ExecuteAsync(default)));
        Assert.Equal(2, independentCalls);

        await using var final = _database.CreateDbContext();
        Assert.Equal(4m, (await final.PickingRouteReservations.SingleAsync(x => x.PickingAssemblyId == owner.Id)).Quantity);
        var task = await final.ReplenishmentTasks.SingleAsync(x => x.WarehouseId == warehouse.Id);
        Assert.Equal(4m, task.OrderedQuantity);
        Assert.Equal(ReplenishmentTaskStatus.Ordered, task.Status);
        Assert.Equal(1, await final.CommandReceipts.CountAsync(x => x.RequestId == fact.Id && x.CommandType == supplyCommand));
        Assert.Equal(1, await final.WarehouseAuditEvents.CountAsync(x => x.RequestId == fact.Id && x.CommandType == supplyCommand));
        Assert.NotNull((await ReadProcessingAsync(fact.Id, WarehouseEventPublisher.PickingSupplyHandler)).ProcessedAtUtc);
        Assert.NotNull((await ReadProcessingAsync(fact.Id, independentKey)).ProcessedAtUtc);
    }

    [Fact]
    public async Task Calendar_recovers_skipped_days_and_rechecks_restored_expirations()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Expiry warehouse" };
        var zone = Zone(warehouse.Id, "EX", ZoneType.Storage);
        var cell = Location(warehouse.Id, zone, 1, allowsMultipleSkus: true);
        var acrossDays = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Several affected dates" };
        var protectedSku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Protected date" };
        var ignored = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Still usable" };
        var owner = PickingAssembly(warehouse.Id, "worker");
        var (active, shipping) = ActiveAssembly(warehouse.Id, acrossDays.Id, 3);
        var start = DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);
        await using (var seed = _database.CreateDbContext())
        {
            seed.AddRange(warehouse, zone, cell, acrossDays, protectedSku, ignored, owner, active, shipping,
                DatedBalance(acrossDays.Id, start),
                DatedBalance(acrossDays.Id, start.AddDays(2)),
                DatedBalance(ignored.Id, start.AddDays(3)),
                Balance(warehouse.Id, cell.Id, ignored.Id, 3),
                Value(PickingRouteReservation.Create(active.Id, warehouse.Id, cell.Id, acrossDays.Id, start, 3)),
                Value(PickingRouteReservation.Create(owner.Id, warehouse.Id, cell.Id, protectedSku.Id,
                    start.AddDays(1), 1)));
            await seed.SaveChangesAsync();
        }

        var calendar = new ProcessWarehouseCalendar(new WarehouseEventStore(_database), _clock);
        Assert.Equal(0, Value(await calendar.ExecuteAsync(default)));
        _clock.Advance(TimeSpan.FromDays(3));
        var runs = await Task.WhenAll(calendar.ExecuteAsync(default), calendar.ExecuteAsync(default));
        Assert.Equal(2, runs.Sum(x => Value(x)));
        var processor = EventProcessor(_database, _clock);
        Assert.True(Value(await processor.ExecuteAsync(default)));
        Assert.True(Value(await processor.ExecuteAsync(default)));
        Assert.False(Value(await processor.ExecuteAsync(default)));
        await using var verify = _database.CreateDbContext();
        Assert.False(await verify.PickingRouteReservations.AnyAsync(x => x.PickingAssemblyId == active.Id));
        _clock.Advance(TimeSpan.FromDays(-1));
        Assert.Equal(1, Value(await calendar.ExecuteAsync(default)));
        Assert.Equal(0, Value(await calendar.ExecuteAsync(default)));
        Assert.True(Value(await processor.ExecuteAsync(default)));
        Assert.False(Value(await processor.ExecuteAsync(default)));

        Assert.Equal(start.AddDays(2), (await verify.WarehouseEventCalendars.SingleAsync()).LastLocalDate);
        var facts = await verify.WarehouseEvents.Include(x => x.Processings)
            .Where(x => x.WarehouseId == warehouse.Id).ToArrayAsync();
        Assert.Equal(3, facts.Length);
        Assert.Equal(2, facts.Count(x => x.StockKeepingUnitId == acrossDays.Id));
        Assert.Single(facts, x => x.StockKeepingUnitId == protectedSku.Id);
        Assert.All(facts, x => Assert.NotNull(Assert.Single(x.Processings).ProcessedAtUtc));
        var restored = await verify.PickingRouteReservations.SingleAsync(x => x.PickingAssemblyId == active.Id);
        Assert.Equal(start.AddDays(2), restored.ExpirationDate);
        Assert.Equal(3m, restored.Quantity);
        Assert.False(await verify.ReplenishmentTasks.AnyAsync(x => x.WarehouseId == warehouse.Id));

        InventoryBalance DatedBalance(Guid skuId, DateOnly date) =>
            Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, cell.Id, skuId, 3, _clock.GetUtcNow(), date));
    }

    [Fact]
    public async Task Concurrent_consumers_commit_one_processing_and_one_receipt()
    {
        var entry = NewEvent(_clock.GetUtcNow(), "test.first");
        await SeedAsync(entry);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var handler = new TestHandler("test.first", async ct =>
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            await resume.Task.WaitAsync(ct);
            return OperationResult.Success();
        });
        var first = Processor(handler).ExecuteAsync(default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var second = Processor(handler).ExecuteAsync(default);
        resume.TrySetResult();
        foreach (var result in await Task.WhenAll(first, second))
            Assert.True(result.IsSuccess, result.Error?.Message);

        await using var verify = _database.CreateDbContext();
        Assert.Equal(1, calls);
        Assert.NotNull((await verify.WarehouseEventProcessings.SingleAsync()).ProcessedAtUtc);
        Assert.Equal(1, await verify.CommandReceipts.CountAsync(x => x.RequestId == entry.Id));
        var audit = await verify.WarehouseAuditEvents.SingleAsync(x => x.RequestId == entry.Id);
        using var values = JsonDocument.Parse(audit.AfterValuesJson!);
        Assert.Equal(entry.Id, values.RootElement.GetProperty("WarehouseEventId").GetGuid());
    }

    [Fact]
    public async Task Independent_failed_delivery_retries_with_backoff_and_cleanup_keeps_pending_work()
    {
        var entry = NewEvent(_clock.GetUtcNow(), "test.first", "test.second");
        await SeedAsync(entry);
        var firstCalls = 0;
        var secondCalls = 0;
        var first = new TestHandler("test.first", _ =>
        {
            firstCalls++;
            return Task.FromResult(OperationResult.Success());
        });
        var second = new TestHandler("test.second", _ =>
        {
            secondCalls++;
            return Task.FromResult(secondCalls <= 2
                ? OperationResult.Failure(OperationError.Failure("Проверка повтора"))
                : OperationResult.Success());
        });

        var processor = Processor(first, second);
        Assert.True(Value(await processor.ExecuteAsync(default)));
        Assert.False((await processor.ExecuteAsync(default)).IsSuccess);
        Assert.False(Value(await processor.ExecuteAsync(default)));
        var failed = await ReadProcessingAsync(entry.Id, second.Key);
        Assert.Equal(1L, failed.FailedAttempts);
        Assert.Equal(_clock.GetUtcNow().AddSeconds(5), failed.AvailableAtUtc);
        Assert.Equal("Проверка повтора", failed.LastError);

        _clock.Advance(TimeSpan.FromSeconds(5));
        Assert.False((await processor.ExecuteAsync(default)).IsSuccess);
        failed = await ReadProcessingAsync(entry.Id, second.Key);
        Assert.Equal(2L, failed.FailedAttempts);
        Assert.Equal(_clock.GetUtcNow().AddSeconds(10), failed.AvailableAtUtc);
        _clock.Advance(TimeSpan.FromSeconds(10));
        var store = new WarehouseEventStore(_database);
        var stale = Assert.IsType<WarehouseEventProcessing>(await store.FindNextAsync(_clock.GetUtcNow(), default));
        Assert.True(Value(await processor.ExecuteAsync(default)));
        Assert.False(Value(await processor.ExecuteAsync(default)));
        await store.DeferAsync(stale, _clock.GetUtcNow().AddMinutes(1), "Устаревший повтор", default);
        var completed = await ReadProcessingAsync(entry.Id, second.Key);
        Assert.NotNull(completed.ProcessedAtUtc);
        Assert.Equal(2L, completed.FailedAttempts);
        Assert.Equal(1, firstCalls);
        Assert.Equal(3, secondCalls);

        _clock.Advance(TimeSpan.FromDays(31));
        var pending = NewEvent(_clock.GetUtcNow().AddDays(-40), "test.first", "test.second");
        pending.Processings.Single(x => x.HandlerKey == first.Key).Complete(_clock.GetUtcNow().AddDays(-35));
        var fresh = NewEvent(_clock.GetUtcNow().AddDays(-1), "test.first");
        Assert.Single(fresh.Processings).Complete(_clock.GetUtcNow().AddDays(-1));
        var recentlyFinished = NewEvent(_clock.GetUtcNow().AddDays(-40), "test.first", "test.second");
        recentlyFinished.Processings.Single(x => x.HandlerKey == first.Key).Complete(_clock.GetUtcNow().AddDays(-35));
        recentlyFinished.Processings.Single(x => x.HandlerKey == second.Key).Complete(_clock.GetUtcNow().AddDays(-1));
        await SeedAsync(pending, fresh, recentlyFinished);

        Assert.Equal(1, await store.CleanupAsync(_clock.GetUtcNow().AddDays(-30), 500, default));
        await using var verify = _database.CreateDbContext();
        Assert.False(await verify.WarehouseEvents.AnyAsync(x => x.Id == entry.Id));
        Assert.False(await verify.WarehouseEventProcessings.AnyAsync(x => x.WarehouseEventId == entry.Id));
        Assert.True(await verify.WarehouseEvents.AnyAsync(x => x.Id == pending.Id));
        Assert.True(await verify.WarehouseEvents.AnyAsync(x => x.Id == fresh.Id));
        Assert.True(await verify.WarehouseEvents.AnyAsync(x => x.Id == recentlyFinished.Id));
        Assert.Equal(2, await verify.CommandReceipts.CountAsync(x => x.RequestId == entry.Id));
        Assert.Equal(2, await verify.WarehouseAuditEvents.CountAsync(x => x.RequestId == entry.Id));
    }

    private ProcessWarehouseEvent Processor(params IWarehouseEventHandler[] handlers) =>
        new(new CommandExecutor(new CommandExecutionStore(_database)), new WarehouseEventStore(_database),
            handlers, new WarehouseEventOptions(), _clock);

    private static WarehouseEvent NewEvent(DateTimeOffset now, params string[] handlers) =>
        new("test.queue", Guid.NewGuid(), null, "test.queue", "test-worker", Guid.NewGuid(), null, now, handlers);

    private async Task SeedAsync(params WarehouseEvent[] events)
    {
        await using var db = _database.CreateDbContext();
        db.WarehouseEvents.AddRange(events);
        await db.SaveChangesAsync();
    }

    private async Task<WarehouseEventProcessing> ReadProcessingAsync(Guid eventId, string handlerKey)
    {
        await using var db = _database.CreateDbContext();
        return await db.WarehouseEventProcessings.SingleAsync(x => x.WarehouseEventId == eventId && x.HandlerKey == handlerKey);
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
    }

    private sealed class FailPlanningAfterReserve(Guid assemblyId) : DbCommandInterceptor
    {
        public const string Message = "Проверка отката между диспетчерами";

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("[ReplenishmentTasks]", StringComparison.Ordinal)
                && eventData.Context!.ChangeTracker.Entries<PickingRouteReservation>()
                    .Any(x => x.State == EntityState.Added && x.Entity.PickingAssemblyId == assemblyId))
                throw new InvalidOperationException(Message);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class TestHandler(string key, Func<CancellationToken, Task<OperationResult>> execute) : IWarehouseEventHandler
    {
        public string Key { get; } = key;

        public Task<OperationResult> LockScopeAsync(ICommandExecutionContext session, WarehouseEvent entry, CancellationToken ct) =>
            Task.FromResult(OperationResult.Success());

        public Task<OperationResult> ExecuteAsync(ICommandExecutionContext session, WarehouseEvent entry,
            string actor, DateTimeOffset now, CancellationToken ct) => execute(ct);
    }
}
