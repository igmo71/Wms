using Microsoft.EntityFrameworkCore;
using Wms.Common;
using Wms.Data;
using Wms.Domain;

namespace Wms.Application.StockKeepingUnits;

public class StockKeepingUnitService(IDbContextFactory<ApplicationDbContext> dbContextFactory)
{
    public async Task CreateOrUpdateAsync(StockKeepingUnit item, CancellationToken ct = default)
    {
        using var activity = AppTracing.StartActivity("StockKeepingUnit CreateOrUpdate", nameof(StockKeepingUnitService));

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var existing = await dbContext.StockKeepingUnits
            .SingleOrDefaultAsync(x => x.Id == item.Id, ct);
        if (existing is null)
            dbContext.StockKeepingUnits.Add(item);
        else
            CopyImportedFields(existing, item);

        await dbContext.SaveChangesAsync(ct);
    }

    public async Task CreateOrUpdateBatchAsync(List<StockKeepingUnit> items, CancellationToken ct = default)
    {
        using var activity = AppTracing.StartActivity("StockKeepingUnit CreateOrUpdateBatch", nameof(StockKeepingUnitService));

        if (items == null || items.Count == 0) return;

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(ct);

        var incomingIds = items.Select(x => x.Id).ToList();

        var existing = await dbContext.StockKeepingUnits
            .Where(x => incomingIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);

        foreach (var item in items)
        {
            if (existing.TryGetValue(item.Id, out var current))
                CopyImportedFields(current, item);
            else
                dbContext.StockKeepingUnits.Add(item);
        }
        await dbContext.SaveChangesAsync(ct);
    }

    private static void CopyImportedFields(StockKeepingUnit target, StockKeepingUnit source)
    {
        target.Code = source.Code;
        target.ArticleNumber = source.ArticleNumber;
        target.Name = source.Name;
        target.DeletionMark = source.DeletionMark;
        target.BaseUnitOfMeasureId = source.BaseUnitOfMeasureId;
        target.WeightKg = source.WeightKg;
        target.VolumeM3 = source.VolumeM3;
        // TracksExpirationDate belongs to WMS and is never supplied by 1C.
    }
}
