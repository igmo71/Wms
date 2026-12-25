using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.Receiving;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Integration.OneS;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;

namespace Wms.Tests.Receiving;

[Collection(SqlDatabaseCollection.Name)]
public sealed class CloseReceivingLpnTests(SqlDatabase database)
{
    [Fact]
    public async Task Closing_posts_once_and_replay_keeps_one_audited_receipt()
    {
        var state = await SeedAsync(5m, 3m);
        var command = new CloseReceivingLpnCommand(
            Guid.NewGuid(), state.OrderId, state.LpnId, "operator-test", 2);
        var close = Handler();
        var first = Value(await close.ExecuteAsync(command));
        Assert.Equal(state.LpnId, first.LpnId);
        Assert.Equal(5m, first.UsedPlan);
        Assert.True(first.SourceCheckSucceeded);
        Assert.Equal(first, Value(await close.ExecuteAsync(command)));

        await using var verify = database.CreateDbContext();
        var lpn = await verify.LicensePlateNumbers.SingleAsync(x => x.Id == state.LpnId);
        Assert.Equal(LicensePlateNumberStatus.Closed, lpn.Status);
        Assert.Equal("operator-test", lpn.ClosedBy);
        var movement = await verify.InventoryMovements.SingleAsync(x =>
            x.LicensePlateNumberId == state.LpnId);
        Assert.Equal(3m, movement.Quantity);
        Assert.Equal(state.LocationId, movement.DestinationStorageLocationId);
        Assert.Equal(3m, (await verify.InventoryBalances.SingleAsync(x =>
            x.StorageLocationId == state.LocationId && x.StockKeepingUnitId == state.SkuId)).Quantity);
        Assert.Equal(3m, (await verify.ReceivingOrderItems.SingleAsync(x =>
            x.ReceivingOrderId == state.OrderId && x.StockKeepingUnitId == state.SkuId)).FactQuantity);
        Assert.Single(await verify.InventoryTurnovers.Where(x =>
            x.InventoryMovementId == movement.Id).ToListAsync());
        var audit = await verify.WarehouseAuditEvents.SingleAsync(x =>
            x.CommandType == "receiving.lpn.close" && x.RequestId == command.RequestId);
        using var values = JsonDocument.Parse(audit.AfterValuesJson!);
        Assert.Equal(5m, values.RootElement.GetProperty("UsedPlan").GetDecimal());
        Assert.True(values.RootElement.GetProperty("SourceCheckSucceeded").GetBoolean());
        Assert.Equal(JsonSerializer.Serialize(new[] { movement.Id }), audit.MovementIdsJson);
        Assert.Single(JsonSerializer.Deserialize<Guid[]>(audit.SourceVersionIdsJson)!);
        Assert.Equal(1, await verify.CommandReceipts.CountAsync(x =>
            x.CommandType == "receiving.lpn.close" && x.RequestId == command.RequestId));
    }

    [Fact]
    public async Task Stale_mobile_commands_cannot_change_or_post_another_sessions_edit()
    {
        var state = await SeedAsync(10m, 3m);
        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var store = new ReceivingWorkStore(database);
        var roles = new WarehousePermission(new ReceivingPermission());
        var edit = new EditReceivingLpn(executor, store, roles, TimeProvider.System);
        var cancel = new CancelReceivingLpn(executor, store, roles, TimeProvider.System);
        var saved = new EditReceivingLpnRequest(Guid.NewGuid(), state.OrderId, state.LpnId,
            state.SkuId, 4m, null, "operator-test", 2);
        Error(await edit.ExecuteAsync(saved with { ExpectedRevision = 0 }), OperationErrorType.Invalid);
        Value(await edit.ExecuteAsync(saved));
        Value(await edit.ExecuteAsync(saved));
        Error(await edit.ExecuteAsync(saved with { ExpectedRevision = 3 }), OperationErrorType.Conflict);
        Error(await edit.ExecuteAsync(saved with { RequestId = Guid.NewGuid(), Quantity = 5m }),
            OperationErrorType.Conflict);
        Error(await cancel.ExecuteAsync(new(Guid.NewGuid(), state.OrderId, state.LpnId, "operator-test", 2)),
            OperationErrorType.Conflict);
        Error(await Handler().ExecuteAsync(new(Guid.NewGuid(), state.OrderId, state.LpnId, "operator-test", 0)),
            OperationErrorType.Invalid);
        Error(await Handler().ExecuteAsync(new(Guid.NewGuid(), state.OrderId, state.LpnId, "operator-test", 2)),
            OperationErrorType.Conflict);
        await using var verify = database.CreateDbContext();
        var lpn = await verify.LicensePlateNumbers.Include(x => x.Items).SingleAsync(x => x.Id == state.LpnId);
        Assert.Equal(LicensePlateNumberStatus.Open, lpn.Status);
        Assert.Equal(4m, Assert.Single(lpn.Items).Quantity);
        Assert.False(await verify.InventoryMovements.AnyAsync(x => x.LicensePlateNumberId == state.LpnId));
    }

