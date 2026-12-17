using Wms.Application.Reports;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Tests.Infrastructure;
using static Wms.Tests.Infrastructure.TestSupport;

namespace Wms.Tests.Inventory;

[Collection(SqlDatabaseCollection.Name)]
public sealed class CellStockStatementTests(SqlDatabase database)
{
    [Fact]
    public async Task Empty_cells_respect_expiration_groups_and_the_exclusive_end_of_the_period()
    {
        var warehouse = new Warehouse { Id = Guid.NewGuid(), Name = "Cell stock statement" };
        var zone = Zone(warehouse.Id, "STATEMENT", ZoneType.Storage);
        var mixed = Location(warehouse.Id, zone, 1);
        var neverUsed = Location(warehouse.Id, zone, 2);
        var receivedAtEnd = Location(warehouse.Id, zone, 3);
        var sku = new StockKeepingUnit { Id = Guid.NewGuid(), Name = "Stock" };
        var nextDay = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);

        await using (var db = database.CreateDbContext())
        {
            db.AddRange(warehouse, zone, mixed, neverUsed, receivedAtEnd, sku);
            AddTurnover(db, mixed, sku.Id, new DateOnly(2027, 1, 1), 5m, nextDay.AddHours(-2));
            AddTurnover(db, mixed, sku.Id, new DateOnly(2027, 2, 1), -5m, nextDay.AddHours(-1));
            AddTurnover(db, receivedAtEnd, sku.Id, null, 2m, nextDay);
            await db.SaveChangesAsync();
        }

        var filter = new CellStockStatementFilter(
            warehouse.Id, new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 15), null,
            [ZoneType.Storage], [], CellStockClosingFilter.Any, CellStockStatementMode.EmptyCells);
        var store = new CellStockStatementStore(database);

        var asOfEnd = Value(await store.ReadAsync(filter, nextDay.AddDays(-1), nextDay, default));

        Assert.Equal(new[] { neverUsed.Id, receivedAtEnd.Id }, asOfEnd.EmptyCells.Select(cell => cell.Id));

        var nextDate = filter.To.AddDays(1);
        var afterEnd = Value(await store.ReadAsync(
            filter with { From = nextDate, To = nextDate }, nextDay, nextDay.AddDays(1), default));

        Assert.Equal(neverUsed.Id, Assert.Single(afterEnd.EmptyCells).Id);
    }

    private static void AddTurnover(
        ApplicationDbContext db, StorageLocation location, Guid skuId, DateOnly? expiration, decimal delta, DateTimeOffset time)
    {
        var movement = Value(InventoryMovement.Create(Guid.NewGuid(), location.WarehouseId,
            delta < 0 ? location.Id : null, delta > 0 ? location.Id : null, skuId, Math.Abs(delta),
            time, RecorderType.Unknown, null, null, expirationDate: expiration));
        Success(movement.Post(time));
        var turnover = Value(InventoryTurnover.Create(Guid.NewGuid(), location.WarehouseId, location.Id,
            skuId, new InventoryBalanceChange(0m, delta, delta), time, movement.Id, expiration));
        db.AddRange(movement, turnover);
    }
}