using Microsoft.EntityFrameworkCore;
using Wms.Data;
using Wms.Domain;

namespace Wms.Application.DeliveryDirections;

public class DeliveryDirectionService(IDbContextFactory<ApplicationDbContext> dbContextFactory)
{
    internal async Task CreateOrUpdateAsync(DeliveryDirection item, CancellationToken ct)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var exists = await dbContext.DeliveryDirections.AnyAsync(x => x.Id == item.Id, ct);

        if (exists)
            dbContext.DeliveryDirections.Update(item);
        else
            dbContext.DeliveryDirections.Add(item);

        await dbContext.SaveChangesAsync(ct);
    }
}
