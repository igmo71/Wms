using Microsoft.EntityFrameworkCore;
using static Wms.Tests.Picking.PickingSourceSelectionSafetyTests;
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
public sealed class PickingRouteReservationTests(SqlDatabase database)
{
    [Fact]
    public async Task Supply_reads_more_skus_and_recomputes_demand_after_fact_and_status_changes()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Demand scope" };
        var first = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "A" };
        var second = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "B" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var cell = Location(warehouse.Id, zone, 1);
        var (owner, source) = ActiveAssembly(warehouse.Id, first.Id, 5);
        var (other, otherSource) = ActiveAssembly(warehouse.Id, second.Id, 3);
        Success(owner.ChangePlan(source.Id, new Dictionary<Guid, decimal>
            { [first.Id] = 5, [second.Id] = 4 }, owner.OperationalRevision));
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, first, second, zone, cell, owner, source, other, otherSource,
                Balance(warehouse.Id, cell.Id, second.Id, 3));
            await seed.SaveChangesAsync();
        }

        var sql = new PickingReads();
        var factory = database.WithInterceptor(sql);
        var sessions = new CommandExecutionStore(factory);
        var store = new ReplenishmentStore(factory);
        Guid[] skus = [first.Id, second.Id];
        await using (var session = await sessions.OpenSessionAsync(default))
        {
            Success(await store.LockSkusAsync(session, warehouse.Id, skus, default));
            var original = Assert.Single(await store.LoadDemandAsync(session, warehouse.Id, first.Id, default));
            Assert.Equal(ShippingOrderQueue.LiveQueue, original.PriorityQueue);
            sql.Commands.Clear();
            Assert.Equal(2, (await store.ReadDemandAsync(session, warehouse.Id, skus, default)).Count);
            Assert.Contains(sql.Commands, s => s.Contains("JOIN [PickingAssemblyPlanLines]"));
            var now = DateTimeOffset.UtcNow;
            session.Stage(Value(PickingEntry.Create(owner.Id, warehouse.Id, cell.Id, second.Id, null, 2, Worker, now)));
            sql.Commands.Clear();
            var updated = await store.LoadDemandAsync(session, warehouse.Id, second.Id, default);
            Assert.Equal(2m, PickingDemand.RemainingQuantity(updated.Single(x => x.Assembly!.Id == owner.Id), second.Id));
            Success(original.Assembly!.RequestCancellation(Manager, original.Assembly.OperationalRevision, now));
            var remaining = Assert.Single(await store.ReadDemandAsync(session, warehouse.Id, skus, default));
            Assert.Equal(other.Id, remaining.Assembly!.Id);
            Assert.Empty(sql.Commands);
        }

        await using (var change = database.CreateDbContext())
            await change.ShippingOrders.Where(x => x.Id == source.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Queue, ShippingOrderQueue.OwnDelivery));
        await using var next = await sessions.OpenSessionAsync(default);
        Success(await store.LockSkusAsync(next, warehouse.Id, skus, default));
        var refreshed = await store.LoadDemandAsync(next, warehouse.Id, second.Id, default);
        Assert.Equal(other.Id, PickingDemand.InPriorityOrder(refreshed).First().Assembly!.Id);
        Assert.Equal(4m, PickingDemand.RemainingQuantity(refreshed.Single(x => x.Assembly!.Id == owner.Id), second.Id));
        Success(await Supply(factory).ReserveAsync(next, warehouse.Id, second.Id, default));
        var stock = Assert.Single(await new StockAvailabilityStore(factory).ReadSkuAsync(next, warehouse.Id, second.Id, default));
        Assert.Equal(3m, stock.RouteReservedFor(other.Id));
        Assert.Equal(0m, stock.RouteReservedFor(owner.Id));
    }

    [Fact]
    public async Task Newly_started_owner_receives_replenishment_after_empty_initial_demand()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Starting demand" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "SKU" };
        var reserve = Zone(warehouse.Id, "RES", ZoneType.Reserve);
        var pallet = Location(warehouse.Id, reserve, 1);
        var (ready, source) = ReadyAssembly(warehouse.Id, sku.Id, 3);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, reserve, pallet, ready, source, Balance(warehouse.Id, pallet.Id, sku.Id, 10));
            await seed.SaveChangesAsync();
        }

        var start = new AllocatePickingStart(new CommandExecutor(new CommandExecutionStore(database)),
            new PickingAssemblyStore(database), new StockAvailabilityStore(database), new BuildPickingRoute(),
            TimeProvider.System, Supply(database));
        Success(await start.ExecuteAsync(new(Guid.NewGuid(), ready.Id, Worker), warehouse.Id, default));
        await using var verify = database.CreateDbContext();
        var task = await verify.ReplenishmentTasks.Include(x => x.Contributions)
            .SingleAsync(x => x.WarehouseId == warehouse.Id);
        Assert.Equal(3m, task.OrderedQuantity);
        Assert.Equal(ready.Id, Assert.Single(task.Contributions).PickingAssemblyId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Concurrent_sku_reconciliations_preserve_route_changes_and_respect_cancellation(bool cancelAssembly)
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Concurrent SKU reconciliation" };
        var firstSku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "First SKU" };
        var secondSku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Second SKU" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var firstCell = Location(warehouse.Id, zone, 1);
        var secondCell = Location(warehouse.Id, zone, 2);
        var (owner, source) = ActiveAssembly(warehouse.Id, firstSku.Id, 5);
        Success(owner.ChangePlan(source.Id, new Dictionary<Guid, decimal>
            { [firstSku.Id] = 5, [secondSku.Id] = 4 }, owner.OperationalRevision));
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, firstSku, secondSku, zone, firstCell, secondCell, owner, source,
                Balance(warehouse.Id, firstCell.Id, firstSku.Id, 5),
                Balance(warehouse.Id, secondCell.Id, secondSku.Id, 4));
            await seed.SaveChangesAsync();
        }

        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var supply = Supply(database);
        var skus = new[] { firstSku.Id, secondSku.Id };
        var requests = skus.Select(_ => Guid.NewGuid()).ToArray();
        var cancel = new CancelPickingAssembly(executor, new PickingAssemblyStore(database), Permission(), TimeProvider.System);
        var cancellation = new CancelPickingAssemblyRequest(Guid.NewGuid(), owner.Id, owner.OperationalRevision,
            Manager, "Проверка отмены при выделении");
        var operations = skus.Select((skuId, index) => ReconcileAsync(skuId, requests[index])).ToList();
        if (cancelAssembly) operations.Add(cancel.ExecuteAsync(cancellation));
        var results = await Task.WhenAll(operations);
        for (var index = 0; index < results.Length; index++)
        {
            if (results[index].IsSuccess) continue;
            Error(results[index], OperationErrorType.Conflict);
            if (index < skus.Length)
                Value(await ReconcileAsync(skus[index], requests[index]));
            else
                Value(await cancel.ExecuteAsync(cancellation));
        }

        await using var verify = database.CreateDbContext();
        var current = await verify.PickingAssemblies.SingleAsync(x => x.Id == owner.Id);
        var reserves = await verify.PickingRouteReservations.Where(x => x.PickingAssemblyId == owner.Id)
            .ToDictionaryAsync(x => x.StockKeepingUnitId, x => x.Quantity);
        if (cancelAssembly)
        {
            Assert.Equal(PickingAssemblyStatus.CancellationPending, current.Status);
            Assert.Empty(reserves);
        }
        else
        {
            Assert.Equal(owner.OperationalRevision, current.OperationalRevision);
            Assert.Equal(owner.RouteRevision + 2, current.RouteRevision);
            Assert.Equal(5m, reserves[firstSku.Id]);
            Assert.Equal(4m, reserves[secondSku.Id]);
        }
        Assert.False(await verify.ReplenishmentTasks.AnyAsync(x => x.WarehouseId == warehouse.Id));

        Task<OperationResult<Guid>> ReconcileAsync(Guid skuId, Guid requestId)
        {
            const string type = "test.picking.supply";
            return executor.ExecuteAsync(type, requestId, CommandExecutor.ComputeHash(skuId.ToString("N")), Worker,
                async (session, ct) =>
                {
                    var locked = await supply.LockSkusAsync(session, warehouse.Id, [skuId], ct);
                    if (!locked.IsSuccess) return locked.Error!;
                    var now = DateTimeOffset.UtcNow;
                    var result = await supply.ReconcileAsync(session, warehouse.Id, skuId, Worker, now, ct);
                    if (!result.IsSuccess) return result.Error!;
                    var audit = WarehouseAuditEvent.Create(type, now, Worker, null, null, null, skuId, null, null, "{}",
                        commandUserId: Worker, commandType: type, requestId: requestId);
                    return audit.IsSuccess ? new CommandExecutionResult(owner.Id, [audit.Value!]) : audit.Error!;
                }, default);
        }
    }

    [Fact]
    public async Task Cell_correction_covers_an_active_assembly_gap_and_protects_already_picked_stock()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Cell correction warehouse" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Found stock" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var cell = Location(warehouse.Id, zone, 1);
        var (assembly, source) = ActiveAssembly(warehouse.Id, sku.Id, 5);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, cell, assembly, source,
                Balance(warehouse.Id, cell.Id, sku.Id, 2),
                Value(PickingRouteReservation.Create(assembly.Id, warehouse.Id, cell.Id, sku.Id, null, 2)));
            await seed.SaveChangesAsync();
        }

        var (scan, pick, _) = Commands();
        var firstPick = new ConfirmPickRequest(Guid.NewGuid(), assembly.Id, assembly.OperationalRevision,
            cell.Code, sku.Id, null, 2, Worker);
        Value(await pick.ExecuteAsync(firstPick with { SelectionId = await SelectAsync(database, firstPick) }));
        Error(await scan.ExecuteAsync(assembly.Id, sku.Id, cell.Code, Worker), OperationErrorType.Conflict);

        var stock = new StockAvailabilityStore(database);
        var correction = new CorrectCellStock(new CommandExecutor(new CommandExecutionStore(database)),
            stock, new PostInventoryMovement.Handler(new InventoryPostingStore()),
            new WarehousePermission(new CorrectionRoles()), TimeProvider.System);
        var request = new CorrectCellStockRequest(Guid.NewGuid(), Manager, warehouse.Id, cell.Id, sku.Id, null, 3);
        Error(await correction.ExecuteAsync(request with { RequestId = Guid.NewGuid(), UserId = "other-user" }),
            OperationErrorType.Conflict);
        var movementId = Value(await correction.ExecuteAsync(request));
        var rejectedRemoval = await correction.ExecuteAsync(request with
        {
            RequestId = Guid.NewGuid(), UserId = Worker, QuantityChange = -4
        });
        Error(rejectedRemoval, OperationErrorType.Conflict);
        Assert.Contains("защиты резервов", rejectedRemoval.Error!.Message);

        var correctionCell = Value(await stock.ReadCorrectionCellAsync(warehouse.Id, cell.Code, default));
        var group = Assert.Single(correctionCell.Groups).Stock;
        Assert.Equal(5m, group.AccountingQuantity);
        Assert.Equal(2m, group.ConfirmedReservedQuantity);
        Assert.Equal(3m, group.AvailableQuantity);

        var skuView = Value(await PickingReplenishments(database, Permission())
            .ExecuteAsync(assembly.Id, Worker));
        Assert.Equal(3m, skuView.StockBySku[sku.Id].FreeStorageQuantity);
        var sourceAfterCorrection = Value(await scan.ExecuteAsync(assembly.Id, sku.Id, cell.Code, Worker));
        Assert.Equal(3m, sourceAfterCorrection.SuggestedQuantity);
        var next = firstPick with
        {
            RequestId = Guid.NewGuid(), ExpectedRevision = skuView.Revision, Quantity = 3
        };
        Value(await pick.ExecuteAsync(next with { SelectionId = await SelectAsync(database, next) }));

        await using var verify = database.CreateDbContext();
        var movement = await verify.InventoryMovements.SingleAsync(x => x.WarehouseId == warehouse.Id);
        Assert.Equal(movementId, movement.Id);
        Assert.Equal(RecorderType.StockCorrection, movement.RecorderType);
        Assert.Equal(cell.Id, movement.DestinationStorageLocationId);
        Assert.Equal(3m, movement.Quantity);
        var turnover = await verify.InventoryTurnovers.SingleAsync(x => x.InventoryMovementId == movementId);
        Assert.Equal(2m, turnover.BalanceBefore);
        Assert.Equal(5m, turnover.BalanceAfter);
        var audit = await verify.WarehouseAuditEvents.SingleAsync(x => x.RequestId == request.RequestId);
        Assert.Equal(CorrectCellStock.PostedEventType, audit.EventType);
        Assert.Equal(Manager, audit.ActorUserId);
        Assert.Equal(cell.Id, audit.StorageLocationId);
        Assert.Equal(5m, (await verify.InventoryBalances.SingleAsync(x => x.WarehouseId == warehouse.Id)).Quantity);
        Assert.Equal(5m, await verify.PickingReservations.Where(x => x.PickingAssemblyId == assembly.Id)
            .SumAsync(x => x.Quantity));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ZoneType.Storage)]
    [InlineData(ZoneType.Receiving)]
    public async Task Pick_can_combine_own_route_and_free_stock_without_using_protected_stock_or_skipping_fefo(
        ZoneType? earlierStockZone)
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Supplemental pick warehouse" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Picking SKU" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var cell = Location(warehouse.Id, zone, 1);
        var receivingZone = Zone(warehouse.Id, "RC", ZoneType.Receiving);
        var earlierCell = Location(warehouse.Id, earlierStockZone == ZoneType.Receiving ? receivingZone : zone, 2);
        var (assembly, source) = ActiveAssembly(warehouse.Id, sku.Id, 6);
        var (other, otherSource) = ActiveAssembly(warehouse.Id, sku.Id, 1);
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(30));
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, receivingZone, cell, earlierCell, assembly, source, other, otherSource,
                Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, cell.Id, sku.Id, 6,
                    DateTimeOffset.UtcNow, date)),
                Value(PickingRouteReservation.Create(assembly.Id, warehouse.Id, cell.Id, sku.Id, date, 2)),
                Value(PickingRouteReservation.Create(other.Id, warehouse.Id, cell.Id, sku.Id, date, 1)));
            if (earlierStockZone is not null)
                seed.Add(Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, earlierCell.Id, sku.Id, 1,
                    DateTimeOffset.UtcNow, date.AddDays(-1))));
            await seed.SaveChangesAsync();
        }

        var (scan, pick, _) = Commands();
        if (earlierStockZone == ZoneType.Receiving)
            Error(await scan.ExecuteAsync(assembly.Id, sku.Id, earlierCell.Code, Worker),
                OperationErrorType.Conflict);
        var earlierStockAvailable = earlierStockZone == ZoneType.Storage;
        var choices = Value(await new GetPickingSku(new StockAvailabilityStore(database), Permission(),
            new PickingAssemblyQueryStore(database), TimeProvider.System, new BuildPickingRoute())
            .ExecuteAsync(assembly.Id, sku.Id, Worker));
        Assert.Equal(!earlierStockAvailable, Assert.Single(choices.Locations,
            x => x.Stock.Group.StorageLocationId == cell.Id).CanPickNow);
        if (earlierStockAvailable)
        {
            Error(await scan.ExecuteAsync(assembly.Id, sku.Id, cell.Code, Worker), OperationErrorType.Conflict);
            Assert.True(Assert.Single(choices.Locations,
                x => x.Stock.Group.StorageLocationId == earlierCell.Id).CanPickNow);
        }
        var selectedCell = earlierStockAvailable ? earlierCell : cell;
        var selectedDate = earlierStockAvailable ? date.AddDays(-1) : date;
        var scanned = Value(await scan.ExecuteAsync(assembly.Id, sku.Id, selectedCell.Code, Worker));
        var expected = earlierStockAvailable ? 1m : 5m;
        Assert.Equal(earlierStockAvailable ? 1m : 2m, scanned.SuggestedQuantity);
        Assert.Equal(expected, scanned.MaximumQuantity);

        var request = new ConfirmPickRequest(Guid.NewGuid(), assembly.Id, assembly.OperationalRevision,
            selectedCell.Code, sku.Id, selectedDate, expected, Worker);
        request = request with { SelectionId = await SelectAsync(database, request) };
        Error(await pick.ExecuteAsync(request with
        {
            RequestId = Guid.NewGuid(), Quantity = earlierStockAvailable ? 5m : 6m
        }), OperationErrorType.Conflict);
        var entryId = Value(await pick.ExecuteAsync(request));

        await using var verify = database.CreateDbContext();
        var routeReservation = await verify.PickingRouteReservations.SingleAsync(x =>
            x.StorageLocationId == cell.Id && x.PickingAssemblyId == other.Id);
        Assert.Equal(1m, routeReservation.Quantity);
        var confirmed = await verify.PickingReservations.SingleAsync(x => x.PickingAssemblyId == assembly.Id);
        Assert.Equal(entryId, confirmed.PickingEntryId);
        Assert.Equal(expected, confirmed.Quantity);
    }

    [Fact]
    public async Task Picking_from_an_alternative_releases_only_the_replaced_quantity_once()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Alternative pick warehouse" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Picking SKU" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var original = Location(warehouse.Id, zone, 1);
        var alternative = Location(warehouse.Id, zone, 2);
        var (assembly, source) = ActiveAssembly(warehouse.Id, sku.Id, 6);
        var (other, otherSource) = ActiveAssembly(warehouse.Id, sku.Id, 2);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, original, alternative, assembly, source, other, otherSource,
                Balance(warehouse.Id, original.Id, sku.Id, 6),
                Balance(warehouse.Id, alternative.Id, sku.Id, 4),
                Value(PickingRouteReservation.Create(assembly.Id, warehouse.Id, original.Id, sku.Id, null, 6)),
                Value(PickingRouteReservation.Create(other.Id, warehouse.Id, alternative.Id, sku.Id, null, 2)));
            await seed.SaveChangesAsync();
        }

        var (scan, pick, _) = Commands();
        var scanned = Value(await scan.ExecuteAsync(assembly.Id, sku.Id, alternative.Code, Worker));
        Assert.Equal(2m, scanned.SuggestedQuantity);
        Assert.Equal(4m, scanned.ExpectedPhysicalQuantity);
        var request = new ConfirmPickRequest(Guid.NewGuid(), assembly.Id, assembly.OperationalRevision,
            alternative.Code, sku.Id, null, 2, Worker);
        Error(await SelectionCommand(database).ExecuteAsync(new(Guid.NewGuid(), assembly.Id,
            assembly.OperationalRevision, alternative.Code, sku.Id, null, 3, Worker)), OperationErrorType.Conflict);
        await using (var rejected = database.CreateDbContext())
            Assert.Equal(6m, (await rejected.PickingRouteReservations
                .SingleAsync(x => x.PickingAssemblyId == assembly.Id)).Quantity);

        request = request with { SelectionId = await SelectAsync(database, request) };
        var entryId = Value(await pick.ExecuteAsync(request));
        Assert.Equal(entryId, Value(await pick.ExecuteAsync(request)));
        await using var verify = database.CreateDbContext();
        var own = await verify.PickingRouteReservations.SingleAsync(x => x.PickingAssemblyId == assembly.Id);
        Assert.Equal(original.Id, own.StorageLocationId);
        Assert.Equal(4m, own.Quantity);
        Assert.Equal(2m, (await verify.PickingRouteReservations.SingleAsync(x => x.PickingAssemblyId == other.Id)).Quantity);
        var fact = await verify.PickingReservations.SingleAsync(x => x.PickingAssemblyId == assembly.Id);
        Assert.Equal(entryId, fact.PickingEntryId);
        Assert.Equal(alternative.Id, fact.StorageLocationId);
        Assert.Equal(2m, fact.Quantity);
        Assert.Empty(await verify.InventoryMovements.Where(x => x.RecorderId == assembly.Id).ToArrayAsync());

        var revision = await verify.PickingAssemblies.Where(x => x.Id == assembly.Id)
            .Select(x => x.OperationalRevision).SingleAsync();
        var cancel = new CancelPickingAssembly(new CommandExecutor(new CommandExecutionStore(database)),
            new PickingAssemblyStore(database), Permission(), TimeProvider.System);
        Error(await cancel.ExecuteAsync(new(Guid.NewGuid(), assembly.Id, revision, Manager)),
            OperationErrorType.Conflict);
        Assert.Equal(4m, await verify.PickingRouteReservations.Where(x => x.PickingAssemblyId == assembly.Id)
            .Select(x => x.Quantity).SingleAsync());
        var remaining = Value(await scan.ExecuteAsync(assembly.Id, sku.Id, original.Code, Worker));
        Assert.Equal(4m, remaining.SuggestedQuantity);
        var finalRequest = new ConfirmPickRequest(Guid.NewGuid(), assembly.Id, revision,
            original.Code, sku.Id, null, 4, Worker);
        var finalEntry = Value(await pick.ExecuteAsync(finalRequest with
        {
            SelectionId = await SelectAsync(database, finalRequest)
        }));
        Assert.False(await verify.PickingRouteReservations.AnyAsync(x => x.PickingAssemblyId == assembly.Id));
        Assert.Equal(4m, (await verify.PickingReservations.SingleAsync(x => x.PickingEntryId == finalEntry)).Quantity);
    }

    [Fact]
    public async Task Plan_change_releases_excess_and_allocates_new_demand()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Picking plan warehouse" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Planned SKU" };
        var addedSku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Added SKU" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var location = Location(warehouse.Id, zone, 1);
        var addedLocation = Location(warehouse.Id, zone, 2);
        var (assembly, source) = ActiveAssembly(warehouse.Id, sku.Id, 8);
        const string reviewed = "{}";
        Success(source.RecordSourceCheck(reviewed, null, DateTimeOffset.UtcNow));
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, addedSku, zone, location, addedLocation, assembly, source,
                Balance(warehouse.Id, location.Id, sku.Id, 10),
                Balance(warehouse.Id, addedLocation.Id, addedSku.Id, 2),
                Value(PickingRouteReservation.Create(assembly.Id, warehouse.Id, location.Id, sku.Id, null, 8)));
            await seed.SaveChangesAsync();
        }

        var assemblies = new PickingAssemblyStore(database);
        var stock = new StockAvailabilityStore(database);
        var routeStock = new AdjustPickingRouteStock(assemblies, stock, new BuildPickingRoute());
        var change = new ChangePickingPlan(new CommandExecutor(new CommandExecutionStore(database)),
            assemblies, Permission(), routeStock, TimeProvider.System);
        var request = new ChangePickingPlanRequest(Guid.NewGuid(), assembly.Id, source.Id, assembly.OperationalRevision,
            new Dictionary<Guid, decimal> { [sku.Id] = 5, [addedSku.Id] = 2 }, reviewed, "Изменение заказа", Manager);
        Value(await change.ExecuteAsync(request));
        var reduced = Assert.Single(await stock.ReadSkuAsync(warehouse.Id, sku.Id, default));
        Assert.Equal(5m, reduced.AvailableForRoute(assembly.Id));
        Assert.Equal(5m, reduced.AvailableQuantity);
        var added = Assert.Single(await stock.ReadSkuAsync(warehouse.Id, addedSku.Id, default));
        Assert.Equal(2m, added.AvailableForRoute(assembly.Id));

        var current = (await assemblies.ReadAssemblyAsync(assembly.Id, default))!;
        Value(await change.ExecuteAsync(request with
        {
            RequestId = Guid.NewGuid(),
            ExpectedRevision = current.OperationalRevision,
            PlanBySku = new Dictionary<Guid, decimal> { [sku.Id] = 9, [addedSku.Id] = 2 }
        }));
        var increased = Assert.Single(await stock.ReadSkuAsync(warehouse.Id, sku.Id, default));
        Assert.Equal(9m, increased.AvailableForRoute(assembly.Id));
        Assert.Equal(1m, increased.AvailableQuantity);
    }

    [Fact]
    public async Task Physical_shortage_invalidates_all_reservations_for_the_group_and_assigns_replacements_once()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Shared shortage warehouse" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Picking SKU" };
        var zone = Zone(warehouse.Id, "PK", ZoneType.Storage);
        var shared = Location(warehouse.Id, zone, 1);
        var replacement = Location(warehouse.Id, zone, 2);
        var (assembly, source) = ActiveAssembly(warehouse.Id, sku.Id, 6);
        var (other, otherSource) = ActiveAssembly(warehouse.Id, sku.Id, 4);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, shared, replacement, assembly, source, other, otherSource,
                Balance(warehouse.Id, shared.Id, sku.Id, 10),
                Balance(warehouse.Id, replacement.Id, sku.Id, 4),
                Value(PickingRouteReservation.Create(assembly.Id, warehouse.Id, shared.Id, sku.Id, null, 6)),
                Value(PickingRouteReservation.Create(other.Id, warehouse.Id, shared.Id, sku.Id, null, 4)));
            await seed.SaveChangesAsync();
        }

        var (scan, pick, report) = Commands();
        var scanned = Value(await scan.ExecuteAsync(assembly.Id, sku.Id, shared.Code, Worker));
        Assert.Equal(6m, scanned.SuggestedQuantity);
        Assert.Equal(10m, scanned.ExpectedPhysicalQuantity);
        var request = new ReportPickingShortageRequest(Guid.NewGuid(), assembly.Id, assembly.OperationalRevision,
            shared.Code, sku.Id, null, 10, 3, Worker);
        request = request with { SelectionId = await SelectAsync(database, request) };
        var otherRequest = new ConfirmPickRequest(Guid.NewGuid(), other.Id, other.OperationalRevision,
            shared.Code, sku.Id, null, 4, Worker);
        otherRequest = otherRequest with { SelectionId = await SelectAsync(database, otherRequest) };
        var shortageId = Value(await report.ExecuteAsync(request));
        Assert.Equal(shortageId, Value(await report.ExecuteAsync(request)));
        Error(await pick.ExecuteAsync(otherRequest), OperationErrorType.Conflict);

        await using var verify = database.CreateDbContext();
        var routes = await verify.PickingRouteReservations.Where(x => x.WarehouseId == warehouse.Id).ToArrayAsync();
        Assert.All(routes, row => Assert.Equal(replacement.Id, row.StorageLocationId));
        Assert.Equal(4m, routes.Sum(x => x.Quantity));
        var oldest = new[] { assembly, other }.OrderBy(x => x.StartedAtUtc).ThenBy(x => x.Id).First();
        Assert.Equal(oldest == assembly ? 3m : 4m, routes.Single(x => x.PickingAssemblyId == oldest.Id).Quantity);
        Assert.Equal(3m, (await verify.PickingReservations.SingleAsync(x => x.PickingAssemblyId == assembly.Id)).Quantity);
        Assert.Equal(7m, (await verify.StockShortages.SingleAsync(x => x.Id == shortageId)).BlockedQuantity);
        var adjusted = await verify.PickingAssemblies.SingleAsync(x => x.Id == other.Id);
        Assert.Equal(other.OperationalRevision, adjusted.OperationalRevision);
        Assert.True(adjusted.RouteRevision > other.RouteRevision);
    }

    private (GetPickingSource Scan, ConfirmPick Pick, ReportPickingShortage Report) Commands()
    {
        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var assemblies = new PickingAssemblyStore(database);
        var stock = new StockAvailabilityStore(database);
        var routeStock = new AdjustPickingRouteStock(assemblies, stock, new BuildPickingRoute());
        var permission = Permission();
        return (new GetPickingSource(assemblies, stock, permission, TimeProvider.System),
            new ConfirmPick(executor, assemblies, stock, stock,
                permission, routeStock, TimeProvider.System),
            new ReportPickingShortage(executor, assemblies, stock, stock, stock,
                permission, routeStock, TimeProvider.System));
    }

    private sealed class CorrectionRoles : IWarehousePermissionStore
    {
        public Task<bool> HasOperatorRoleAsync(string userId, CancellationToken ct) => Task.FromResult(userId == Worker);
        public Task<bool> HasManagerRoleAsync(string userId, CancellationToken ct) => Task.FromResult(userId == Manager);
    }
}