    [Fact]
    public async Task Stale_web_lpn_revision_rejects_close_without_posting()
    {
        var state = await SeedAsync(5m, 3m);
        long revision;
        await using (var read = database.CreateDbContext())
            revision = (await read.LicensePlateNumbers.SingleAsync(x => x.Id == state.LpnId))
                .OperationalRevision;
        var command = new CloseReceivingLpnCommand(Guid.NewGuid(), state.OrderId,
            state.LpnId, "manager-test", ExpectedLpnRevision: revision + 1);

        Error(await Handler().ExecuteFromWebAsync(command), OperationErrorType.Conflict);

        await using var verify = database.CreateDbContext();
        Assert.Equal(LicensePlateNumberStatus.Open,
            (await verify.LicensePlateNumbers.SingleAsync(x => x.Id == state.LpnId)).Status);
        Assert.False(await verify.InventoryMovements.AnyAsync(x =>
            x.LicensePlateNumberId == state.LpnId));
        Assert.False(await verify.CommandReceipts.AnyAsync(x =>
            x.CommandType == "receiving.lpn.close" && x.RequestId == command.RequestId));
    }

    [Fact]
    public async Task Manager_only_cannot_post_mobile_close_but_can_close_prepared_lpn_in_web()
    {
        var state = await SeedAsync(5m, 3m);
        var close = Handler();
        var mobileRequestId = Guid.NewGuid();
        Error(await close.ExecuteAsync(new CloseReceivingLpnCommand(
            mobileRequestId, state.OrderId, state.LpnId, "manager-only-test", 2)),
            OperationErrorType.Conflict);

        long revision;
        await using (var read = database.CreateDbContext())
        {
            Assert.False(await read.InventoryMovements.AnyAsync(x =>
                x.LicensePlateNumberId == state.LpnId));
            Assert.False(await read.CommandReceipts.AnyAsync(x =>
                x.RequestId == mobileRequestId));
            revision = (await read.LicensePlateNumbers.SingleAsync(x =>
                x.Id == state.LpnId)).OperationalRevision;
        }

        Error(await close.ExecuteFromWebAsync(new CloseReceivingLpnCommand(
            Guid.NewGuid(), state.OrderId, state.LpnId, "operator-test",
            ExpectedLpnRevision: revision)),
            OperationErrorType.Conflict);
        var webResult = Value(await close.ExecuteFromWebAsync(new CloseReceivingLpnCommand(
            Guid.NewGuid(), state.OrderId, state.LpnId, "manager-only-test",
            ExpectedLpnRevision: revision)));
        Assert.Equal(state.LpnId, webResult.LpnId);
        await using var verify = database.CreateDbContext();
        Assert.Single(await verify.InventoryMovements.Where(x =>
            x.LicensePlateNumberId == state.LpnId).ToListAsync());
    }

