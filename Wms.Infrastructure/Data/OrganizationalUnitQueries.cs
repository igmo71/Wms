using Microsoft.EntityFrameworkCore;
using Wms.Common;
using Wms.Domain;

namespace Wms.Data;

public sealed class OrganizationalUnitQueries(IDbContextFactory<ApplicationDbContext> dbContextFactory)
{
    public async Task<ListResult<OrganizationalUnit>> ListAsync(
        ListQuery listQuery,
        CancellationToken ct = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        IQueryable<OrganizationalUnit> query = dbContext.OrganizationalUnits.AsNoTracking();

        if (listQuery.ExcludeDeleted)
            query = query.Where(x => !x.DeletionMark);

        if (!string.IsNullOrWhiteSpace(listQuery.SearchString))
            query = query.Where(x => x.Name!.Contains(listQuery.SearchString));

        var totalItems = await query.CountAsync(ct);

        query = listQuery.SortBy switch
        {
            "Code" => listQuery.SortDescending
                ? query.OrderByDescending(x => x.Code)
                : query.OrderBy(x => x.Code),
            "Name" => listQuery.SortDescending
                ? query.OrderByDescending(x => x.Name)
                : query.OrderBy(x => x.Name),
            _ => query.OrderBy(x => x.Name)
        };

        var items = await query
            .Skip(listQuery.Skip)
            .Take(listQuery.Take)
            .ToListAsync(ct);

        return new ListResult<OrganizationalUnit>
        {
            Items = items,
            TotalItems = totalItems
        };
    }
}
