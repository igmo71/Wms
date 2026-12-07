using Microsoft.EntityFrameworkCore;
using Wms.Common;
using Wms.Data;
using Wms.Domain;

namespace Wms.Application.Partners;

public class PartnerService(IDbContextFactory<ApplicationDbContext> dbContextFactory)
{
    public async Task CreateOrUpdateAsync(Partner item, CancellationToken ct = default)
    {
        using var activity = AppTracing.StartActivity("Partner CreateOrUpdate", nameof(PartnerService));

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var exists = await dbContext.Partners.AnyAsync(x => x.Id == item.Id, ct);

        if (exists)
            dbContext.Partners.Update(item);
        else
            dbContext.Partners.Add(item);

        await dbContext.SaveChangesAsync(ct);
    }

    public async Task CreateOrUpdateBatchAsync(List<Partner> items, CancellationToken ct = default)
    {
        using var activity = AppTracing.StartActivity("Partner CreateOrUpdateBatch", nameof(PartnerService));

        if (items.Count == 0)
            return;

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var incomingIds = items.Select(x => x.Id).ToList();
        var existingIds = await dbContext.Partners
            .Where(x => incomingIds.Contains(x.Id))
            .Select(x => x.Id)
            .ToHashSetAsync(ct);

        foreach (var item in items)
        {
            if (existingIds.Contains(item.Id))
                dbContext.Partners.Update(item);
            else
                dbContext.Partners.Add(item);
        }

        await dbContext.SaveChangesAsync(ct);
    }
}
