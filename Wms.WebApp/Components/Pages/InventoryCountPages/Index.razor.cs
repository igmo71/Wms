using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Wms.Application.Reports;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.WebApp.Components.Pages.InventoryCountPages;

public partial class Index : IDisposable
{
    private const int PageSize = 25;

    [SupplyParameterFromQuery(Name = "view")] public string? ViewQuery { get; set; }
    [SupplyParameterFromQuery(Name = "coverage")] public string? CoverageQuery { get; set; }
    [SupplyParameterFromQuery(Name = "discrepancySort")] public string? DiscrepancySortQuery { get; set; }
    [SupplyParameterFromQuery(Name = "discrepancyDescending")] public string? DiscrepancyDescendingQuery { get; set; }
    [SupplyParameterFromQuery(Name = "detailSku")] public string? DetailSkuQuery { get; set; }
    [SupplyParameterFromQuery(Name = "summaryPage")] public string? SummaryPageQuery { get; set; }
    [SupplyParameterFromQuery(Name = "detailPage")] public string? DetailPageQuery { get; set; }
    [SupplyParameterFromQuery(Name = "from")] public string? FromQuery { get; set; }
    [SupplyParameterFromQuery(Name = "to")] public string? ToQuery { get; set; }
    [SupplyParameterFromQuery(Name = "warehouse")] public string? WarehouseQuery { get; set; }
    [SupplyParameterFromQuery(Name = "zone")] public string? ZoneQuery { get; set; }
    [SupplyParameterFromQuery(Name = "location")] public string? LocationQuery { get; set; }
    [SupplyParameterFromQuery(Name = "employee")] public string? EmployeeQuery { get; set; }
    [SupplyParameterFromQuery(Name = "sku")] public string? SkuQuery { get; set; }
    [SupplyParameterFromQuery(Name = "status")] public string? StatusQuery { get; set; }
    [SupplyParameterFromQuery(Name = "differences")] public string? DifferenceQuery { get; set; }
    [SupplyParameterFromQuery(Name = "openDrafts")] public string? OpenDraftsQuery { get; set; }
    [SupplyParameterFromQuery(Name = "sort")] public string? SortQuery { get; set; }
    [SupplyParameterFromQuery(Name = "descending")] public string? DescendingQuery { get; set; }

