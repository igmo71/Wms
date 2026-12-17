using Wms.Domain.Enums;

namespace Wms.Application.Reports;

public enum CellStockStatementMode
{
    Statement,
    EmptyCells
}

public enum CellStockClosingFilter
{
    Any,
    Zero,
    Nonzero
}

public enum CellStockHistoryStatus
{
    UnknownStart,
    Available,
    Partial,
    BeforeStart
}

public sealed record CellStockStatementFilter(
    Guid WarehouseId,
    DateOnly From,
    DateOnly To,
    Guid? LocationId,
    IReadOnlyList<ZoneType> ZoneTypes,
    IReadOnlyList<Guid> SkuIds,
    CellStockClosingFilter ClosingFilter,
    CellStockStatementMode Mode)
{
    public static IReadOnlyList<ZoneType> PhysicalZoneTypes { get; } =
        Array.AsReadOnly(new[] { ZoneType.Reserve, ZoneType.Storage, ZoneType.Receiving, ZoneType.Shipping });
}

public sealed record CellStockWarehouse(Guid Id, string? Name);

public sealed record CellStockLocation(
    Guid Id, Guid? ParentId, string Code, string Name, bool IsFolder, ZoneType? ZoneType, bool IsActive);

public sealed record CellStockSku(Guid Id, string? Name, string? Code, string? ArticleNumber);

public sealed record CellStockSkuPage(IReadOnlyList<CellStockSku> Items, bool HasNext);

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
    CellStockStatementFilter Filter,
    CellStockWarehouse Warehouse,
    CellStockLocation? Location,
    DateTimeOffset GeneratedAtUtc,
    DateTimeOffset? HistoryStartUtc,
    CellStockHistoryStatus History,
    IReadOnlyList<CellStockStatementRow> Rows,
    IReadOnlyList<CellStockStatementGroup> Groups,
    IReadOnlyList<CellStockEmptyCell> EmptyCells);