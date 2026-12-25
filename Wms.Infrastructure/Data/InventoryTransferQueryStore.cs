using Microsoft.EntityFrameworkCore;
using Wms.Application.Inventory.Transfers;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.Infrastructure.Data;

namespace Wms.Data;

public sealed class InventoryTransferQueryStore(IDbContextFactory<ApplicationDbContext> factory)
    : IInventoryTransferQueryStore
{
    public async Task<TransferSource?> ReadSourceAsync(Guid warehouseId, Guid locationId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var location = await db.StorageLocations.AsNoTracking().Include(x => x.Zone)
            .SingleOrDefaultAsync(x => x.Id == locationId && x.WarehouseId == warehouseId && x.Warehouse!.IsActive && !x.Warehouse.DeletionMark && x.Warehouse.Type == WarehouseType.Addressed
                && !x.IsFolder && !x.DeletionMark && x.Zone!.WarehouseId == warehouseId && !x.Zone.DeletionMark
                && (x.Zone.Type == ZoneType.Storage || x.Zone.Type == ZoneType.Reserve), ct);
        return location is null ? null : new TransferSource(location, await ReadGroupsAsync(db, warehouseId, locationId, ct));
    }

    internal static async Task<IReadOnlyList<TransferStockGroup>> ReadGroupsAsync(ApplicationDbContext db,
        Guid warehouseId, Guid locationId, CancellationToken ct)
    {
        var skus = await db.StockKeepingUnits.AsNoTracking().Include(x => x.BaseUnitOfMeasure)
            .Where(x => !x.DeletionMark && db.InventoryBalances.Any(b => b.WarehouseId == warehouseId
                && b.StorageLocationId == locationId && b.StockKeepingUnitId == x.Id && b.Quantity > 0))
            .ToDictionaryAsync(x => x.Id, ct);
        var stock = await StockAvailabilityStore.ReadSkusAsync(db, warehouseId, skus.Keys, ct, locationId);
        return stock.Where(x => x.AccountingQuantity > 0)
            .Select(x => new TransferStockGroup(skus[x.Group.StockKeepingUnitId], x.Group.ExpirationDate,
                x.AccountingQuantity, x.AvailableQuantity))
            .OrderBy(x => x.Sku.Name).ThenBy(x => x.Sku.Code).ThenBy(x => x.Sku.Id)
            .ThenBy(x => x.ExpirationDate is null).ThenBy(x => x.ExpirationDate).ToArray();
    }

    public async Task<InventoryTransfer?> FindAsync(Guid id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.InventoryTransfers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
    }

    public async Task<TransferInventoryDetails?> GetDetailsAsync(Guid id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var transfer = await db.InventoryTransfers.AsNoTracking().Include(x => x.Warehouse)
            .SingleOrDefaultAsync(x => x.Id == id, ct);
        if (transfer is null)
            return null;

        var movements = await db.InventoryMovements.AsNoTracking()
            .Where(x => x.RecorderType == RecorderType.InventoryTransfer && x.RecorderId == id && x.PostedAtUtc != null)
            .Include(x => x.SourceStorageLocation).ThenInclude(x => x!.Zone)
            .Include(x => x.DestinationStorageLocation).ThenInclude(x => x!.Zone)
            .Include(x => x.StockKeepingUnit).ThenInclude(x => x!.BaseUnitOfMeasure)
            .OrderBy(x => x.RecorderLineNumber).ToArrayAsync(ct);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == transfer.CreatedBy, ct);
        return new(transfer, movements, user?.GetDisplayName() ?? transfer.CreatedBy);
    }
}
