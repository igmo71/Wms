using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wms.Application.Authorization;
using Wms.Application.CommandExecution;
using Wms.Application.Inventory;
using Wms.Application.Inventory.Transfers;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;
using static Wms.Tests.Replenishment.ReplenishmentTestScenario;

namespace Wms.Tests.Inventory;

[Collection(SqlDatabaseCollection.Name)]
public sealed class InventoryTransferSafetyTests(SqlDatabase database)
{
    [Fact]
    public async Task Removing_second_sku_from_a_pallet_reconciles_the_sku_that_stayed()
    {
        var setup = await SeedAsync(reserveSource: true);
        var (owner, order) = ActiveAssembly(setup.Warehouse, setup.Sku, 2m);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(owner, order);
            await seed.SaveChangesAsync();
        }

        var source = await SourceAsync(setup);
        var request = Command("transfer-worker");
        var command = new ConfirmDirectTransfer(setup.Warehouse, setup.Source, source.Version,
            setup.Destination, [new(setup.OtherSku, null, 3m)]);
        var transfer = Value(await Service(database).ConfirmAsync(command, request));
        Assert.Equal(transfer, Value(await Service(database).ConfirmAsync(command, request)));

        await using var verify = database.CreateDbContext();
        var events = await verify.WarehouseEvents.Where(x => x.SourceRequestId == request.RequestId).ToArrayAsync();
        Assert.Equal(2, events.Length);
        var stayed = Assert.Single(events, x => x.StockKeepingUnitId == setup.Sku);
        Assert.Equal(transfer, stayed.ResourceId);
        var processor = EventProcessor(database);
        while (!await verify.WarehouseEventProcessings.AnyAsync(x => x.WarehouseEventId == stayed.Id
                   && x.ProcessedAtUtc != null))
            Assert.True(Value(await processor.ExecuteAsync(default)));
        var reservation = await verify.PickingRouteReservations.SingleAsync(x => x.PickingAssemblyId == owner.Id);
        Assert.Equal(setup.Source, reservation.StorageLocationId);
        Assert.Equal(2m, reservation.Quantity);
    }

    [Fact]
    public async Task One_confirmation_moves_multiple_groups_and_replays_the_same_operation()
    {
        var setup = await SeedAsync();
        var dated = new DateOnly(2024, 1, 1);
        var assembly = PickingAssembly(setup.Warehouse, "route-picker");
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(assembly,
                Value(InventoryBalance.Create(Guid.NewGuid(), setup.Warehouse, setup.Source, setup.Sku, 10m,
                    DateTimeOffset.UtcNow, dated)),
                Value(PickingRouteReservation.Create(assembly.Id, setup.Warehouse, setup.Source, setup.Sku, dated, 8m)));
            await seed.SaveChangesAsync();
        }

        var source = await SourceAsync(setup);
        var group = Assert.Single(source.Groups, x => x.ExpirationDate == dated);
        Assert.Equal(10m, group.AccountingQuantity);
        Assert.Equal(2m, group.AvailableQuantity);

        var command = new ConfirmDirectTransfer(setup.Warehouse, setup.Source, source.Version, setup.Destination,
            [new(setup.Sku, null, 2m), new(setup.Sku, dated, 2m), new(setup.OtherSku, null, 3m)]);
        var context = Command("transfer-worker");
        var service = Service(database);
        Error(await service.ConfirmAsync(command with
        {
            Lines = [new(setup.Sku, null, 2m), new(setup.Sku, dated, 3m)]
        }, Command("transfer-worker")), OperationErrorType.Conflict);

        var id = Value(await service.ConfirmAsync(command, context));
        Assert.Equal(id, Value(await service.ConfirmAsync(command with { Lines = command.Lines.Reverse().ToArray() }, context)));
        Error(await service.ConfirmAsync(command with { Lines = [new(setup.Sku, null, 1m)] }, context),
            OperationErrorType.Conflict);

        await using var verify = database.CreateDbContext();
        var movements = await verify.InventoryMovements.Where(x => x.RecorderId == id)
            .OrderBy(x => x.RecorderLineNumber).ToArrayAsync();
        Assert.Equal(3, movements.Length);
        Assert.Equal(new int?[] { 1, 2, 3 }, movements.Select(x => x.RecorderLineNumber));
        var movementIds = movements.Select(x => x.Id).ToArray();
        Assert.Equal(6, await verify.InventoryTurnovers.CountAsync(x => movementIds.Contains(x.InventoryMovementId)));
        var audit = await verify.WarehouseAuditEvents.SingleAsync(x => x.RequestId == context.RequestId);
        using var after = JsonDocument.Parse(audit.AfterValuesJson!);
        Assert.Equal(id, after.RootElement.GetProperty("InventoryTransferId").GetGuid());
        Assert.Equal(movements.Length, after.RootElement.GetProperty("LineCount").GetInt32());
        Assert.Equal(JsonSerializer.Serialize(movementIds), audit.MovementIdsJson);
        Assert.Equal(8m, (await verify.InventoryBalances.SingleAsync(x =>
            x.StorageLocationId == setup.Source && x.ExpirationDate == dated)).Quantity);
    }

    [Fact]
    public async Task A_line_that_fails_during_posting_rolls_back_the_already_prepared_line()
    {
        var setup = await SeedAsync();
        var first = new[] { setup.Sku, setup.OtherSku }.Order().First();
        var last = first == setup.Sku ? setup.OtherSku : setup.Sku;
        await using (var seed = database.CreateDbContext())
        {
            seed.Add(Balance(setup.Warehouse, setup.Destination, last, WarehouseQuantity.Maximum));
            await seed.SaveChangesAsync();
        }

        var source = await SourceAsync(setup);
        var result = await Service(database).ConfirmAsync(new(setup.Warehouse, setup.Source, source.Version,
            setup.Destination, [new(first, null, 1m), new(last, null, 1m)]), Command("transfer-worker"));
        Assert.False(result.IsSuccess);
        await using var verify = database.CreateDbContext();
        Assert.False(await verify.InventoryTransfers.AnyAsync(x => x.WarehouseId == setup.Warehouse));
        Assert.False(await verify.InventoryMovements.AnyAsync(x => x.WarehouseId == setup.Warehouse));
        Assert.False(await verify.InventoryTurnovers.AnyAsync(x => x.WarehouseId == setup.Warehouse));
        Assert.False(await verify.WarehouseEvents.AnyAsync(x => x.WarehouseId == setup.Warehouse));
        Assert.False(await verify.InventoryBalances.AnyAsync(x => x.StorageLocationId == setup.Destination
            && x.StockKeepingUnitId == first));
        Assert.Equal(5m, await verify.InventoryBalances.Where(x => x.StorageLocationId == setup.Source).SumAsync(x => x.Quantity));
    }

    [Fact]
    public async Task Restricted_destination_rejection_allows_posting_the_same_lines_to_another_cell()
    {
        var setup = await SeedAsync(mixing: false);
        var source = await SourceAsync(setup);
        var alternate = Location(setup.Warehouse, source.Location.Zone!, 3, allowsMultipleSkus: true);
        await using var verify = database.CreateDbContext();
        verify.StorageLocations.Add(alternate);
        await verify.SaveChangesAsync();

        var service = Service(database);
        var command = new ConfirmDirectTransfer(setup.Warehouse, setup.Source, source.Version, setup.Destination,
            [new(setup.Sku, null, 1m), new(setup.OtherSku, null, 2m)]);
        var rejected = await service.ConfirmAsync(command, Command("transfer-worker"));

        Assert.Equal(OperationErrorType.Conflict, Assert.IsType<TransferDestinationRejected>(rejected.Error).Type);
        Assert.False(await verify.InventoryTransfers.AnyAsync(x => x.WarehouseId == setup.Warehouse));
        Assert.False(await verify.InventoryBalances.AnyAsync(x => x.StorageLocationId == setup.Destination));

        var id = Value(await service.ConfirmAsync(command with { DestinationId = alternate.Id },
            Command("transfer-worker")));
        var movements = await verify.InventoryMovements.Where(x => x.WarehouseId == setup.Warehouse).ToArrayAsync();
        Assert.Equal(2, movements.Length);
        Assert.All(movements, movement =>
        {
            Assert.Equal(id, movement.RecorderId);
            Assert.Equal(alternate.Id, movement.DestinationStorageLocationId);
        });
        Assert.Equal(1m, Assert.Single(movements, x => x.StockKeepingUnitId == setup.Sku).Quantity);
        Assert.Equal(2m, Assert.Single(movements, x => x.StockKeepingUnitId == setup.OtherSku).Quantity);
    }

    [Fact]
    public async Task Concurrent_confirmations_with_the_same_source_snapshot_cannot_both_post()
    {
        var setup = await SeedAsync();
        var source = await SourceAsync(setup);
        var service = Service(database.WithInterceptor(new CommandLockBarrier()));
        var command = new ConfirmDirectTransfer(setup.Warehouse, setup.Source, source.Version, setup.Destination,
            [new(setup.Sku, null, 2m)]);
        var results = await Task.WhenAll(service.ConfirmAsync(command, Command("transfer-a")),
            service.ConfirmAsync(command, Command("transfer-b")));

        Assert.Single(results, x => x.IsSuccess);
        Error(results.Single(x => !x.IsSuccess), OperationErrorType.Conflict);
        await using var verify = database.CreateDbContext();
        Assert.Equal(1, await verify.InventoryMovements.CountAsync(x => x.WarehouseId == setup.Warehouse));
        Assert.Equal(5m, await verify.InventoryBalances.Where(x => x.WarehouseId == setup.Warehouse).SumAsync(x => x.Quantity));
    }

    private async Task<(Guid Warehouse, Guid Source, Guid Destination, Guid Sku, Guid OtherSku)> SeedAsync(
        bool mixing = true, bool reserveSource = false)
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "Transfer stock");
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Unlabelled SKU" };
        var otherSku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Second SKU" };
        var zone = Zone(warehouse.Id, "TR", ZoneType.Storage);
        var sourceZone = reserveSource ? Zone(warehouse.Id, "RES", ZoneType.Reserve) : zone;
        var source = Location(warehouse.Id, sourceZone, 1, allowsMultipleSkus: true);
        var destination = Location(warehouse.Id, zone, 2, allowsMultipleSkus: mixing);
        await using var db = database.CreateDbContext();
        db.AddRange(warehouse, sku, otherSku, zone, source, destination,
            Balance(warehouse.Id, source.Id, sku.Id, 2m), Balance(warehouse.Id, source.Id, otherSku.Id, 3m));
        if (reserveSource) db.Add(sourceZone);
        await db.SaveChangesAsync();
        return (warehouse.Id, source.Id, destination.Id, sku.Id, otherSku.Id);
    }

    private async Task<TransferSource> SourceAsync(
        (Guid Warehouse, Guid Source, Guid Destination, Guid Sku, Guid OtherSku) setup)
    {
        var queries = new TransferInventoryQueries(new InventoryTransferQueryStore(database), Permission());
        return Value(await queries.GetSourceAsync(setup.Warehouse, setup.Source, "transfer-worker"));
    }

    private static TransferInventoryCommands Service(IDbContextFactory<ApplicationDbContext> factory) =>
        new(new CommandExecutor(new CommandExecutionStore(factory)), new InventoryTransferStore(),
            new PostInventoryMovement.Handler(new InventoryPostingStore()), Permission(), TimeProvider.System);

    private static WarehousePermission Permission() => new(new TransferPermission());

    private sealed class TransferPermission : IWarehousePermissionStore
    {
        public Task<bool> HasManagerRoleAsync(string userId, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> HasOperatorRoleAsync(string userId, CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class CommandLockBarrier : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!_ready.Task.IsCompleted && command.CommandText.Contains("[StorageLocations] WITH (UPDLOCK, HOLDLOCK)",
                    StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref _arrivals) == 2)
                    _ready.TrySetResult();
                await _ready.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            }
            return result;
        }
    }
}
