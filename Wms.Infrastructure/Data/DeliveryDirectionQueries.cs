using Microsoft.EntityFrameworkCore;
using Wms.Domain;

namespace Wms.Data;

public sealed class DeliveryDirectionQueries(IDbContextFactory<ApplicationDbContext> dbContextFactory)
{
    public async Task<List<DeliveryDirection>> ListTreeAsync(bool includeDeleted, CancellationToken ct = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var items = await dbContext.DeliveryDirections
            .AsNoTracking()
            .Where(x => includeDeleted || !x.DeletionMark)
            .ToListAsync(ct);

        return items;
    }
}
