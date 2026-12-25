using Wms.Domain.Enums;

namespace Wms.Application.Reports;

public enum CellStockClosingFilter
{
    Any,
    Zero,
    Nonzero
}

public sealed record CellStockStatementFilter(
    Guid WarehouseId,
    DateOnly From,
    DateOnly To,
    Guid? LocationId,
    IReadOnlyList<ZoneType> ZoneTypes,
    IReadOnlyList<Guid> SkuIds,
    CellStockClosingFilter ClosingFilter)
{
    public static IReadOnlyList<ZoneType> PhysicalZoneTypes { get; } =
        Array.AsReadOnly(new[] { ZoneType.Reserve, ZoneType.Storage, ZoneType.Receiving, ZoneType.Shipping });
}

public sealed record EmptyCellsReportFilter(
    Guid WarehouseId,
    DateOnly AsOf,
    Guid? LocationId,
    IReadOnlyList<ZoneType> ZoneTypes);

public sealed record CellStockWarehouse(Guid Id, string? Name);

public sealed record CellStockLocation(
    Guid Id, Guid? ParentId, string Code, string Name, bool IsFolder, ZoneType? ZoneType, bool IsActive);

public sealed record CellStockSku(Guid Id, string? Name, string? Code, string? ArticleNumber);

public sealed record CellStockSkuPage(IReadOnlyList<CellStockSku> Items, int? TotalCount);

public readonly record struct CellStockQuantities(decimal Opening, decimal Incoming, decimal Outgoing)
{
    public decimal Closing => Opening + Incoming - Outgoing;
}

public sealed record CellStockStatementRow(
    Guid LocationId, string LocationCode, ZoneType ZoneType,
    Guid SkuId, string? SkuName, string? SkuCode, string? Unit, CellStockQuantities Quantities);

public sealed record CellStockStatementGroup(
    Guid SkuId, string? SkuName, string? SkuCode, string? Unit,
    CellStockQuantities Quantities, IReadOnlyList<CellStockStatementRow> Locations);

public sealed record CellStockEmptyCell(Guid Id, string Code, ZoneType ZoneType);

public sealed record CellStockStatementResult(
    bool IsBeforeHistoryStart,
    IReadOnlyList<CellStockStatementRow> Rows,
    IReadOnlyList<CellStockStatementGroup> Groups);

public sealed record EmptyCellsReportResult(
    bool IsBeforeHistoryStart, int TotalCount, IReadOnlyList<CellStockEmptyCell> Cells)
{
    public int EmptyCount => Cells.Count;
    public int OccupiedCount => TotalCount - EmptyCount;
}
