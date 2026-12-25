using Microsoft.EntityFrameworkCore;
using Wms.Application.Catalogs;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

internal sealed class WarehouseCatalogStore(IDbContextFactory<ApplicationDbContext> contextFactory)
    : ICatalogStore<Warehouse>
{
    public async Task<OperationResult> SaveAsync(IReadOnlyCollection<Warehouse> items, CancellationToken ct)
    {
        foreach (var item in items)
        {
            await using var db = await contextFactory.CreateDbContextAsync(ct);
            var previous = await db.Warehouses.AsNoTracking().Where(x => x.Id == item.Id)
                .Select(x => (bool?)x.DeletionMark).SingleOrDefaultAsync(ct);
            if (previous is null)
            {
                db.Warehouses.Add(item);
            }
            else
            {
                IReadOnlyDictionary<Guid, StorageLocation> locations = new Dictionary<Guid, StorageLocation>();
                if (previous != item.DeletionMark)
                {
                    var scope = await InventoryLocationLock.AcquireScopeAsync(db, x => x.WarehouseId == item.Id, ct);
                    if (!scope.IsSuccess) return scope.Error!;
                    locations = scope.Value!;
                }
                var stored = await db.Warehouses.SingleAsync(x => x.Id == item.Id, ct);
                stored.Name = item.Name;
                if (previous != item.DeletionMark && stored.DeletionMark != item.DeletionMark)
                {
                    stored.DeletionMark = item.DeletionMark;
                    foreach (var location in locations.Values)
                        location.AdvanceOperationalRevision();
                    var pickingLocations = locations.Values.Where(x => !x.IsFolder
                            && x.Zone?.Type is ZoneType.Storage or ZoneType.Reserve)
                        .Select(x => x.Id).ToArray();
                    await WarehouseEventStore.StageLocationFactsAsync(db, "warehouse.activity.changed", item.Id,
                        pickingLocations, ct);
                }
            }

            var saved = await ApplicationPersistence.SaveChangesAndCommitAsync(db, ct);
            if (!saved.IsSuccess)
                return saved;
        }

        return OperationResult.Success();
    }
}
