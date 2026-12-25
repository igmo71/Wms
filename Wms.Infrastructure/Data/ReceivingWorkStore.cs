using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wms.Application.CommandExecution;
using Wms.Application.Receiving;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class ReceivingWorkStore(IDbContextFactory<ApplicationDbContext> contextFactory)
    : IReceivingWorkStore
{
    public Task<OperationResult<IAsyncDisposable>> AcquireJoinAsync(Guid orderId, CancellationToken ct) =>
        OneSDocumentExchangeLock.AcquireSessionAsync(contextFactory, $"wms:receiving:join:{orderId:N}",
            "Другой сотрудник вступает в приёмку. Повторите вступление.", ct, timeoutMs: 15000);

    public async Task<ReceivingCycleInputs?> LoadCycleInputsAsync(Guid orderId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.ReceivingOrders.AsNoTracking()
            .Where(x => x.Id == orderId && x.Status != ReceivingOrderStatus.Deleted)
            .Select(x => new ReceivingCycleInputs(x.ActiveCycleNumber, x.Status,
                x.SourceLinks.Where(link => link.DetachedAtUtc == null)
                    .Select(link => link.ReceivingSourceDocument!.RefKey).ToArray()))
            .SingleOrDefaultAsync(ct);
    }

    public Task<ReceivingOrder?> LoadCycleOrderAsync(ICommandExecutionContext session, Guid orderId,
        CancellationToken ct, Guid? skuId = null, bool includeClosedLpns = false)
    {
        var query = Db(session).ReceivingOrders
            .Where(x => x.Warehouse!.IsActive && !x.Warehouse.DeletionMark && x.Warehouse.Type == WarehouseType.Addressed)
            .Include(x => x.Cycles.Where(c => c.CompletedAtUtc == null))
            .Include(x => x.Participants)
            .AsSplitQuery();
        if (skuId is Guid sku)
        {
            query = query.Include(x => x.Items.Where(i => i.StockKeepingUnitId == sku));
            if (includeClosedLpns)
                query = query.Include(x => x.LicensePlateNumbers.Where(lpn =>
                        lpn.Status == LicensePlateNumberStatus.Closed
                        && lpn.Items.Any(i => i.DeletedAtUtc == null && i.StockKeepingUnitId == sku)))
                    .ThenInclude(x => x.Items.Where(i => i.DeletedAtUtc == null && i.StockKeepingUnitId == sku));
        }
        return query.SingleOrDefaultAsync(x => x.Id == orderId && x.Status != ReceivingOrderStatus.Deleted, ct);
    }

    public Task<ReceivingOrder?> LoadOrderAsync(
        ICommandExecutionContext session, Guid orderId, CancellationToken ct) =>
        Db(session).ReceivingOrders
            .Where(x => x.Warehouse!.IsActive && !x.Warehouse.DeletionMark && x.Warehouse.Type == WarehouseType.Addressed)
            .Include(x => x.Cycles)
            .Include(x => x.Participants)
            .Include(x => x.Items)
            .Include(x => x.LicensePlateNumbers).ThenInclude(x => x.Items)
            .AsSplitQuery()
            .SingleOrDefaultAsync(x => x.Id == orderId
                && x.Status != ReceivingOrderStatus.Deleted, ct);

    public async Task<IReadOnlyList<ReceivingWorkSource>> LoadSourcesAsync(
        ICommandExecutionContext session, Guid orderId, CancellationToken ct)
    {
        var db = Db(session);
        return await (from link in db.ReceivingOrderSourceLinks.AsNoTracking()
                join source in db.ReceivingSourceDocuments.AsNoTracking()
                    on link.ReceivingSourceDocumentId equals source.Id
                join version in db.ReceivingSourceVersions
                    on source.LastSuccessfulVersionId equals (Guid?)version.Id into versions
                from version in versions.DefaultIfEmpty()
                where link.ReceivingOrderId == orderId && link.DetachedAtUtc == null
                select new ReceivingWorkSource(source, version == null ? null : version.SnapshotJson))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ReceivingSourceDocument>> LoadClosingSourcesAsync(
        ICommandExecutionContext session, Guid orderId, CancellationToken ct)
    {
        var db = Db(session);
        return await (from link in db.ReceivingOrderSourceLinks.AsNoTracking()
                join source in db.ReceivingSourceDocuments.AsNoTracking()
                    on link.ReceivingSourceDocumentId equals source.Id
                where link.ReceivingOrderId == orderId && link.DetachedAtUtc == null
                select source).ToArrayAsync(ct);
    }

    public Task<StorageLocation?> LoadLocationAsync(
        ICommandExecutionContext session, Guid locationId, CancellationToken ct) =>
        Db(session).StorageLocations.Include(x => x.Zone).Include(x => x.ActiveLock)
            .SingleOrDefaultAsync(x => x.Id == locationId, ct);

    public Task<LicensePlateNumber?> LoadLpnAsync(
        ICommandExecutionContext session, string code, CancellationToken ct) =>
        Db(session).LicensePlateNumbers.Include(x => x.Items)
            .SingleOrDefaultAsync(x => x.Code == code, ct);

    public Task<LicensePlateNumber?> LoadLpnAsync(
        ICommandExecutionContext session, Guid lpnId, CancellationToken ct) =>
        Db(session).LicensePlateNumbers.Include(x => x.Items)
            .SingleOrDefaultAsync(x => x.Id == lpnId, ct);

    public Task<LicensePlateNumber?> LoadLpnForPutawayAsync(
        ICommandExecutionContext session, Guid lpnId, CancellationToken ct) =>
        Db(session).LicensePlateNumbers.Include(x => x.Items)
            .Include(x => x.Putaways).AsSplitQuery()
            .SingleOrDefaultAsync(x => x.Id == lpnId, ct);

    public Task<StockKeepingUnit?> LoadSkuAsync(
        ICommandExecutionContext session, Guid skuId, CancellationToken ct) =>
        Db(session).StockKeepingUnits.SingleOrDefaultAsync(x => x.Id == skuId, ct);

    public void GuardClosingInputs(
        ICommandExecutionContext session, ReceivingOrderItem item, StockKeepingUnit sku)
    {
        var db = Db(session);
        if (db.Entry(item).State == EntityState.Detached
            || db.Entry(sku).State == EntityState.Detached)
            throw new InvalidOperationException("План и признак SKU должны быть загружены в сессии команды.");
        db.Entry(item).Property(x => x.CurrentPlanQuantity).IsModified = true;
        db.Entry(sku).Property(x => x.TracksExpirationDate).IsModified = true;
    }

    public void GuardSources(ICommandExecutionContext session, Guid orderId,
        IEnumerable<ReceivingSourceDocument> sources)
    {
        if (session is not CommandExecutionStore.Session command)
            throw new InvalidOperationException("Проверка источников требует сессии команды.");
        command.ReceivingSources = new SourceGuard(orderId, sources);
    }

    // One locked read before commit replaces a no-op UPDATE per document.
    internal sealed class SourceGuard(Guid orderId, IEnumerable<ReceivingSourceDocument> sources)
    {
        private readonly Dictionary<Guid, (Guid? Version, DateTimeOffset? Checked, DateTimeOffset? Attempt, string? Error)>
            _expected = sources.ToDictionary(x => x.Id, x => (x.LastSuccessfulVersionId,
                x.LastSuccessfulCheckAtUtc, x.LastAttemptAtUtc, x.LastAttemptError));

        internal async Task ValidateAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var links = db.ReceivingOrderSourceLinks
                .FromSqlRaw("SELECT * FROM [ReceivingOrderSourceLinks] WITH (HOLDLOCK)");
            var documents = db.ReceivingSourceDocuments
                .FromSqlRaw("SELECT * FROM [ReceivingSourceDocuments] WITH (HOLDLOCK)");
            var actual = await (from link in links
                join source in documents on link.ReceivingSourceDocumentId equals source.Id
                where link.ReceivingOrderId == orderId && link.DetachedAtUtc == null
                select new { source.Id, source.LastSuccessfulVersionId, source.LastSuccessfulCheckAtUtc,
                    source.LastAttemptAtUtc, source.LastAttemptError }).ToArrayAsync(ct);
            if (actual.Length != _expected.Count || actual.Any(x =>
                    !_expected.TryGetValue(x.Id, out var saved) || saved != (x.LastSuccessfulVersionId,
                        x.LastSuccessfulCheckAtUtc, x.LastAttemptAtUtc, x.LastAttemptError)))
                throw new DbUpdateConcurrencyException("Состав или состояние источников приёмки изменилось.");
        }
    }

    public async Task<CloseReceivingLpnResult?> LoadClosingResultAsync(
        string userId, Guid requestId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var json = await db.WarehouseAuditEvents.AsNoTracking()
            .Where(x => x.CommandType == "receiving.lpn.close"
                && x.RequestId == requestId && x.CommandUserId == userId
                && x.EventType == "receiving.lpn.closed")
            .Select(x => x.AfterValuesJson).SingleOrDefaultAsync(ct);
        return json is null ? null : JsonSerializer.Deserialize<CloseReceivingLpnResult>(json);
    }

    private static ApplicationDbContext Db(ICommandExecutionContext session) =>
        session is CommandExecutionStore.Session commandSession
            ? commandSession.Db
            : throw new InvalidOperationException("Работа с приёмкой требует сессию команды.");
}
