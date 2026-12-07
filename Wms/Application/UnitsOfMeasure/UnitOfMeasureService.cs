using Microsoft.EntityFrameworkCore;
using Wms.Data;
using Wms.Domain;

namespace Wms.Application.UnitsOfMeasure;

public class UnitOfMeasureService(IDbContextFactory<ApplicationDbContext> dbContextFactory)
{
    public async Task CreateOrUpdateAsync(UnitOfMeasure item, CancellationToken ct = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var exists = await dbContext.UnitsOfMeasure.AnyAsync(x => x.Id == item.Id, ct);

        if (exists)
            dbContext.UnitsOfMeasure.Update(item);
        else
            dbContext.UnitsOfMeasure.Add(item);

        await dbContext.SaveChangesAsync(ct);
    }

    public async Task CreateOrUpdateBatchAsync(
        IReadOnlyCollection<UnitOfMeasure> items,
        CancellationToken ct = default)
    {
        if (items.Count == 0)
        {
            return;
        }

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var incomingIds = items.Select(x => x.Id).ToList();
        var existingIds = await dbContext.UnitsOfMeasure
            .Where(x => incomingIds.Contains(x.Id))
            .Select(x => x.Id)
            .ToHashSetAsync(ct);

        foreach (var item in items)
        {
            if (existingIds.Contains(item.Id))
            {
                dbContext.UnitsOfMeasure.Update(item);
            }
            else
            {
                dbContext.UnitsOfMeasure.Add(item);
            }
        }

        await dbContext.SaveChangesAsync(ct);
    }
}
