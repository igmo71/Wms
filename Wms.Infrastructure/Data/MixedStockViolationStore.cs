using Microsoft.EntityFrameworkCore;
using Wms.Application.Reports;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class MixedStockViolationStore(IDbContextFactory<ApplicationDbContext> contextFactory)
    : IMixedStockViolationStore
{
    public async Task<IReadOnlyList<MixedStockViolation>> ReadAsync(Guid warehouseId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var occupiedPairs = db.InventoryBalances.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && x.Quantity != 0
                && x.StorageLocation != null
                && !x.StorageLocation.IsFolder
                && !x.StorageLocation.AllowsMultipleSkus
                && x.StorageLocation.Zone != null
                && (x.StorageLocation.Zone.Type == ZoneType.Storage
                    || x.StorageLocation.Zone.Type == ZoneType.Reserve))
            .Select(x => new
            {
                x.StorageLocationId, x.StockKeepingUnitId,
                Address = x.StorageLocation!.Code
            })
            .Distinct();

        var violations = await occupiedPairs
            .GroupBy(x => new { x.StorageLocationId, x.Address })
            .Where(group => group.Count() > 1)
            .Select(group => new MixedStockViolation(
                group.Key.StorageLocationId, group.Key.Address, group.Count()))
            .ToArrayAsync(ct);
        return violations.OrderBy(x => x.Address, StringComparer.Ordinal).ToArray();
    }
}
