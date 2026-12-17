using Wms.Application.Authorization;
using Wms.Common;
using Wms.Domain.Enums;

namespace Wms.Application.Reports;

public sealed class GetCellStockStatement(
    ICellStockStatementStore store, WarehousePermission permission, TimeProvider timeProvider)
{
    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public async Task<OperationResult<IReadOnlyList<CellStockWarehouse>>> ReadWarehousesAsync(
        string? userId, CancellationToken ct = default)
    {
        var authorization = await permission.RequireManagerAsync(userId, ct);
        if (!authorization.IsSuccess)
            return authorization.Error!;

        return OperationResult<IReadOnlyList<CellStockWarehouse>>.Success(await store.ReadWarehousesAsync(ct));
    }

    public async Task<OperationResult<IReadOnlyList<CellStockLocation>>> ReadLocationsAsync(
        string? userId, Guid warehouseId, CancellationToken ct = default)
    {
        var authorization = await permission.RequireManagerAsync(userId, ct);
        if (!authorization.IsSuccess)
            return authorization.Error!;

        return await store.ReadLocationsAsync(warehouseId, ct);
    }

    public async Task<OperationResult<CellStockSkuPage>> SearchSkusAsync(
        string? userId, string? text, int skip, int take, bool includeTotal, CancellationToken ct = default)
    {
        var authorization = await permission.RequireManagerAsync(userId, ct);
        if (!authorization.IsSuccess)
            return authorization.Error!;

        if (skip < 0 || take < 0)
            return OperationError.Invalid("Некорректный диапазон поиска SKU.");

        if (string.IsNullOrWhiteSpace(text))
            return new CellStockSkuPage([], 0);

        return await store.SearchSkusAsync(text, skip, take, includeTotal, ct);
    }

    public async Task<OperationResult<CellStockStatementResult>> ExecuteAsync(
        string? userId, CellStockStatementFilter filter, CancellationToken ct = default)
    {
        var authorization = await permission.RequireManagerAsync(userId, ct);
        if (!authorization.IsSuccess)
            return authorization.Error!;

        if (filter.From == DateOnly.MinValue || filter.To == DateOnly.MaxValue || filter.From > filter.To)
            return OperationError.Invalid("Укажите корректные даты начала и окончания периода.");

        if (ValidateScope(filter.WarehouseId, filter.ZoneTypes) is { } scopeError)
            return scopeError;

        if (!Enum.IsDefined(filter.ClosingFilter))
            return OperationError.Invalid("Некорректные параметры ведомости.");

        var toExclusiveUtc = EndExclusive(filter.To);
        var fromUtc = StartOfDay(filter.From);

        filter = filter with
        {
            ZoneTypes = filter.ZoneTypes.Distinct().ToArray(),
            SkuIds = filter.SkuIds.Distinct().ToArray()
        };

        var read = await store.ReadStatementAsync(filter, fromUtc, toExclusiveUtc, ct);
        if (!read.IsSuccess)
            return read.Error!;

        var data = read.Value!;
        var isBeforeHistoryStart = data.HistoryStartUtc is { } start && toExclusiveUtc <= start;
        CellStockStatementGroup[] groups = data.IsFolder
            ? data.Rows.GroupBy(row => row.SkuId).Select(SumLocations).ToArray()
            : [];

        return new CellStockStatementResult(
            isBeforeHistoryStart, groups.Length == 0 ? data.Rows : [], groups);
    }

    public async Task<OperationResult<EmptyCellsReportResult>> ReadEmptyCellsAsync(
        string? userId, EmptyCellsReportFilter filter, CancellationToken ct = default)
    {
        var authorization = await permission.RequireManagerAsync(userId, ct);
        if (!authorization.IsSuccess)
            return authorization.Error!;

        if (filter.AsOf == DateOnly.MinValue || filter.AsOf == DateOnly.MaxValue)
            return OperationError.Invalid("Укажите корректную дату.");

        if (ValidateScope(filter.WarehouseId, filter.ZoneTypes) is { } scopeError)
            return scopeError;

        filter = filter with { ZoneTypes = filter.ZoneTypes.Distinct().ToArray() };
        return await store.ReadEmptyCellsAsync(filter, EndExclusive(filter.AsOf), ct);
    }

    private static OperationError? ValidateScope(Guid warehouseId, IReadOnlyList<ZoneType> zoneTypes)
    {
        if (warehouseId == Guid.Empty)
            return OperationError.Invalid("Выберите склад.");

        if (zoneTypes.Count == 0 || zoneTypes.Any(type => !CellStockStatementFilter.PhysicalZoneTypes.Contains(type)))
            return OperationError.Invalid("Выберите один или несколько видов ячеек.");

        return null;
    }

    private DateTimeOffset EndExclusive(DateOnly date)
    {
        var now = timeProvider.GetUtcNow();
        var nextDayUtc = StartOfDay(date.AddDays(1));
        return nextDayUtc <= now ? nextDayUtc : now;
    }

    private static CellStockStatementGroup SumLocations(IGrouping<Guid, CellStockStatementRow> locations)
    {
        var rows = locations.ToArray();
        var sku = rows[0];
        var totals = new CellStockQuantities(
            rows.Sum(row => row.Quantities.Opening),
            rows.Sum(row => row.Quantities.Incoming),
            rows.Sum(row => row.Quantities.Outgoing));
        return new CellStockStatementGroup(sku.SkuId, sku.SkuName, sku.SkuCode, sku.Unit, totals, rows);
    }

    private DateTimeOffset StartOfDay(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        var zone = timeProvider.LocalTimeZone;
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(1);

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone));
    }
}