using Wms.Common;

namespace Wms.Application.Reports;

public interface ICellStockStatementStore
{
    Task<IReadOnlyList<CellStockWarehouse>> ReadWarehousesAsync(CancellationToken ct);

    Task<OperationResult<IReadOnlyList<CellStockLocation>>> ReadLocationsAsync(Guid warehouseId, CancellationToken ct);

    Task<CellStockSkuPage> SearchSkusAsync(string text, int skip, int take, bool includeTotal, CancellationToken ct);

    Task<OperationResult<CellStockStatementData>> ReadStatementAsync(
        CellStockStatementFilter filter, DateTimeOffset fromUtc, DateTimeOffset toExclusiveUtc, CancellationToken ct);

    Task<OperationResult<EmptyCellsReportResult>> ReadEmptyCellsAsync(
        EmptyCellsReportFilter filter, DateTimeOffset toExclusiveUtc, CancellationToken ct);
}

public sealed record CellStockStatementData(
    bool IsFolder,
    DateTimeOffset? HistoryStartUtc,
    IReadOnlyList<CellStockStatementRow> Rows);