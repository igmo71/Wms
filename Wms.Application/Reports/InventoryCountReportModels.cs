using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.Application.Reports;

public enum InventoryCountDifferenceFilter
{
    Any,
    With,
    Without
}

public enum InventoryCountHistorySort
{
    Time,
    Number,
    Warehouse,
    Location
}

public sealed record InventoryCountReportScope(DateOnly From, DateOnly To, Guid? WarehouseId,
    Guid? ZoneId, Guid? LocationId, string? UserId, Guid? SkuId);

public sealed record InventoryCountHistoryFilter(InventoryCountReportScope Scope,
    InventoryCountStatus? Status, InventoryCountDifferenceFilter Differences, bool OpenDraftsOnly,
    InventoryCountHistorySort Sort = InventoryCountHistorySort.Time, bool Descending = true);

public sealed record InventoryCountHistoryRow(Guid Id, string Number, Guid WarehouseId, string? WarehouseName,
    Guid LocationId, string LocationCode, string? ZoneName, InventoryCountStatus Status,
    DateTimeOffset CreatedAtUtc, DateTimeOffset? PostedAtUtc, string EmployeeId, string EmployeeName,
    int LineCount, int DifferenceLineCount);

public sealed record InventoryCountHistorySummary(int PostedCount, int DistinctCountedCells,
    int WithDifferencesCount)
{
    public int WithoutDifferencesCount => PostedCount - WithDifferencesCount;
    public decimal? WithDifferencesPercent => PostedCount == 0 ? null : 100m * WithDifferencesCount / PostedCount;
}

public sealed record InventoryCountHistoryResult(InventoryCountHistorySummary Summary,
    int TotalItems, IReadOnlyList<InventoryCountHistoryRow> Rows);

public sealed record InventoryCountReportZone(Guid Id, string Name, ZoneType Type);
public sealed record InventoryCountReportUser(string Id, string Name);
public sealed record InventoryCountReportLookups(IReadOnlyList<CellStockWarehouse> Warehouses,
    IReadOnlyList<InventoryCountReportZone> Zones, IReadOnlyList<CellStockLocation> Locations);

public sealed record InventoryCountReportAudit(DateTimeOffset OccurredAtUtc, string EventType, string? ActorId,
    bool Resumed, Guid? SkuId, Guid? ItemId, DateOnly? ExpirationDate, decimal? CountedQuantity);

public sealed record InventoryCountReportDetail(InventoryCount Count,
    IReadOnlyDictionary<(Guid SkuId, DateOnly? ExpirationDate), decimal>? RouteReservations,
    IReadOnlyList<InventoryMovement> Movements, IReadOnlyList<InventoryCountReportAudit> Audit,
    IReadOnlyDictionary<string, string> UserNames, IReadOnlyDictionary<Guid, string> AuditSkuNames)
{
    public IReadOnlyDictionary<Guid, string?> AuditSkuCodes { get; init; } = new Dictionary<Guid, string?>();

    public decimal? GetRouteReservedQuantity(InventoryCountItem item) =>
        RouteReservations?.GetValueOrDefault((item.StockKeepingUnitId, item.ExpirationDate));

    public string UserName(string? id) => id is null ? "—" : UserNames.GetValueOrDefault(id, id);
}

public enum InventoryCountCoverageMode
{
    All,
    Counted,
    Missed
}

public sealed record InventoryCountCoverageFilter(InventoryCountReportScope Scope, InventoryCountCoverageMode Mode);

public sealed record InventoryCountCoverageDraft(Guid Id, string Number, DateTimeOffset OpenedAtUtc,
    DateTimeOffset LastActionAtUtc, string LastActionBy);

public sealed record InventoryCountCoverageShortage(string SkuName, DateOnly? ExpirationDate,
    decimal Quantity, string? Unit)
{
    public string? SkuCode { get; init; }
}

public sealed record InventoryCountCoverageRow(Guid LocationId, string LocationCode, string ZoneName,
    int PeriodPostedCount, DateTimeOffset? LastPostedAtUtc, string? LastPostedBy,
    InventoryCountCoverageDraft? Draft, string? OtherHoldReason,
    IReadOnlyList<InventoryCountCoverageShortage> Shortages)
{
    public bool IsCounted => PeriodPostedCount > 0;
    public bool HasBlocker => OtherHoldReason is not null || Shortages.Count > 0;
}

public sealed record InventoryCountCoverageSummary(int TotalCells, int CountedCells)
{
    public int MissedCells => TotalCells - CountedCells;
    public decimal? CoveragePercent => TotalCells == 0 ? null : 100m * CountedCells / TotalCells;
}

public sealed record InventoryCountCoverageResult(InventoryCountCoverageFilter Filter, string WarehouseName,
    string? ZoneName, string? AreaName, DateTimeOffset GeneratedAtUtc, InventoryCountCoverageSummary Summary,
    IReadOnlyList<InventoryCountCoverageRow> Rows);

public enum InventoryCountDiscrepancySort
{
    Sku,
    Shortage,
    Surplus,
    Net,
    AffectedCells
}

public sealed record InventoryCountDiscrepancyFilter(InventoryCountReportScope Scope,
    InventoryCountDiscrepancySort Sort = InventoryCountDiscrepancySort.Sku, bool Descending = false);

public sealed record InventoryCountDiscrepancyRow(Guid SkuId, string? SkuName, string? SkuCode, string? Unit,
    decimal ShortageQuantity, decimal SurplusQuantity, int AffectedCellsCount)
{
    public decimal NetQuantity => SurplusQuantity - ShortageQuantity;
}

public sealed record InventoryCountDiscrepancyResult(int TotalItems, IReadOnlyList<InventoryCountDiscrepancyRow> Rows);

public sealed record InventoryCountDiscrepancyDetailRow(Guid CountId, string CountNumber, Guid ItemId, int LineNumber,
    Guid SkuId, DateOnly? ExpirationDate, string? Unit, Guid WarehouseId, string? WarehouseName,
    Guid LocationId, string LocationCode, DateTimeOffset PostedAtUtc, string? PostedBy, decimal SignedCorrection);

public sealed record InventoryCountDiscrepancyDetails(Guid SkuId, InventoryCountDiscrepancyRow? Summary,
    int TotalItems, IReadOnlyList<InventoryCountDiscrepancyDetailRow> Rows);

public sealed record InventoryCountDiscrepancyExport(IReadOnlyList<InventoryCountDiscrepancyRow> Summary,
    IReadOnlyList<InventoryCountDiscrepancyDetailRow> Details);
