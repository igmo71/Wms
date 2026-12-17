using Microsoft.EntityFrameworkCore;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class LicensePlateNumberQueries(IDbContextFactory<ApplicationDbContext> factory)
{
    public async Task<(IReadOnlyList<LicensePlateNumber> Items, int TotalBatches)> ListByBatchAsync(
        string? search, bool includeClosed, int skip, int take, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.LicensePlateNumbers.AsNoTracking();
        if (!includeClosed)
            query = query.Where(x => x.Status != LicensePlateNumberStatus.Closed);
        if (!string.IsNullOrWhiteSpace(search))
            query = query.Where(x => x.Code.Contains(search.Trim()));
        var batches = query.GroupBy(x => x.BatchId)
            .Select(group => new { BatchId = group.Key, LatestCode = group.Max(x => x.Code) });
        var total = await batches.CountAsync(ct);
        var page = batches.OrderByDescending(x => x.LatestCode)
            .Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 5));
        var items = await (
            from label in query.Include(x => x.Batch)
            join batch in page on label.BatchId equals batch.BatchId
            orderby batch.LatestCode descending, label.Code descending
            select label).ToListAsync(ct);
        return (items, total);
    }

    public async Task<IReadOnlyList<LicensePlateNumber>> GetForPrintAsync(Guid id, bool batch, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.LicensePlateNumbers.AsNoTracking().Include(x => x.Batch)
            .Where(x => batch ? x.BatchId == id : x.Id == id).OrderBy(x => x.Code).ToListAsync(ct);
    }
}
