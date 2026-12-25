using Microsoft.EntityFrameworkCore;
using Wms.Application.Authorization;
using Wms.Application.Inventory;
using Wms.Application.Inventory.Counts;
using Wms.Application.StorageLocations;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;
using static Wms.Tests.Replenishment.ReplenishmentTestScenario;

namespace Wms.Tests.Inventory;

[Collection(SqlDatabaseCollection.Name)]
public sealed class InventorySafetyTests(SqlDatabase database)
{
    [Fact]
    public async Task Posting_positive_count_reconciles_counted_stock_after_releasing_the_cell()
    {
        var setup = await CreateCountSetup(3m);
        var (owner, order) = ActiveAssembly(setup.WarehouseId, setup.ExpectedSkuId, 5m);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(owner, order);
            await seed.SaveChangesAsync();
        }

        var service = CountService(database);
        var countId = Value(await service.StartAsync(new(setup.WarehouseId, setup.LocationId), Command("counter")));
        var count = await LoadCount(countId);
        Value(await service.SetCountedQuantityAsync(new(countId, count.Items.Single().Id, 5m), Command("counter")));
        var request = Command("counter");
        Value(await service.PostAsync(countId, request));

        await using var verify = database.CreateDbContext();
        var fact = await verify.WarehouseEvents.SingleAsync(x => x.SourceRequestId == request.RequestId);
        var processor = EventProcessor(database);
        while (!await verify.WarehouseEventProcessings.AnyAsync(x => x.WarehouseEventId == fact.Id
                   && x.ProcessedAtUtc != null))
            Assert.True(Value(await processor.ExecuteAsync(default)));
        var reserve = await verify.PickingRouteReservations.SingleAsync(x => x.PickingAssemblyId == owner.Id);
        Assert.Equal(5m, reserve.Quantity);
    }

    [Fact]
    public async Task Inventory_count_reports_open_shortage_in_another_date_group()
    {
        var setup = await CreateCountSetup(10m);
        var assembly = PickingAssembly(setup.WarehouseId, "picker");
        var now = DateTimeOffset.UtcNow;
        var otherDate = DateOnly.FromDateTime(now.UtcDateTime).AddDays(30);
        var entry = Value(PickingEntry.Create(assembly.Id, setup.WarehouseId, setup.LocationId,
            setup.ExpectedSkuId, null, 2m, "picker", now));
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(assembly, entry,
                Value(PickingRouteReservation.Create(assembly.Id, setup.WarehouseId,
                    setup.LocationId, setup.ExpectedSkuId, null, 3m)),
                Value(PickingReservation.Create(entry.Id, assembly.Id, setup.WarehouseId,
                    setup.LocationId, setup.ExpectedSkuId, null, 2m, "picker", now)),
                Value(InventoryBalance.Create(Guid.NewGuid(), setup.WarehouseId,
                    setup.LocationId, setup.ExpectedSkuId, 4m, now, otherDate)),
                Value(StockShortage.Report(Guid.NewGuid(), setup.WarehouseId, setup.LocationId,
                    setup.ExpectedSkuId, otherDate, assembly.Id, 4m, 0m, null, "picker", now)));
            await seed.SaveChangesAsync();
        }

        var result = await CountService(database).StartAsync(
            new(setup.WarehouseId, setup.LocationId), Command("counter"));
        Error(result, OperationErrorType.Conflict);
        var message = result.Error!.Message;
        Assert.Contains("недостача ожидает решения руководителя", message);
        Assert.Contains($"«Expected SKU» ({otherDate:dd.MM.yyyy}) — 4", message);
        await using var verify = database.CreateDbContext();
        Assert.False(await verify.InventoryCounts.AnyAsync(x => x.StorageLocationId == setup.LocationId));
        Assert.False(await verify.StorageLocationLocks.AnyAsync(x => x.StorageLocationId == setup.LocationId));
    }

    [Fact]
    public async Task Inventory_count_preserves_confirmed_pick_for_its_later_issue()
    {
        var setup = await CreateCountSetup(10m);
        var picking = PickingAssembly(setup.WarehouseId, "picker");
        var routed = PickingAssembly(setup.WarehouseId, "next-picker");
        var now = DateTimeOffset.UtcNow;
        var entry = Value(PickingEntry.Create(picking.Id, setup.WarehouseId, setup.LocationId,
            setup.ExpectedSkuId, null, 4m, "picker", now));
        var route = Value(PickingRouteReservation.Create(routed.Id, setup.WarehouseId,
            setup.LocationId, setup.ExpectedSkuId, null, 2m));
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(picking, routed, entry, route,
                Value(PickingReservation.Create(entry.Id, picking.Id, setup.WarehouseId,
                    setup.LocationId, setup.ExpectedSkuId, null, 4m, "picker", now)));
            await seed.SaveChangesAsync();
        }

        var service = CountService(database);
        var countId = Value(await service.StartAsync(new(setup.WarehouseId, setup.LocationId), Command("counter")));
        var details = await new InventoryCountQueryService(database).GetAsync(countId);
        Assert.NotNull(details);
        var item = Assert.Single(details.Count.Items);
        Assert.Equal(10m, item.ExpectedQuantity);
        Assert.Equal(4m, item.ConfirmedPickQuantity);
        Assert.Equal(6m, item.ExpectedPhysicalQuantity);
        Assert.Equal(2m, details.GetRouteReservedQuantity(item));
        Value(await service.SetCountedQuantityAsync(new(countId, item.Id, 6m), Command("counter")));
        Value(await service.PostAsync(countId, Command("counter")));

        var postedAt = DateTimeOffset.UtcNow;
        var issue = Value(InventoryMovement.Create(Guid.NewGuid(), setup.WarehouseId, setup.LocationId, null,
            setup.ExpectedSkuId, 4m, postedAt, RecorderType.PickingAssembly, picking.Id, 1, "picker"));
        var posting = new PostInventoryMovement.Handler(new InventoryPostingStore());
        var executor = new Wms.Application.CommandExecution.CommandExecutor(new CommandExecutionStore(database));
        const string commandType = "test.inventory-count.picking-issue";
        var requestId = Guid.NewGuid();
        var hash = Wms.Application.CommandExecution.CommandExecutor.ComputeHash(issue.Id.ToString("N"));
        Value(await executor.ExecuteAsync(commandType, requestId, hash, "picker", async (session, ct) =>
            {
                var result = await posting.HandleAsync(new(issue, InventoryPostingKind.PickingIssue, postedAt, entry.Id),
                    session, ct);
                if (!result.IsSuccess)
                    return result.Error!;
                var audit = Value(WarehouseAuditEvent.Create(commandType, postedAt, "picker", null, null,
                    null, setup.ExpectedSkuId, null, null, null, [issue.Id], commandUserId: "picker",
                    commandType: commandType, requestId: requestId));
                return new Wms.Application.CommandExecution.CommandExecutionResult(result.Value, [audit]);
            }, default));

        await using var verify = database.CreateDbContext();
        Assert.False(await verify.InventoryMovements.AnyAsync(x => x.RecorderId == countId));
        Assert.Equal(6m, (await verify.InventoryBalances.SingleAsync(x => x.Id == setup.ExpectedBalanceId)).Quantity);
        Assert.NotNull((await verify.PickingReservations.SingleAsync(x => x.PickingEntryId == entry.Id)).CompletedAtUtc);
        Assert.Equal(2m, (await verify.PickingRouteReservations.SingleAsync(x => x.Id == route.Id)).Quantity);
    }

    [Fact]
    public async Task Inventory_count_rejects_route_deficit_without_posting_other_date_groups()
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30);
        var otherDate = date.AddDays(1);
        var setup = await CreateCountSetup(10m, expirationDate: date);
        var assembly = PickingAssembly(setup.WarehouseId, "picker");
        var route = Value(PickingRouteReservation.Create(assembly.Id, setup.WarehouseId,
            setup.LocationId, setup.ExpectedSkuId, date, 8m));
        var otherBalance = Value(InventoryBalance.Create(Guid.NewGuid(), setup.WarehouseId,
            setup.LocationId, setup.ExpectedSkuId, 4m, DateTimeOffset.UtcNow, otherDate));
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(assembly, route, otherBalance);
            await seed.SaveChangesAsync();
        }

        var service = CountService(database);
        var countId = Value(await service.StartAsync(new(setup.WarehouseId, setup.LocationId), Command("counter")));
        var count = await LoadCount(countId);
        var reservedItem = Assert.Single(count.Items, x => x.ExpirationDate == date);
        var otherItem = Assert.Single(count.Items, x => x.ExpirationDate == otherDate);
        Value(await service.SetCountedQuantityAsync(new(countId, reservedItem.Id, 6m, true), Command("counter")));
        Value(await service.SetCountedQuantityAsync(new(countId, otherItem.Id, 8m, true), Command("counter")));

        var rejected = await service.PostAsync(countId, Command("counter"));
        Error(rejected, OperationErrorType.Conflict);
        Assert.Contains("маршрутных резервов не хватает 2", rejected.Error!.Message);
        Assert.Contains($"«Expected SKU» ({date:dd.MM.yyyy})", rejected.Error.Message);
        await using (var verify = database.CreateDbContext())
        {
            Assert.False(await verify.InventoryMovements.AnyAsync(x => x.RecorderId == countId));
            Assert.Equal(10m, (await verify.InventoryBalances.SingleAsync(x => x.Id == setup.ExpectedBalanceId)).Quantity);
            Assert.Equal(4m, (await verify.InventoryBalances.SingleAsync(x => x.Id == otherBalance.Id)).Quantity);
            Assert.Equal(8m, (await verify.PickingRouteReservations.SingleAsync(x => x.Id == route.Id)).Quantity);
        }
        Assert.Equal(InventoryCountStatus.Draft, (await LoadCount(countId)).Status);

        Value(await service.SetCountedQuantityAsync(new(countId, reservedItem.Id, 9m, true), Command("counter")));
        Value(await service.PostAsync(countId, Command("counter")));
        await using var posted = database.CreateDbContext();
        Assert.Equal(9m, (await posted.InventoryBalances.SingleAsync(x => x.Id == setup.ExpectedBalanceId)).Quantity);
        Assert.Equal(8m, (await posted.PickingRouteReservations.SingleAsync(x => x.Id == route.Id)).Quantity);
    }

    [Fact]
    public async Task Inventory_count_posts_signed_dated_groups_once_and_releases_reserve_cell()
    {
        var date = new DateOnly(2025, 1, 31);
        var newDate = date.AddMonths(1);
        var setup = await CreateCountSetup(-2m, zoneType: ZoneType.Reserve, expirationDate: date);
        await using (var seed = database.CreateDbContext())
        {
            var sku = await seed.StockKeepingUnits.SingleAsync(x => x.Id == setup.ExpectedSkuId);
            sku.SetExpirationTracking(true);
            seed.Add(Balance(setup.WarehouseId, setup.LocationId, sku.Id, 5m));
            await seed.SaveChangesAsync();
        }
        var service = CountService(database);
        var countId = Value(await service.StartAsync(new(setup.WarehouseId, setup.LocationId), Command("count-correction")));
        var count = await LoadCount(countId);
        var negative = Assert.Single(count.Items, x => x.ExpirationDate == date);
        Assert.True(negative.IsExpected);
        Assert.Equal(-2m, negative.ExpectedQuantity);
        var undated = Assert.Single(count.Items, x => x.ExpirationDate is null);
        Error(await service.SetCountedQuantityAsync(new(countId, undated.Id, 2m), Command("count-correction")),
            OperationErrorType.Invalid);
        Value(await service.SetCountedQuantityAsync(new(countId, undated.Id, 2m, true), Command("count-correction")));
        Value(await service.SetCountedQuantityAsync(new(countId, negative.Id, 0m), Command("count-correction")));
        Value(await service.SetSkuCountedQuantityAsync(
            new(countId, setup.ExpectedSkuId, 3m, newDate, true), Command("count-correction")));
        var postContext = Command("count-correction");

        Value(await service.PostAsync(countId, postContext));
        Value(await service.PostAsync(countId, postContext));

        await using var verify = database.CreateDbContext();
        var balances = await verify.InventoryBalances.Where(x => x.StorageLocationId == setup.LocationId).ToListAsync();
        Assert.Equal(2m, Assert.Single(balances, x => x.ExpirationDate is null).Quantity);
        Assert.Equal(0m, Assert.Single(balances, x => x.ExpirationDate == date).Quantity);
        Assert.Equal(3m, Assert.Single(balances, x => x.ExpirationDate == newDate).Quantity);
        Assert.Equal(3, await verify.InventoryMovements.CountAsync(x => x.RecorderId == countId && x.PostedAtUtc != null));
        Assert.Equal(3, await verify.InventoryTurnovers.CountAsync(x => x.InventoryMovement!.RecorderId == countId));
        Assert.False(await verify.StorageLocationLocks.AnyAsync(x => x.StorageLocationId == setup.LocationId));
        var fact = await verify.WarehouseEvents.SingleAsync(x => x.SourceRequestId == postContext.RequestId);
        Assert.Equal(setup.ExpectedSkuId, fact.StockKeepingUnitId);
    }

    [Fact]
    public async Task Restricted_count_accepts_sku_replacement_but_rejects_mixed_final_stock()
    {
        var setup = await CreateCountSetup(10m, allowsMultipleSkus: false);
        var service = CountService(database);
        var countId = Value(await service.StartAsync(
            new(setup.WarehouseId, setup.LocationId), Command("count-replace")));
        var count = await LoadCount(countId);
        Value(await service.SetCountedQuantityAsync(
            new(countId, count.Items.Single().Id, 0m), Command("count-replace")));
        Value(await service.SetSkuCountedQuantityAsync(
            new(countId, setup.UnexpectedSkuId, 10m), Command("count-replace")));
        Value(await service.PostAsync(countId, Command("count-replace")));

        var secondId = Value(await service.StartAsync(
            new(setup.WarehouseId, setup.LocationId), Command("count-mixed")));
        var second = await LoadCount(secondId);
        Value(await service.SetCountedQuantityAsync(
            new(secondId, second.Items.Single().Id, 10m), Command("count-mixed")));
        Value(await service.SetSkuCountedQuantityAsync(
            new(secondId, setup.ExpectedSkuId, 1m), Command("count-mixed")));
        Error(await service.PostAsync(secondId, Command("count-mixed")),
            OperationErrorType.Conflict);

        await using var verify = database.CreateDbContext();
        var balances = await verify.InventoryBalances
            .Where(x => x.StorageLocationId == setup.LocationId)
            .ToDictionaryAsync(x => x.StockKeepingUnitId);
        Assert.Equal(0m, balances[setup.ExpectedSkuId].Quantity);
        Assert.Equal(10m, balances[setup.UnexpectedSkuId].Quantity);
        Assert.Equal(InventoryCountStatus.Draft,
            (await verify.InventoryCounts.SingleAsync(x => x.Id == secondId)).Status);
        Assert.False(await verify.InventoryMovements.AnyAsync(x => x.RecorderId == secondId));
        var mixing = new SetStorageLocationSkuMixing(
            new Wms.Application.CommandExecution.CommandExecutor(new CommandExecutionStore(database)),
            new InventoryPostingStore(), new WarehousePermission(new CountPermission()), TimeProvider.System);
        Error(await mixing.ExecuteAsync(setup.LocationId, true, Command("count-mixed")), OperationErrorType.Conflict);
        var allowMixing = Command("count-manager");
        Value(await mixing.ExecuteAsync(setup.LocationId, true, allowMixing));
        Value(await mixing.ExecuteAsync(setup.LocationId, true, allowMixing));
        Value(await service.PostAsync(secondId, Command("count-mixed")));
        Error(await mixing.ExecuteAsync(setup.LocationId, false, Command("count-manager")),
            OperationErrorType.Conflict);
        Assert.Equal(1m, await verify.InventoryBalances.Where(x => x.StorageLocationId == setup.LocationId
            && x.StockKeepingUnitId == setup.ExpectedSkuId).Select(x => x.Quantity).SingleAsync());
    }

    [Fact]
    public async Task Inventory_count_rejects_stock_drift_without_partial_posting_and_can_retry()
    {
        var setup = await CreateCountSetup(10m);
        var service = CountService(database);
        var countId = Value(await service.StartAsync(new(setup.WarehouseId, setup.LocationId), Command("count-drift")));
        var item = (await LoadCount(countId)).Items.Single();
        Value(await service.SetCountedQuantityAsync(new(countId, item.Id, 8m), Command("count-drift")));

        await AdjustBalance(setup.ExpectedBalanceId, 1m);
        var postContext = Command("count-drift");
        Error(await service.PostAsync(countId, postContext), OperationErrorType.Conflict);

        await using (var verifyFailure = database.CreateDbContext())
        {
            Assert.Equal(InventoryCountStatus.Draft, (await verifyFailure.InventoryCounts.SingleAsync(x => x.Id == countId)).Status);
            Assert.False(await verifyFailure.InventoryMovements.AnyAsync(x => x.RecorderId == countId));
            Assert.True(await verifyFailure.StorageLocationLocks.AnyAsync(x => x.StorageLocationId == setup.LocationId));
            Assert.False(await verifyFailure.CommandReceipts.AnyAsync(x => x.RequestId == postContext.RequestId));
        }

        await AdjustBalance(setup.ExpectedBalanceId, -1m);
        Value(await service.PostAsync(countId, postContext));

        await using var verify = database.CreateDbContext();
        Assert.Equal(8m, (await verify.InventoryBalances.SingleAsync(x => x.Id == setup.ExpectedBalanceId)).Quantity);
        Assert.Equal(1, await verify.InventoryMovements.CountAsync(x => x.RecorderId == countId));
        Assert.Equal(1, await verify.InventoryTurnovers.CountAsync(x => x.InventoryMovement!.RecorderId == countId));
    }

    [Fact]
    public async Task Concurrent_count_starts_share_one_draft_and_hold()
    {
        var setup = await CreateCountSetup(10m);
        var service = CountService(database);
        var command = new StartInventoryCountCommand(setup.WarehouseId, setup.LocationId);
        var starts = await Task.WhenAll(service.StartAsync(command, Command("counter-one")),
            service.StartAsync(command, Command("counter-two")));
        var countId = Value(starts[0]);
        Assert.Equal(countId, Value(starts[1]));

        await using var verify = database.CreateDbContext();
        Assert.Equal(1, await verify.InventoryCounts.CountAsync(x =>
            x.StorageLocationId == setup.LocationId && x.Status == InventoryCountStatus.Draft));
        Assert.Equal(countId, (await verify.StorageLocationLocks.SingleAsync(x =>
            x.StorageLocationId == setup.LocationId)).OwnerId);
    }

    [Fact]
    public async Task Inventory_count_manager_deletes_draft_once_and_preserves_a_new_hold()
    {
        var setup = await CreateCountSetup(10m);
        var service = CountService(database);
        var start = new StartInventoryCountCommand(setup.WarehouseId, setup.LocationId);
        var countId = Value(await service.StartAsync(start, Command("counter")));
        var denied = Command("counter");
        Error(await service.DeleteDraftAsManagerAsync(countId, denied), OperationErrorType.Conflict);

        await using (var verifyDenied = database.CreateDbContext())
        {
            Assert.True(await verifyDenied.InventoryCounts.AnyAsync(x => x.Id == countId));
            Assert.Equal(countId, (await verifyDenied.StorageLocationLocks.SingleAsync(x =>
                x.StorageLocationId == setup.LocationId)).OwnerId);
        }

        var manager = Command("count-manager");
        Assert.Equal(countId, Value(await service.DeleteDraftAsManagerAsync(countId, manager)));

        await using (var verifyDeleted = database.CreateDbContext())
        {
            Assert.False(await verifyDeleted.InventoryCounts.AnyAsync(x => x.Id == countId));
            Assert.False(await verifyDeleted.InventoryCountItems.AnyAsync(x => x.InventoryCountId == countId));
            Assert.False(await verifyDeleted.StorageLocationLocks.AnyAsync(x => x.StorageLocationId == setup.LocationId));
            Assert.Equal(10m, (await verifyDeleted.InventoryBalances.SingleAsync(x => x.Id == setup.ExpectedBalanceId)).Quantity);
            Assert.False(await verifyDeleted.InventoryMovements.AnyAsync(x => x.RecorderId == countId));
            var fact = await verifyDeleted.WarehouseEvents.SingleAsync(x => x.SourceRequestId == manager.RequestId);
            Assert.Equal(setup.ExpectedSkuId, fact.StockKeepingUnitId);
        }

        var newId = Value(await service.StartAsync(start, Command("counter")));
        Assert.Equal(countId, Value(await service.DeleteDraftAsManagerAsync(countId, manager)));
        await using var verify = database.CreateDbContext();
        Assert.Equal(newId, (await verify.StorageLocationLocks.SingleAsync(x =>
            x.StorageLocationId == setup.LocationId)).OwnerId);
        Assert.True(await verify.InventoryCounts.AnyAsync(x => x.Id == newId));
        var audit = Assert.Single(await verify.WarehouseAuditEvents.Where(x =>
            x.StorageLocationId == setup.LocationId && x.EventType == "inventory-count.manager-delete-draft").ToListAsync());
        Assert.Equal("count-manager", audit.ActorUserId);
        Assert.Equal(manager.RequestId, audit.RequestId);
    }

    [Fact]
    public async Task Inventory_count_manager_delete_and_post_cannot_both_succeed()
    {
        var setup = await CreateCountSetup(10m);
        var service = CountService(database);
        var countId = Value(await service.StartAsync(new(setup.WarehouseId, setup.LocationId), Command("counter")));
        var item = (await LoadCount(countId)).Items.Single();
        Value(await service.SetCountedQuantityAsync(new(countId, item.Id, 8m), Command("counter")));

        var outcomes = await Task.WhenAll(service.PostAsync(countId, Command("counter")),
            service.DeleteDraftAsManagerAsync(countId, Command("count-manager")));
        Assert.NotEqual(outcomes[0].IsSuccess, outcomes[1].IsSuccess);
        Error(outcomes.Single(x => !x.IsSuccess), OperationErrorType.Conflict);

        await using var verify = database.CreateDbContext();
        Assert.False(await verify.StorageLocationLocks.AnyAsync(x => x.StorageLocationId == setup.LocationId));
        var count = await verify.InventoryCounts.SingleOrDefaultAsync(x => x.Id == countId);
        var balance = await verify.InventoryBalances.SingleAsync(x => x.Id == setup.ExpectedBalanceId);
        var movements = await verify.InventoryMovements.Where(x => x.RecorderId == countId).ToListAsync();
        if (outcomes[0].IsSuccess)
        {
            Assert.NotNull(count);
            Assert.Equal(InventoryCountStatus.Posted, count.Status);
            Assert.Equal(8m, balance.Quantity);
            Assert.Equal(2m, Assert.Single(movements).Quantity);
        }
        else
        {
            Assert.Null(count);
            Assert.Equal(10m, balance.Quantity);
            Assert.Empty(movements);
        }
    }

    private async Task<CountSetup> CreateCountSetup(decimal quantity, bool allowsMultipleSkus = false,
        ZoneType zoneType = ZoneType.Storage, DateOnly? expirationDate = null)
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Count safety" };
        var expectedSku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Expected SKU" };
        var unexpectedSku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Unexpected SKU" };
        var zone = Zone(warehouse.Id, "CS", zoneType);
        var location = Location(warehouse.Id, zone, 1, allowsMultipleSkus);
        var balance = Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, location.Id,
            expectedSku.Id, quantity, DateTimeOffset.UtcNow, expirationDate, allowNegative: true));
        await using var seed = database.CreateDbContext();
        seed.AddRange(warehouse, expectedSku, unexpectedSku, zone, location, balance);
        await seed.SaveChangesAsync();
        return new(warehouse.Id, location.Id, expectedSku.Id, unexpectedSku.Id, balance.Id);
    }

    private async Task<InventoryCount> LoadCount(Guid id)
    {
        await using var db = database.CreateDbContext();
        return await db.InventoryCounts.Include(x => x.Items).SingleAsync(x => x.Id == id);
    }

    private async Task AdjustBalance(Guid balanceId, decimal delta)
    {
        await using var db = database.CreateDbContext();
        Success((await db.InventoryBalances.SingleAsync(x => x.Id == balanceId)).Adjust(delta, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
    }

    private static InventoryCountCommandService CountService(IDbContextFactory<ApplicationDbContext> factory) =>
        new(new Wms.Application.CommandExecution.CommandExecutor(new CommandExecutionStore(factory)),
            new InventoryCountStore(), new PostInventoryMovement.Handler(new InventoryPostingStore()),
            new WarehousePermission(new CountPermission()), TimeProvider.System);

    private sealed class CountPermission : IWarehousePermissionStore
    {
        public Task<bool> HasManagerRoleAsync(string userId, CancellationToken ct) =>
            Task.FromResult(userId == "count-manager");

        public Task<bool> HasOperatorRoleAsync(string userId, CancellationToken ct) =>
            Task.FromResult(userId != "count-manager");
    }

    private sealed record CountSetup(Guid WarehouseId, Guid LocationId, Guid ExpectedSkuId, Guid UnexpectedSkuId, Guid ExpectedBalanceId);
}
