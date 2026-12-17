using Wms.Application.Authorization;
using Wms.Common;

namespace Wms.Application.Reports;

public sealed class GetCellStockStatement(
    ICellStockStatementStore store, WarehousePermission permission, TimeProvider timeProvider)
{
    private const int SkuPageSize = 20;

    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public DateTimeOffset ToLocalTime(DateTimeOffset utc) =>
        TimeZoneInfo.ConvertTime(utc, timeProvider.LocalTimeZone);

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
        string? userId, string? text, int page, CancellationToken ct = default)
    {
        var authorization = await permission.RequireManagerAsync(userId, ct);
        if (!authorization.IsSuccess)
            return authorization.Error!;

        if (page < 0 || page > int.MaxValue / SkuPageSize)
            return OperationError.Invalid("Некорректная страница поиска SKU.");

        if (string.IsNullOrWhiteSpace(text))
            return new CellStockSkuPage([], false);

        return await store.SearchSkusAsync(text, page * SkuPageSize, SkuPageSize, ct);
    }

    public async Task<OperationResult<CellStockStatementResult>> ExecuteAsync(
        string? userId, CellStockStatementFilter filter, CancellationToken ct = default)
    {
        var authorization = await permission.RequireManagerAsync(userId, ct);
        if (!authorization.IsSuccess)
            return authorization.Error!;

        if (filter.From == DateOnly.MinValue || filter.To == DateOnly.MaxValue || filter.From > filter.To)
            return OperationError.Invalid("Укажите корректные даты начала и окончания периода.");

        if (filter.WarehouseId == Guid.Empty)
            return OperationError.Invalid("Выберите склад.");

        if (filter.ZoneTypes.Count == 0
            || filter.ZoneTypes.Any(type => !CellStockStatementFilter.PhysicalZoneTypes.Contains(type)))
            return OperationError.Invalid("Выберите один или несколько видов ячеек.");

        if (!Enum.IsDefined(filter.Mode) || !Enum.IsDefined(filter.ClosingFilter))
            return OperationError.Invalid("Некорректные параметры ведомости.");

        var generatedAtUtc = timeProvider.GetUtcNow();
        var fromUtc = StartOfDay(filter.From);
        var nextDayUtc = StartOfDay(filter.To.AddDays(1));
        var toExclusiveUtc = nextDayUtc <= generatedAtUtc ? nextDayUtc : generatedAtUtc;

        filter = filter with
        {
            ZoneTypes = filter.ZoneTypes.Distinct().ToArray(),
            SkuIds = filter.SkuIds.Distinct().ToArray()
        };

        var read = await store.ReadAsync(filter, fromUtc, toExclusiveUtc, ct);
        if (!read.IsSuccess)
            return read.Error!;

        var data = read.Value!;
        var history = data.HistoryStartUtc switch
        {
            null => CellStockHistoryStatus.UnknownStart,
            DateTimeOffset start when toExclusiveUtc <= start => CellStockHistoryStatus.BeforeStart,
            DateTimeOffset start when fromUtc < start => CellStockHistoryStatus.Partial,
            _ => CellStockHistoryStatus.Available
        };
        CellStockStatementGroup[] groups = data.Location is { IsFolder: true }
            ? data.Rows.GroupBy(row => row.SkuId).Select(SumLocations).ToArray()
            : [];

        return new CellStockStatementResult(
            filter, data.Warehouse, data.Location, generatedAtUtc, data.HistoryStartUtc, history,
            groups.Length == 0 ? data.Rows : [], groups, data.EmptyCells);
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