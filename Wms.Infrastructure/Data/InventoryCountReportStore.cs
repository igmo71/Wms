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
        var query = db.InventoryCounts.AsNoTracking();
        if (scope.WarehouseId is Guid warehouse)
        {
            if (!await db.Warehouses.AnyAsync(x => x.Id == warehouse, ct))
                return OperationError.NotFound("Склад недоступен.");
            query = query.Where(x => x.WarehouseId == warehouse);
            if (scope.ZoneId is Guid zone)
            {
                if (!await db.Zones.AnyAsync(x => x.Id == zone && x.WarehouseId == warehouse, ct))
                    return OperationError.Invalid("Функциональная зона не принадлежит выбранному складу.");
                query = query.Where(x => x.StorageLocation!.ZoneId == zone);
            }

            if (scope.LocationId is Guid location)
            {
                var topology = await ReadTopologyAsync(db, warehouse, ct);
                var selected = topology.FirstOrDefault(x => x.Id == location);
                if (selected is null)
                    return OperationError.Invalid("Адресная область не принадлежит выбранному складу.");
                var ids = selected.IsFolder ? DescendantCells(topology, location) : new[] { location };
                query = ids.Length == 0
                    ? query.Where(_ => false)
                    : query.Where(x => EF.Constant(ids).Contains(x.StorageLocationId));
            }
        }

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
        var skuNames = skuIds.Length == 0 ? new Dictionary<Guid, string>()
            : await db.StockKeepingUnits.AsNoTracking().Where(x => skuIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name ?? x.Code ?? x.Id.ToString(), ct);
        await transaction.CommitAsync(ct);
        return new InventoryCountReportDetail(count, details.RouteReservations, movements, audit, names, skuNames);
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
