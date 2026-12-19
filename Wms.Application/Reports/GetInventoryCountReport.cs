using Wms.Application.Authorization;
using Wms.Common;
using Wms.Domain.Enums;

namespace Wms.Application.Reports;

public sealed class GetInventoryCountReport(IInventoryCountReportStore store, WarehousePermission permission,
    TimeProvider timeProvider)
{
    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);
    public DateTimeOffset ToLocalTime(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, timeProvider.LocalTimeZone);

    public Task<OperationResult<InventoryCountReportLookups>> ReadLookupsAsync(string? userId, Guid? warehouseId,
        CancellationToken ct = default) =>
        ReadAsync(userId, () => store.ReadLookupsAsync(warehouseId, ct), ct);

    public Task<OperationResult<IReadOnlyList<CellStockSku>>> SearchSkusAsync(string? userId, string? text,
        Guid? id = null, CancellationToken ct = default) =>
        ReadAsync(userId, () => store.SearchSkusAsync(text, id, ct), ct);

    public Task<OperationResult<IReadOnlyList<InventoryCountReportUser>>> SearchUsersAsync(string? userId,
        string? text, string? id = null, CancellationToken ct = default) =>
        ReadAsync(userId, () => store.SearchUsersAsync(text, id, ct), ct);

    public Task<OperationResult<InventoryCountHistoryResult>> ReadHistoryAsync(string? userId,
        InventoryCountHistoryFilter filter, int skip, int take, CancellationToken ct = default) =>
        ReadAsync(userId, () => ReadHistoryCoreAsync(filter, skip, take, ct), ct);

    public Task<OperationResult<InventoryCountReportDetail>> ReadDetailAsync(string? userId, Guid id,
        CancellationToken ct = default) =>
        ReadAsync(userId, () => store.ReadDetailAsync(id, ct), ct);

    private Task<OperationResult<InventoryCountHistoryResult>> ReadHistoryCoreAsync(
        InventoryCountHistoryFilter filter, int skip, int take, CancellationToken ct)
    {
        var scope = filter.Scope;
        if (ValidateScope(scope) is { } scopeError)
            return Task.FromResult(OperationResult<InventoryCountHistoryResult>.Failure(scopeError));
        if (skip < 0 || take < 1 || !Enum.IsDefined(filter.Sort) || !Enum.IsDefined(filter.Differences)
            || (filter.Status.HasValue && !Enum.IsDefined(filter.Status.Value)))
            return Task.FromResult(OperationResult<InventoryCountHistoryResult>.Failure(
                OperationError.Invalid("Некорректные параметры истории инвентаризации.")));

        if (filter.OpenDraftsOnly)
            filter = filter with { Status = InventoryCountStatus.Draft, Differences = InventoryCountDifferenceFilter.Any };

        return store.ReadHistoryAsync(filter, StartOfDay(scope.From), StartOfDay(scope.To.AddDays(1)), skip, take, ct);
    }

    public Task<OperationResult<InventoryCountCoverageResult>> ReadCoverageAsync(string? userId,
        InventoryCountCoverageFilter filter, CancellationToken ct = default) =>
        ReadAsync(userId, () => ReadCoverageCoreAsync(filter, ct), ct);

    private Task<OperationResult<InventoryCountCoverageResult>> ReadCoverageCoreAsync(
        InventoryCountCoverageFilter filter, CancellationToken ct)
    {
        var scope = filter.Scope with { UserId = null, SkuId = null };
        if (scope.WarehouseId is null)
            return Task.FromResult(OperationResult<InventoryCountCoverageResult>.Failure(
                OperationError.Invalid("Выберите склад для контроля пересчёта.")));
        if (ValidateScope(scope) is { } scopeError)
            return Task.FromResult(OperationResult<InventoryCountCoverageResult>.Failure(scopeError));
        if (!Enum.IsDefined(filter.Mode))
            return Task.FromResult(OperationResult<InventoryCountCoverageResult>.Failure(
                OperationError.Invalid("Некорректный режим контроля пересчёта.")));

        return store.ReadCoverageAsync(filter with { Scope = scope }, StartOfDay(scope.From),
            StartOfDay(scope.To.AddDays(1)), timeProvider.GetUtcNow(), ct);
    }

    public Task<OperationResult<InventoryCountDiscrepancyResult>> ReadDiscrepanciesAsync(string? userId,
        InventoryCountDiscrepancyFilter filter, int skip, int take, CancellationToken ct = default) =>
        ReadAsync(userId, () => ReadDiscrepanciesCoreAsync(filter, skip, take, ct), ct);

    public Task<OperationResult<InventoryCountDiscrepancyDetails>> ReadDiscrepancyDetailsAsync(string? userId,
        InventoryCountReportScope scope, Guid skuId, int skip, int take, CancellationToken ct = default) =>
        ReadAsync(userId, () => ReadDiscrepancyDetailsCoreAsync(scope, skuId, skip, take, ct), ct);

    private Task<OperationResult<InventoryCountDiscrepancyResult>> ReadDiscrepanciesCoreAsync(
        InventoryCountDiscrepancyFilter filter, int skip, int take, CancellationToken ct)
    {
        if (ValidateScope(filter.Scope) is { } scopeError)
            return Task.FromResult(OperationResult<InventoryCountDiscrepancyResult>.Failure(scopeError));
        if (skip < 0 || take < 1 || !Enum.IsDefined(filter.Sort))
            return Task.FromResult(OperationResult<InventoryCountDiscrepancyResult>.Failure(
                OperationError.Invalid("Некорректные параметры отчёта по расхождениям.")));

        return store.ReadDiscrepanciesAsync(filter, StartOfDay(filter.Scope.From),
            StartOfDay(filter.Scope.To.AddDays(1)), skip, take, ct);
    }

    private Task<OperationResult<InventoryCountDiscrepancyDetails>> ReadDiscrepancyDetailsCoreAsync(
        InventoryCountReportScope scope, Guid skuId, int skip, int take, CancellationToken ct)
    {
        if (ValidateScope(scope) is { } scopeError)
            return Task.FromResult(OperationResult<InventoryCountDiscrepancyDetails>.Failure(scopeError));
        if (skip < 0 || take < 1 || skuId == Guid.Empty || (scope.SkuId.HasValue && scope.SkuId != skuId))
            return Task.FromResult(OperationResult<InventoryCountDiscrepancyDetails>.Failure(
                OperationError.Invalid("Некорректные параметры детализации расхождений.")));

        return store.ReadDiscrepancyDetailsAsync(scope, skuId, StartOfDay(scope.From),
            StartOfDay(scope.To.AddDays(1)), skip, take, ct);
    }

    public Task<OperationResult<InventoryCountDiscrepancyExport>> ReadDiscrepancyExportAsync(string? userId,
        InventoryCountDiscrepancyFilter filter, CancellationToken ct = default) =>
        ReadAsync(userId, () => ReadDiscrepancyExportCoreAsync(filter, ct), ct);

    private Task<OperationResult<InventoryCountDiscrepancyExport>> ReadDiscrepancyExportCoreAsync(
        InventoryCountDiscrepancyFilter filter, CancellationToken ct)
    {
        if (ValidateScope(filter.Scope) is { } scopeError)
            return Task.FromResult(OperationResult<InventoryCountDiscrepancyExport>.Failure(scopeError));
        if (!Enum.IsDefined(filter.Sort))
            return Task.FromResult(OperationResult<InventoryCountDiscrepancyExport>.Failure(
                OperationError.Invalid("Некорректные параметры отчёта по расхождениям.")));

        return store.ReadDiscrepancyExportAsync(filter, StartOfDay(filter.Scope.From),
            StartOfDay(filter.Scope.To.AddDays(1)), ct);
    }

    private static OperationError? ValidateScope(InventoryCountReportScope scope)
    {
        if (scope.From == DateOnly.MinValue || scope.To == DateOnly.MaxValue || scope.From > scope.To)
            return OperationError.Invalid("Укажите корректные даты начала и окончания периода.");
        if (scope.WarehouseId == Guid.Empty || scope.LocationId == Guid.Empty || scope.ZoneId == Guid.Empty
            || scope.SkuId == Guid.Empty || (scope.WarehouseId is null && (scope.ZoneId.HasValue || scope.LocationId.HasValue)))
            return OperationError.Invalid("Выберите корректный склад и адресную область.");
        return null;
    }

    private async Task<OperationResult<T>> ReadAsync<T>(string? userId,
        Func<Task<OperationResult<T>>> read, CancellationToken ct)
    {
        var access = await permission.RequireOperatorOrManagerAsync(userId, ct);
        if (!access.IsSuccess)
            return access.Error!;
        return await read();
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