    [Fact]
    public async Task Failed_refresh_uses_last_plan_and_requires_manager_for_excess()
    {
        var state = await SeedAsync(2m, 3m);
        state.Reader.Fail = true;
        Assert.False((await Synchronize(state.Reader).ExecuteAsync(state.SourceKey)).IsSuccess);
        var close = Handler();
        var operatorCommand = new CloseReceivingLpnCommand(
            Guid.NewGuid(), state.OrderId, state.LpnId, "operator-test", 2);
        Error(await close.ExecuteAsync(operatorCommand), OperationErrorType.Conflict);
        var managerCommand = new CloseReceivingLpnCommand(
            Guid.NewGuid(), state.OrderId, state.LpnId, "manager-test", 2);
        var result = Value(await close.ExecuteFromWebAsync(managerCommand));
        Assert.Equal(state.LpnId, result.LpnId);
        Assert.Equal(2m, result.UsedPlan);
        Assert.False(result.SourceCheckSucceeded);
        Assert.True(result.ManagerException);

        await using var verify = database.CreateDbContext();
        Assert.Equal(1, await verify.InventoryMovements.CountAsync(x =>
            x.LicensePlateNumberId == state.LpnId));
        Assert.False(await verify.CommandReceipts.AnyAsync(x =>
            x.RequestId == operatorCommand.RequestId));
        var audit = await verify.WarehouseAuditEvents.SingleAsync(x =>
            x.RequestId == managerCommand.RequestId && x.CommandType == "receiving.lpn.close");
        using var values = JsonDocument.Parse(audit.AfterValuesJson!);
        Assert.Equal(2m, values.RootElement.GetProperty("UsedPlan").GetDecimal());
        Assert.False(values.RootElement.GetProperty("SourceCheckSucceeded").GetBoolean());
        Assert.True(values.RootElement.GetProperty("ManagerException").GetBoolean());
    }

    [Fact]
    public async Task Source_warehouse_change_keeps_zero_plan_when_manager_closes_lpn()
    {
        var state = await SeedAsync(5m, 3m);
        state.Reader.WarehouseId = Guid.NewGuid();
        Assert.True((await Synchronize(state.Reader).ExecuteAsync(state.SourceKey)).IsSuccess);
        var command = new CloseReceivingLpnCommand(
            Guid.NewGuid(), state.OrderId, state.LpnId, "manager-test", 2);

        var result = Value(await Handler().ExecuteFromWebAsync(command));

        Assert.True(result.SourceCheckSucceeded);
        Assert.Equal(0m, result.UsedPlan);
        Assert.True(result.ManagerException);
        await using var verify = database.CreateDbContext();
        var item = await verify.ReceivingOrderItems.SingleAsync(x =>
            x.ReceivingOrderId == state.OrderId && x.StockKeepingUnitId == state.SkuId);
        Assert.Equal(0m, item.CurrentPlanQuantity);
        Assert.Equal(3m, item.FactQuantity);
    }

    [Fact]
    public async Task Last_source_detached_allows_manager_close_against_zero_plan()
    {
        var state = await SeedAsync(5m, 3m);
        var parser = new ReceivingSourceParser();
        var permission = new WarehousePermission(new ReceivingPermission());
        var sourceChangeStore = new ReceivingOrderSourceChangeStore(database);
        var synchronize = new SynchronizeReceivingSource(state.Reader, parser,
            new ReceivingSourceStore(database, parser), TimeProvider.System);
        var preview = new PreviewReceivingOrderSourceChange(sourceChangeStore,
            parser, synchronize, new ReceivingReferenceNameStore(database), permission);
        var changeSources = new ChangeReceivingOrderSources(
            new CommandExecutor(new CommandExecutionStore(database)),
            sourceChangeStore,
            new ReceivingWorkQueryStore(database), parser,
            synchronize,
            permission, TimeProvider.System);
        var stateToken = Value(await preview.ExecuteAsync(
            new PreviewReceivingOrderSourceChangeRequest(state.OrderId, state.SourceKey,
                ReceivingSourceChangeKind.Detach, "manager-test"))).StateToken;
        Value(await changeSources.ExecuteAsync(new ChangeReceivingOrderSourcesRequest(
            Guid.NewGuid(), state.OrderId, state.SourceKey, "manager-test",
            ReceivingSourceChangeKind.Detach, ReceivingSourceChangeChannel.Web,
            stateToken)));

        var close = Handler();
        var operatorCommand = new CloseReceivingLpnCommand(
            Guid.NewGuid(), state.OrderId, state.LpnId, "operator-test", 2);
        Error(await close.ExecuteAsync(operatorCommand), OperationErrorType.Conflict);
        var managerCommand = new CloseReceivingLpnCommand(
            Guid.NewGuid(), state.OrderId, state.LpnId, "manager-test", 2);
        var result = Value(await close.ExecuteFromWebAsync(managerCommand));

        Assert.Equal(0m, result.UsedPlan);
        Assert.Equal(3m, result.TotalFact);
        Assert.True(result.ManagerException);
        await using var verify = database.CreateDbContext();
        Assert.False(await verify.CommandReceipts.AnyAsync(x =>
            x.RequestId == operatorCommand.RequestId));
        Assert.Single(await verify.InventoryMovements.Where(x =>
            x.LicensePlateNumberId == state.LpnId).ToListAsync());
    }

