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
    public decimal? GetRouteReservedQuantity(InventoryCountItem item) =>
        RouteReservations?.GetValueOrDefault((item.StockKeepingUnitId, item.ExpirationDate));

    public string UserName(string? id) => id is null ? "—" : UserNames.GetValueOrDefault(id, id);
}
