using Microsoft.EntityFrameworkCore;
using Wms.Application.OneCNotifications;
using Wms.Domain;

namespace Wms.Data;

public sealed class OneCNotificationStore(IDbContextFactory<ApplicationDbContext> factory, TimeProvider clock)
    : IOneCNotificationStore
{
    public Task EnqueueAsync(string resource, IReadOnlyCollection<Guid> keys, CancellationToken ct) =>
        InQueueAsync(async (db, now) =>
        {
            foreach (var batch in keys.Distinct().Chunk(500))
            {
                var existing = await db.OneCNotifications
                    .Where(x => x.Resource == resource && batch.Contains(x.RefKey))
                    .ToDictionaryAsync(x => x.RefKey, ct);
                foreach (var key in batch)
                {
                    if (existing.TryGetValue(key, out var item)) item.Receive(now);
                    else db.OneCNotifications.Add(new OneCNotification(resource, key, now));
                }
            }
            return true;
        }, ct);

    public async Task<OneCNotificationPoll> PollAsync(CancellationToken ct)
    {
        DateTimeOffset? next;
        await using (var db = await factory.CreateDbContextAsync(ct))
            next = await db.OneCNotifications.MinAsync(x => x.AvailableAtUtc, ct);
        if (!next.HasValue || next > clock.GetUtcNow()) return new(null, next);

        // A live importer owns this session across the HTTP call, without an open transaction.
        // On process loss SQL releases it. The next owner can reclaim any interrupted attempt.
        var acquired = await OneSDocumentExchangeLock.AcquireSessionAsync(factory, "wms:1c:worker",
            "Уведомления обрабатывает другой экземпляр WebApi.", ct);
        if (!acquired.IsSuccess) return new(null, null);
        var lease = acquired.Value!;
        var claimed = false;
        try
        {
            var result = await InQueueAsync(async (db, now) =>
            {
                var item = await db.OneCNotifications.Where(x => x.AvailableAtUtc != null)
                    .OrderBy(x => x.AvailableAtUtc).ThenBy(x => x.FirstPendingAtUtc)
                    .ThenBy(x => x.Resource).ThenBy(x => x.RefKey).FirstOrDefaultAsync(ct);
                if (item is null || item.AvailableAtUtc > now)
                    return new OneCNotificationPoll(null, item?.AvailableAtUtc);
                var work = new OneCNotificationClaim(item.Resource, item.RefKey, item.Claim(now), lease);
                return new OneCNotificationPoll(work, null);
            }, ct);
            claimed = result.Work is not null;
            return result;
        }
        finally
        {
            if (!claimed) await lease.DisposeAsync();
        }
    }

    public Task CompleteAsync(OneCNotificationClaim claim, OneCNotificationFailure? failure, CancellationToken ct) =>
        InQueueAsync(async (db, now) =>
        {
            var item = await db.OneCNotifications.SingleOrDefaultAsync(
                x => x.Resource == claim.Resource && x.RefKey == claim.RefKey, ct);
            if (item?.FinishAttemptAndShouldRemove(claim.ClaimId, now, failure) == true)
                db.OneCNotifications.Remove(item);
            return true;
        }, ct);

    public Task<OneCNotificationStatus> StatusAsync(CancellationToken ct) =>
        InQueueAsync(async (db, _) =>
        {
            var items = db.OneCNotifications.AsNoTracking();
            var totals = await items.GroupBy(x => 1)
                .Select(g => new { Count = g.Count(), Failed = g.Count(x => x.Failure != null),
                    Oldest = g.Min(x => x.FirstPendingAtUtc) }).SingleOrDefaultAsync(ct);
            if (totals is null) return new OneCNotificationStatus(0, 0, null, null);
            var last = await items.Where(x => x.Failure != null).OrderByDescending(x => x.LastErrorAtUtc)
                .ThenBy(x => x.Resource).ThenBy(x => x.RefKey)
                .Select(x => new OneCNotificationError(x.Resource, x.RefKey, x.LastErrorAtUtc!.Value,
                    x.FailedAttempts, x.Failure!.Value, x.AvailableAtUtc)).FirstOrDefaultAsync(ct);
            return new OneCNotificationStatus(totals.Count, totals.Failed, totals.Oldest, last);
        }, ct);

    public Task<int> RetryFailedAsync(CancellationToken ct) =>
        InQueueAsync(async (db, now) =>
        {
            var items = await db.OneCNotifications.Where(x => x.Failure != null && x.ClaimId == null)
                .ToArrayAsync(ct);
            return items.Count(x => x.Retry(now));
        }, ct);

    private async Task<T> InQueueAsync<T>(Func<ApplicationDbContext, DateTimeOffset, Task<T>> action, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await WarehouseScopeLock.AcquireApplicationAsync(db, "wms:1c:queue", ct))
            throw new TimeoutException("Очередь уведомлений 1С занята.");
        var result = await action(db, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }
}
