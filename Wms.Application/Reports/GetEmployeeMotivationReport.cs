namespace Wms.Application.Reports;

public sealed class GetEmployeeMotivationReport(IEmployeeMotivationReportStore store, TimeProvider timeProvider)
{
    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public DateTimeOffset ToLocalTime(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, timeProvider.LocalTimeZone);

    public Task<EmployeeMotivationSummary> ReadSummaryAsync(EmployeeMotivationPeriod period,
        EmployeeMotivationSort sort, bool descending, int skip, int take, CancellationToken ct = default)
    {
        ValidatePage(skip, take);
        if (!Enum.IsDefined(sort))
            throw new ArgumentOutOfRangeException(nameof(sort));

        return store.ReadSummaryAsync(ToFilter(period), sort, descending, skip, take, ct);
    }

    public Task<EmployeeMotivationDetails> ReadDetailsAsync(EmployeeMotivationPeriod period,
        EmployeeMotivationMetric metric, EmployeeMotivationViewer viewer, int skip, int take,
        CancellationToken ct = default)
    {
        ValidatePage(skip, take);
        ArgumentException.ThrowIfNullOrWhiteSpace(period.UserId);
        ArgumentException.ThrowIfNullOrWhiteSpace(viewer.UserId);
        if (!Enum.IsDefined(metric))
            throw new ArgumentOutOfRangeException(nameof(metric));

        return store.ReadDetailsAsync(ToFilter(period), metric, viewer, skip, take, ct);
    }

    public Task<IReadOnlyList<EmployeeMotivationUser>> SearchUsersAsync(EmployeeMotivationPeriod period,
        string? text, CancellationToken ct = default) =>
        store.SearchUsersAsync(ToFilter(period with { UserId = null }), text, ct);

    public Task<EmployeeMotivationUser> ReadUserAsync(string userId, CancellationToken ct = default) =>
        store.ReadUserAsync(userId, ct);

    public Task<EmployeeMotivationWarehouse?> ReadWarehouseAsync(Guid warehouseId, CancellationToken ct = default) =>
        store.ReadWarehouseAsync(warehouseId, ct);

    public Task<EmployeeMotivationWarehouse?> ReadDefaultWarehouseAsync(string userId, CancellationToken ct = default) =>
        store.ReadDefaultWarehouseAsync(userId, ct);

    public Task<IReadOnlyList<EmployeeMotivationWarehouse>> SearchWarehousesAsync(string? text,
        CancellationToken ct = default) => store.SearchWarehousesAsync(text, ct);

    private EmployeeMotivationFilter ToFilter(EmployeeMotivationPeriod period)
    {
        if (period.From > period.To || period.From == DateOnly.MinValue || period.To == DateOnly.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(period));

        return new EmployeeMotivationFilter(StartOfDay(period.From), StartOfDay(period.To.AddDays(1)),
            period.WarehouseId, period.UserId);
    }

    private DateTimeOffset StartOfDay(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        var zone = timeProvider.LocalTimeZone;
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(1);

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone));
    }

    private static void ValidatePage(int skip, int take)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfLessThan(take, 1);
    }
}
