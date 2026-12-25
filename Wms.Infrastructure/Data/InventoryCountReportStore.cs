using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Wms.Application.Reports;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class InventoryCountReportStore(IDbContextFactory<ApplicationDbContext> contextFactory)
    : IInventoryCountReportStore
{
    public async Task<OperationResult<InventoryCountReportLookups>> ReadLookupsAsync(Guid? warehouseId,
        CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var warehouses = await db.Warehouses.AsNoTracking()
            .Where(x => !x.DeletionMark || db.InventoryCounts.Any(c => c.WarehouseId == x.Id))
            .OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new CellStockWarehouse(x.Id, x.Name)).ToArrayAsync(ct);
        if (warehouseId is null)
            return new InventoryCountReportLookups(warehouses, [], []);
        if (!warehouses.Any(x => x.Id == warehouseId))
            return OperationError.NotFound("Склад недоступен.");

        var zones = await db.Zones.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && (x.Type == ZoneType.Storage || x.Type == ZoneType.Reserve
                || db.InventoryCounts.Any(c => c.StorageLocation!.ZoneId == x.Id)))
            .OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new InventoryCountReportZone(x.Id, x.Name, x.Type)).ToArrayAsync(ct);
        return new InventoryCountReportLookups(warehouses, zones,
            await ReadTopologyAsync(db, warehouseId.Value, ct));
    }

    public async Task<OperationResult<IReadOnlyList<CellStockSku>>> SearchSkusAsync(string? text, Guid? id,
        CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var query = db.StockKeepingUnits.AsNoTracking();
        if (id.HasValue)
            query = query.Where(x => x.Id == id);
        else
        {
            var term = text?.Trim();
            if (string.IsNullOrEmpty(term))
                return OperationResult<IReadOnlyList<CellStockSku>>.Success([]);
            query = query.Where(x => (x.Name != null && x.Name.Contains(term))
                || (x.Code != null && x.Code.Contains(term))
                || x.Barcodes.Any(b => b.Value != null && b.Value.Contains(term)));
        }

        return OperationResult<IReadOnlyList<CellStockSku>>.Success(await query
            .OrderBy(x => x.Name).ThenBy(x => x.Code).ThenBy(x => x.Id)
            .Select(x => new CellStockSku(x.Id, x.Name, x.Code, x.ArticleNumber)).Take(25).ToArrayAsync(ct));
    }

    public async Task<OperationResult<IReadOnlyList<InventoryCountReportUser>>> SearchUsersAsync(string? text,
        string? id, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var query = db.Users.AsNoTracking();
        if (id is not null)
            query = query.Where(x => x.Id == id);
        else if (!string.IsNullOrWhiteSpace(text))
        {
            var term = text.Trim();
            query = query.Where(x => (x.DisplayName != null && x.DisplayName.Contains(term))
                || (x.UserName != null && x.UserName.Contains(term)));
        }

        var users = await query.OrderBy(x => x.DisplayName).ThenBy(x => x.UserName).ThenBy(x => x.Id)
            .Select(x => new InventoryCountReportUser(x.Id,
                string.IsNullOrEmpty(x.DisplayName) ? x.UserName ?? x.Id : x.DisplayName))
            .Take(25).ToArrayAsync(ct);
        if (id is not null && users.Length == 0)
            users = [new InventoryCountReportUser(id, id)];
        return OperationResult<IReadOnlyList<InventoryCountReportUser>>.Success(users);
    }

    public async Task<OperationResult<InventoryCountHistoryResult>> ReadHistoryAsync(InventoryCountHistoryFilter filter,
        DateTimeOffset fromUtc, DateTimeOffset toExclusiveUtc, int skip, int take, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        await using var transaction = await BeginReadAsync(db, ct);
        var scope = filter.Scope;
        var address = await ResolveAddressAsync(db, scope, ct);
        if (!address.IsSuccess)
            return address.Error!;
        var query = FilterCountsByArea(db.InventoryCounts.AsNoTracking(), scope, address.Value!);

        if (filter.OpenDraftsOnly)
            query = query.Where(x => x.Status == InventoryCountStatus.Draft);
        else
        {
            query = query.Where(x =>
                (x.Status == InventoryCountStatus.Posted && x.PostedAtUtc >= fromUtc && x.PostedAtUtc < toExclusiveUtc)
                || (x.Status == InventoryCountStatus.Draft && x.CreatedAtUtc >= fromUtc && x.CreatedAtUtc < toExclusiveUtc));
            if (filter.Status is InventoryCountStatus status)
                query = query.Where(x => x.Status == status);
        }

        if (scope.UserId is { } employee)
            query = query.Where(x => (x.Status == InventoryCountStatus.Posted ? x.PostedBy : x.CreatedBy) == employee);
        if (scope.SkuId is Guid skuId)
            query = query.Where(x => x.Items.Any(i => i.StockKeepingUnitId == skuId));

        var rows = query.Select(x => new
        {
            x.Id, x.Number, x.WarehouseId, WarehouseName = x.Warehouse!.Name,
            LocationId = x.StorageLocationId, LocationCode = x.StorageLocation!.Code,
            ZoneName = x.StorageLocation.Zone == null ? null : x.StorageLocation.Zone.Name,
            x.Status, x.CreatedAtUtc, x.PostedAtUtc,
            EmployeeId = (x.Status == InventoryCountStatus.Posted ? x.PostedBy : x.CreatedBy) ?? x.CreatedBy,
            LineCount = x.Items.Count(),
            DifferenceLineCount = x.Status == InventoryCountStatus.Posted ? x.Items.Count(i =>
                (scope.SkuId == null || i.StockKeepingUnitId == scope.SkuId)
                && i.CountedQuantity.HasValue
                && i.CountedQuantity.Value + i.ConfirmedPickQuantity != i.ExpectedQuantity) : 0
        });

        if (!filter.OpenDraftsOnly && filter.Differences != InventoryCountDifferenceFilter.Any)
            rows = rows.Where(x => x.Status == InventoryCountStatus.Posted
                && (filter.Differences == InventoryCountDifferenceFilter.With
                    ? x.DifferenceLineCount > 0 : x.DifferenceLineCount == 0));

        var posted = rows.Where(x => x.Status == InventoryCountStatus.Posted);
        var summary = new InventoryCountHistorySummary(await posted.CountAsync(ct),
            await posted.Select(x => x.LocationId).Distinct().CountAsync(ct),
            await posted.CountAsync(x => x.DifferenceLineCount > 0, ct));
        var total = await rows.CountAsync(ct);
        var sorted = filter.Sort switch
        {
            InventoryCountHistorySort.Number => filter.Descending ? rows.OrderByDescending(x => x.Number) : rows.OrderBy(x => x.Number),
            InventoryCountHistorySort.Warehouse => filter.Descending ? rows.OrderByDescending(x => x.WarehouseName) : rows.OrderBy(x => x.WarehouseName),
            InventoryCountHistorySort.Location => filter.Descending ? rows.OrderByDescending(x => x.LocationCode) : rows.OrderBy(x => x.LocationCode),
            _ => filter.Descending ? rows.OrderByDescending(x => x.PostedAtUtc ?? x.CreatedAtUtc)
                : rows.OrderBy(x => x.PostedAtUtc ?? x.CreatedAtUtc)
        };
        var page = await sorted.ThenBy(x => x.Id).Skip(skip).Take(take).ToArrayAsync(ct);
        var names = await ReadUserNamesAsync(db, page.Select(x => x.EmployeeId), ct);
        await transaction.CommitAsync(ct);
        return new InventoryCountHistoryResult(summary, total, page.Select(x => new InventoryCountHistoryRow(
            x.Id, x.Number, x.WarehouseId, x.WarehouseName, x.LocationId, x.LocationCode, x.ZoneName,
            x.Status, x.CreatedAtUtc, x.PostedAtUtc, x.EmployeeId, names.GetValueOrDefault(x.EmployeeId, x.EmployeeId),
            x.LineCount, x.DifferenceLineCount)).ToArray());
    }

    public async Task<OperationResult<InventoryCountCoverageResult>> ReadCoverageAsync(
        InventoryCountCoverageFilter filter, DateTimeOffset fromUtc, DateTimeOffset toExclusiveUtc,
        DateTimeOffset generatedAtUtc, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        await using var transaction = await BeginReadAsync(db, ct);
        var scope = filter.Scope;
        if (scope.WarehouseId is not Guid warehouseId)
            return OperationError.Invalid("Выберите склад для контроля пересчёта.");
        var address = await ResolveAddressAsync(db, scope, ct);
        if (!address.IsSuccess)
            return address.Error!;
        if (address.Value!.WarehouseInactive)
            return OperationError.Invalid("Для контроля пересчёта выберите действующий склад.");

        var cells = db.StorageLocations.AsNoTracking().Where(x => x.WarehouseId == warehouseId
            && !x.IsFolder && !x.DeletionMark && x.Zone != null && !x.Zone.DeletionMark
            && x.Zone.WarehouseId == warehouseId
            && (x.Zone.Type == ZoneType.Storage || x.Zone.Type == ZoneType.Reserve));
        if (scope.ZoneId is Guid zoneId)
            cells = cells.Where(x => x.ZoneId == zoneId);
        if (address.Value.CellIds is { } locationIds)
            cells = locationIds.Length == 0 ? cells.Where(_ => false)
                : cells.Where(x => EF.Constant(locationIds).Contains(x.Id));

        var cellRows = await cells.OrderBy(x => x.Code).ThenBy(x => x.Id).Select(x => new
        {
            x.Id, x.Code, ZoneName = x.Zone!.Name,
            HoldType = x.ActiveLock == null ? (StorageLocationLockOwnerType?)null : x.ActiveLock.OwnerType,
            HoldOwnerId = x.ActiveLock == null ? null : x.ActiveLock.OwnerId,
            HoldReason = x.ActiveLock == null ? null : x.ActiveLock.Reason
        }).ToArrayAsync(ct);

        if (cellRows.Length == 0)
        {
            await transaction.CommitAsync(ct);
            return new InventoryCountCoverageResult(filter, address.Value.WarehouseName!,
                address.Value.ZoneName, address.Value.AreaName, generatedAtUtc, new(0, 0), []);
        }

        var counts = db.InventoryCounts.AsNoTracking().Where(x => x.WarehouseId == warehouseId
            && cells.Select(cell => cell.Id).Contains(x.StorageLocationId));
        var posted = counts.Where(x => x.Status == InventoryCountStatus.Posted && x.PostedAtUtc != null);
        var periodCounts = await posted.Where(x => x.PostedAtUtc >= fromUtc && x.PostedAtUtc < toExclusiveUtc)
            .GroupBy(x => x.StorageLocationId).Select(g => new { LocationId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.LocationId, x => x.Count, ct);

        var lastTimes = posted.GroupBy(x => x.StorageLocationId)
            .Select(g => new { LocationId = g.Key, PostedAtUtc = g.Max(x => x.PostedAtUtc) });
        var latestPostedCandidates = await (from count in posted
                                            join last in lastTimes on new { LocationId = count.StorageLocationId, count.PostedAtUtc }
                                                equals new { last.LocationId, last.PostedAtUtc }
                                            select count).ToArrayAsync(ct);
        var latestPosted = latestPostedCandidates.GroupBy(x => x.StorageLocationId)
            .Select(g => g.OrderBy(x => x.Id).First()).ToArray();
        var latestByCell = latestPosted.ToDictionary(x => x.StorageLocationId);

        var draftsQuery = counts.Where(x => x.Status == InventoryCountStatus.Draft);
        var drafts = await draftsQuery.ToArrayAsync(ct);
        var draftsByCell = drafts.ToLookup(x => x.StorageLocationId);
        var draftAudits = await (from entry in db.WarehouseAuditEvents.AsNoTracking()
                                 join draft in draftsQuery on entry.StorageLocationId equals (Guid?)draft.StorageLocationId
                                 where entry.OccurredAtUtc >= draft.CreatedAtUtc
                                     && entry.EventType.StartsWith("inventory-count.")
                                 orderby entry.OccurredAtUtc descending, entry.Id descending
                                 select new { DraftId = draft.Id, Entry = entry }).ToArrayAsync(ct);
        var lastActions = draftAudits.Select(x => new { x.DraftId, Audit = ReadAudit(x.Entry, x.DraftId) })
            .Where(x => x.Audit is not null).GroupBy(x => x.DraftId)
            .ToDictionary(g => g.Key, g => g.First().Audit!);

        var shortages = await (from shortage in db.StockShortages.AsNoTracking()
                               join sku in db.StockKeepingUnits.AsNoTracking() on shortage.StockKeepingUnitId equals sku.Id
                               where shortage.WarehouseId == warehouseId && shortage.ResolvedAtUtc == null
                                   && cells.Select(cell => cell.Id).Contains(shortage.StorageLocationId)
                               orderby sku.Name, sku.Code, shortage.ExpirationDate, shortage.Id
                               select new
                               {
                                   shortage.StorageLocationId,
                                   Item = new InventoryCountCoverageShortage(sku.Name ?? sku.Code ?? sku.Id.ToString(),
                                       shortage.ExpirationDate, shortage.ExpectedQuantity - shortage.FoundQuantity,
                                       sku.BaseUnitOfMeasure == null ? null : sku.BaseUnitOfMeasure.Description)
                                   { SkuCode = sku.Code }
                               }).ToArrayAsync(ct);
        var shortagesByCell = shortages.ToLookup(x => x.StorageLocationId, x => x.Item);

        var userNames = await ReadUserNamesAsync(db, latestPosted.Select(x => x.PostedBy)
            .Concat(drafts.Select(x => x.UpdatedBy ?? x.CreatedBy)).Concat(lastActions.Values.Select(x => x.ActorId)), ct);
        var resultRows = new List<InventoryCountCoverageRow>(cellRows.Length);
        foreach (var cell in cellRows)
        {
            var draft = draftsByCell[cell.Id].FirstOrDefault(x => x.Id == cell.HoldOwnerId)
                ?? draftsByCell[cell.Id].OrderByDescending(x => x.UpdatedAtUtc ?? x.CreatedAtUtc).ThenBy(x => x.Id).FirstOrDefault();
            InventoryCountCoverageDraft? draftInfo = null;
            if (draft is not null)
            {
                var lastAt = draft.UpdatedAtUtc ?? draft.CreatedAtUtc;
                var lastBy = draft.UpdatedBy ?? draft.CreatedBy;
                if (lastActions.TryGetValue(draft.Id, out var action) && action.OccurredAtUtc >= lastAt)
                {
                    lastAt = action.OccurredAtUtc;
                    lastBy = action.ActorId ?? lastBy;
                }
                draftInfo = new(draft.Id, draft.Number, draft.CreatedAtUtc, lastAt,
                    userNames.GetValueOrDefault(lastBy, lastBy));
            }

            var ownDraftHold = draft is not null && cell.HoldType == StorageLocationLockOwnerType.InventoryCount
                && cell.HoldOwnerId == draft.Id;
            var hold = cell.HoldType.HasValue && !ownDraftHold ? cell.HoldReason ?? "Ячейка удерживается" : null;
            var latest = latestByCell.GetValueOrDefault(cell.Id);
            resultRows.Add(new(cell.Id, cell.Code, cell.ZoneName, periodCounts.GetValueOrDefault(cell.Id),
                latest?.PostedAtUtc, latest?.PostedBy is { } postedBy ? userNames.GetValueOrDefault(postedBy, postedBy) : null,
                draftInfo, hold, shortagesByCell[cell.Id].ToArray()));
        }

        var summary = new InventoryCountCoverageSummary(resultRows.Count, resultRows.Count(x => x.IsCounted));
        IReadOnlyList<InventoryCountCoverageRow> filtered = filter.Mode switch
        {
            InventoryCountCoverageMode.Counted => resultRows.Where(x => x.IsCounted).ToArray(),
            InventoryCountCoverageMode.Missed => resultRows.Where(x => !x.IsCounted).ToArray(),
            _ => resultRows
        };

        await transaction.CommitAsync(ct);
        return new InventoryCountCoverageResult(filter, address.Value.WarehouseName!,
            address.Value.ZoneName, address.Value.AreaName, generatedAtUtc, summary, filtered);
    }

    public async Task<OperationResult<InventoryCountDiscrepancyResult>> ReadDiscrepanciesAsync(
        InventoryCountDiscrepancyFilter filter, DateTimeOffset fromUtc, DateTimeOffset toExclusiveUtc,
        int skip, int take, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        await using var transaction = await BeginReadAsync(db, ct);
        var address = await ResolveAddressAsync(db, filter.Scope, ct);
        if (!address.IsSuccess)
            return address.Error!;

        var lines = DiscrepancyLines(db, filter.Scope, address.Value!, fromUtc, toExclusiveUtc);
        var grouped = GroupDiscrepancies(lines);
        var total = await lines.Select(x => x.SkuId).Distinct().CountAsync(ct);
        var rows = await OrderDiscrepancies(grouped, filter).Skip(skip).Take(take).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new InventoryCountDiscrepancyResult(total, rows.Select(ToDiscrepancyRow).ToArray());
    }

    public async Task<OperationResult<InventoryCountDiscrepancyDetails>> ReadDiscrepancyDetailsAsync(
        InventoryCountReportScope scope, Guid skuId, DateTimeOffset fromUtc, DateTimeOffset toExclusiveUtc,
        int skip, int take, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        await using var transaction = await BeginReadAsync(db, ct);
        var address = await ResolveAddressAsync(db, scope, ct);
        if (!address.IsSuccess)
            return address.Error!;

        var lines = DiscrepancyLines(db, scope, address.Value!, fromUtc, toExclusiveUtc)
            .Where(x => x.SkuId == skuId);
        var aggregate = await GroupDiscrepancies(lines).SingleOrDefaultAsync(ct);
        if (aggregate is null)
        {
            await transaction.CommitAsync(ct);
            return new InventoryCountDiscrepancyDetails(skuId, null, 0, []);
        }

        var total = await lines.CountAsync(ct);
        var page = await lines.OrderByDescending(x => x.PostedAtUtc).ThenBy(x => x.CountId)
            .ThenBy(x => x.LineNumber).ThenBy(x => x.ItemId).Skip(skip).Take(take).ToArrayAsync(ct);
        var names = await ReadUserNamesAsync(db, page.Select(x => x.PostedBy), ct);
        await transaction.CommitAsync(ct);
        return new InventoryCountDiscrepancyDetails(skuId, ToDiscrepancyRow(aggregate), total,
            page.Select(x => ToDiscrepancyDetailRow(x, names)).ToArray());
    }

    public async Task<OperationResult<InventoryCountDiscrepancyExport>> ReadDiscrepancyExportAsync(
        InventoryCountDiscrepancyFilter filter, DateTimeOffset fromUtc, DateTimeOffset toExclusiveUtc,
        CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        await using var transaction = await BeginReadAsync(db, ct);
        var address = await ResolveAddressAsync(db, filter.Scope, ct);
        if (!address.IsSuccess)
            return address.Error!;

        var lines = DiscrepancyLines(db, filter.Scope, address.Value!, fromUtc, toExclusiveUtc);
        var summary = await OrderDiscrepancies(GroupDiscrepancies(lines), filter).ToArrayAsync(ct);
        var detail = await lines.OrderBy(x => x.SkuName).ThenBy(x => x.SkuCode).ThenBy(x => x.SkuId)
            .ThenByDescending(x => x.PostedAtUtc).ThenBy(x => x.CountId).ThenBy(x => x.LineNumber)
            .ThenBy(x => x.ItemId).ToArrayAsync(ct);
        var names = await ReadUserNamesAsync(db, detail.Select(x => x.PostedBy), ct);
        await transaction.CommitAsync(ct);

        return new InventoryCountDiscrepancyExport(summary.Select(ToDiscrepancyRow).ToArray(),
            detail.Select(x => ToDiscrepancyDetailRow(x, names)).ToArray());
    }

    private static IOrderedQueryable<DiscrepancyAggregate> OrderDiscrepancies(
        IQueryable<DiscrepancyAggregate> grouped, InventoryCountDiscrepancyFilter filter)
    {
        var sorted = filter.Sort switch
        {
            InventoryCountDiscrepancySort.Shortage => filter.Descending
                ? grouped.OrderByDescending(x => x.ShortageQuantity) : grouped.OrderBy(x => x.ShortageQuantity),
            InventoryCountDiscrepancySort.Surplus => filter.Descending
                ? grouped.OrderByDescending(x => x.SurplusQuantity) : grouped.OrderBy(x => x.SurplusQuantity),
            InventoryCountDiscrepancySort.Net => filter.Descending
                ? grouped.OrderByDescending(x => x.SignedTotal) : grouped.OrderBy(x => x.SignedTotal),
            InventoryCountDiscrepancySort.AffectedCells => filter.Descending
                ? grouped.OrderByDescending(x => x.AffectedCellsCount) : grouped.OrderBy(x => x.AffectedCellsCount),
            _ => filter.Descending ? grouped.OrderByDescending(x => x.SkuName) : grouped.OrderBy(x => x.SkuName)
        };

        return sorted.ThenBy(x => x.SkuCode).ThenBy(x => x.SkuId);
    }

    private static InventoryCountDiscrepancyDetailRow ToDiscrepancyDetailRow(DiscrepancyLine line,
        IReadOnlyDictionary<string, string> names) =>
        new(line.CountId, line.CountNumber, line.ItemId, line.LineNumber, line.SkuId, line.ExpirationDate, line.Unit,
            line.WarehouseId, line.WarehouseName, line.LocationId, line.LocationCode, line.PostedAtUtc,
            line.PostedBy is { } userId ? names.GetValueOrDefault(userId, userId) : null, line.SignedCorrection);

    private static IQueryable<DiscrepancyLine> DiscrepancyLines(ApplicationDbContext db, InventoryCountReportScope scope,
        AddressScope address, DateTimeOffset fromUtc, DateTimeOffset toExclusiveUtc)
    {
        var counts = FilterCountsByArea(db.InventoryCounts.AsNoTracking(), scope, address)
            .Where(x => x.Status == InventoryCountStatus.Posted && x.PostedAtUtc >= fromUtc
                && x.PostedAtUtc < toExclusiveUtc);
        if (scope.UserId is { } userId)
            counts = counts.Where(x => x.PostedBy == userId);

        var items = db.InventoryCountItems.AsNoTracking().Where(x => x.CountedQuantity.HasValue);
        if (scope.SkuId is Guid skuId)
            items = items.Where(x => x.StockKeepingUnitId == skuId);

        return (from count in counts
                join item in items on count.Id equals item.InventoryCountId
                select new DiscrepancyLine
                {
                    CountId = count.Id,
                    CountNumber = count.Number,
                    ItemId = item.Id,
                    LineNumber = item.LineNumber,
                    SkuId = item.StockKeepingUnitId,
                    SkuName = item.StockKeepingUnit!.Name,
                    SkuCode = item.StockKeepingUnit.Code,
                    Unit = item.StockKeepingUnit.BaseUnitOfMeasure == null ? null : item.StockKeepingUnit.BaseUnitOfMeasure.Description,
                    ExpirationDate = item.ExpirationDate,
                    WarehouseId = count.WarehouseId,
                    WarehouseName = count.Warehouse!.Name,
                    LocationId = count.StorageLocationId,
                    LocationCode = count.StorageLocation!.Code,
                    PostedAtUtc = count.PostedAtUtc!.Value,
                    PostedBy = count.PostedBy,
                    SignedCorrection = item.CountedQuantity!.Value + item.ConfirmedPickQuantity - item.ExpectedQuantity
                }).Where(x => x.SignedCorrection != 0m);
    }

    private static IQueryable<DiscrepancyAggregate> GroupDiscrepancies(IQueryable<DiscrepancyLine> lines) =>
        lines.GroupBy(x => new { x.SkuId, x.SkuName, x.SkuCode, x.Unit })
            .Select(g => new DiscrepancyAggregate
            {
                SkuId = g.Key.SkuId,
                SkuName = g.Key.SkuName,
                SkuCode = g.Key.SkuCode,
                Unit = g.Key.Unit,
                ShortageQuantity = g.Sum(x => x.SignedCorrection < 0m ? -x.SignedCorrection : 0m),
                SurplusQuantity = g.Sum(x => x.SignedCorrection > 0m ? x.SignedCorrection : 0m),
                SignedTotal = g.Sum(x => x.SignedCorrection),
                AffectedCellsCount = g.Select(x => x.LocationId).Distinct().Count()
            });

    private static InventoryCountDiscrepancyRow ToDiscrepancyRow(DiscrepancyAggregate row) =>
        new(row.SkuId, row.SkuName, row.SkuCode, row.Unit, row.ShortageQuantity,
            row.SurplusQuantity, row.AffectedCellsCount);

    private sealed class DiscrepancyLine
    {
        public Guid CountId { get; init; }
        public string CountNumber { get; init; } = null!;
        public Guid ItemId { get; init; }
        public int LineNumber { get; init; }
        public Guid SkuId { get; init; }
        public string? SkuName { get; init; }
        public string? SkuCode { get; init; }
        public string? Unit { get; init; }
        public DateOnly? ExpirationDate { get; init; }
        public Guid WarehouseId { get; init; }
        public string? WarehouseName { get; init; }
        public Guid LocationId { get; init; }
        public string LocationCode { get; init; } = null!;
        public DateTimeOffset PostedAtUtc { get; init; }
        public string? PostedBy { get; init; }
        public decimal SignedCorrection { get; init; }
    }

    private sealed class DiscrepancyAggregate
    {
        public Guid SkuId { get; init; }
        public string? SkuName { get; init; }
        public string? SkuCode { get; init; }
        public string? Unit { get; init; }
        public decimal ShortageQuantity { get; init; }
        public decimal SurplusQuantity { get; init; }
        public decimal SignedTotal { get; init; }
        public int AffectedCellsCount { get; init; }
    }

    public async Task<OperationResult<InventoryCountReportDetail>> ReadDetailAsync(Guid id, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        await using var transaction = await BeginReadAsync(db, ct);
        var details = await InventoryCountQueryService.ReadAsync(db, id, ct);
        if (details is null)
            return OperationError.NotFound("Инвентаризация не найдена.");

        var count = details.Count;
        var movements = await db.InventoryMovements.AsNoTracking()
            .Include(x => x.StockKeepingUnit).ThenInclude(x => x!.BaseUnitOfMeasure)
            .Include(x => x.SourceStorageLocation).Include(x => x.DestinationStorageLocation)
            .Where(x => x.RecorderType == RecorderType.InventoryCount && x.RecorderId == id && x.PostedAtUtc != null)
            .OrderBy(x => x.RecorderLineNumber).ThenBy(x => x.PostedAtUtc).ThenBy(x => x.Id)
            .ToArrayAsync(ct);

        var auditQuery = db.WarehouseAuditEvents.AsNoTracking()
            .Where(x => x.StorageLocationId == count.StorageLocationId && x.OccurredAtUtc >= count.CreatedAtUtc
                && x.EventType.StartsWith("inventory-count."));
        if (count.PostedAtUtc.HasValue)
            auditQuery = auditQuery.Where(x => x.OccurredAtUtc <= count.PostedAtUtc.Value);
        var events = await auditQuery.OrderBy(x => x.OccurredAtUtc).ThenBy(x => x.Id).ToArrayAsync(ct);
        var audit = events.Select(x => ReadAudit(x, id)).OfType<InventoryCountReportAudit>().ToArray();
        var userIds = new[] { count.CreatedBy, count.UpdatedBy, count.PostedBy, count.StorageLocation?.ActiveLock?.LockedBy }
            .Concat(audit.Select(x => x.ActorId)).Concat(movements.Select(x => x.ConfirmedBy));
        var names = await ReadUserNamesAsync(db, userIds, ct);
        var skuIds = audit.Where(x => x.SkuId.HasValue).Select(x => x.SkuId!.Value).Distinct().ToArray();
        var skus = skuIds.Length == 0 ? []
            : await db.StockKeepingUnits.AsNoTracking().Where(x => skuIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Name, x.Code }).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new InventoryCountReportDetail(count, details.RouteReservations, movements, audit, names,
            skus.ToDictionary(x => x.Id, x => x.Name ?? x.Code ?? x.Id.ToString()))
        {
            AuditSkuCodes = skus.ToDictionary(x => x.Id, x => x.Code)
        };
    }

    private static InventoryCountReportAudit? ReadAudit(WarehouseAuditEvent entry, Guid id)
    {
        if (string.IsNullOrWhiteSpace(entry.AfterValuesJson))
            return null;
        try
        {
            using var json = JsonDocument.Parse(entry.AfterValuesJson);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("InventoryCountId", out var count)
                || count.ValueKind != JsonValueKind.String || !count.TryGetGuid(out var countId) || countId != id)
                return null;
            Guid? sku = root.TryGetProperty("StockKeepingUnitId", out var skuValue) && skuValue.ValueKind == JsonValueKind.String
                && skuValue.TryGetGuid(out var skuId) ? skuId : null;
            Guid? item = root.TryGetProperty("ItemId", out var itemValue) && itemValue.ValueKind == JsonValueKind.String
                && itemValue.TryGetGuid(out var itemId) ? itemId : null;
            DateOnly? expiration = root.TryGetProperty("ExpirationDate", out var dateValue)
                && dateValue.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(dateValue.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date : null;
            decimal? quantity = root.TryGetProperty("CountedQuantity", out var fact)
                && fact.ValueKind == JsonValueKind.Number && fact.TryGetDecimal(out var qty) ? qty : null;
            var resumed = root.TryGetProperty("Resumed", out var resumedValue) && resumedValue.ValueKind == JsonValueKind.True;
            return new InventoryCountReportAudit(entry.OccurredAtUtc, entry.EventType, entry.ActorUserId,
                resumed, sku, item, expiration, quantity);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<IReadOnlyDictionary<string, string>> ReadUserNamesAsync(ApplicationDbContext db,
        IEnumerable<string?> userIds, CancellationToken ct)
    {
        var ids = userIds.OfType<string>().Distinct().ToArray();
        if (ids.Length == 0)
            return new Dictionary<string, string>();
        return await db.Users.AsNoTracking().Where(x => ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => string.IsNullOrWhiteSpace(x.DisplayName) ? x.UserName ?? x.Id : x.DisplayName, ct);
    }

    private sealed record AddressScope(string? WarehouseName, bool WarehouseInactive,
        string? ZoneName, string? AreaName, Guid[]? CellIds);

    private static async Task<OperationResult<AddressScope>> ResolveAddressAsync(ApplicationDbContext db,
        InventoryCountReportScope scope, CancellationToken ct)
    {
        if (scope.WarehouseId is not Guid warehouseId)
            return new AddressScope(null, false, null, null, null);

        var warehouse = await db.Warehouses.AsNoTracking().Where(x => x.Id == warehouseId)
            .Select(x => new { x.Name, x.DeletionMark }).SingleOrDefaultAsync(ct);
        if (warehouse is null)
            return OperationError.NotFound("Склад недоступен.");

        string? zoneName = null;
        if (scope.ZoneId is Guid zoneId)
        {
            var zone = await db.Zones.AsNoTracking().Where(x => x.Id == zoneId && x.WarehouseId == warehouseId)
                .Select(x => new { x.Name }).SingleOrDefaultAsync(ct);
            if (zone is null)
                return OperationError.Invalid("Функциональная зона не принадлежит выбранному складу.");
            zoneName = zone.Name;
        }

        string? areaName = null;
        Guid[]? cellIds = null;
        if (scope.LocationId is Guid locationId)
        {
            var topology = await ReadTopologyAsync(db, warehouseId, ct);
            var selected = topology.FirstOrDefault(x => x.Id == locationId);
            if (selected is null)
                return OperationError.Invalid("Адресная область не принадлежит выбранному складу.");
            areaName = selected.IsFolder ? selected.Name : StorageLocationAddress.Format(selected.Code);
            cellIds = selected.IsFolder ? DescendantCells(topology, locationId) : [locationId];
        }

        return new AddressScope(warehouse.Name ?? warehouseId.ToString(), warehouse.DeletionMark,
            zoneName, areaName, cellIds);
    }

    private static IQueryable<InventoryCount> FilterCountsByArea(IQueryable<InventoryCount> query,
        InventoryCountReportScope scope, AddressScope address)
    {
        if (scope.WarehouseId is Guid warehouseId)
            query = query.Where(x => x.WarehouseId == warehouseId);
        if (scope.ZoneId is Guid zoneId)
            query = query.Where(x => x.StorageLocation!.ZoneId == zoneId);
        if (address.CellIds is { } ids)
            query = ids.Length == 0 ? query.Where(_ => false)
                : query.Where(x => EF.Constant(ids).Contains(x.StorageLocationId));
        return query;
    }

    private static Task<CellStockLocation[]> ReadTopologyAsync(ApplicationDbContext db, Guid warehouseId,
        CancellationToken ct) =>
        db.StorageLocations.AsNoTracking().Where(x => x.WarehouseId == warehouseId)
            .OrderBy(x => x.Code).ThenBy(x => x.Id)
            .Select(x => new CellStockLocation(x.Id, x.ParentId, x.Code, x.Name,
                x.IsFolder, x.Zone == null ? null : x.Zone.Type,
                !x.DeletionMark && (x.IsFolder || (x.Zone != null && !x.Zone.DeletionMark))))
            .ToArrayAsync(ct);

    private static Guid[] DescendantCells(IReadOnlyList<CellStockLocation> topology, Guid folderId)
    {
        var byParent = topology.ToLookup(x => x.ParentId);
        var pending = new Stack<Guid>();
        var cells = new List<Guid>();
        var visited = new HashSet<Guid>();
        pending.Push(folderId);
        while (pending.TryPop(out var id))
        {
            if (!visited.Add(id))
                continue;
            foreach (var child in byParent[id])
            {
                if (child.IsFolder)
                    pending.Push(child.Id);
                else
                    cells.Add(child.Id);
            }
        }
        return cells.ToArray();
    }

    private static async Task<IDbContextTransaction> BeginReadAsync(ApplicationDbContext db, CancellationToken ct)
    {
        var snapshotState = await db.Database.SqlQueryRaw<int>(
            "SELECT CONVERT(int, snapshot_isolation_state) AS [Value] FROM sys.databases WHERE database_id = DB_ID()")
            .SingleAsync(ct);
        return await db.Database.BeginTransactionAsync(
            snapshotState == 1 ? IsolationLevel.Snapshot : IsolationLevel.Serializable, ct);
    }
}