    [Fact]
    public async Task Tracked_sku_requires_date_and_expired_date_never_posts_receipt()
    {
        var state = await SeedAsync(5m, 3m);
        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var clock = new FixedTimeProvider(now);
        await using (var update = database.CreateDbContext())
        {
            var sku = await update.StockKeepingUnits.SingleAsync(x => x.Id == state.SkuId);
            sku.SetExpirationTracking(true);
            await update.SaveChangesAsync();
        }

        var close = Handler(clock: clock);
        var missingDate = new CloseReceivingLpnCommand(
            Guid.NewGuid(), state.OrderId, state.LpnId, "operator-test", 2);
        var missing = await close.ExecuteAsync(missingDate);
        Error(missing, OperationErrorType.Conflict);
        Assert.Contains("укажите дату", missing.Error!.Message, StringComparison.OrdinalIgnoreCase);

        var edit = new EditReceivingLpn(
            new CommandExecutor(new CommandExecutionStore(database)),
            new ReceivingWorkStore(database),
            new WarehousePermission(new ReceivingPermission()), clock);
        var missingEdit = new EditReceivingLpnRequest(
            Guid.NewGuid(), state.OrderId, state.LpnId,
            state.SkuId, 3m, null, "operator-test", 2);
        Error(await edit.ExecuteAsync(missingEdit), OperationErrorType.Invalid);
        var expiredEdit = new EditReceivingLpnRequest(
            Guid.NewGuid(), state.OrderId, state.LpnId,
            state.SkuId, 3m, today.AddDays(-1), "operator-test", 2);
        Error(await edit.ExecuteAsync(expiredEdit), OperationErrorType.Invalid);
        Value(await edit.ExecuteAsync(new EditReceivingLpnRequest(
            Guid.NewGuid(), state.OrderId, state.LpnId,
            state.SkuId, 3m, today, "operator-test", 2)));

        var expiredClose = new CloseReceivingLpnCommand(
            Guid.NewGuid(), state.OrderId, state.LpnId, "operator-test", 3);
        Error(await Handler(clock: new FixedTimeProvider(now.AddDays(1)))
            .ExecuteAsync(expiredClose), OperationErrorType.Conflict);
        await using (var beforeClose = database.CreateDbContext())
            Assert.False(await beforeClose.InventoryMovements.AnyAsync(x =>
                x.LicensePlateNumberId == state.LpnId));
        var validClose = new CloseReceivingLpnCommand(
            Guid.NewGuid(), state.OrderId, state.LpnId, "operator-test", 3);
        Value(await close.ExecuteAsync(validClose));

        await using var verify = database.CreateDbContext();
        Assert.Equal(today, (await verify.InventoryMovements.SingleAsync(x =>
            x.LicensePlateNumberId == state.LpnId)).ExpirationDate);
        Assert.False(await verify.CommandReceipts.AnyAsync(x =>
            x.RequestId == missingDate.RequestId || x.RequestId == missingEdit.RequestId
            || x.RequestId == expiredEdit.RequestId || x.RequestId == expiredClose.RequestId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Source_version_change_before_commit_rejects_every_close_effect(bool changesPlan)
    {
        var state = await SeedAsync(5m, 3m);
        var barrier = new ReceiptBarrier();
        var close = Handler(database.WithInterceptor(barrier));
        var command = new CloseReceivingLpnCommand(
            Guid.NewGuid(), state.OrderId, state.LpnId, "operator-test", 2);
        var pending = close.ExecuteAsync(command);
        await WaitForGateAsync(barrier.Entered.Task, pending);
        try
        {
            if (changesPlan) state.Reader.Quantity = 2m;
            else state.Reader.Number = "New number";
            var sync = new SynchronizeReceivingSource(state.Reader,
                new ReceivingSourceParser(),
                new ReceivingSourceStore(database, new ReceivingSourceParser()), TimeProvider.System);
            Assert.True((await sync.ExecuteAsync(state.SourceKey)).IsSuccess);
        }
        finally
        {
            barrier.Release.TrySetResult();
        }
        Error(await pending, OperationErrorType.Conflict);

        await using var verify = database.CreateDbContext();
        var unchanged = await verify.ReceivingOrderItems.SingleAsync(x => x.ReceivingOrderId == state.OrderId);
        Assert.Null(unchanged.FactQuantity);
        Assert.Equal(changesPlan ? 2m : 5m, unchanged.CurrentPlanQuantity);
        Assert.Equal(LicensePlateNumberStatus.Open,
            (await verify.LicensePlateNumbers.SingleAsync(x => x.Id == state.LpnId)).Status);
        Assert.False(await verify.InventoryMovements.AnyAsync(x =>
            x.LicensePlateNumberId == state.LpnId));
        Assert.False(await verify.InventoryBalances.AnyAsync(x =>
            x.StorageLocationId == state.LocationId && x.StockKeepingUnitId == state.SkuId));
        Assert.False(await verify.InventoryTurnovers.AnyAsync(x =>
            x.WarehouseId == state.WarehouseId && x.StockKeepingUnitId == state.SkuId));
        Assert.False(await verify.WarehouseAuditEvents.AnyAsync(x =>
            x.CommandType == "receiving.lpn.close" && x.RequestId == command.RequestId));
        Assert.False(await verify.CommandReceipts.AnyAsync(x => x.RequestId == command.RequestId));
    }

    [Fact]
    public async Task Unknown_plan_is_not_zero_and_requires_a_manager()
    {
        var state = await SeedAsync(5m, 1m);
        state.Reader.UnknownPlan = true;
        Value(await Synchronize(state.Reader).ExecuteAsync(state.SourceKey));
        var request = new CloseReceivingLpnCommand(Guid.NewGuid(), state.OrderId, state.LpnId, "operator-test", 2);
        Error(await Handler().ExecuteAsync(request), OperationErrorType.Conflict);
        var closed = Value(await Handler().ExecuteFromWebAsync(request with
        {
            RequestId = Guid.NewGuid(), UserId = "manager-test"
        }));
        Assert.True(closed.ManagerException);
        Assert.Null(closed.UsedPlan);
        Assert.Equal(1m, closed.TotalFact);
        await using var verify = database.CreateDbContext();
        Assert.False(await verify.CommandReceipts.AnyAsync(x => x.RequestId == request.RequestId));
        Assert.Single(await verify.InventoryMovements.Where(x => x.LicensePlateNumberId == state.LpnId).ToListAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Concurrent_closes_cannot_spend_the_same_remaining_plan_twice(bool sameLpn)
    {
        var state = await SeedAsync(5m, 3m);
        var secondId = state.LpnId;
        if (!sameLpn)
        {
            var batch = Value(LicensePlateNumberBatch.Issue(1, "operator-test", DateTimeOffset.UtcNow));
            await using var seed = database.CreateDbContext();
            seed.Add(batch);
            await seed.SaveChangesAsync();
            var executor = new CommandExecutor(new CommandExecutionStore(database));
            var store = new ReceivingWorkStore(database);
            var rights = new WarehousePermission(new ReceivingPermission());
            secondId = Value(await new OpenReceivingLpn(executor, store, rights, TimeProvider.System)
                .ExecuteAsync(new OpenReceivingLpnRequest(Guid.NewGuid(), state.OrderId,
                    batch.Labels.Single().Code, "operator-test")));
            Value(await new EditReceivingLpn(executor, store, rights, TimeProvider.System)
                .ExecuteAsync(new EditReceivingLpnRequest(Guid.NewGuid(), state.OrderId,
                    secondId, state.SkuId, 3m, null, "operator-test", 1)));
        }

        var first = new CloseReceivingLpnCommand(Guid.NewGuid(), state.OrderId, state.LpnId, "operator-test", 2);
        var second = first with { RequestId = Guid.NewGuid(), LpnId = secondId };
        var firstGate = new ReceiptBarrier();
        var secondGate = new BeforeLocationLock();
        var posting = Handler(database.WithInterceptor(firstGate)).ExecuteAsync(first);
        await WaitForGateAsync(firstGate.Entered.Task, posting);
        Task<OperationResult<CloseReceivingLpnResult>> competing;
        try
        {
            competing = Handler(database.WithInterceptor(secondGate)).ExecuteAsync(second);
            await WaitForGateAsync(secondGate.Entered.Task, competing);
        }
        finally { firstGate.Release.TrySetResult(); }
        Assert.Equal(3m, Value(await posting).TotalFact);
        Error(await competing, OperationErrorType.Conflict);
        // A retry now sees either a stale LPN revision or insufficient remaining plan.
        Error(await Handler().ExecuteAsync(second), OperationErrorType.Conflict);

        await using var db = database.CreateDbContext();
        var movement = await db.InventoryMovements.SingleAsync(x =>
            x.LicensePlateNumberId == state.LpnId || x.LicensePlateNumberId == secondId);
        Assert.Equal(3m, movement.Quantity);
        Assert.Equal(3m, (await db.InventoryBalances.SingleAsync(x => x.StorageLocationId == state.LocationId)).Quantity);
        Assert.Single(await db.InventoryTurnovers.Where(x => x.WarehouseId == state.WarehouseId).ToListAsync());
        Assert.Equal(3m, (await db.ReceivingOrderItems.SingleAsync(x => x.ReceivingOrderId == state.OrderId)).FactQuantity);
        Assert.Equal(1, await db.WarehouseAuditEvents.CountAsync(x => x.RequestId == first.RequestId));
        Assert.False(await db.WarehouseAuditEvents.AnyAsync(x => x.RequestId == second.RequestId));
        Assert.False(await db.CommandReceipts.AnyAsync(x => x.RequestId == second.RequestId));
        Assert.True(await db.CommandReceipts.AnyAsync(x => x.RequestId == first.RequestId));
        Assert.Equal(LicensePlateNumberStatus.Closed,
            (await db.LicensePlateNumbers.SingleAsync(x => x.Id == state.LpnId)).Status);
        if (!sameLpn)
            Assert.Equal(LicensePlateNumberStatus.Open, (await db.LicensePlateNumbers.SingleAsync(x => x.Id == secondId)).Status);
    }

    private static async Task WaitForGateAsync(Task entered, Task<OperationResult<CloseReceivingLpnResult>> closing)
    {
        if (await Task.WhenAny(entered, closing).WaitAsync(TimeSpan.FromSeconds(20)) == entered)
            return;

        // Propagate an early exception rather than hiding it behind a barrier timeout.
        var result = await closing;
        Assert.Fail($"Закрытие завершилось до точки синхронизации. {result.Error?.Message}");
    }

    private sealed class BeforeLocationLock : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDLOCK", StringComparison.OrdinalIgnoreCase))
                Entered.TrySetResult();
            return ValueTask.FromResult(result);
        }
    }

    private SynchronizeReceivingSource Synchronize(MutableReader reader) =>
        new(reader, new ReceivingSourceParser(),
            new ReceivingSourceStore(database, new ReceivingSourceParser()), TimeProvider.System);

    private CloseReceivingLpn Handler(
        IDbContextFactory<ApplicationDbContext>? factory = null,
        TimeProvider? clock = null)
    {
        factory ??= database;
        return new CloseReceivingLpn(
            new CommandExecutor(new CommandExecutionStore(factory)),
            new ReceivingWorkStore(factory),
            new PostInventoryMovement.Handler(new InventoryPostingStore()),
            new WarehousePermission(new ReceivingPermission()), clock ?? TimeProvider.System);
    }

    private async Task<CloseState> SeedAsync(decimal plan, decimal quantity)
    {
        var now = DateTimeOffset.UtcNow;
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Close receiving" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Close SKU" };
        var zone = Zone(warehouse.Id, "RC", ZoneType.Receiving);
        var location = Location(warehouse.Id, zone, 1);
        var batch = Value(LicensePlateNumberBatch.Issue(1, "operator-test", now));
        var sourceKey = Guid.NewGuid();
        var reader = new MutableReader(sourceKey, warehouse.Id, sku.Id, plan);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, location, batch);
            await seed.SaveChangesAsync();
        }
        var parser = new ReceivingSourceParser();
        var sync = new SynchronizeReceivingSource(reader, parser,
            new ReceivingSourceStore(database, parser), TimeProvider.System);
        Assert.True((await sync.ExecuteAsync(sourceKey)).IsSuccess);
        var orderId = Value(await new CreateReceivingOrder(
            new ReceivingOrderStore(database), parser, TimeProvider.System)
            .ExecuteAsync(new CreateReceivingOrderRequest(Guid.NewGuid(), [sourceKey], "manager")));
        var lpnId = batch.Labels.Single().Id;
        var joinedAt = DateTimeOffset.UtcNow;
        await using (var prepare = database.CreateDbContext())
        {
            var order = await prepare.ReceivingOrders
                .Include(x => x.Cycles).Include(x => x.Participants)
                .Include(x => x.Items).Include(x => x.LicensePlateNumbers)
                .ThenInclude(x => x.Items).SingleAsync(x => x.Id == orderId);
            var lpn = await prepare.LicensePlateNumbers.Include(x => x.Items)
                .SingleAsync(x => x.Id == lpnId);
            Value(order.JoinCurrentCycle(location.Id, "operator-test", joinedAt));
            prepare.ReceivingOrderParticipants.Add(Assert.Single(order.Participants));
            Assert.True(Value(order.OpenReceivingLpn(lpn, "operator-test", joinedAt)));
            Success(order.EditReceivingLpn(
                lpn, sku.Id, null, quantity, "operator-test", joinedAt));
            prepare.LicensePlateNumberItems.Add(Assert.Single(lpn.Items));
            await prepare.SaveChangesAsync();
        }
        return new CloseState(warehouse.Id, orderId, location.Id, sku.Id,
            lpnId, sourceKey, reader);
    }

