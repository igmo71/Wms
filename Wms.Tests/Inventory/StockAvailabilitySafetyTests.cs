using Microsoft.EntityFrameworkCore;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Infrastructure.Data;
using Wms.Domain.Enums;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;
using static Wms.Tests.Replenishment.ReplenishmentTestScenario;

namespace Wms.Tests.Inventory;

[Collection(SqlDatabaseCollection.Name)]
public sealed class StockAvailabilitySafetyTests(SqlDatabase database)
{
    private const string UserId = "stock-worker";
    private const string ReserveCommand = "test.stock.reserve";

    [Fact]
    public async Task Locked_stock_rebuilds_groups_from_current_rows_and_loads_missing_skus()
    {
        var (warehouse, cell, sku) = await SeedAsync();
        var second = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Second SKU" };
        var owner = PickingAssembly(warehouse, UserId);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(owner, second, Balance(warehouse, cell, second.Id, 7));
            await seed.SaveChangesAsync();
        }

        var sessions = new CommandExecutionStore(database);
        var stock = new StockAvailabilityStore(database);
        var assemblies = new PickingAssemblyStore(database);
        var supply = Supply(database);
        var now = DateTimeOffset.UtcNow;
        await using (var session = await sessions.OpenSessionAsync(default))
        {
            Success(await supply.LockSkusAsync(session, warehouse, [sku, second.Id], default));
            Assert.Equal(10m, Assert.Single(await stock.ReadSkuAsync(session, warehouse, sku, default)).AvailableQuantity);
            var route = Value(PickingRouteReservation.Create(owner.Id, warehouse, cell, sku, null, 2));
            var reservation = Reservation(warehouse, cell, sku, owner.Id, Guid.NewGuid(), 3);
            var shortage = Value(StockShortage.Report(Guid.NewGuid(), warehouse, cell, sku, null,
                owner.Id, 10, 9, null, UserId, now));
            session.Stage(route);
            session.Stage(reservation);
            session.Stage(shortage);
            var batch = await stock.ReadSkusAsync(session, warehouse, [sku, second.Id], default);
            Assert.Equal(7m, batch.Single(x => x.Group.StockKeepingUnitId == second.Id).AvailableQuantity);
            Assert.Equal(4m, batch.Single(x => x.Group.StockKeepingUnitId == sku).AvailableQuantity);
            assemblies.RemoveRouteReservation(session, route);
            Success(reservation.Complete(now.AddMinutes(1)));
            Success(shortage.Resolve(UserId, now.AddMinutes(1), "Проверено"));
            var date = new DateOnly(2031, 1, 2);
            var added = Value(InventoryBalance.Create(Guid.NewGuid(), warehouse, cell, sku, 4, now, date));
            session.Stage(added);
            var changed = await stock.ReadSkuAsync(session, warehouse, sku, default);
            Assert.Equal(10m, changed.Single(x => x.Group.ExpirationDate is null).AvailableQuantity);
            Assert.Equal(4m, changed.Single(x => x.Group.ExpirationDate == date).AvailableQuantity);
            Value(added.Adjust(-4, now.AddMinutes(2)));
            Assert.Equal(0m, (await stock.ReadSkuAsync(session, warehouse, sku, default))
                .Single(x => x.Group.ExpirationDate == date).AccountingQuantity);
            Value(added.Adjust(2, now.AddMinutes(3)));
            session.Stage(Value(StorageLocationLock.CreateForPicking(cell, owner.Id, now, UserId)));
            var held = await stock.ReadSkuAsync(session, warehouse, sku, default);
            Assert.All(held, x => Assert.Equal(0m, x.AvailableQuantity));
            Assert.Equal(2m, held.Single(x => x.Group.ExpirationDate == date).AvailableForNewPick(owner.Id));
        }
        await using var next = await sessions.OpenSessionAsync(default);
        Success(await supply.LockSkusAsync(next, warehouse, [sku], default));
        Assert.Equal(10m, Assert.Single(await stock.ReadSkuAsync(next, warehouse, sku, default)).AvailableQuantity);
    }

    [Fact]
    public async Task Dates_shortages_and_own_reservations_are_accounted_separately()
    {
        var (warehouseId, locationId, skuId) = await SeedAsync();
        var assembly = PickingAssembly(warehouseId, UserId);
        var assemblyId = assembly.Id;
        var date = new DateOnly(2027, 1, 1);
        var otherSku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Batch stock" };
        var reservationOnlyDate = date.AddMonths(1);
        await using (var db = database.CreateDbContext())
        {
            db.Add(assembly);
            db.Add(otherSku);
            db.Add(Value(InventoryBalance.Create(Guid.NewGuid(), warehouseId, locationId,
                skuId, 5, DateTimeOffset.UtcNow, date)));
            db.Add(Reservation(warehouseId, locationId, skuId, assemblyId, Guid.NewGuid(), 7));
            db.Add(Value(StockShortage.Report(Guid.NewGuid(), warehouseId, locationId, skuId,
                date, assemblyId, 5, 3, null,
                UserId, DateTimeOffset.UtcNow)));
            db.Add(Value(InventoryBalance.Create(Guid.NewGuid(), warehouseId, locationId,
                otherSku.Id, 20, DateTimeOffset.UtcNow)));
            db.Add(Value(InventoryBalance.Create(Guid.NewGuid(), warehouseId, locationId,
                otherSku.Id, 9, DateTimeOffset.UtcNow, date)));
            db.Add(Reservation(warehouseId, locationId, otherSku.Id, assemblyId, Guid.NewGuid(), 4));
            db.Add(Value(PickingReservation.Create(Guid.NewGuid(), assemblyId, warehouseId,
                locationId, otherSku.Id, reservationOnlyDate, 1, UserId, DateTimeOffset.UtcNow)));
            db.Add(Value(StockShortage.Report(Guid.NewGuid(), warehouseId, locationId, otherSku.Id,
                date, assemblyId, 9, 6, null,
                UserId, DateTimeOffset.UtcNow)));
            await db.SaveChangesAsync();
        }

        var store = new StockAvailabilityStore(database);
        var batch = await store.ReadSkusAsync(warehouseId, [skuId, otherSku.Id, skuId,
            Guid.NewGuid()], default);
        Assert.Equal(5, batch.Count);
        var groups = batch.Where(x => x.Group.StockKeepingUnitId == skuId).ToArray();
        var undated = Assert.Single(groups.Where(x => x.Group.ExpirationDate is null));
        Assert.Equal(10m, undated.AccountingQuantity);
        Assert.Equal(3m, undated.AvailableQuantity);
        Assert.Equal(7m, undated.AvailableForReservedIssue(assemblyId));
        Assert.Equal(3m, Assert.Single(groups.Where(x => x.Group.ExpirationDate == date)).AvailableQuantity);
        var otherGroups = batch.Where(x => x.Group.StockKeepingUnitId == otherSku.Id).ToArray();
        var otherUndated = Assert.Single(otherGroups.Where(x => x.Group.ExpirationDate is null));
        Assert.Equal(20m, otherUndated.AccountingQuantity);
        Assert.Equal(4m, otherUndated.ReservedQuantity);
        Assert.Equal(16m, otherUndated.AvailableQuantity);
        Assert.Equal(6m, Assert.Single(otherGroups.Where(x => x.Group.ExpirationDate == date)).AvailableQuantity);
        var reservationOnly = Assert.Single(otherGroups.Where(x =>
            x.Group.ExpirationDate == reservationOnlyDate));
        Assert.Equal(0m, reservationOnly.AccountingQuantity);
        Assert.Equal(1m, reservationOnly.ReservedQuantity);
        Assert.Equal(0m, reservationOnly.AvailableQuantity);

        await using (var db = database.CreateDbContext())
        {
            db.Add(Value(StorageLocationLock.CreateForPicking(
                locationId, assemblyId, DateTimeOffset.UtcNow, UserId)));
            await db.SaveChangesAsync();
        }

        batch = await store.ReadSkusAsync(warehouseId, [skuId, otherSku.Id], default);
        Assert.All(batch, x => Assert.Equal(0m, x.AvailableQuantity));
        groups = batch.Where(x => x.Group.StockKeepingUnitId == skuId).ToArray();
        undated = Assert.Single(groups.Where(x => x.Group.ExpirationDate is null));
        Assert.Equal(3m, undated.AvailableForNewPick(assemblyId));
        Assert.Equal(7m, undated.AvailableForReservedIssue(assemblyId));
        Assert.Equal(0m, undated.AvailableForReservedIssue(Guid.NewGuid()));
        Assert.Equal(16m, Assert.Single(batch.Where(x => x.Group.StockKeepingUnitId == otherSku.Id
            && x.Group.ExpirationDate is null)).AvailableForNewPick(assemblyId));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Two_contending_requests_cannot_reserve_the_same_stock(
        bool duplicateRequest, bool postingRequest)
    {
        var (warehouseId, locationId, skuId) = await SeedAsync();
        var store = new StockAvailabilityStore(database);
        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var requestId = Guid.NewGuid();
        var assembly = PickingAssembly(warehouseId, UserId);
        var assemblyId = assembly.Id;
        var entryId = Guid.NewGuid();
        var competingAssembly = PickingAssembly(warehouseId, UserId);
        var competingAssemblyId = competingAssembly.Id;
        await using (var db = database.CreateDbContext())
        {
            db.AddRange(assembly, competingAssembly);
            await db.SaveChangesAsync();
        }
        var firstHasLock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = ExecuteReservation(requestId, entryId, assemblyId, firstAttempt: true);
        await firstHasLock.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var second = ExecuteReservation(duplicateRequest ? requestId : Guid.NewGuid(),
            duplicateRequest ? entryId : Guid.NewGuid(),
            duplicateRequest ? assemblyId : competingAssemblyId, firstAttempt: false);
        try
        {
            await secondEntered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally
        {
            releaseFirst.TrySetResult();
        }

        Assert.Equal(entryId, Value(await first));
        var secondResult = await second;
        if (duplicateRequest)
            Assert.Equal(entryId, Value(secondResult));
        else
            Error(secondResult, OperationErrorType.Conflict);

        await using var verify = database.CreateDbContext();
        Assert.Single(await verify.PickingReservations.Where(x => x.WarehouseId == warehouseId).ToArrayAsync());
        Assert.Equal(1, await verify.CommandReceipts.CountAsync(x => x.ResultResourceId == entryId));
        Assert.Equal(10m, (await verify.InventoryBalances.SingleAsync(x => x.WarehouseId == warehouseId)).Quantity);
        Assert.False(await verify.InventoryMovements.AnyAsync(x => x.WarehouseId == warehouseId));

        Task<OperationResult<Guid>> ExecuteReservation(
            Guid commandId, Guid pickId, Guid ownerId, bool firstAttempt) =>
            executor.ExecuteAsync(ReserveCommand, commandId,
                CommandExecutor.ComputeHash($"{pickId:N}:{ownerId:N}:10"), UserId,
                async (context, ct) =>
                {
                    if (!firstAttempt)
                        secondEntered.TrySetResult();
                    if (!firstAttempt && postingRequest)
                    {
                        var now = DateTimeOffset.UtcNow;
                        var movement = Value(InventoryMovement.Create(Guid.NewGuid(), warehouseId,
                            locationId, null, skuId, 10, now, RecorderType.StockCorrection,
                            ownerId, 1, UserId));
                        var posted = await new PostInventoryMovement.Handler(new InventoryPostingStore())
                            .HandleAsync(new(movement, InventoryPostingKind.StockCorrection, now.AddSeconds(1)), context, ct);
                        if (!posted.IsSuccess)
                            return posted.Error!;
                        return Effect(movement.Id, skuId, ReserveCommand, commandId);
                    }
                    var reserved = await store.ReserveAsync(context,
                        Reservation(warehouseId, locationId, skuId, ownerId, pickId, 10), ct);
                    if (!reserved.IsSuccess)
                        return reserved.Error!;
                    if (firstAttempt)
                    {
                        firstHasLock.TrySetResult();
                        await releaseFirst.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
                    }
                    return Effect(pickId, skuId, ReserveCommand, commandId);
                }, default);
    }

    [Fact]
    public async Task Manual_unlock_publishes_all_cell_skus_without_a_movement()
    {
        var (warehouseId, locationId, skuId) = await SeedAsync();
        var second = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Second SKU on held shelf" };
        var (owner, order) = ActiveAssembly(warehouseId, skuId, 4);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(second, owner, order, Balance(warehouseId, locationId, second.Id, 3));
            await seed.SaveChangesAsync();
        }

        var service = new StorageLocationLockCommandService(database);
        Success(await service.LockManuallyAsync(locationId, "Проверка ячейки", UserId));
        Success(await service.UnlockManualAsync(locationId, UserId));

        await using var verify = database.CreateDbContext();
        var facts = await verify.WarehouseEvents.Where(x => x.ResourceId == locationId
            && x.EventType == "storage-location.manual-unlock").ToArrayAsync();
        Assert.Equal(2, facts.Length);
        var work = Assert.Single(facts, x => x.StockKeepingUnitId == skuId);
        Assert.Contains(facts, x => x.StockKeepingUnitId == second.Id);
        Assert.False(await verify.InventoryMovements.AnyAsync(x => x.WarehouseId == warehouseId));
        var processor = EventProcessor(database);
        while (!await verify.WarehouseEventProcessings.AnyAsync(x => x.WarehouseEventId == work.Id
                   && x.ProcessedAtUtc != null))
            Assert.True(Value(await processor.ExecuteAsync(default)));
        var reserve = await verify.PickingRouteReservations.SingleAsync(x => x.PickingAssemblyId == owner.Id);
        Assert.Equal(4m, reserve.Quantity);
    }

    [Fact]
    public async Task Whole_location_hold_rejects_reservations_of_another_sku()
    {
        var (warehouseId, locationId, skuId) = await SeedAsync();
        var otherSku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Other reserved SKU" };
        var assembly = PickingAssembly(warehouseId, UserId);
        var assemblyId = assembly.Id;
        await using (var db = database.CreateDbContext())
        {
            db.Add(assembly);
            db.Add(otherSku);
            db.Add(Value(InventoryBalance.Create(Guid.NewGuid(), warehouseId, locationId,
                otherSku.Id, 3, DateTimeOffset.UtcNow)));
            db.Add(Reservation(warehouseId, locationId, otherSku.Id, assemblyId, Guid.NewGuid(), 3));
            await db.SaveChangesAsync();
        }

        var store = new StockAvailabilityStore(database);
        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var requestId = Guid.NewGuid();
        var held = await executor.ExecuteAsync("test.stock.hold", requestId,
            CommandExecutor.ComputeHash(locationId.ToString()), UserId, async (context, ct) =>
            {
                var hold = Value(StorageLocationLock.CreateForReplenishment(
                    locationId, Guid.NewGuid(), DateTimeOffset.UtcNow, UserId));
                var result = await store.HoldAsync(context, warehouseId, hold, ct);
                if (!result.IsSuccess)
                    return result.Error!;
                return Effect(locationId, skuId, "test.stock.hold", requestId);
            }, default);

        Error(held, OperationErrorType.Conflict);
        await using var verify = database.CreateDbContext();
        Assert.False(await verify.StorageLocationLocks.AnyAsync(x => x.StorageLocationId == locationId));
        Assert.Equal(0, (await verify.StorageLocations.SingleAsync(x => x.Id == locationId)).OperationalRevision);
    }

    [Fact]
    public async Task Rejected_command_rolls_back_reservation_and_releases_location_lock()
    {
        var (warehouseId, locationId, skuId) = await SeedAsync();
        var store = new StockAvailabilityStore(database);
        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var requestId = Guid.NewGuid();
        var result = await executor.ExecuteAsync(ReserveCommand, requestId,
            CommandExecutor.ComputeHash(requestId.ToString()), UserId, async (context, ct) =>
            {
                Success(await store.ReserveAsync(context,
                    Reservation(warehouseId, locationId, skuId, Guid.NewGuid(), Guid.NewGuid(), 7), ct));
                var staged = await store.ReadSkusAsync(context, warehouseId,
                    [skuId, Guid.NewGuid()], ct);
                Assert.Equal(3m, Assert.Single(staged).AvailableQuantity);
                var second = await store.ReserveAsync(context,
                    Reservation(warehouseId, locationId, skuId, Guid.NewGuid(), Guid.NewGuid(), 4), ct);
                Assert.False(second.IsSuccess);
                return second.Error!;
            }, default);
        Error(result, OperationErrorType.Conflict);

        await using (var verify = database.CreateDbContext())
        {
            Assert.False(await verify.PickingReservations.AnyAsync(x => x.WarehouseId == warehouseId));
            Assert.Equal(0, (await verify.StorageLocations.SingleAsync(x => x.Id == locationId)).OperationalRevision);
        }
        var availability = Assert.Single(await store.ReadSkuAsync(warehouseId, skuId, default));
        Assert.Equal(10m, availability.AvailableQuantity);
    }

    private async Task<(Guid WarehouseId, Guid LocationId, Guid SkuId)> SeedAsync()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Stock availability" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Reserved stock" };
        var zone = Zone(warehouse.Id, "AV", ZoneType.Storage);
        var location = Location(warehouse.Id, zone, 1, allowsMultipleSkus: true);
        await using var db = database.CreateDbContext();
        db.AddRange(warehouse, sku, zone, location, Balance(warehouse.Id, location.Id, sku.Id, 10));
        await db.SaveChangesAsync();
        return (warehouse.Id, location.Id, sku.Id);
    }

    private static PickingReservation Reservation(
        Guid warehouseId, Guid locationId, Guid skuId, Guid assemblyId, Guid entryId, decimal quantity) =>
        Value(PickingReservation.Create(entryId, assemblyId, warehouseId, locationId, skuId,
            null, quantity, UserId, DateTimeOffset.UtcNow));

    private static CommandExecutionResult Effect(Guid resourceId, Guid skuId, string commandType, Guid requestId) =>
        new(resourceId, [Value(WarehouseAuditEvent.Create(commandType, DateTimeOffset.UtcNow,
            UserId, null, null, null, skuId, null, null, null,
            commandUserId: UserId, commandType: commandType, requestId: requestId))]);
}
