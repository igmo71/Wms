using Microsoft.EntityFrameworkCore;
using Wms.Application.WarehouseQueues;
using Wms.Domain;

namespace Wms.Data;

internal sealed class WarehouseQueueWorkspaceStore(IDbContextFactory<ApplicationDbContext> contextFactory)
    : IWarehouseQueueWorkspaceStore
{
    public async Task<WarehouseQueueUserWarehouse?> ReadDefaultWarehouseAsync(string userId, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        return await context.Users.AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => new WarehouseQueueUserWarehouse(user.DefaultWarehouseId, user.DefaultWarehouse,
                user.LockoutEnabled ? user.LockoutEnd : null))
            .SingleOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<Warehouse>> ReadActiveWarehousesAsync(CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        return await context.Warehouses.AsNoTracking()
            .Where(warehouse => warehouse.IsActive && !warehouse.DeletionMark && warehouse.Type != null)
            .OrderBy(warehouse => warehouse.Name).ThenBy(warehouse => warehouse.Id)
            .ToArrayAsync(ct);
    }
}
