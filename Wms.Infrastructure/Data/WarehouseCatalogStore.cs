using Microsoft.EntityFrameworkCore;
using Wms.Application.Catalogs;
using Wms.Common;
using Wms.Domain;

namespace Wms.Data;

internal sealed class WarehouseCatalogStore(IDbContextFactory<ApplicationDbContext> contextFactory)
    : ICatalogStore<Warehouse>
{
    public async Task<OperationResult> SaveAsync(IReadOnlyCollection<Warehouse> items, CancellationToken ct)
    {
        foreach (var item in items)
        {
            await using var db = await contextFactory.CreateDbContextAsync(ct);
            var stored = await db.Warehouses.FirstOrDefaultAsync(warehouse => warehouse.Id == item.Id, ct);
            if (stored is null)
            {
                db.Warehouses.Add(item);
            }
            else
            {
                var activityChanged = stored.DeletionMark != item.DeletionMark;
                stored.Name = item.Name;
                stored.DeletionMark = item.DeletionMark;

                if (activityChanged)
                {
                    var locations = await db.StorageLocations
                        .Where(location => location.WarehouseId == stored.Id)
                        .ToListAsync(ct);
                    foreach (var location in locations)
                        location.AdvanceOperationalRevision();
                }
            }

            var saved = await ApplicationPersistence.SaveChangesAsync(db, ct);
            if (!saved.IsSuccess)
                return saved;
        }

        return OperationResult.Success();
    }
}
