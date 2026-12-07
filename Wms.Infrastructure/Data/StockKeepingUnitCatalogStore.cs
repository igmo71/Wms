using Microsoft.EntityFrameworkCore;
using Wms.Application.Catalogs;
using Wms.Common;
using Wms.Domain;

namespace Wms.Data;

public sealed class StockKeepingUnitCatalogStore(IDbContextFactory<ApplicationDbContext> contextFactory)
    : ICatalogStore<StockKeepingUnit>
{
    public async Task<OperationResult> SaveAsync(IReadOnlyCollection<StockKeepingUnit> items, CancellationToken ct)
    {
        if (items.Count == 0)
            return OperationResult.Success();

        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var incomingIds = items.Select(item => item.Id).ToArray();
        var existing = await db.StockKeepingUnits
            .Where(item => incomingIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, ct);

        foreach (var item in items)
        {
            if (existing.TryGetValue(item.Id, out var stored))
                CopyImportedFields(stored, item);
            else
                db.StockKeepingUnits.Add(item);
        }

        await db.SaveChangesAsync(ct);
        return OperationResult.Success();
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
    }
}
