using System.Data;
using Microsoft.EntityFrameworkCore;
using Wms.Application.Reports;
using Wms.Common;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Data;

public sealed class CellStockStatementStore(
    IDbContextFactory<ApplicationDbContext> contextFactory) : ICellStockStatementStore
{
    public async Task<IReadOnlyList<CellStockWarehouse>> ReadWarehousesAsync(CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await AvailableWarehouses(db)
            .OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new CellStockWarehouse(x.Id, x.Name)).ToArrayAsync(ct);
    }

    public async Task<OperationResult<IReadOnlyList<CellStockLocation>>> ReadLocationsAsync(
        Guid warehouseId, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        if (!await AvailableWarehouses(db).AnyAsync(x => x.Id == warehouseId, ct))
            return OperationError.NotFound("Склад недоступен.");

        return OperationResult<IReadOnlyList<CellStockLocation>>.Success(
            await ReadTopologyAsync(db, warehouseId, ct));
    }

    public async Task<CellStockSkuPage> SearchSkusAsync(
        string text, int skip, int take, bool includeTotal, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var query = db.StockKeepingUnits.AsNoTracking()
            .Where(sku => (sku.Name != null && sku.Name.Contains(text))
                || (sku.Code != null && sku.Code.Contains(text))
                || (sku.ArticleNumber != null && sku.ArticleNumber.Contains(text))
                || sku.Barcodes.Any(barcode => barcode.Value != null && barcode.Value.Contains(text)));

        int? totalCount = includeTotal ? await query.CountAsync(ct) : null;
        if (take == 0 || (totalCount is int total && skip >= total))
            return new CellStockSkuPage([], totalCount);

        var items = await query.OrderBy(sku => sku.Name).ThenBy(sku => sku.Code).ThenBy(sku => sku.Id)
            .Select(sku => new CellStockSku(sku.Id, sku.Name, sku.Code, sku.ArticleNumber))
            .Skip(skip).Take(take).ToArrayAsync(ct);

        if (items.Length < take && (totalCount is null || skip + items.Length < totalCount.Value))
            totalCount = await query.CountAsync(ct);

        return new CellStockSkuPage(items, totalCount);
    }

    public Task<OperationResult<CellStockStatementData>> ReadStatementAsync(
        CellStockStatementFilter filter, DateTimeOffset fromUtc, DateTimeOffset toExclusiveUtc, CancellationToken ct) =>
        ReadAsync(filter.WarehouseId, filter.LocationId, filter.ZoneTypes, toExclusiveUtc, async scope =>
        {
            var turnovers = scope.Turnovers;
            var skuIds = filter.SkuIds.ToArray();
            if (skuIds.Length > 0)
                turnovers = turnovers.Where(x => EF.Constant(skuIds).Contains(x.StockKeepingUnitId));

            var rows = await ReadRowsAsync(scope.Db, scope.Cells, turnovers, fromUtc, filter.ClosingFilter, ct);
            return new CellStockStatementData(scope.IsFolder, scope.HistoryStartUtc, rows);
        }, ct);

    public Task<OperationResult<EmptyCellsReportResult>> ReadEmptyCellsAsync(
        EmptyCellsReportFilter filter, DateTimeOffset toExclusiveUtc, CancellationToken ct) =>
        ReadAsync(filter.WarehouseId, filter.LocationId, filter.ZoneTypes, toExclusiveUtc, async scope =>
        {
            if (scope.HistoryStartUtc is { } start && toExclusiveUtc <= start)
                return new EmptyCellsReportResult(true, 0, []);

            var activeCells = scope.Cells.Where(x => !x.DeletionMark && !x.Zone!.DeletionMark);
            var totalCount = await activeCells.CountAsync(ct);
            var cells = await QueryEmptyCellsAsync(activeCells, scope.Turnovers, ct);
            return new EmptyCellsReportResult(false, totalCount, cells);
        }, ct);

    private async Task<OperationResult<T>> ReadAsync<T>(
        Guid warehouseId, Guid? selectedLocationId, IReadOnlyList<ZoneType> zoneTypes,
        DateTimeOffset toExclusiveUtc, Func<ReportScope, Task<T>> readReport, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var snapshotState = await db.Database.SqlQueryRaw<int>(
            "SELECT CONVERT(int, snapshot_isolation_state) AS [Value] FROM sys.databases WHERE database_id = DB_ID()")
            .SingleAsync(ct);
        var isolation = snapshotState == 1 ? IsolationLevel.Snapshot : IsolationLevel.Serializable;
        await using var transaction = await db.Database.BeginTransactionAsync(isolation, ct);

        if (!await AvailableWarehouses(db).AnyAsync(x => x.Id == warehouseId, ct))
            return OperationError.NotFound("Склад недоступен.");

        var locations = PhysicalLocations(db, warehouseId);
        CellStockLocation? selected = null;
        if (selectedLocationId is Guid locationId)
        {
            var topology = await ReadTopologyAsync(db, warehouseId, ct);
            selected = topology.FirstOrDefault(x => x.Id == locationId);
            if (selected is null)
                return OperationError.Invalid("Выберите ячейку или папку в указанном складе.");

            var scopeIds = selected.IsFolder ? DescendantCells(topology, locationId) : new[] { locationId };
            locations = scopeIds.Length == 0
                ? locations.Where(_ => false)
                : locations.Where(x => EF.Constant(scopeIds).Contains(x.Id));
        }

        var includedZoneTypes = zoneTypes.ToArray();
        var cells = locations.Where(x => !x.IsFolder && x.Zone != null && includedZoneTypes.Contains(x.Zone.Type));
        var historyStart = await db.WarehouseOpeningImports.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId)
            .Select(x => x.StockImportedAtUtc)
            .SingleOrDefaultAsync(ct);

        var turnovers = db.InventoryTurnovers.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && x.CreatedAtUtc < toExclusiveUtc);
        var result = await readReport(new ReportScope(db, cells, turnovers, selected?.IsFolder == true, historyStart));
        await transaction.CommitAsync(ct);
        return OperationResult<T>.Success(result);
    }

    private sealed record ReportScope(
        ApplicationDbContext Db,
        IQueryable<StorageLocation> Cells,
        IQueryable<InventoryTurnover> Turnovers,
        bool IsFolder,
        DateTimeOffset? HistoryStartUtc);

    private static IQueryable<Warehouse> AvailableWarehouses(ApplicationDbContext db) =>
        db.Warehouses.AsNoTracking().Where(x => !x.DeletionMark);

    private static IQueryable<StorageLocation> PhysicalLocations(ApplicationDbContext db, Guid warehouseId)
    {
        var zoneTypes = CellStockStatementFilter.PhysicalZoneTypes.ToArray();
        return db.StorageLocations.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && (x.Zone == null || EF.Constant(zoneTypes).Contains(x.Zone.Type)));
    }

    private static Task<CellStockLocation[]> ReadTopologyAsync(
        ApplicationDbContext db, Guid warehouseId, CancellationToken ct) =>
        PhysicalLocations(db, warehouseId)
            .OrderBy(x => x.Code).ThenBy(x => x.Id)
            .Select(x => new CellStockLocation(x.Id, x.ParentId, x.Code, x.Name, x.IsFolder,
                x.Zone == null ? null : x.Zone.Type,
                !x.DeletionMark && (x.IsFolder || (x.Zone != null && !x.Zone.DeletionMark))))
            .ToArrayAsync(ct);

    private static Guid[] DescendantCells(IReadOnlyList<CellStockLocation> topology, Guid folderId)
    {
        var byParent = topology.ToLookup(x => x.ParentId);
        var pending = new Stack<Guid>();
        var cells = new List<Guid>();
        pending.Push(folderId);
        while (pending.TryPop(out var id))
        {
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

    private static Task<CellStockStatementRow[]> ReadRowsAsync(
        ApplicationDbContext db,
        IQueryable<StorageLocation> cells,
        IQueryable<InventoryTurnover> turnovers,
        DateTimeOffset fromUtc,
        CellStockClosingFilter closingFilter,
        CancellationToken ct)
    {
        var quantities = turnovers.Where(x => cells.Select(cell => cell.Id).Contains(x.StorageLocationId))
            .GroupBy(x => new { x.StorageLocationId, x.StockKeepingUnitId })
            .Select(group => new
            {
                group.Key.StorageLocationId,
                group.Key.StockKeepingUnitId,
                Opening = group.Sum(x => x.CreatedAtUtc < fromUtc ? x.QuantityDelta : 0m),
                Incoming = group.Sum(x => x.CreatedAtUtc >= fromUtc && x.QuantityDelta > 0m ? x.QuantityDelta : 0m),
                Outgoing = group.Sum(x => x.CreatedAtUtc >= fromUtc && x.QuantityDelta < 0m ? -x.QuantityDelta : 0m),
                Closing = group.Sum(x => x.QuantityDelta)
            })
            .Where(x => x.Opening != 0m || x.Incoming != 0m || x.Outgoing != 0m || x.Closing != 0m);

        quantities = closingFilter switch
        {
            CellStockClosingFilter.Zero => quantities.Where(x => x.Closing == 0m),
            CellStockClosingFilter.Nonzero => quantities.Where(x => x.Closing != 0m),
            _ => quantities
        };

        var rows =
            from quantity in quantities
            join cell in db.StorageLocations.AsNoTracking() on quantity.StorageLocationId equals cell.Id
            join sku in db.StockKeepingUnits.AsNoTracking() on quantity.StockKeepingUnitId equals sku.Id
            orderby sku.Name, sku.Code, sku.Id, cell.Code, cell.Id
            select new CellStockStatementRow(cell.Id, cell.Code, cell.Zone!.Type,
                sku.Id, sku.Name, sku.Code,
                sku.BaseUnitOfMeasure == null ? null
                    : sku.BaseUnitOfMeasure.Description ?? sku.BaseUnitOfMeasure.Abbreviation,
                new CellStockQuantities(quantity.Opening, quantity.Incoming, quantity.Outgoing));

        return rows.ToArrayAsync(ct);
    }

    private static Task<CellStockEmptyCell[]> QueryEmptyCellsAsync(
        IQueryable<StorageLocation> activeCells, IQueryable<InventoryTurnover> turnovers, CancellationToken ct)
    {
        var occupied = turnovers.Where(x => activeCells.Select(cell => cell.Id).Contains(x.StorageLocationId))
            .GroupBy(x => new { x.StorageLocationId, x.StockKeepingUnitId, x.ExpirationDate })
            .Where(group => group.Sum(x => x.QuantityDelta) != 0m)
            .Select(group => group.Key.StorageLocationId);

        return activeCells.Where(x => !occupied.Contains(x.Id))
            .OrderBy(x => x.Code).ThenBy(x => x.Id)
            .Select(x => new CellStockEmptyCell(x.Id, x.Code, x.Zone!.Type))
            .ToArrayAsync(ct);
    }
}
