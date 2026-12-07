using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Wms.Application.Reports;

namespace Wms.WebApp.Components.Pages.ReportPages.EmployeeMotivation;

public partial class Index
{
    private const int PageSize = 25;

    [SupplyParameterFromQuery(Name = "from")] public DateTime? From { get; set; }
    [SupplyParameterFromQuery(Name = "to")] public DateTime? To { get; set; }
    [SupplyParameterFromQuery(Name = "warehouse")] public string? Warehouse { get; set; }
    [SupplyParameterFromQuery(Name = "employee")] public string? Employee { get; set; }
    [SupplyParameterFromQuery(Name = "sort")] public string? Sort { get; set; }
    [SupplyParameterFromQuery(Name = "descending")] public bool? Descending { get; set; }

    [Inject] private GetEmployeeMotivationReport Report { get; set; } = null!;
    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;
    [Inject] private ILogger<Index> Logger { get; set; } = null!;

    private DateTime? _from;
    private DateTime? _to;
    private EmployeeMotivationWarehouse? _warehouse;
    private EmployeeMotivationUser? _employee;
    private EmployeeMotivationSort _sort;
    private bool _descending;
    private bool _loading;
    private bool _warehouseValid;
    private string? _error;
    private EmployeeMotivationSummary? _summary;
    private int _page;
    private int _loadVersion;
    private int PageCount => (_summary!.TotalItems - 1) / PageSize + 1;

    protected override async Task OnParametersSetAsync()
    {
        var month = EmployeeMotivationNavigation.CurrentMonth(Report.Today);
        _from = From ?? month.From;
        _to = To ?? month.To;
        _sort = EmployeeMotivationNavigation.TryParseName<EmployeeMotivationSort>(Sort, out var requestedSort)
            ? requestedSort : EmployeeMotivationSort.Total;
        _descending = Descending ?? true;

        var user = (await Authentication.GetAuthenticationStateAsync()).User;
        (_warehouse, _warehouseValid) = await EmployeeMotivationNavigation.GetWarehouseAsync(Report, Warehouse,
            user.FindFirstValue(ClaimTypes.NameIdentifier));
        _employee = string.IsNullOrWhiteSpace(Employee) ? null : await Report.ReadUserAsync(Employee);
        await LoadAsync(resetPage: true);
    }

    private EmployeeMotivationPeriod Period => new(DateOnly.FromDateTime(_from!.Value),
        DateOnly.FromDateTime(_to!.Value), _warehouse?.Id, _employee?.Id);

    private async Task LoadAsync(bool resetPage = false)
    {
        var version = ++_loadVersion;
        if (resetPage)
            _page = 0;
        _summary = null;
        _error = !_warehouseValid ? "Склад из ссылки недоступен. Выберите склад в фильтре."
            : !EmployeeMotivationNavigation.IsValidPeriod(_from, _to) ? "Укажите начало и конец периода в правильном порядке."
            : null;
        _loading = _error is null;
        if (!_loading)
            return;

        try
        {
            var result = await Report.ReadSummaryAsync(Period, _sort, _descending, _page * PageSize, PageSize);
            if (version == _loadVersion)
                _summary = result;
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Unable to load employee motivation report.");
            if (version == _loadVersion)
                _error = "Не удалось загрузить отчёт. Измените фильтр или обновите страницу.";
        }
        finally
        {
            if (version == _loadVersion)
                _loading = false;
        }
    }

    private Task ChangeFromAsync(DateTime? value)
    {
        _from = value;
        return LoadAsync(resetPage: true);
    }

    private Task ChangeToAsync(DateTime? value)
    {
        _to = value;
        return LoadAsync(resetPage: true);
    }

    private Task ChangeWarehouseAsync(EmployeeMotivationWarehouse? value)
    {
        _warehouse = value;
        _warehouseValid = true;
        return LoadAsync(resetPage: true);
    }

    private Task ChangeEmployeeAsync(EmployeeMotivationUser? value)
    {
        _employee = value;
        return LoadAsync(resetPage: true);
    }

    private Task ChangeSortAsync(EmployeeMotivationSort sort)
    {
        _descending = sort == _sort ? !_descending : sort != EmployeeMotivationSort.User;
        _sort = sort;
        return LoadAsync(resetPage: true);
    }

    private Task PreviousPageAsync()
    {
        _page--;
        return LoadAsync();
    }

    private Task NextPageAsync()
    {
        _page++;
        return LoadAsync();
    }

    private async Task<IEnumerable<EmployeeMotivationWarehouse>> SearchWarehousesAsync(string? value, CancellationToken ct) =>
        await Report.SearchWarehousesAsync(value, ct);

    private async Task<IEnumerable<EmployeeMotivationUser>> SearchUsersAsync(string? value, CancellationToken ct) =>
        EmployeeMotivationNavigation.IsValidPeriod(_from, _to) ? await Report.SearchUsersAsync(Period, value, ct) : [];

    private string? SortState(EmployeeMotivationSort sort) => _sort == sort
        ? (_descending ? "descending" : "ascending") : null;

    private static bool CanOpen(EmployeeMotivationTotals totals, EmployeeMotivationMetric metric) =>
        metric == EmployeeMotivationMetric.PickingKg
            ? totals.KnownWeightKg != 0 || !totals.IsWeightComplete
            : totals.GetCount(metric) > 0;

    private static string Display(EmployeeMotivationTotals totals, EmployeeMotivationMetric? metric) => metric switch
    {
        EmployeeMotivationMetric.PickingKg => WeightDisplay.FormatTotal(totals.KnownWeightKg, totals.IsWeightComplete),
        EmployeeMotivationMetric count => totals.GetCount(count).ToString("N0"),
        _ => totals.Total.ToString("N0")
    };

    private string DetailsHref(string userId, EmployeeMotivationMetric metric) =>
        EmployeeMotivationNavigation.ReportUrl(_from, _to, _warehouse?.Id.ToString("D")
            ?? EmployeeMotivationNavigation.AllWarehouses, _employee?.Id, _sort, _descending, userId, metric);
}
