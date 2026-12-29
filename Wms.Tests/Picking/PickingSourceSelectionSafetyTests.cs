using Microsoft.EntityFrameworkCore;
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
public sealed class PickingSourceSelectionSafetyTests(SqlDatabase database)
{
    [Fact]
    public async Task Rescan_checks_current_stock_preserves_reserves_on_error_and_replaces_the_previous_choice()
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "Rescan");
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Picked" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var original = Location(warehouse.Id, zone, 1);
        var empty = Location(warehouse.Id, zone, 2);
        var alternate = Location(warehouse.Id, zone, 3);
        var (owner, order) = ActiveAssembly(warehouse.Id, sku.Id, 4);
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(10));
        var now = DateTimeOffset.UtcNow;
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, original, empty, alternate, owner, order,
                Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, original.Id, sku.Id, 4, now, date)),
                Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, alternate.Id, sku.Id, 4, now, date)),
                Value(PickingRouteReservation.Create(owner.Id, warehouse.Id, original.Id, sku.Id, date, 4)));
            await seed.SaveChangesAsync();
        }

        var command = SelectionCommand(database);
        var request = new SelectPickingSourceRequest(Guid.NewGuid(), owner.Id, owner.OperationalRevision,
            original.Code, sku.Id, null, null, Worker, DateGroupSelected: false);
        var first = Value(await command.ExecuteAsync(request));
        Assert.Equal(date, first.Source.ExpirationDate);
        Assert.Equal(4m, first.SelectedQuantity);
        Error(await command.ExecuteAsync(request with { RequestId = Guid.NewGuid(), LocationCode = empty.Code }),
            OperationErrorType.Conflict);
        Error(await command.ExecuteAsync(request with { RequestId = Guid.NewGuid(), DateGroupSelected = true }),
            OperationErrorType.Conflict);
        Error(await command.ExecuteAsync(request with { RequestId = Guid.NewGuid(), DesiredQuantity = 5 }),
            OperationErrorType.Conflict);
        await using (var verify = database.CreateDbContext())
        {
            var reservation = await verify.PickingRouteReservations.SingleAsync(x => x.PickingAssemblyId == owner.Id);
            Assert.Equal((original.Id, 4m), (reservation.StorageLocationId, reservation.Quantity));
            Assert.Equal(1, await verify.PickingSourceSelections.CountAsync(x => x.PickingAssemblyId == owner.Id));
            Assert.False(await verify.PickingEntries.AnyAsync(x => x.PickingAssemblyId == owner.Id));
            Assert.False(await verify.PickingReservations.AnyAsync(x => x.PickingAssemblyId == owner.Id));
        }

        var other = Value(await command.ExecuteAsync(request with
            { RequestId = Guid.NewGuid(), LocationCode = alternate.Code }));
        Assert.Equal(alternate.Id, other.Source.StorageLocationId);
        Assert.Equal(first.Revision, other.Revision);
        Assert.True(other.RouteRevision > first.RouteRevision);
        Assert.Equal(PickingSourceSelectionState.Superseded, Value(await command.ExecuteAsync(request)).State);
        var assemblies = new PickingAssemblyStore(database);
        var stock = new StockAvailabilityStore(database);
        var confirm = new ConfirmPick(new CommandExecutor(new CommandExecutionStore(database)), assemblies, stock,
            stock, Permission(), new AdjustPickingRouteStock(assemblies, stock, new BuildPickingRoute()), TimeProvider.System);
        var pick = new ConfirmPickRequest(Guid.NewGuid(), owner.Id, first.Revision, original.Code,
            sku.Id, date, 4, Worker, SelectionId: first.SelectionId);
        Error(await confirm.ExecuteAsync(pick), OperationErrorType.Conflict);

        // Only the route changed. The original source is still eligible at this expiration date.
        var again = Value(await command.ExecuteAsync(request with { RequestId = Guid.NewGuid() }));
        Assert.NotEqual(first.SelectionId, again.SelectionId);
        Error(await confirm.ExecuteAsync(pick with { RequestId = Guid.NewGuid(), SelectionId = other.SelectionId,
            ScannedLocationCode = alternate.Code }), OperationErrorType.Conflict);
        pick = pick with { RequestId = Guid.NewGuid(), SelectionId = again.SelectionId };
        Error(await confirm.ExecuteAsync(pick with { RequestId = Guid.NewGuid(), ExpirationDate = null }),
            OperationErrorType.Conflict);
        Error(await confirm.ExecuteAsync(pick with { RequestId = Guid.NewGuid(), Quantity = 5 }),
            OperationErrorType.Conflict);
        var entry = Value(await confirm.ExecuteAsync(pick));
        Assert.Equal(entry, Value(await confirm.ExecuteAsync(pick)));
        await using var final = database.CreateDbContext();
        Assert.Equal(entry, (await final.PickingEntries.SingleAsync(x => x.PickingAssemblyId == owner.Id)).Id);
    }

    [Theory]
    [InlineData(10, 5)]
    [InlineData(7, 5)]
    public async Task Selection_covers_a_gap_before_replacing_own_reserve(int oldReserve, int count)
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "Selection reserve");
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Selected SKU" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var original = Location(warehouse.Id, zone, 1);
        var selected = Location(warehouse.Id, zone, 2);
        var (owner, order) = ActiveAssembly(warehouse.Id, sku.Id, 10);
        var other = PickingAssembly(warehouse.Id, "other-picker");
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, original, selected, owner, order, other,
                Balance(warehouse.Id, original.Id, sku.Id, oldReserve),
                Balance(warehouse.Id, selected.Id, sku.Id, count + 2),
                Value(PickingRouteReservation.Create(owner.Id, warehouse.Id, original.Id, sku.Id, null, oldReserve)),
                Value(PickingRouteReservation.Create(other.Id, warehouse.Id, selected.Id, sku.Id, null, 2)));
            await seed.SaveChangesAsync();
        }

        var reads = new PickingReads();
        var command = SelectionCommand(database.WithInterceptor(reads));
        var request = new SelectPickingSourceRequest(Guid.NewGuid(), owner.Id, owner.OperationalRevision,
            selected.Code, sku.Id, null, count, Worker);
        var choice = Value(await command.ExecuteAsync(request));
        Assert.Equal(PickingSourceSelectionState.Active, choice.State);
        Assert.Equal((decimal)count, choice.SelectedQuantity);
        var stockReads = reads.Commands.Count(s => s.Contains("FROM [StockShortages]") && s.Contains("[FoundQuantity]"));
        var priorities = reads.Commands.Count(s => s.Contains("FROM [PickingAssemblySourceLinks]") && s.Contains("[Queue]"));
        Assert.Equal((1, 1), (stockReads, priorities));
        Assert.Equal(owner.OperationalRevision, choice.Revision);
        Assert.Equal(choice.SelectionId, Value(await command.ExecuteAsync(request)).SelectionId);

        await using var verify = database.CreateDbContext();
        var reserves = await verify.PickingRouteReservations.Where(x => x.PickingAssemblyId == owner.Id)
            .ToDictionaryAsync(x => x.StorageLocationId, x => x.Quantity);
        Assert.Equal((decimal)count, reserves[selected.Id]);
        Assert.Equal(10m - count, reserves[original.Id]);
        Assert.Equal(2m, (await verify.PickingRouteReservations.SingleAsync(x => x.PickingAssemblyId == other.Id)).Quantity);
        Assert.Equal(1, await verify.PickingSourceSelections.CountAsync(x => x.PickingAssemblyId == owner.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Added_reservations_preserve_the_original_selection_and_shortage_threshold(bool reportShortage)
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "Selection revisions");
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Selected SKU" };
        var otherSku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Newly available SKU" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var selected = Location(warehouse.Id, zone, 1);
        var earlier = Location(warehouse.Id, zone, 2);
        var otherCell = Location(warehouse.Id, zone, 3);
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(10));
        var (owner, order) = ActiveAssembly(warehouse.Id, sku.Id, 10);
        var other = PickingAssembly(warehouse.Id, "other-picker");
        Success(owner.ChangePlan(order.Id, new Dictionary<Guid, decimal> { [sku.Id] = 10, [otherSku.Id] = 1 },
            owner.OperationalRevision));
        var now = DateTimeOffset.UtcNow;
        var group = Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, selected.Id, sku.Id, 7, now, date));
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, otherSku, zone, selected, earlier, otherCell, owner, order, other, group,
                Value(PickingRouteReservation.Create(owner.Id, warehouse.Id, selected.Id, sku.Id, date, 5)),
                Value(PickingRouteReservation.Create(other.Id, warehouse.Id, selected.Id, sku.Id, date, 2)));
            await seed.SaveChangesAsync();
        }

        var command = SelectionCommand(database);
        var request = new SelectPickingSourceRequest(Guid.NewGuid(), owner.Id, owner.OperationalRevision,
            selected.Code, sku.Id, date, null, Worker);
        var choice = Value(await command.ExecuteAsync(request));
        Assert.Equal(5m, choice.SelectedQuantity);
        await using (var seed = database.CreateDbContext())
        {
            seed.Remove(await seed.PickingRouteReservations.SingleAsync(x => x.PickingAssemblyId == other.Id));
            seed.AddRange(Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, earlier.Id, sku.Id,
                    3, now, date.AddDays(-1))),
                Balance(warehouse.Id, otherCell.Id, otherSku.Id, 1));
            await seed.SaveChangesAsync();
        }
        await ReconcileAsync(warehouse.Id, sku.Id, selected.Id);
        await ReconcileAsync(warehouse.Id, otherSku.Id, otherCell.Id);

        var replay = Value(await command.ExecuteAsync(request));
        Assert.Equal(choice.SelectionId, replay.SelectionId);
        Assert.Equal(choice.Revision, replay.Revision);
        Assert.True(replay.RouteRevision > choice.RouteRevision);
        Assert.Equal(PickingSourceSelectionState.Active, replay.State);
        Error(await command.ExecuteAsync(request with { RequestId = Guid.NewGuid() }), OperationErrorType.Conflict);
        var later = await command.ExecuteAsync(request with
            { RequestId = Guid.NewGuid(), ExpirationDate = null, DateGroupSelected = false });
        Error(later, OperationErrorType.Conflict);
        Assert.Contains("ранним сроком", later.Error!.Message);

        var assemblies = new PickingAssemblyStore(database);
        var stock = new StockAvailabilityStore(database);
        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var route = new AdjustPickingRouteStock(assemblies, stock, new BuildPickingRoute());
        var shortage = new ReportPickingShortage(executor, assemblies, stock, stock, stock, Permission(), route,
            TimeProvider.System);
        var shortageRequest = new ReportPickingShortageRequest(Guid.NewGuid(), owner.Id, choice.Revision,
            selected.Code, sku.Id, date, 7, 5, Worker, SelectionId: choice.SelectionId);
        Error(await shortage.ExecuteAsync(shortageRequest), OperationErrorType.Conflict);
        if (reportShortage)
        {
            var actualShortage = shortageRequest with { RequestId = Guid.NewGuid(), FoundQuantity = 4 };
            var shortageId = Value(await shortage.ExecuteAsync(actualShortage));
            Assert.Equal(shortageId, Value(await shortage.ExecuteAsync(actualShortage)));
            Assert.Equal(PickingSourceSelectionState.Consumed, Value(await command.ExecuteAsync(request)).State);
            await using var verifyShortage = database.CreateDbContext();
            Assert.Equal(3m, (await verifyShortage.StockShortages.SingleAsync(x => x.Id == shortageId)).BlockedQuantity);
            return;
        }

        var pick = new ConfirmPick(executor, assemblies, stock, stock, Permission(), route, TimeProvider.System);
        var pickRequest = new ConfirmPickRequest(Guid.NewGuid(), owner.Id, choice.Revision, selected.Code,
            sku.Id, date, 5, Worker, SelectionId: choice.SelectionId);
        var competitor = pickRequest with { RequestId = Guid.NewGuid() };
        var results = await Task.WhenAll(pick.ExecuteAsync(pickRequest), pick.ExecuteAsync(competitor));
        var entry = Value(Assert.Single(results, x => x.IsSuccess));
        Error(Assert.Single(results, x => !x.IsSuccess), OperationErrorType.Conflict);
        Assert.Equal(entry, Value(await pick.ExecuteAsync(results[0].IsSuccess ? pickRequest : competitor)));
        Assert.Equal(PickingSourceSelectionState.Consumed, Value(await command.ExecuteAsync(request)).State);
        var work = await assemblies.ReadWorkAsync(owner.Id, selected.Code, default);
        var confirmed = Assert.Single(work.Entries, x => x.StockKeepingUnitId == sku.Id);
        Assert.Equal(entry, confirmed.Id);
        Assert.Equal(5m, confirmed.Quantity);
        Assert.Equal(date, confirmed.ExpirationDate);
        Assert.Empty(work.Assembly!.SourceLinks);
        await using var verify = database.CreateDbContext();
        Assert.Equal(2m, (await verify.PickingRouteReservations.SingleAsync(x =>
            x.PickingAssemblyId == owner.Id && x.StorageLocationId == selected.Id)).Quantity);
        Assert.Equal(1m, (await verify.PickingRouteReservations.SingleAsync(x =>
            x.PickingAssemblyId == owner.Id && x.StockKeepingUnitId == otherSku.Id)).Quantity);
        Assert.Equal(5m, (await verify.PickingReservations.SingleAsync(x => x.PickingEntryId == entry)).Quantity);
    }

    [Fact]
    public async Task Failed_replacement_rolls_back_released_reserve_when_another_group_is_locked()
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "Selection rollback");
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Selected SKU" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var locked = Location(warehouse.Id, zone, 1);
        var original = Location(warehouse.Id, zone, 2);
        var alternative = Location(warehouse.Id, zone, 3);
        var (owner, order) = ActiveAssembly(warehouse.Id, sku.Id, 10);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, locked, original, alternative, owner, order,
                Balance(warehouse.Id, locked.Id, sku.Id, 7),
                Balance(warehouse.Id, original.Id, sku.Id, 3),
                Balance(warehouse.Id, alternative.Id, sku.Id, 5),
                Value(StorageLocationLock.CreateManual(locked.Id, "Ячейка закрыта", DateTimeOffset.UtcNow, Manager)),
                Value(PickingRouteReservation.Create(owner.Id, warehouse.Id, locked.Id, sku.Id, null, 7)),
                Value(PickingRouteReservation.Create(owner.Id, warehouse.Id, original.Id, sku.Id, null, 3)));
            await seed.SaveChangesAsync();
        }

        var request = new SelectPickingSourceRequest(Guid.NewGuid(), owner.Id, owner.OperationalRevision,
            alternative.Code, sku.Id, null, 5, Worker);
        var result = await SelectionCommand(database).ExecuteAsync(request);
        Error(result, OperationErrorType.Conflict);
        Assert.Contains("перенести", result.Error!.Message);
        await using var verify = database.CreateDbContext();
        var routes = await verify.PickingRouteReservations.Where(x => x.PickingAssemblyId == owner.Id)
            .ToDictionaryAsync(x => x.StorageLocationId, x => x.Quantity);
        Assert.Equal(7m, routes[locked.Id]);
        Assert.Equal(3m, routes[original.Id]);
        Assert.Equal(2, routes.Count);
        Assert.False(await verify.PickingSourceSelections.AnyAsync(x => x.PickingAssemblyId == owner.Id));
        Assert.False(await verify.CommandReceipts.AnyAsync(x => x.RequestId == request.RequestId));
    }

    [Fact]
    public async Task Holding_a_pallet_reserves_all_date_groups_and_protects_them_until_return()
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "Selection pallet");
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Pallet SKU" };
        var storage = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var reserve = Zone(warehouse.Id, "RS", ZoneType.Reserve);
        var original = Location(warehouse.Id, storage, 1);
        var pallet = Location(warehouse.Id, reserve, 2);
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(10));
        var now = DateTimeOffset.UtcNow;
        var (owner, order) = ActiveAssembly(warehouse.Id, sku.Id, 10);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, storage, reserve, original, pallet, owner, order,
                Balance(warehouse.Id, original.Id, sku.Id, 10),
                Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, pallet.Id, sku.Id, 3, now, date)),
                Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, pallet.Id, sku.Id, 2, now, date.AddDays(1))),
                Value(PickingRouteReservation.Create(owner.Id, warehouse.Id, original.Id, sku.Id, null, 10)));
            await seed.SaveChangesAsync();
        }
        var assemblies = new PickingAssemblyStore(database);
        var stock = new StockAvailabilityStore(database);
        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var hold = new HoldPickingPallet(executor, assemblies, stock, stock, Permission(),
            new AdjustPickingRouteStock(assemblies, stock, new BuildPickingRoute()), Supply(database), TimeProvider.System);
        Assert.Equal(pallet.Id, Value(await hold.ExecuteAsync(new(Guid.NewGuid(), owner.Id, owner.OperationalRevision,
            pallet.Code, sku.Id, Worker))));

        var header = (await assemblies.ReadAssemblyAsync(owner.Id, default))!;
        var select = SelectionCommand(database);
        var request = new SelectPickingSourceRequest(Guid.NewGuid(), owner.Id, header.OperationalRevision,
            pallet.Code, sku.Id, date, null, Worker);
        var choice = Value(await select.ExecuteAsync(request));
        Assert.True(choice.Source.PalletHeld);
        Assert.Equal(3m, choice.SelectedQuantity);
        Error(await select.ExecuteAsync(request with
        {
            RequestId = Guid.NewGuid(), LocationCode = original.Code, ExpirationDate = null, DesiredQuantity = 6
        }), OperationErrorType.Conflict);
        await using var verify = database.CreateDbContext();
        var quantities = await verify.PickingRouteReservations.Where(x => x.PickingAssemblyId == owner.Id)
            .OrderBy(x => x.Quantity).Select(x => x.Quantity).ToArrayAsync();
        Assert.Equal(new[] { 2m, 3m, 5m }, quantities);

        var release = new ReturnPickingPallet(executor, assemblies, Permission(), TimeProvider.System);
        Assert.Equal(pallet.Id, Value(await release.ExecuteAsync(new(Guid.NewGuid(), owner.Id, choice.Revision,
            pallet.Code, Worker))));
        Assert.Equal(PickingSourceSelectionState.Superseded, Value(await select.ExecuteAsync(request)).State);
    }

    [Fact]
    public async Task Tapped_pallet_must_still_be_on_the_route_when_held()
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "Tapped pallet");
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Pallet SKU" };
        var reserve = Zone(warehouse.Id, "RS", ZoneType.Reserve);
        var storage = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var original = Location(warehouse.Id, reserve, 1);
        var replacement = Location(warehouse.Id, reserve, 2);
        var shelf = Location(warehouse.Id, storage, 3);
        var (owner, order) = ActiveAssembly(warehouse.Id, sku.Id, 7);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, reserve, storage, original, replacement, shelf, owner, order,
                Balance(warehouse.Id, original.Id, sku.Id, 3), Balance(warehouse.Id, replacement.Id, sku.Id, 3),
                Balance(warehouse.Id, shelf.Id, sku.Id, 4),
                Value(PickingRouteReservation.Create(owner.Id, warehouse.Id, original.Id, sku.Id, null, 3)),
                Value(PickingRouteReservation.Create(owner.Id, warehouse.Id, shelf.Id, sku.Id, null, 4)));
            await seed.SaveChangesAsync();
        }

        var assemblies = new PickingAssemblyStore(database);
        var stock = new StockAvailabilityStore(database);
        var permission = Permission();
        var preview = new GetPickingSource(assemblies, stock, permission, TimeProvider.System,
            new PickingAssemblyQueryStore(database));
        Assert.True(Value(await preview.ExecuteAsync(owner.Id, sku.Id, original.Code, Worker,
            fromRouteTap: true)).FromRouteTap);
        Error(await preview.ExecuteAsync(owner.Id, sku.Id, shelf.Code, Worker, fromRouteTap: true),
            OperationErrorType.Conflict);

        await using (var change = database.CreateDbContext())
        {
            var reservation = await change.PickingRouteReservations.SingleAsync(x => x.PickingAssemblyId == owner.Id
                && x.StorageLocationId == original.Id);
            change.Remove(reservation);
            change.Add(Value(PickingRouteReservation.Create(owner.Id, warehouse.Id, replacement.Id, sku.Id, null, 3)));
            var assembly = await change.PickingAssemblies.SingleAsync(x => x.Id == owner.Id);
            assembly.AdvanceRouteRevision();
            await change.SaveChangesAsync();
        }

        Error(await preview.ExecuteAsync(owner.Id, sku.Id, original.Code, Worker, fromRouteTap: true),
            OperationErrorType.Conflict);
        Assert.True(Value(await preview.ExecuteAsync(owner.Id, sku.Id, original.Code, Worker)).FromReserve);
        var hold = new HoldPickingPallet(new CommandExecutor(new CommandExecutionStore(database)), assemblies,
            stock, stock, permission, new AdjustPickingRouteStock(assemblies, stock, new BuildPickingRoute()),
            Supply(database), TimeProvider.System);
        var stale = new HoldPickingPalletRequest(Guid.NewGuid(), owner.Id, owner.OperationalRevision,
            original.Code, sku.Id, Worker, FromRouteTap: true);
        Error(await hold.ExecuteAsync(stale), OperationErrorType.Conflict);
        await using (var verify = database.CreateDbContext())
        {
            Assert.False(await verify.StorageLocationLocks.AnyAsync(x => x.StorageLocationId == original.Id));
            Assert.False(await verify.CommandReceipts.AnyAsync(x => x.RequestId == stale.RequestId));
        }

        var current = stale with { RequestId = Guid.NewGuid(), LocationCode = replacement.Code };
        Assert.True(Value(await preview.ExecuteAsync(owner.Id, sku.Id, replacement.Code, Worker,
            fromRouteTap: true)).FromRouteTap);
        Assert.Equal(replacement.Id, Value(await hold.ExecuteAsync(current)));
        Assert.Equal(replacement.Id, Value(await hold.ExecuteAsync(current)));
        var header = (await assemblies.ReadAssemblyAsync(owner.Id, default))!;
        var selection = Value(await SelectionCommand(database).ExecuteAsync(new(Guid.NewGuid(), owner.Id,
            header.OperationalRevision, replacement.Code, sku.Id, null, null, Worker, FromRouteTap: true)));
        Assert.True(selection.Source.FromRouteTap);
        Assert.Equal(3m, selection.SelectedQuantity);
    }

    private async Task ReconcileAsync(Guid warehouseId, Guid skuId, Guid locationId)
    {
        var now = DateTimeOffset.UtcNow;
        var changed = new WarehouseEvent("test.stock.changed", warehouseId, skuId,
            "test.stock.changed", Worker, Guid.NewGuid(), locationId, now.AddMinutes(-1),
            [WarehouseEventPublisher.PickingSupplyHandler]);
        await using (var seed = database.CreateDbContext())
        {
            seed.Add(changed);
            await seed.SaveChangesAsync();
        }
        var processor = EventProcessor(database);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            Value(await processor.ExecuteAsync(default));
            await using var verify = database.CreateDbContext();
            if (await verify.WarehouseEventProcessings.AnyAsync(x => x.WarehouseEventId == changed.Id
                && x.ProcessedAtUtc != null))
                return;
        }
        Assert.Fail("Изменение остатков не было обработано.");
    }

    internal static SelectPickingSource SelectionCommand(IDbContextFactory<ApplicationDbContext> database)
    {
        var assemblies = new PickingAssemblyStore(database);
        var stock = new StockAvailabilityStore(database);
        return new SelectPickingSource(new CommandExecutor(new CommandExecutionStore(database)), assemblies, stock,
            Permission(), new AdjustPickingRouteStock(assemblies, stock, new BuildPickingRoute()),
            Supply(database), TimeProvider.System);
    }

    internal static async Task<Guid> SelectAsync(SqlDatabase database, ConfirmPickRequest request) =>
        Value(await SelectionCommand(database).ExecuteAsync(new(Guid.NewGuid(), request.PickingAssemblyId,
            request.ExpectedRevision, request.ScannedLocationCode, request.StockKeepingUnitId, request.ExpirationDate,
            request.Quantity, request.UserId, request.ScannedSkuId))).SelectionId;

    internal static async Task<Guid> SelectAsync(SqlDatabase database, ReportPickingShortageRequest request) =>
        Value(await SelectionCommand(database).ExecuteAsync(new(Guid.NewGuid(), request.PickingAssemblyId,
            request.ExpectedRevision, request.ScannedLocationCode, request.StockKeepingUnitId, request.ExpirationDate,
            null, request.UserId))).SelectionId;
}
