using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Wms.Application.Authorization;
using Wms.Common;
using Wms.Integration.OneS;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using static Wms.Tests.Infrastructure.TestSupport;

namespace Wms.Tests.Infrastructure;

[Collection(SqlDatabaseCollection.Name)]
public sealed class WarehouseCatalogTests(SqlDatabase database)
{
    [Fact]
    public async Task Upgrade_preserves_the_two_configured_modes_and_leaves_other_warehouses_inactive()
    {
        var isolated = new SqlDatabase();
        try
        {
            await using var db = isolated.CreateDbContext();
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261225134312_AddOneCNotifications");
            var shop = Guid.Parse("B9DF4054-74A3-11E0-AB18-000C29DCD88A");
            var depot = Guid.Parse("C70E495D-E705-11EC-BAAE-00155D01D105");
            var other = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO [Warehouses] ([Id], [Name], [DeletionMark])
                VALUES ({shop}, N'Магазин', 0), ({depot}, N'Склад', 0), ({other}, N'Архив', 1)
                """);
            await migrator.MigrateAsync();
            var rows = await db.Warehouses.ToDictionaryAsync(x => x.Id);
            Assert.Equal(3, rows.Count);
            Assert.True(rows[shop].IsAvailable);
            Assert.Equal(WarehouseType.Store, rows[shop].Type);
            Assert.True(rows[depot].IsAddressed);
            Assert.False(rows[other].IsActive);
            Assert.Null(rows[other].Type);
            Assert.True(rows[other].DeletionMark);
            Assert.Equal("Архив", rows[other].Name);
        }
        finally
        {
            await isolated.DisposeAsync();
        }
    }

    [Fact]
    public async Task Import_owns_only_source_fields_and_deletion_temporarily_blocks_operations()
    {
        var store = new WarehouseCatalogStore(database);
        var source = new Warehouse { Id = Guid.NewGuid(), Name = "Склад" };
        Success(source.ConfigureOperations(true, WarehouseType.Store));
        Success(await store.SaveAsync([source], default));

        await using (var db = database.CreateDbContext())
        {
            var warehouse = await db.Warehouses.SingleAsync(x => x.Id == source.Id);
            Assert.False(warehouse.IsActive);
            Assert.Null(warehouse.Type);
            Error(warehouse.ConfigureOperations(true, null), OperationErrorType.Invalid);
            Error(warehouse.ConfigureOperations(false, (WarehouseType)99), OperationErrorType.Invalid);
            Success(warehouse.ConfigureOperations(true, WarehouseType.Addressed));
            await db.SaveChangesAsync();
        }

        source.Name = "Новое название";
        foreach (var deleted in new[] { true, false })
        {
            source.DeletionMark = deleted;
            Success(await store.SaveAsync([source], default));
            await using var verify = database.CreateDbContext();
            var warehouse = await verify.Warehouses.SingleAsync(x => x.Id == source.Id);
            Assert.Equal(source.Name, warehouse.Name);
            Assert.True(warehouse.IsActive);
            Assert.Equal(WarehouseType.Addressed, warehouse.Type);
            Assert.Equal(deleted, warehouse.DeletionMark);
            Assert.Equal(!deleted, warehouse.IsAddressed);
        }
    }

    private WarehouseSettingsService Settings() =>
        new(database, new WarehousePermission(new Roles()), new ReceivingSourceParser(), new ShippingStoredSnapshotParser());

    private sealed class Roles : IWarehousePermissionStore
    {
        public Task<bool> HasManagerRoleAsync(string userId, CancellationToken ct) => Task.FromResult(userId == "manager");
        public Task<bool> HasOperatorRoleAsync(string userId, CancellationToken ct) => Task.FromResult(true);
    }

    [Fact]
    public async Task Settings_require_manager_and_current_values_and_block_unfinished_work()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Новый" };
        await using var db = database.CreateDbContext();
        db.Add(warehouse);
        await db.SaveChangesAsync();

        var service = Settings();
        Error(await service.UpdateAsync("operator", warehouse, true, WarehouseType.Addressed), OperationErrorType.Conflict);
        Success(await service.UpdateAsync("manager", warehouse, true, WarehouseType.Addressed));
        Error(await service.UpdateAsync("manager", warehouse, true, WarehouseType.Store), OperationErrorType.Conflict);
        await db.Entry(warehouse).ReloadAsync();
        Assert.True(warehouse.IsAddressed);

        var order = Value(ReceivingOrder.CreateNew(warehouse.Id, DateTimeOffset.UtcNow));
        AssignTestReceivingOrderNumber(order);
        db.Add(order);
        await db.SaveChangesAsync();
        Error(await service.UpdateAsync("manager", warehouse, false, warehouse.Type), OperationErrorType.Conflict);
        Error(await service.UpdateAsync("manager", warehouse, true, WarehouseType.Store), OperationErrorType.Conflict);
        await db.Entry(warehouse).ReloadAsync();
        Assert.True(warehouse.IsAddressed);
    }

    [Fact]
    public async Task Stock_blocks_retyping_even_after_deactivation_and_history_survives()
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "Остатки");
        var zone = Zone(warehouse.Id, "ST", ZoneType.Storage);
        var cell = Location(warehouse.Id, zone, 1);
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Товар" };
        await using var db = database.CreateDbContext();
        db.AddRange(warehouse, zone, cell, sku, Balance(warehouse.Id, cell.Id, sku.Id, 1));
        await db.SaveChangesAsync();
        var service = Settings();
        Error(await service.UpdateAsync("manager", warehouse, true, WarehouseType.Store), OperationErrorType.Conflict);
        Success(await service.UpdateAsync("manager", warehouse, false, warehouse.Type));
        await db.Entry(warehouse).ReloadAsync();
        Assert.False(warehouse.IsActive);
        Error(await service.UpdateAsync("manager", warehouse, false, null), OperationErrorType.Conflict);
        Assert.Equal(1m, (await db.InventoryBalances.AsNoTracking().SingleAsync(x => x.WarehouseId == warehouse.Id)).Quantity);
    }

    [Fact]
    public async Task Mobile_ignores_store_inactive_and_deleted_warehouses_even_with_matching_addresses()
    {
        var depot = AddressedWarehouse(Guid.NewGuid(), "Адресный");
        var store = new Warehouse { Id = Guid.NewGuid(), Name = "Магазин" };
        Success(store.ConfigureOperations(true, WarehouseType.Store));
        var inactive = new Warehouse { Id = Guid.NewGuid() };
        var deleted = AddressedWarehouse(Guid.NewGuid(), "Удалённый");
        deleted.DeletionMark = true;
        var all = new[] { depot, store, inactive, deleted };
        await using var db = database.CreateDbContext();
        foreach (var warehouse in all)
        {
            var zone = Zone(warehouse.Id, "RC", ZoneType.Receiving);
            db.AddRange(warehouse, zone, Location(warehouse.Id, zone, 1));
        }
        await db.SaveChangesAsync();
        var warehouses = new WarehouseQueries(database);
        var visible = await warehouses.ListAddressedAsync(new ListQuery { Take = int.MaxValue });
        var ids = all.Select(x => x.Id).ToHashSet();
        Assert.Equal(depot.Id, Assert.Single(visible.Items.Where(x => ids.Contains(x.Id))).Id);
        var cells = new StorageLocationLookup(database);
        foreach (var warehouse in all)
        {
            var result = await cells.ResolveBarcodeAsync("RC1", warehouse.Id, ZoneType.Receiving);
            Assert.Equal(warehouse.Id == depot.Id, result.IsSuccess);
        }
    }

    [Fact]
    public async Task Store_transition_and_settings_recheck_mode_inside_the_write_transaction()
    {
        var warehouse = AddressedWarehouse(Guid.NewGuid(), "Очередь");
        await using var db = database.CreateDbContext();
        db.Add(warehouse);
        await db.SaveChangesAsync();
        var store = new WarehouseQueueTransitionStore(database);
        var intent = new WarehouseQueueTransitionIntent(WarehouseQueueOrderKind.Receiving, Guid.NewGuid(),
            warehouse.Id, WarehouseQueueTransitionAction.Start, Guid.NewGuid().ToString("D"),
            Guid.NewGuid().ToString("D"), Guid.NewGuid(),
            Wms.Application.CommandExecution.CommandExecutor.ComputeHash("{}"), "{}", "{}");
        var transition = Value(WarehouseQueueTransition.Create(intent, DateTimeOffset.UtcNow));
        Error(await store.SaveIntentAsync(transition, default), OperationErrorType.Conflict);
        var settings = Settings();
        Success(await settings.UpdateAsync("manager", warehouse, true, WarehouseType.Store));
        await db.Entry(warehouse).ReloadAsync();
        Value(await store.SaveIntentAsync(transition, default));
        Error(await settings.UpdateAsync("manager", warehouse, false, WarehouseType.Store), OperationErrorType.Conflict);
        Error(await settings.UpdateAsync("manager", warehouse, true, WarehouseType.Addressed), OperationErrorType.Conflict);
    }

    [Fact]
    public async Task Concurrent_change_of_type_invalidates_pending_activation()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid() };
        Success(warehouse.ConfigureOperations(false, WarehouseType.Addressed));
        await using var first = database.CreateDbContext();
        first.Warehouses.Add(warehouse);
        await first.SaveChangesAsync();

        await using var second = database.CreateDbContext();
        var copy = await second.Warehouses.SingleAsync(x => x.Id == warehouse.Id);
        Success(copy.ConfigureOperations(false, WarehouseType.Store));
        await second.SaveChangesAsync();

        Success(warehouse.ConfigureOperations(true, WarehouseType.Addressed));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => first.SaveChangesAsync());
        await first.Entry(warehouse).ReloadAsync();
        Assert.False(warehouse.IsActive);
        Assert.Equal(WarehouseType.Store, warehouse.Type);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, 99)]
    [InlineData(true, 99)]
    public async Task Database_rejects_invalid_operational_settings(bool active, int? type)
    {
        await using var db = database.CreateDbContext();
        var entry = db.Warehouses.Add(new Warehouse { Id = Guid.NewGuid() });
        entry.Property(x => x.IsActive).CurrentValue = active;
        entry.Property(x => x.Type).CurrentValue = (WarehouseType?)type;
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_Warehouses_OperationalType", error.InnerException!.Message);
    }
}