    private sealed record CloseState(Guid WarehouseId, Guid OrderId, Guid LocationId,
        Guid SkuId, Guid LpnId, Guid SourceKey, MutableReader Reader);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class MutableReader(Guid key, Guid warehouseId, Guid skuId, decimal quantity)
        : IReceivingSourceReader
    {
        public bool Fail { get; set; }
        public bool UnknownPlan { get; set; }
        public string Number { get; set; } = "Close";
        private string QuantityJson => UnknownPlan ? "\"unsupported\"" : Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture);
        public decimal Quantity { get; set; } = quantity;
        public Guid WarehouseId { get; set; } = warehouseId;

        public Task<OperationResult<ReceivingSourceRead>> ReadAsync(
            Guid refKey, CancellationToken ct) =>
            Task.FromResult<OperationResult<ReceivingSourceRead>>(
                Fail ? OperationError.Failure("1С недоступна.")
                    : new ReceivingSourceRead(refKey, $$"""
                        {"value":[{"Ref_Key":"{{key}}","Склад_Key":"{{WarehouseId}}",
                        "Отправитель":"11111111-1111-1111-1111-111111111111",
                        "Posted":true,"DeletionMark":false,"Number":"{{Number}}",
                        "Товары":[{"LineNumber":"1","Номенклатура_Key":"{{skuId}}",
                        "Количество":{{QuantityJson}}}]}]}
                        """));
    }

    private sealed class ReceivingPermission : IWarehousePermissionStore
    {
        public Task<bool> HasManagerRoleAsync(string userId, CancellationToken ct) =>
            Task.FromResult(userId is "manager-test" or "manager-only-test");

        public Task<bool> HasOperatorRoleAsync(string userId, CancellationToken ct) =>
            Task.FromResult(userId is "operator-test" or "manager-test");
    }

    private sealed class ReceiptBarrier : SaveChangesInterceptor
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<CommandReceipt>()
                .Any(x => x.State == EntityState.Added))
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            }
            return result;
        }
    }
}
