using Microsoft.EntityFrameworkCore;
using Wms.Application.Catalogs;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class WarehouseCatalogStore(IDbContextFactory<ApplicationDbContext> contextFactory)
    : ICatalogStore<Warehouse>
{
    public async Task<OperationResult> SaveAsync(IReadOnlyCollection<Warehouse> items, CancellationToken ct)
    {
        foreach (var item in items)
        {
            await using var db = await contextFactory.CreateDbContextAsync(ct);
            var stored = await db.Warehouses.SingleOrDefaultAsync(x => x.Id == item.Id, ct);
            if (stored is null)
            {
                db.Warehouses.Add(new Warehouse
                {
                    Id = item.Id,
                    Name = item.Name,
                    DeletionMark = item.DeletionMark
                });
            }
            else
            {
                stored.Name = item.Name;
                if (stored.DeletionMark != item.DeletionMark)
                {
                    var scope = await InventoryLocationLock.AcquireScopeAsync(db, x => x.WarehouseId == item.Id, ct);
                    if (!scope.IsSuccess) return scope.Error!;
                    var locations = scope.Value!;
                    stored.DeletionMark = item.DeletionMark;
                    await InvalidateLocationsAsync(db, item.Id, locations.Values, "warehouse-catalog", ct);
                }
            }

            var saved = await ApplicationPersistence.SaveChangesAndCommitAsync(db, ct);
            if (!saved.IsSuccess)
                return saved;
        }

        return OperationResult.Success();
    }

    internal static async Task InvalidateLocationsAsync(ApplicationDbContext db, Guid id,
        IEnumerable<StorageLocation> locations, string actor, CancellationToken ct)
    {
        var picking = new List<Guid>();
        foreach (var location in locations)
        {
            location.AdvanceOperationalRevision();
            if (!location.IsFolder && location.Zone?.Type is ZoneType.Storage or ZoneType.Reserve)
                picking.Add(location.Id);
        }

        await WarehouseEventStore.StageLocationFactsAsync(db, "warehouse.activity.changed", id,
            picking.ToArray(), ct, actor);
    }
}
