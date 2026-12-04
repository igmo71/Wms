using System.Data.Common;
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

namespace Wms.Tests.Inventory;

[Collection(SqlDatabaseCollection.Name)]
public sealed class InventoryTransferSafetyTests(SqlDatabase database)
{
    [Fact]
    public async Task Transfer_preserves_exact_expiration_group_and_its_reservation()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Reserved transfer stock" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Reserved transfer SKU" };
        var picking = Zone(warehouse.Id, "TR", ZoneType.Storage);
        var reserve = Zone(warehouse.Id, "RS", ZoneType.Reserve);
        var source = Location(warehouse.Id, picking, 1);
        var destination = Location(warehouse.Id, reserve, 1);
        var assembly = PickingAssembly(warehouse.Id, "route-picker");
        var expiration = new DateOnly(2024, 1, 1);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, picking, reserve, source, destination, assembly,
                Balance(warehouse.Id, source.Id, sku.Id, 3m),
                Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, source.Id, sku.Id, 10m,
                    DateTimeOffset.UtcNow, expiration)),
                Value(PickingRouteReservation.Create(assembly.Id, warehouse.Id, source.Id, sku.Id, expiration, 8m)));
            await seed.SaveChangesAsync();
        }

        var commands = TransferService(database);
        var transfer = Value(await commands.CreateDirectAsync(warehouse.Id, Command("transfer-worker")));
        var queries = new TransferInventoryQueries(new InventoryTransferQueryStore(database), Permission());
        var groups = Value(await queries.GetPhysicalSourceGroupsAsync(transfer, source.Id,
            "transfer-worker", sku.Id));
        Assert.Equal(2m, Assert.Single(groups, group => group.ExpirationDate == expiration).AvailableQuantity);
        Assert.Equal(3m, Assert.Single(groups, group => group.ExpirationDate is null).AvailableQuantity);

        var move = new MoveDirectTransferCommand(transfer, source.Id, destination.Id, sku.Id, expiration, 2m);
        Error(await commands.MoveDirectAsync(move with { Quantity = 3m }, Command("transfer-worker")),
            OperationErrorType.Conflict);
        var context = Command("transfer-worker");
        var movementId = Value(await commands.MoveDirectAsync(move, context));
        Assert.Equal(movementId, Value(await commands.MoveDirectAsync(move, context)));
        Error(await commands.MoveDirectAsync(move with { ExpirationDate = null }, context), OperationErrorType.Conflict);

        await using var verify = database.CreateDbContext();
        var balances = await verify.InventoryBalances.Where(x => x.WarehouseId == warehouse.Id).ToListAsync();
        Assert.Equal(8m, Assert.Single(balances, x => x.StorageLocationId == source.Id
            && x.ExpirationDate == expiration).Quantity);
        Assert.Equal(3m, Assert.Single(balances, x => x.ExpirationDate is null).Quantity);
        Assert.Equal(2m, Assert.Single(balances, x => x.StorageLocationId == destination.Id
            && x.ExpirationDate == expiration).Quantity);
        Assert.Equal(expiration, Assert.Single(await verify.InventoryMovements
            .Where(x => x.RecorderId == transfer).ToArrayAsync()).ExpirationDate);
        Assert.Equal(2, await verify.InventoryTurnovers.CountAsync(x => x.InventoryMovementId == movementId));
        Assert.Equal(1, await verify.WarehouseAuditEvents.CountAsync(x => x.RequestId == context.RequestId));
    }

    [Fact]
    public async Task Concurrent_transfers_cannot_withdraw_the_same_stock_twice()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Transfer race" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Transfer SKU" };
        var zone = Zone(warehouse.Id, "TR", ZoneType.Storage);
        var source = Location(warehouse.Id, zone, 1);
        var firstDestination = Location(warehouse.Id, zone, 2);
        var secondDestination = Location(warehouse.Id, zone, 3);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, sku, zone, source, firstDestination, secondDestination,
                Balance(warehouse.Id, source.Id, sku.Id, 1m));
            await seed.SaveChangesAsync();
        }

        var commands = TransferService(database);
        var firstTransfer = Value(await commands.CreateDirectAsync(warehouse.Id, Command("transfer-a")));
        var secondTransfer = Value(await commands.CreateDirectAsync(warehouse.Id, Command("transfer-b")));
        var racing = TransferService(database.WithInterceptor(new CommandLockBarrier("StorageLocations")));
        var results = await Task.WhenAll(
            racing.MoveDirectAsync(new(firstTransfer, source.Id, firstDestination.Id, sku.Id, null, 1m), Command("transfer-a")),
            racing.MoveDirectAsync(new(secondTransfer, source.Id, secondDestination.Id, sku.Id, null, 1m), Command("transfer-b")));

        Assert.Single(results, result => result.IsSuccess);
        Error(results.Single(result => !result.IsSuccess), OperationErrorType.Conflict);
        await using var verify = database.CreateDbContext();
        var balances = await verify.InventoryBalances.Where(x => x.WarehouseId == warehouse.Id).ToListAsync();
        Assert.DoesNotContain(balances, balance => balance.Quantity < 0);
        Assert.Equal(1m, balances.Sum(balance => balance.Quantity));
        Assert.Equal(1, await verify.InventoryMovements.CountAsync(x =>
            (x.RecorderId == firstTransfer || x.RecorderId == secondTransfer) && x.PostedAtUtc != null));
    }

    [Fact]
    public async Task Concurrent_transfers_cannot_mix_distinct_skus_in_restricted_location()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Destination race" };
        var firstSku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "First SKU" };
        var secondSku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Second SKU" };
        var zone = Zone(warehouse.Id, "RM", ZoneType.Storage);
        var firstSource = Location(warehouse.Id, zone, 1);
        var secondSource = Location(warehouse.Id, zone, 2);
        var destination = Location(warehouse.Id, zone, 3);
        await using (var seed = database.CreateDbContext())
        {
            seed.AddRange(warehouse, firstSku, secondSku, zone, firstSource, secondSource, destination,
                Balance(warehouse.Id, firstSource.Id, firstSku.Id, 1m),
                Balance(warehouse.Id, secondSource.Id, secondSku.Id, 1m));
            await seed.SaveChangesAsync();
        }

        var commands = TransferService(database);
        var firstTransfer = Value(await commands.CreateDirectAsync(warehouse.Id, Command("mix-a")));
        var secondTransfer = Value(await commands.CreateDirectAsync(warehouse.Id, Command("mix-b")));
        var racing = TransferService(database.WithInterceptor(new CommandLockBarrier("StorageLocations")));
        var results = await Task.WhenAll(
            racing.MoveDirectAsync(new(firstTransfer, firstSource.Id, destination.Id, firstSku.Id, null, 1m), Command("mix-a")),
            racing.MoveDirectAsync(new(secondTransfer, secondSource.Id, destination.Id, secondSku.Id, null, 1m), Command("mix-b")));

        Assert.Single(results, result => result.IsSuccess);
        Error(results.Single(result => !result.IsSuccess), OperationErrorType.Conflict);
        await using var verify = database.CreateDbContext();
        var destinationBalances = await verify.InventoryBalances
            .Where(x => x.StorageLocationId == destination.Id && x.Quantity != 0).ToListAsync();
        Assert.Equal(1m, Assert.Single(destinationBalances).Quantity);
        Assert.Equal(2m, await verify.InventoryBalances.Where(x => x.WarehouseId == warehouse.Id).SumAsync(x => x.Quantity));
    }

    [Fact]
    public async Task Concurrent_transit_opens_share_the_assignment_and_reuse_it_after_completion()
    {
        var (warehouseId, sourceId, destinationId, skuId, userId) = await SeedTransitAsync();
        var racing = TransferService(database.WithInterceptor(new CommandLockBarrier("Warehouses")));
        var opened = await Task.WhenAll(racing.OpenTransitAsync(warehouseId, Command(userId)),
            racing.OpenTransitAsync(warehouseId, Command(userId)));
        var firstId = Value(opened[0]);
        Assert.Equal(firstId, Value(opened[1]));

        var commands = TransferService(database);
        var expiration = new DateOnly(2024, 1, 1);
        Value(await commands.LoadTransitAsync(new(firstId, sourceId, skuId, expiration, 2m), Command(userId)));
        Value(await commands.UnloadTransitAsync(new(firstId, destinationId, skuId, expiration, 1m), Command(userId)));
        Error(await commands.CompleteAsync(firstId, Command(userId)), OperationErrorType.Conflict);
        Value(await commands.UnloadTransitAsync(new(firstId, destinationId, skuId, expiration, 1m), Command(userId)));
        Value(await commands.CompleteAsync(firstId, Command(userId)));
        var secondId = Value(await commands.OpenTransitAsync(warehouseId, Command(userId)));
        Assert.NotEqual(firstId, secondId);
        Value(await commands.LoadTransitAsync(new(secondId, sourceId, skuId, expiration, 1m), Command(userId)));

        var queries = new TransferInventoryQueries(new InventoryTransferQueryStore(database), Permission());
        Assert.Empty(Value(await queries.GetDetailsAsync(firstId, userId)).TransitBalances);
        Assert.Equal(1m, Assert.Single(Value(await queries.GetDetailsAsync(secondId, "transfer-manager",
            allowManager: true)).TransitBalances).AvailableQuantity);
        Error(await queries.GetDetailsAsync(secondId, "other-operator"), OperationErrorType.NotFound);
        Error(await queries.GetTransitSourceGroupsAsync(secondId, "other-operator"), OperationErrorType.NotFound);
        Error(await commands.CompleteAsync(secondId, Command("transfer-manager")), OperationErrorType.Conflict);

        await using var verify = database.CreateDbContext();
        Assert.Equal(1, await verify.Zones.CountAsync(x => x.WarehouseId == warehouseId && x.Type == ZoneType.Transit));
        var assignment = await verify.OperatorTransitLocations.SingleAsync(x => x.WarehouseId == warehouseId);
        var transfers = await verify.InventoryTransfers.Where(x => x.WarehouseId == warehouseId).ToListAsync();
        Assert.Equal(2, transfers.Count);
        Assert.All(transfers, transfer => Assert.Equal(assignment.StorageLocationId, transfer.TransitStorageLocationId));
        Assert.Equal(secondId, Assert.Single(transfers, x => x.Status != InventoryTransferStatus.Completed).Id);
    }

    [Fact]
    public async Task Concurrent_transit_load_and_completion_cannot_leave_stock_in_a_closed_document()
    {
        var (warehouseId, sourceId, destinationId, skuId, userId) = await SeedTransitAsync();
        var commands = TransferService(database);
        var transferId = Value(await commands.OpenTransitAsync(warehouseId, Command(userId)));
        var expiration = new DateOnly(2024, 1, 1);
        var load = new TransitTransferMovementCommand(transferId, sourceId, skuId, expiration, 1m);
        Value(await commands.LoadTransitAsync(load, Command(userId)));
        Value(await commands.UnloadTransitAsync(new(transferId, destinationId, skuId, expiration, 1m), Command(userId)));

        var racing = TransferService(database.WithInterceptor(new CommandLockBarrier("InventoryTransfers")));
        var results = await Task.WhenAll(racing.LoadTransitAsync(load, Command(userId)),
            racing.CompleteAsync(transferId, Command(userId)));
        Assert.Single(results, x => x.IsSuccess);

        await using var verify = database.CreateDbContext();
        var transfer = await verify.InventoryTransfers.SingleAsync(x => x.Id == transferId);
        var transit = await verify.InventoryBalances.SingleAsync(x => x.StorageLocationId == transfer.TransitStorageLocationId);
        Assert.Equal(results[1].IsSuccess ? InventoryTransferStatus.Completed : InventoryTransferStatus.InProgress,
            transfer.Status);
        Assert.Equal(results[1].IsSuccess ? 0m : 1m, transit.Quantity);
    }

    private async Task<(Guid WarehouseId, Guid SourceId, Guid DestinationId, Guid SkuId, string UserId)> SeedTransitAsync()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Transit warehouse" };
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Transit SKU" };
        var zone = Zone(warehouse.Id, "ST", ZoneType.Storage);
        var source = Location(warehouse.Id, zone, 1);
        var destination = Location(warehouse.Id, zone, 2);
        var user = new ApplicationUser { UserName = Guid.NewGuid().ToString("N") };
        await using var seed = database.CreateDbContext();
        seed.AddRange(warehouse, sku, zone, source, destination, user,
            Value(InventoryBalance.Create(Guid.NewGuid(), warehouse.Id, source.Id, sku.Id, 4m,
                DateTimeOffset.UtcNow, new DateOnly(2024, 1, 1))));
        await seed.SaveChangesAsync();
        return (warehouse.Id, source.Id, destination.Id, sku.Id, user.Id);
    }

    private static TransferInventoryCommands TransferService(IDbContextFactory<ApplicationDbContext> factory) =>
        new(new CommandExecutor(new CommandExecutionStore(factory)), new InventoryTransferStore(),
            new PostInventoryMovement.Handler(new InventoryPostingStore()), Permission(), TimeProvider.System);

    private static WarehousePermission Permission() => new(new TransferPermission());

    private sealed class TransferPermission : IWarehousePermissionStore
    {
        public Task<bool> HasManagerRoleAsync(string userId, CancellationToken ct) => Task.FromResult(userId == "transfer-manager");

        public Task<bool> HasOperatorRoleAsync(string userId, CancellationToken ct) => Task.FromResult(userId != "transfer-manager");
    }

    private sealed class CommandLockBarrier(string table) : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!_ready.Task.IsCompleted && command.CommandText.Contains($"[{table}] WITH (UPDLOCK, HOLDLOCK)",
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
