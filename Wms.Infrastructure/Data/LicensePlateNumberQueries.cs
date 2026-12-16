using Microsoft.EntityFrameworkCore;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class LicensePlateNumberQueries(IDbContextFactory<ApplicationDbContext> factory)
{
    public async Task<(IReadOnlyList<LicensePlateNumber> Items, int Total)> ListAsync(
        string? search, bool includeClosed, int skip, int take, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.LicensePlateNumbers.AsNoTracking();
        if (!includeClosed)
            query = query.Where(x => x.Status != LicensePlateNumberStatus.Closed);
        if (!string.IsNullOrWhiteSpace(search))
            query = query.Where(x => x.Code.Contains(search.Trim()));
        var total = await query.CountAsync(ct);
        var items = await query.Include(x => x.Batch).OrderByDescending(x => x.Code)
            .Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 100)).ToListAsync(ct);
        return (items, total);
    }

    public async Task<IReadOnlyList<LicensePlateNumber>> GetForPrintAsync(Guid id, bool batch, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.LicensePlateNumbers.AsNoTracking().Include(x => x.Batch)
            .Where(x => batch ? x.BatchId == id : x.Id == id).OrderBy(x => x.Code).ToListAsync(ct);
    }
}
