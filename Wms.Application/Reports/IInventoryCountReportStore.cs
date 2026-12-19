using Wms.Common;

namespace Wms.Application.Reports;

public interface IInventoryCountReportStore
{
    Task<OperationResult<InventoryCountReportLookups>> ReadLookupsAsync(Guid? warehouseId, CancellationToken ct);
    Task<OperationResult<IReadOnlyList<CellStockSku>>> SearchSkusAsync(string? text, Guid? id, CancellationToken ct);
    Task<OperationResult<IReadOnlyList<InventoryCountReportUser>>> SearchUsersAsync(string? text, string? id,
        CancellationToken ct);
    Task<OperationResult<InventoryCountHistoryResult>> ReadHistoryAsync(InventoryCountHistoryFilter filter,
        DateTimeOffset fromUtc, DateTimeOffset toExclusiveUtc, int skip, int take, CancellationToken ct);
    Task<OperationResult<InventoryCountCoverageResult>> ReadCoverageAsync(InventoryCountCoverageFilter filter,
        DateTimeOffset fromUtc, DateTimeOffset toExclusiveUtc, DateTimeOffset generatedAtUtc, CancellationToken ct);
    Task<OperationResult<InventoryCountDiscrepancyResult>> ReadDiscrepanciesAsync(InventoryCountDiscrepancyFilter filter,
        DateTimeOffset fromUtc, DateTimeOffset toExclusiveUtc, int skip, int take, CancellationToken ct);
    Task<OperationResult<InventoryCountDiscrepancyDetails>> ReadDiscrepancyDetailsAsync(InventoryCountReportScope scope,
        Guid skuId, DateTimeOffset fromUtc, DateTimeOffset toExclusiveUtc, int skip, int take, CancellationToken ct);
    Task<OperationResult<InventoryCountDiscrepancyExport>> ReadDiscrepancyExportAsync(InventoryCountDiscrepancyFilter filter,
        DateTimeOffset fromUtc, DateTimeOffset toExclusiveUtc, CancellationToken ct);
    Task<OperationResult<InventoryCountReportDetail>> ReadDetailAsync(Guid id, CancellationToken ct);
}
