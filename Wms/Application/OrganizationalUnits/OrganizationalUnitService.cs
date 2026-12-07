using Microsoft.EntityFrameworkCore;
using Wms.Common;
using Wms.Data;
using Wms.Domain;

namespace Wms.Application.OrganizationalUnits;

public class OrganizationalUnitService(IDbContextFactory<ApplicationDbContext> dbContextFactory)
{
    public async Task CreateOrUpdateAsync(OrganizationalUnit item, CancellationToken ct = default)
    {
        using var activity = AppTracing.StartActivity(
            "OrganizationalUnit CreateOrUpdate",
            nameof(OrganizationalUnitService));

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var exists = await dbContext.OrganizationalUnits.AnyAsync(x => x.Id == item.Id, ct);

        if (exists)
            dbContext.OrganizationalUnits.Update(item);
        else
            dbContext.OrganizationalUnits.Add(item);

        await dbContext.SaveChangesAsync(ct);
    }

    public async Task CreateOrUpdateBatchAsync(List<OrganizationalUnit> items, CancellationToken ct = default)
    {
        using var activity = AppTracing.StartActivity(
            "OrganizationalUnit CreateOrUpdateBatch",
            nameof(OrganizationalUnitService));

        if (items.Count == 0)
            return;

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var incomingIds = items.Select(x => x.Id).ToList();
        var existingIds = await dbContext.OrganizationalUnits
            .Where(x => incomingIds.Contains(x.Id))
            .Select(x => x.Id)
            .ToHashSetAsync(ct);

        foreach (var item in items)
        {
            if (existingIds.Contains(item.Id))
                dbContext.OrganizationalUnits.Update(item);
            else
                dbContext.OrganizationalUnits.Add(item);
        }

        await dbContext.SaveChangesAsync(ct);
    }
}
