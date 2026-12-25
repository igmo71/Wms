using Microsoft.EntityFrameworkCore;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

internal static class WarehouseQueryExtensions
{
    internal static IQueryable<Warehouse> Addressed(this IQueryable<Warehouse> warehouses) =>
        warehouses.Where(x => x.IsActive && !x.DeletionMark && x.Type == WarehouseType.Addressed);
}

public sealed class WarehouseQueries(IDbContextFactory<ApplicationDbContext> dbContextFactory)
{
    public async Task<bool> IsAddressedAsync(Guid warehouseId, CancellationToken ct)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct);
        return await db.Warehouses.Addressed().AnyAsync(x => x.Id == warehouseId, ct);
    }

    public async Task<bool> AllowsMobileDocumentAsync(Guid? orderId, Guid? assemblyId, Guid? taskId,
        Guid? countId, CancellationToken ct)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct);
        var owners = orderId.HasValue ? db.ReceivingOrders.Where(x => x.Id == orderId).Select(x => x.WarehouseId)
            : assemblyId.HasValue ? db.PickingAssemblies.Where(x => x.Id == assemblyId).Select(x => x.WarehouseId)
            : taskId.HasValue ? db.ReplenishmentTasks.Where(x => x.Id == taskId).Select(x => x.WarehouseId)
            : db.InventoryCounts.Where(x => x.Id == countId).Select(x => x.WarehouseId);

        // A missing document is handled by the use case, including replay of an already deleted draft.
        var addressed = db.Warehouses.Addressed();
        return await owners.AllAsync(id => addressed.Any(w => w.Id == id), ct);
    }

    public async Task<Warehouse?> GetDefaultAsync(string userId, CancellationToken ct = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);
        return await dbContext.Users.AsNoTracking()
            .Where(user => user.Id == userId && user.DefaultWarehouse != null
                && user.DefaultWarehouse.IsActive && !user.DefaultWarehouse.DeletionMark)
            .Select(user => user.DefaultWarehouse)
            .SingleOrDefaultAsync(ct);
    }

    public async Task<Warehouse?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var result = await dbContext.Warehouses
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        return result;
    }

    public Task<ListResult<Warehouse>> ListAsync(ListQuery listQuery, CancellationToken ct = default) =>
        ListCoreAsync(listQuery, false, null, ct);

    public Task<ListResult<Warehouse>> ListAvailableAsync(ListQuery query, CancellationToken ct = default) =>
        ListCoreAsync(query, true, null, ct);

    public Task<ListResult<Warehouse>> ListAddressedAsync(ListQuery query, CancellationToken ct = default) =>
        ListCoreAsync(query, true, WarehouseType.Addressed, ct);

    private async Task<ListResult<Warehouse>> ListCoreAsync(
        ListQuery listQuery, bool availableOnly, WarehouseType? type, CancellationToken ct)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        IQueryable<Warehouse> query = dbContext.Warehouses
                .AsNoTracking();

        if (availableOnly)
            query = query.Where(x => x.IsActive && !x.DeletionMark && x.Type != null);
        if (type.HasValue)
            query = query.Where(x => x.Type == type);
        if (listQuery.ExcludeDeleted && !availableOnly)
            query = query.Where(x => x.DeletionMark == false);

        query = ApplySearch(query, listQuery.SearchString);

        int totalItems = await query.CountAsync(ct);

        query = ApplySorting(query, listQuery.SortBy, listQuery.SortDescending);

        var items = await query
            .Skip(listQuery.Skip)
            .Take(listQuery.Take)
            .ToListAsync(ct);

        return new ListResult<Warehouse>
        {
            Items = items,
            TotalItems = totalItems
        };
    }

    private static IQueryable<Warehouse> ApplySearch(IQueryable<Warehouse> query, string? searchString)
    {
        if (!string.IsNullOrWhiteSpace(searchString))
        {
            query = query.Where(x => x.Name!.Contains(searchString));
        }

        return query;
    }

    private static IQueryable<Warehouse> ApplySorting(IQueryable<Warehouse> query, string? sortBy, bool sortDescending)
    {
        return sortBy switch
        {
            "Name" => sortDescending ? query.OrderByDescending(x => x.Name) : query.OrderBy(x => x.Name),
            _ => query.OrderByDescending(x => x.Name),
        };
    }
}
