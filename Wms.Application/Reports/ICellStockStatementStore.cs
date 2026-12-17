using Wms.Common;

namespace Wms.Application.Reports;

public interface ICellStockStatementStore
{
    Task<IReadOnlyList<CellStockWarehouse>> ReadWarehousesAsync(CancellationToken ct);

    Task<OperationResult<IReadOnlyList<CellStockLocation>>> ReadLocationsAsync(Guid warehouseId, CancellationToken ct);

    Task<CellStockSkuPage> SearchSkusAsync(string text, int skip, int take, CancellationToken ct);

    Task<OperationResult<CellStockStatementData>> ReadAsync(
        CellStockStatementFilter filter, DateTimeOffset fromUtc, DateTimeOffset toExclusiveUtc, CancellationToken ct);
}

public sealed record CellStockStatementData(
    CellStockWarehouse Warehouse,
    CellStockLocation? Location,
    DateTimeOffset? HistoryStartUtc,
    IReadOnlyList<CellStockStatementRow> Rows,
    IReadOnlyList<CellStockEmptyCell> EmptyCells);