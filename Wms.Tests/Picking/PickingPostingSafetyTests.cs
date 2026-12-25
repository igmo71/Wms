using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.Picking;
using Wms.Application.WarehouseEvents;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Infrastructure.Data;
using Wms.Domain.Enums;
using Wms.Integration.OneS;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;
using static Wms.Tests.Replenishment.ReplenishmentTestScenario;

namespace Wms.Tests.Picking;

[Collection(SqlDatabaseCollection.Name)]
public sealed class PickingPostingSafetyTests(SqlDatabase database)
{
    private const string UserId = "picking-worker";

    [Fact]
    public async Task Failed_second_issue_rolls_back_first_and_same_request_can_retry_once()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Picking closure" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Picked SKU" };
        var zone = Zone(warehouse.Id, "STOCK", ZoneType.Storage);
        var first = Location(warehouse.Id, zone, 1);
        var second = Location(warehouse.Id, zone, 2);
        var sourceId = Guid.NewGuid();
        var receiverId = Guid.NewGuid();
        var sourceSnapshot = Source(sourceId, warehouse.Id, sku.Id, receiverId);
        var source = Value(ShippingOrder.Create(SourceImport(sourceSnapshot,
            ShippingOrderStatus.Prepared), DateTimeOffset.UtcNow));
        Success(source.ApplyCurrentSource(SourceImport(sourceSnapshot,
            ShippingOrderStatus.ReadyForPicking), DateTimeOffset.UtcNow));
        Success(source.RecordSourceCheck(sourceSnapshot.RawDocumentJson, null,
            DateTimeOffset.UtcNow));

        var assembly = PickingAssembly(warehouse.Id, UserId);
        Value(assembly.AttachSource(sourceId, sourceSnapshot.RawDocumentJson,
            new Dictionary<Guid, decimal> { [sku.Id] = 10 }, UserId,
            DateTimeOffset.UtcNow));
        var leaseId = Guid.NewGuid();
        var startedAt = DateTimeOffset.UtcNow;
        Success(assembly.FreezeForStart(UserId, startedAt));
        Success(assembly.ClaimStart(leaseId, startedAt, startedAt.AddMinutes(10)));
        Success(assembly.RecordSourceStartResult(leaseId, sourceId, startedAt, null));
        Success(assembly.CompleteStart(startedAt));

        var firstEntry = Value(PickingEntry.Create(assembly.Id, warehouse.Id,
            first.Id, sku.Id, null, 4, UserId, DateTimeOffset.UtcNow));
        var secondEntry = Value(PickingEntry.Create(assembly.Id, warehouse.Id,
            second.Id, sku.Id, null, 6, UserId, DateTimeOffset.UtcNow));
        var firstBalance = Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id,
            first.Id, sku.Id, 4, DateTimeOffset.UtcNow));
        var secondBalance = Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id,
            second.Id, sku.Id, 5, DateTimeOffset.UtcNow));
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, first, second, source, assembly,
                firstEntry, secondEntry, firstBalance, secondBalance);
            seed.AddRange(
                Value(PickingReservation.Create(firstEntry.Id, assembly.Id,
                    warehouse.Id, first.Id, sku.Id, null, 4, UserId,
                    DateTimeOffset.UtcNow)),
                Value(PickingReservation.Create(secondEntry.Id, assembly.Id,
                    warehouse.Id, second.Id, sku.Id, null, 6, UserId,
                    DateTimeOffset.UtcNow)));
            await seed.SaveChangesAsync();
        }

        var store = new PickingAssemblyStore(database);
        var permission = new WarehousePermission(new OperatorPermission());
        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var preparation = new PreparePickingClosure(executor, store, Supply(database), TimeProvider.System);
        var replenishments = PickingReplenishments(database, permission);
        var checker = new CheckPickingClosure(store,
            new SynchronizeShippingSource(new FixedReader(sourceSnapshot),
                new ShippingSourceStore(database), TimeProvider.System),
            new FixedParser(sourceSnapshot), new AllocatePickingFact(),
            permission, TimeProvider.System, preparation, replenishments);
        var close = new ClosePickingAssembly(
            executor, store,
            checker, new AllocatePickingFact(),
            new PostInventoryMovement.Handler(new InventoryPostingStore()),
            new ShippingSourceWriter(new OneSDocumentWriter(new HttpClient())),
            permission, TimeProvider.System, replenishments, preparation);
        var request = new ClosePickingAssemblyRequest(Guid.NewGuid(), assembly.Id,
            assembly.OperationalRevision, UserId);

        Error(await close.ExecuteAsync(request), OperationErrorType.Conflict);
        await using (var verify = database.CreateDbContext())
        {
            Assert.Empty(await verify.InventoryMovements.Where(x =>
                x.RecorderId == assembly.Id).ToArrayAsync());
            Assert.Empty(await verify.PickingClosures.Where(x =>
                x.PickingAssemblyId == assembly.Id).ToArrayAsync());
            Assert.Empty(await verify.ShippingExchangeTargets.Where(x =>
                x.PickingAssemblyId == assembly.Id).ToArrayAsync());
            Assert.False(await verify.CommandReceipts.AnyAsync(x =>
                x.RequestId == request.RequestId));
            Assert.Equal(4m, (await verify.InventoryBalances.SingleAsync(x =>
                x.StorageLocationId == first.Id)).Quantity);
            Assert.Equal(5m, (await verify.InventoryBalances.SingleAsync(x =>
                x.StorageLocationId == second.Id)).Quantity);
            Assert.Equal(2, await verify.PickingReservations.CountAsync(x =>
                x.PickingAssemblyId == assembly.Id && x.CompletedAtUtc == null));
            Assert.Equal(PickingAssemblyStatus.InProgress,
                (await verify.PickingAssemblies.SingleAsync(x => x.Id == assembly.Id)).Status);
        }

        await using (var repair = database.CreateDbContext())
        {
            var balance = await repair.InventoryBalances.SingleAsync(x =>
                x.StorageLocationId == second.Id);
            Value(balance.Adjust(1, DateTimeOffset.UtcNow));
            await repair.SaveChangesAsync();
        }
        var retryState = await store.ReadWorkAsync(assembly.Id, null, default);
        Assert.Equal(request.ExpectedRevision, retryState.Assembly!.OperationalRevision);
        Assert.Equal(10m, retryState.Assembly.PlanLines.Sum(x => x.Quantity));
        Assert.Equal(10m, retryState.Entries.Sum(x => x.Quantity));
        var reservedStock = await new StockAvailabilityStore(database).ReadSkuAsync(
            warehouse.Id, sku.Id, CancellationToken.None);
        Assert.Equal(10m, reservedStock.Sum(x => x.ReservedQuantity));
        Assert.All(reservedStock, x => Assert.Equal(0m, x.AvailableQuantity));
        Assert.Equal(assembly.Id, Value(await close.ExecuteAsync(request)));
        string savedSnapshot;
        await using (var verify = database.CreateDbContext())
            savedSnapshot = (await verify.PickingClosures.SingleAsync(x => x.PickingAssemblyId == assembly.Id))
                .ShortagesSnapshotJson;
        Assert.Equal(assembly.Id, Value(await close.ExecuteAsync(request)));

        await using var final = database.CreateDbContext();
        Assert.Equal(2, await final.InventoryMovements.CountAsync(x =>
            x.RecorderId == assembly.Id));
        Assert.Equal(2, await final.InventoryTurnovers.CountAsync(x =>
            x.InventoryMovement!.RecorderId == assembly.Id));
        Assert.All(await final.InventoryBalances.Where(x =>
            x.WarehouseId == warehouse.Id).ToArrayAsync(), x => Assert.Equal(0m, x.Quantity));
        Assert.Equal(2, await final.PickingReservations.CountAsync(x =>
            x.PickingAssemblyId == assembly.Id && x.CompletedAtUtc != null));
        var closure = Assert.Single(await final.PickingClosures.Where(x =>
            x.PickingAssemblyId == assembly.Id).ToArrayAsync());
        Assert.Equal(savedSnapshot, closure.ShortagesSnapshotJson);
        var historical = Value(await PickingReplenishments(database, permission).ExecuteAsync(assembly.Id, "another-operator"));
        Assert.Equal(closure.ClosedAtUtc, historical.SnapshotAtUtc);
        Assert.Equal(PickingAssemblyStatus.Closed, historical.Work.Status);
        Assert.Equal(10m, Assert.Single(historical.Work.Skus).ConfirmedQuantity);
        Assert.Equal(2, historical.Work.Entries.Count);
        Assert.Empty(historical.Deficits);
        Assert.Single(await final.ShippingExchangeTargets.Where(x =>
            x.PickingAssemblyId == assembly.Id).ToArrayAsync());
        Assert.Equal(1, await final.CommandReceipts.CountAsync(x =>
            x.RequestId == request.RequestId));
        Assert.Equal(PickingAssemblyStatus.Closed,
            (await final.PickingAssemblies.SingleAsync(x => x.Id == assembly.Id)).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stale_revision_or_coverage_cannot_close_a_zero_fact_assembly(bool stockArrives)
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Zero picking close" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Unpicked SKU" };
        var zone = Zone(warehouse.Id, "CMP", ZoneType.Storage);
        var location = Location(warehouse.Id, zone, 1);
        var sourceId = Guid.NewGuid();
        var snapshot = Source(sourceId, warehouse.Id, sku.Id, Guid.NewGuid());
        var source = Value(ShippingOrder.Create(SourceImport(snapshot,
            ShippingOrderStatus.Prepared), DateTimeOffset.UtcNow));
        Success(source.ApplyCurrentSource(SourceImport(snapshot,
            ShippingOrderStatus.ReadyForPicking), DateTimeOffset.UtcNow));
        Success(source.RecordSourceCheck(snapshot.RawDocumentJson, null,
            DateTimeOffset.UtcNow));
        var assembly = PickingAssembly(warehouse.Id, UserId);
        Value(assembly.AttachSource(sourceId, snapshot.RawDocumentJson,
            new Dictionary<Guid, decimal> { [sku.Id] = 10 }, UserId,
            DateTimeOffset.UtcNow));
        var startedAt = DateTimeOffset.UtcNow;
        var leaseId = Guid.NewGuid();
        Success(assembly.FreezeForStart(UserId, startedAt));
        Success(assembly.ClaimStart(leaseId, startedAt, startedAt.AddMinutes(10)));
        Success(assembly.RecordSourceStartResult(leaseId, sourceId, startedAt, null));
        Success(assembly.CompleteStart(startedAt));
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, location, source, assembly);
            if (!stockArrives)
                seed.AddRange(Balance(warehouse.Id, location.Id, sku.Id, 10),
                    Value(PickingRouteReservation.Create(assembly.Id, warehouse.Id, location.Id, sku.Id, null, 10)));
            await seed.SaveChangesAsync();
        }

        var permission = new WarehousePermission(new BothPermission());
        var store = new PickingAssemblyStore(database);
        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var preparation = new PreparePickingClosure(executor, store, Supply(database), TimeProvider.System);
        var replenishments = PickingReplenishments(database, permission);
        var checker = new CheckPickingClosure(store,
            new SynchronizeShippingSource(new FixedReader(snapshot),
                new ShippingSourceStore(database), TimeProvider.System),
            new FixedParser(snapshot), new AllocatePickingFact(), permission,
            TimeProvider.System, preparation, replenishments);
        var close = new ClosePickingAssembly(executor, store, checker,
            new AllocatePickingFact(),
            new PostInventoryMovement.Handler(new InventoryPostingStore()),
            new ShippingSourceWriter(new OneSDocumentWriter(new HttpClient())),
            permission, TimeProvider.System, replenishments, preparation);
        var takeOver = new TakeOverPickingAssembly(executor, store, permission,
            TimeProvider.System);
        var originalReview = Value(await checker.ExecuteAsync(assembly.Id, "manager"));
        var stale = new ClosePickingAssemblyRequest(Guid.NewGuid(), assembly.Id,
            originalReview.Revision, "manager", ManagerOverride: true,
            DecisionReason: "Физический факт нулевой",
            ReviewedSourcesById: new Dictionary<Guid, string>
            {
                [sourceId] = snapshot.RawDocumentJson
            }, ReviewedCoverageHash: originalReview.CoverageHash);

        Value(await takeOver.ExecuteAsync(new TakeOverPickingAssemblyRequest(
            Guid.NewGuid(), assembly.Id, originalReview.Revision, "second-worker")));
        Error(await close.ExecuteAsync(stale), OperationErrorType.Conflict);
        await using (var verify = database.CreateDbContext())
        {
            Assert.Empty(await verify.InventoryMovements.Where(x =>
                x.RecorderId == assembly.Id).ToArrayAsync());
            Assert.False(await verify.PickingClosures.AnyAsync(x =>
                x.PickingAssemblyId == assembly.Id));
            Assert.Equal(stockArrives ? 0m : 10m, await verify.PickingRouteReservations
                .Where(x => x.PickingAssemblyId == assembly.Id).SumAsync(x => x.Quantity));
        }

        var reviewId = Guid.NewGuid();
        var approved = Value(await checker.ExecuteAsync(assembly.Id, "manager", clientRequestId: reviewId));
        if (stockArrives)
        {
            Assert.Equal(0m, Assert.Single(approved.CoverageRows).PickableQuantity);
            Assert.Equal(10m, Assert.Single(approved.CoverageRows).ShortageQuantity);
            var fact = new WarehouseEvent("test.stock.changed", warehouse.Id, sku.Id,
                "test.stock.changed", "stock-worker", Guid.NewGuid(), location.Id, DateTimeOffset.UtcNow,
                [WarehouseEventPublisher.PickingSupplyHandler]);
            await using (var seed = database.CreateDbContext())
            {
                seed.AddRange(fact, Balance(warehouse.Id, location.Id, sku.Id, 6));
                await seed.SaveChangesAsync();
            }
            var outdated = stale with
            {
                RequestId = Guid.NewGuid(), ExpectedRevision = approved.Revision,
                ReviewedCoverageHash = approved.CoverageHash
            };
            var rejected = await close.ExecuteAsync(outdated);
            Error(rejected, OperationErrorType.Conflict);
            Assert.Contains("Обеспеченность", rejected.Error!.Message);
            await using (var verify = database.CreateDbContext())
            {
                Assert.False(await verify.PickingClosures.AnyAsync(x => x.PickingAssemblyId == assembly.Id));
                Assert.False(await verify.PickingRouteReservations.AnyAsync(x => x.PickingAssemblyId == assembly.Id));
                Assert.False(await verify.CommandReceipts.AnyAsync(x => x.RequestId == outdated.RequestId));
                Assert.False(await verify.InventoryMovements.AnyAsync(x => x.RecorderId == assembly.Id));
                Assert.Null((await verify.WarehouseEventProcessings.SingleAsync(x => x.WarehouseEventId == fact.Id)).ProcessedAtUtc);
            }
            var updated = Value(await checker.ExecuteAsync(assembly.Id, "manager"));
            Assert.Equal(approved.Revision, updated.Revision);
            Assert.True(updated.RouteRevision > approved.RouteRevision);
            Assert.NotEqual(approved.CoverageHash, updated.CoverageHash);
            Assert.Equal(6m, Assert.Single(updated.CoverageRows).PickableQuantity);
            Assert.Equal(4m, Assert.Single(updated.CoverageRows).ShortageQuantity);
            var repeatedCheck = Value(await checker.ExecuteAsync(assembly.Id, "manager", clientRequestId: reviewId));
            Assert.Equal(updated.CoverageHash, repeatedCheck.CoverageHash);
            approved = updated;
        }
        var fresh = stale with
        {
            RequestId = Guid.NewGuid(), ExpectedRevision = approved.Revision,
            ReviewedCoverageHash = approved.CoverageHash
        };
        Error(await close.ExecuteAsync(fresh with { ReviewedCoverageHash = null }), OperationErrorType.Conflict);
        var closed = Value(await close.ExecuteAsync(fresh));
        Assert.Equal(closed, Value(await close.ExecuteAsync(fresh)));
        Error(await close.ExecuteAsync(fresh with { ReviewedCoverageHash = new string('A', 64) }), OperationErrorType.Conflict);
        await using var final = database.CreateDbContext();
        Assert.Empty(await final.InventoryMovements.Where(x =>
            x.RecorderId == assembly.Id).ToArrayAsync());
        var closure = Assert.Single(await final.PickingClosures.Where(x =>
            x.PickingAssemblyId == assembly.Id).ToArrayAsync());
        var storedCoverage = JsonNode.Parse(closure.ShortagesSnapshotJson)!;
        Assert.Equal(3, storedCoverage["Version"]!.GetValue<int>());
        Assert.Equal(approved.CoverageHash, storedCoverage["CoverageHash"]!.GetValue<string>());
        var historical = Value(await PickingReplenishments(database, permission).ExecuteAsync(assembly.Id, UserId));
        Assert.Equal(closure.ClosedAtUtc, historical.SnapshotAtUtc);
        var pickable = historical.PickableBySku[sku.Id];
        Assert.Equal(stockArrives ? 6m : 10m, pickable);
        Assert.Equal(10m - pickable, historical.ShortageBySku[sku.Id]);
        Assert.Equal(0m, Assert.Single(historical.Work.Skus).ConfirmedQuantity);
        Assert.Equal(stockArrives ? 4m : 0m, historical.Deficits.Sum(x => x.Quantity));
        var allocation = await final.PickingAllocations.SingleAsync(x =>
            x.PickingAssemblyId == assembly.Id);
        Assert.Equal(0m, allocation.Quantity);
        Assert.Single(await final.ShippingExchangeTargets.Where(x =>
            x.PickingAssemblyId == assembly.Id).ToArrayAsync());
        Assert.False(await final.PickingRouteReservations.AnyAsync(x => x.PickingAssemblyId == assembly.Id));
        var balance = await final.InventoryBalances.SingleAsync(x => x.StorageLocationId == location.Id);
        Assert.Equal(stockArrives ? 6m : 10m, balance.Quantity);
        Value(balance.Adjust(10, DateTimeOffset.UtcNow));
        await final.SaveChangesAsync();
        var afterStockChange = Value(await PickingReplenishments(database, permission).ExecuteAsync(assembly.Id, UserId));
        Assert.Equal(pickable, afterStockChange.PickableBySku[sku.Id]);
        Assert.Equal(10m - pickable, afterStockChange.ShortageBySku[sku.Id]);
    }

    [Fact]
    public async Task Missing_basis_rows_block_closure_before_stock_posting()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Unbuildable exchange" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Picked SKU" };
        var zone = Zone(warehouse.Id, "STOCK", ZoneType.Storage);
        var location = Location(warehouse.Id, zone, 1);
        var sourceId = Guid.NewGuid();
        var sourceSnapshot = Source(sourceId, warehouse.Id, sku.Id,
            Guid.NewGuid(), includeBasis: false);
        var source = Value(ShippingOrder.Create(SourceImport(sourceSnapshot,
            ShippingOrderStatus.Prepared), DateTimeOffset.UtcNow));
        Success(source.ApplyCurrentSource(SourceImport(sourceSnapshot,
            ShippingOrderStatus.ReadyForPicking), DateTimeOffset.UtcNow));
        Success(source.RecordSourceCheck(sourceSnapshot.RawDocumentJson, null,
            DateTimeOffset.UtcNow));
        var assembly = PickingAssembly(warehouse.Id, UserId);
        Value(assembly.AttachSource(sourceId, sourceSnapshot.RawDocumentJson,
            new Dictionary<Guid, decimal> { [sku.Id] = 10 }, UserId,
            DateTimeOffset.UtcNow));
        var startedAt = DateTimeOffset.UtcNow;
        var leaseId = Guid.NewGuid();
        Success(assembly.FreezeForStart(UserId, startedAt));
        Success(assembly.ClaimStart(leaseId, startedAt, startedAt.AddMinutes(10)));
        Success(assembly.RecordSourceStartResult(leaseId, sourceId, startedAt, null));
        Success(assembly.CompleteStart(startedAt));
        var entry = Value(PickingEntry.Create(assembly.Id, warehouse.Id,
            location.Id, sku.Id, null, 10, UserId, DateTimeOffset.UtcNow));
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, location, source, assembly,
                entry, Balance(warehouse.Id, location.Id, sku.Id, 10));
            seed.Add(Value(PickingReservation.Create(entry.Id, assembly.Id,
                warehouse.Id, location.Id, sku.Id, null, 10, UserId,
                DateTimeOffset.UtcNow)));
            await seed.SaveChangesAsync();
        }
        var store = new PickingAssemblyStore(database);
        var permission = new WarehousePermission(new OperatorPermission());
        var executor = new CommandExecutor(new CommandExecutionStore(database));
        var preparation = new PreparePickingClosure(executor, store, Supply(database), TimeProvider.System);
        var replenishments = PickingReplenishments(database, permission);
        var checker = new CheckPickingClosure(store,
            new SynchronizeShippingSource(new FixedReader(sourceSnapshot),
                new ShippingSourceStore(database), TimeProvider.System),
            new FixedParser(sourceSnapshot), new AllocatePickingFact(),
            permission, TimeProvider.System, preparation, replenishments);
        var close = new ClosePickingAssembly(
            executor, store,
            checker, new AllocatePickingFact(),
            new PostInventoryMovement.Handler(new InventoryPostingStore()),
            new ShippingSourceWriter(new OneSDocumentWriter(new HttpClient())),
            permission, TimeProvider.System, replenishments, preparation);
        var request = new ClosePickingAssemblyRequest(Guid.NewGuid(), assembly.Id,
            assembly.OperationalRevision, UserId);

        Error(await close.ExecuteAsync(request), OperationErrorType.Conflict);
        await using var verify = database.CreateDbContext();
        Assert.Empty(await verify.InventoryMovements.Where(x =>
            x.RecorderId == assembly.Id).ToArrayAsync());
        Assert.False(await verify.PickingClosures.AnyAsync(x =>
            x.PickingAssemblyId == assembly.Id));
        Assert.False(await verify.ShippingExchangeTargets.AnyAsync(x =>
            x.PickingAssemblyId == assembly.Id));
        Assert.False(await verify.CommandReceipts.AnyAsync(x =>
            x.RequestId == request.RequestId));
        Assert.Equal(PickingAssemblyStatus.InProgress,
            (await verify.PickingAssemblies.SingleAsync(x => x.Id == assembly.Id)).Status);
        Assert.Equal(10, (await verify.InventoryBalances.SingleAsync(x =>
            x.StorageLocationId == location.Id)).Quantity);
    }

    private static ShippingSourceSnapshot Source(Guid sourceId, Guid warehouseId,
        Guid skuId, Guid receiverId, bool includeBasis = true)
    {
        var item = new JsonObject
        {
            ["LineNumber"] = 1, ["Номенклатура_Key"] = skuId.ToString(),
            ["Количество"] = 10, ["КоличествоУпаковок"] = 10,
            ["Действие"] = "Отгрузить", ["ЭтоУпаковочныйЛист"] = false,
            ["ЭтоСлужебнаяСтрокаПустогоУпаковочногоЛиста"] = 0
        };
        var basis = new JsonObject
        {
            ["LineNumber"] = 1, ["Номенклатура_Key"] = skuId.ToString(),
            ["Количество"] = 10, ["Распоряжение"] = Guid.NewGuid().ToString()
        };
        var raw = new JsonObject
        {
            ["Ref_Key"] = sourceId.ToString(),
            ["ОтгружаемыеТовары"] = new JsonArray(item.DeepClone()),
            ["ТоварыПоРаспоряжениям"] = includeBasis
                ? new JsonArray(basis.DeepClone()) : new JsonArray()
        }.ToJsonString();
        return new ShippingSourceSnapshot(
            RefKey: sourceId, RawDocumentJson: raw, Posted: true,
            DeletionMark: false, Number: "РО 1С", Date: DateTime.UtcNow,
            WarehouseId: warehouseId, Comment: null, RawStatus: null,
            Status: ShippingOrderStatus.ReadyForPicking, RawWarehouseOperation: null,
            WarehouseOperation: WarehouseOperation.CustomerShipment,
            ReceiverId: receiverId, RawReceiverType: null,
            ReceiverType: PartyType.Partner, RawQueue: null,
            Queue: ShippingOrderQueue.Unknown, PlannedShippingDate: null,
            DeliveryDirectionId: null,
            Items: [new ShippingSourceItem(1, skuId, "10", 10, "10", 10,
                null, ShippingOrderAction.PickUp, false, false, item.ToJsonString())],
            BasisItems: includeBasis
                ? [new ShippingSourceBasisItem(1, skuId, "10", 10,
                    null, null, basis.ToJsonString())] : []);
    }

    private static ShippingOrderImportSnapshot SourceImport(
        ShippingSourceSnapshot source, ShippingOrderStatus status) => new(
            source.RefKey, false, true, source.Number, source.Date!.Value,
            source.WarehouseId!.Value, null, status, source.Queue, null, null,
            source.WarehouseOperation, source.ReceiverId!.Value,
            source.ReceiverType!.Value,
            [new ShippingOrderItemImportSnapshot(1,
                source.Items[0].StockKeepingUnitId!.Value, 10, 10,
                ShippingOrderAction.PickUp)], []);

    private sealed class FixedReader(ShippingSourceSnapshot source)
        : IShippingSourceReader
    {
        public Task<OperationResult<ShippingSourceSnapshot>> ReadAsync(
            Guid refKey, CancellationToken ct) =>
            Task.FromResult<OperationResult<ShippingSourceSnapshot>>(source);
    }

    private sealed class FixedParser(ShippingSourceSnapshot source)
        : IShippingStoredSnapshotParser
    {
        public OperationResult<ShippingSourceSnapshot> Parse(Guid refKey,
            string storedDocumentJson) => source;

        public OperationResult<bool> UnchangedApartFromStatusAndPosting(
            Guid refKey, string originalDocumentJson,
            ShippingSourceSnapshot current) => true;
    }

    private sealed class OperatorPermission : IWarehousePermissionStore
    {
        public Task<bool> HasManagerRoleAsync(string userId, CancellationToken ct) =>
            Task.FromResult(false);

        public Task<bool> HasOperatorRoleAsync(string userId, CancellationToken ct) =>
            Task.FromResult(true);
    }

    private sealed class BothPermission : IWarehousePermissionStore
    {
        public Task<bool> HasManagerRoleAsync(string userId, CancellationToken ct) =>
            Task.FromResult(true);

        public Task<bool> HasOperatorRoleAsync(string userId, CancellationToken ct) =>
            Task.FromResult(true);
    }
}