    [Inject] private GetInventoryCountReport Report { get; set; } = null!;
    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;
    [Inject] private CurrentUserWarehouse CurrentUserWarehouse { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private ILogger<Index> Logger { get; set; } = null!;

    private readonly CancellationTokenSource _lifetime = new();
    private string? _userId;
    private Guid? _preferredWarehouse;
    private InventoryCountReportLookups _lookups = new([], [], []);
    private DateTime? _from;
    private DateTime? _to;
    private Guid? _warehouseId;
    private Guid? _zoneId;
    private CellStockLocation? _location;
    private InventoryCountReportUser? _employee;
    private CellStockSku? _sku;
    private InventoryCountStatus? _status;
    private InventoryCountDifferenceFilter _differences;
    private bool _openDrafts;
    private InventoryCountHistorySort _sort;
    private bool _descending = true;
    private InventoryCountReportView _view;
    private InventoryCountCoverageMode _coverageMode;
    private InventoryCountDiscrepancySort _discrepancySort;
    private bool _discrepancyDescending;
    private Guid? _detailSku;
    private int _summaryPage;
    private int _detailPage;
    private InventoryCountDiscrepancyResult? _discrepancyResult;
    private InventoryCountDiscrepancyDetails? _discrepancyDetails;
    private InventoryCountReportState? _applied;
    private InventoryCountCoverageResult? _coverageResult;
    private InventoryCountHistoryResult? _result;
    private bool _loading;
    private string? _error;
    private int _page;
    private int _version;
    private bool _disposed;

    private int PageCount => _result is null || _result.TotalItems == 0 ? 1
        : (_result.TotalItems - 1) / PageSize + 1;

    protected override async Task OnInitializedAsync()
    {
        _userId = (await Authentication.GetAuthenticationStateAsync()).User.FindFirstValue(ClaimTypes.NameIdentifier);
        _preferredWarehouse = (await CurrentUserWarehouse.ReadAsync(_lifetime.Token))?.Id;
    }

    protected override async Task OnParametersSetAsync()
    {
        var version = ++_version;
        _loading = true;
        _error = null;
        _result = null;
        _coverageResult = null;
        _discrepancyResult = null;
        _discrepancyDetails = null;
        _applied = null;
        _page = 0;
        var parsed = InventoryCountReportNavigation.Parse(new Uri(Navigation.Uri), Report.Today, _preferredWarehouse);
        var state = parsed.Value ?? new InventoryCountReportState(
            InventoryCountReportNavigation.Default(Report.Today, _preferredWarehouse),
            InventoryCountReportView.History, InventoryCountCoverageMode.All);
        var filter = state.History;
        _view = state.View;
        _coverageMode = state.CoverageMode;
        _discrepancySort = state.DiscrepancySort;
        _discrepancyDescending = state.DiscrepancyDescending;
        _detailSku = state.DetailSku;
        _summaryPage = state.SummaryPage;
        _detailPage = state.DetailPage;
        _from = filter.Scope.From.ToDateTime(TimeOnly.MinValue);
        _to = filter.Scope.To.ToDateTime(TimeOnly.MinValue);
        _warehouseId = filter.Scope.WarehouseId;
        _zoneId = filter.Scope.ZoneId;
        _status = filter.OpenDraftsOnly ? InventoryCountStatus.Draft : filter.Status;
        _openDrafts = filter.OpenDraftsOnly;
        _differences = _openDrafts ? InventoryCountDifferenceFilter.Any : filter.Differences;
        _sort = filter.Sort;
        _descending = filter.Descending;
        _location = null;
        _employee = null;
        _sku = null;

        try
        {
            var lookup = await Report.ReadLookupsAsync(_userId, _warehouseId, _lifetime.Token);
            if (!IsCurrent(version))
                return;
            if (!lookup.IsSuccess)
            {
                _error = lookup.Error!.Message;
                var fallback = await Report.ReadLookupsAsync(_userId, null, _lifetime.Token);
                if (IsCurrent(version) && fallback.IsSuccess)
                    _lookups = fallback.Value!;
                return;
            }

            _lookups = lookup.Value!;
            if (filter.Scope.LocationId is Guid locationId)
            {
                _location = _lookups.Locations.FirstOrDefault(x => x.Id == locationId);
                if (_location is null)
                {
                    _error = "Адресная область из ссылки недоступна на выбранном складе.";
                    return;
                }
            }

            if (filter.Scope.UserId is { } employeeId)
            {
                var users = await Report.SearchUsersAsync(_userId, null, employeeId, _lifetime.Token);
                if (!IsCurrent(version))
                    return;
                if (!users.IsSuccess)
                {
                    _error = users.Error!.Message;
                    return;
                }
                _employee = users.Value!.FirstOrDefault();
            }

            if (filter.Scope.SkuId is Guid skuId)
            {
                var skus = await Report.SearchSkusAsync(_userId, null, skuId, _lifetime.Token);
                if (!IsCurrent(version))
                    return;
                if (!skus.IsSuccess)
                {
                    _error = skus.Error!.Message;
                    return;
                }
                _sku = skus.Value!.FirstOrDefault() ?? new CellStockSku(skuId, "Товар не найден", skuId.ToString(), null);
            }

            if (!parsed.IsSuccess)
            {
                _error = parsed.Error!.Message;
                return;
            }

            _applied = state;
            if (state.View == InventoryCountReportView.Coverage)
                await ReadCoverageAsync(state.Coverage, version);
            else if (state.View == InventoryCountReportView.Discrepancies)
                await ReadDiscrepanciesAsync(state, version);
            else
                await ReadPageAsync(filter, 0, version);
        }
        catch (OperationCanceledException) when (_disposed)
        {
        }
        catch (Exception exception)
        {
            if (IsCurrent(version))
            {
                Logger.LogError(exception, "Failed to initialize inventory count history.");
                _error = "Не удалось загрузить фильтры истории инвентаризации.";
            }
        }
        finally
        {
            if (IsCurrent(version))
                _loading = false;
        }
    }

    private async Task ChangeWarehouseAsync(Guid? warehouseId)
    {
        var version = ++_version;
        _warehouseId = warehouseId;
        _lookups = new(_lookups.Warehouses, [], []);
        _zoneId = null;
        _location = null;
        ClearReport();
        _loading = true;
        try
        {
            var result = await Report.ReadLookupsAsync(_userId, warehouseId, _lifetime.Token);
            if (!IsCurrent(version))
                return;
            if (result.IsSuccess)
                _lookups = result.Value!;
            else
                _error = result.Error!.Message;
        }
        catch (OperationCanceledException) when (_disposed)
        {
        }
        catch (Exception exception)
        {
            if (IsCurrent(version))
            {
                Logger.LogError(exception, "Failed to load inventory count warehouse filters.");
                _error = "Не удалось загрузить складскую топологию.";
            }
        }
        finally
        {
            if (IsCurrent(version))
                _loading = false;
        }
    }

    private void ClearReport()
    {
        _result = null;
        _coverageResult = null;
        _discrepancyResult = null;
        _discrepancyDetails = null;
        _applied = null;
        _error = null;
        _page = 0;
        _detailSku = null;
        _summaryPage = 0;
        _detailPage = 0;
    }

    private Task OpenDraftsChangedAsync()
    {
        if (_openDrafts)
        {
            _status = InventoryCountStatus.Draft;
            _differences = InventoryCountDifferenceFilter.Any;
            if (_from is null || _to is null || _from.Value.Date > _to.Value.Date)
            {
                var defaults = InventoryCountReportNavigation.Default(Report.Today, _warehouseId);
                _from = defaults.Scope.From.ToDateTime(TimeOnly.MinValue);
                _to = defaults.Scope.To.ToDateTime(TimeOnly.MinValue);
            }
        }
        else
            _status = null;

        ClearReport();
        return ApplyAsync();
    }

    private Task ChangeViewAsync(InventoryCountReportView view)
    {
        if (_view == view)
            return Task.CompletedTask;
        _view = view;
        ClearReport();
        return ApplyAsync();
    }

    private Task ChangeCoverageModeAsync()
    {
        ClearReport();
        return ApplyAsync();
    }

    private async Task ApplyAsync()
    {
        if (_from is not DateTime from || _to is not DateTime to || from.Date > to.Date)
        {
            _error = "Укажите корректные даты начала и окончания периода.";
            return;
        }

        var scope = new InventoryCountReportScope(DateOnly.FromDateTime(from), DateOnly.FromDateTime(to),
            _warehouseId, _zoneId, _location?.Id, _employee?.Id, _sku?.Id);
        var filter = new InventoryCountHistoryFilter(scope, _status, _differences, _openDrafts, _sort, _descending);
        var state = new InventoryCountReportState(filter, _view, _coverageMode,
            _discrepancySort, _discrepancyDescending, _detailSku, _summaryPage, _detailPage);
        var url = InventoryCountReportNavigation.ListUrl(state);
        if (!string.Equals(Navigation.ToAbsoluteUri(url).AbsoluteUri, Navigation.Uri, StringComparison.Ordinal))
        {
            Navigation.NavigateTo(url);
            return;
        }

        _applied = state;
        await LoadPageAsync(0);
    }

    private Task PreviousPageAsync() => LoadPageAsync(_page - 1);
    private Task NextPageAsync() => LoadPageAsync(_page + 1);

    private async Task LoadPageAsync(int page)
    {
        if (_applied is not { } state || page < 0)
            return;
        var version = ++_version;
        _loading = true;
        _error = null;
        try
        {
            if (state.View == InventoryCountReportView.Coverage)
                await ReadCoverageAsync(state.Coverage, version);
            else if (state.View == InventoryCountReportView.Discrepancies)
                await ReadDiscrepanciesAsync(state, version);
            else
                await ReadPageAsync(state.History, page, version);
        }
        finally
        {
            if (IsCurrent(version))
                _loading = false;
        }
    }

    private async Task ReadCoverageAsync(InventoryCountCoverageFilter filter, int version)
    {
        try
        {
            var result = await Report.ReadCoverageAsync(_userId, filter, _lifetime.Token);
            if (!IsCurrent(version))
                return;
            _coverageResult = result.IsSuccess ? result.Value : null;
            if (!result.IsSuccess)
                _error = result.Error!.Message;
        }
        catch (OperationCanceledException) when (_disposed)
        {
        }
        catch (Exception exception)
        {
            if (IsCurrent(version))
            {
                Logger.LogError(exception, "Failed to load inventory count coverage.");
                _coverageResult = null;
                _error = "Не удалось сформировать контроль пересчёта ячеек. Повторите запрос.";
            }
        }
    }

    private async Task ReadDiscrepanciesAsync(InventoryCountReportState state, int version)
    {
        try
        {
            if (state.DetailSku is Guid skuId)
            {
                var result = await Report.ReadDiscrepancyDetailsAsync(_userId, state.History.Scope, skuId,
                    state.DetailPage * PageSize, PageSize, _lifetime.Token);
                if (!IsCurrent(version))
                    return;
                _discrepancyDetails = result.IsSuccess ? result.Value : null;
                if (!result.IsSuccess)
                {
                    _error = result.Error!.Message;
                    return;
                }

                _detailPage = Math.Min(state.DetailPage, LastPage(_discrepancyDetails!.TotalItems));
                if (_detailPage != state.DetailPage)
                {
                    var updated = state with { DetailPage = _detailPage };
                    _applied = updated;
                    if (_discrepancyDetails.TotalItems > 0)
                        await ReadDiscrepanciesAsync(updated, version);
                }
            }
            else
            {
                var result = await Report.ReadDiscrepanciesAsync(_userId, state.Discrepancies,
                    state.SummaryPage * PageSize, PageSize, _lifetime.Token);
                if (!IsCurrent(version))
                    return;
                _discrepancyResult = result.IsSuccess ? result.Value : null;
                if (!result.IsSuccess)
                {
                    _error = result.Error!.Message;
                    return;
                }

                _summaryPage = Math.Min(state.SummaryPage, LastPage(_discrepancyResult!.TotalItems));
                if (_summaryPage != state.SummaryPage)
                {
                    var updated = state with { SummaryPage = _summaryPage };
                    _applied = updated;
                    if (_discrepancyResult.TotalItems > 0)
                        await ReadDiscrepanciesAsync(updated, version);
                }
            }
        }
        catch (OperationCanceledException) when (_disposed)
        {
        }
        catch (Exception exception)
        {
            if (IsCurrent(version))
            {
                Logger.LogError(exception, "Failed to load inventory count discrepancies.");
                _discrepancyResult = null;
                _discrepancyDetails = null;
                _error = "Не удалось сформировать отчёт по расхождениям. Повторите запрос.";
            }
        }
    }

    private static int LastPage(int totalItems) => totalItems == 0 ? 0 : (totalItems - 1) / PageSize;

    private async Task ChangeDiscrepancyPageAsync(int page)
    {
        if (_applied is not { View: InventoryCountReportView.Discrepancies } state || page < 0)
            return;

        if (state.DetailSku.HasValue)
        {
            _detailPage = page;
            _applied = state with { DetailPage = page };
        }
        else
        {
            _summaryPage = page;
            _applied = state with { SummaryPage = page };
        }

        await LoadPageAsync(0);
    }

    private string DiscrepancySkuHref(Guid skuId) => _applied is { } state
        ? InventoryCountReportNavigation.ListUrl(state with { DetailSku = skuId, DetailPage = 0 })
        : string.Empty;
    private string DiscrepancySummaryHref => _applied is { } state
        ? InventoryCountReportNavigation.ListUrl(state with { DetailSku = null, DetailPage = 0 })
        : InventoryCountReportNavigation.Path;

    private async Task ReadPageAsync(InventoryCountHistoryFilter filter, int page, int version)
    {
        try
        {
            var result = await Report.ReadHistoryAsync(_userId, filter, page * PageSize, PageSize, _lifetime.Token);
            if (!IsCurrent(version))
                return;
            if (!result.IsSuccess)
            {
                _result = null;
                _error = result.Error!.Message;
                return;
            }

            _result = result.Value!;
            _page = _result.TotalItems == 0 ? 0 : page;
            if (_result.TotalItems > 0 && _result.Rows.Count == 0 && page > 0)
                await ReadPageAsync(filter, (_result.TotalItems - 1) / PageSize, version);
        }
        catch (OperationCanceledException) when (_disposed)
        {
        }
        catch (Exception exception)
        {
            if (IsCurrent(version))
            {
                Logger.LogError(exception, "Failed to load inventory count history.");
                _result = null;
                _error = "Не удалось сформировать историю инвентаризаций. Повторите запрос.";
            }
        }
    }

    private async Task<IEnumerable<CellStockSku>> SearchSkusAsync(string? value, CancellationToken ct)
    {
        var result = await Report.SearchSkusAsync(_userId, value, ct: ct);
        return result.IsSuccess ? result.Value! : [];
    }

    private async Task<IEnumerable<InventoryCountReportUser>> SearchUsersAsync(string? value, CancellationToken ct)
    {
        var result = await Report.SearchUsersAsync(_userId, value, ct: ct);
        return result.IsSuccess ? result.Value! : [];
    }

    private static string SkuLabel(CellStockSku? sku) =>
        sku is null ? string.Empty : sku.Name ?? "Без наименования";

    private string? SelectedSkuCode => _sku?.Code is { Length: > 0 } code ? $"Код: {code}" : null;

    private bool IsCurrent(int version) => !_disposed && _version == version;
    private string DetailsUrl(Guid id) => _applied is { } filter
        ? InventoryCountReportNavigation.DetailUrl(id, filter) : $"{InventoryCountReportNavigation.Path}/{id}";
    private string PrintMissedHref => _applied is { } state ? InventoryCountReportNavigation.PrintMissedUrl(state) : string.Empty;
    private string ExcelHref => _applied is { } state ? InventoryCountReportNavigation.ExportUrl(state) : string.Empty;
    private bool CanExport => !_loading && _error is null && _applied is not null && (_view switch
    {
        InventoryCountReportView.History => _result is not null,
        InventoryCountReportView.Coverage => _coverageResult is not null,
        InventoryCountReportView.Discrepancies => _discrepancyResult is not null || _discrepancyDetails is not null,
        _ => false
    });
    private string FormatDate(DateTimeOffset? value) =>
        value is DateTimeOffset date ? Report.ToLocalTime(date).ToString("dd.MM.yyyy HH:mm") : "—";

    public void Dispose()
    {
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
