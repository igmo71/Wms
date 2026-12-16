using Microsoft.AspNetCore.Components;
using MudBlazor;
using Wms.Application.Reports.EmployeePerformance;
using Wms.Common;
using Wms.Data;
using Wms.Domain;

namespace Wms.WebApp.Components.Pages.ReportPages.EmployeePerformance;

public partial class Details
{
    [Parameter] public string UserId { get; set; } = string.Empty;
    [SupplyParameterFromQuery] public Guid? WarehouseId { get; set; }
    [SupplyParameterFromQuery] public bool SummaryAllWarehouses { get; set; }
    [SupplyParameterFromQuery] public DateTime? DateFrom { get; set; }
    [SupplyParameterFromQuery] public DateTime? DateTo { get; set; }

    [Inject] private EmployeePerformanceReportService ReportService { get; set; } = null!;
    [Inject] private WarehouseQueries WarehouseQueries { get; set; } = null!;
    [Inject] private CurrentUserWarehouse CurrentUserWarehouse { get; set; } = null!;

    private MudDataGrid<EmployeePerformanceDocumentItem> _dataGrid = null!;
    private string _userName = string.Empty;
    private string? _searchString;
    private Warehouse? _warehouse;
    private DateTime? _dateFrom;
    private DateTime? _dateTo;
    private EmployeePerformanceDocumentType? _documentType;
    private bool _parametersInitialized;

    protected override async Task OnInitializedAsync()
    {
        var today = DateTime.Today;
        var monthStart = new DateTime(today.Year, today.Month, 1);
        _dateFrom = DateFrom ?? monthStart;
        _dateTo = DateTo ?? monthStart.AddMonths(1).AddDays(-1);
        _userName = await ReportService.GetUserNameAsync(UserId);
        _warehouse = WarehouseId is Guid warehouseId
            ? await WarehouseQueries.GetAsync(warehouseId)
            : await CurrentUserWarehouse.ReadAsync();
        _parametersInitialized = true;
    }

    private async Task<GridData<EmployeePerformanceDocumentItem>> LoadServerDataAsync(
        GridState<EmployeePerformanceDocumentItem> state,
        CancellationToken ct)
    {
        var sortDefinition = state.SortDefinitions.FirstOrDefault();
        var result = await ReportService.GetDetailsAsync(new EmployeePerformanceDetailsQuery
        {
            UserId = UserId,
            SearchString = _searchString,
            WarehouseId = _warehouse?.Id,
            DateFrom = _dateFrom,
            DateTo = _dateTo,
            DocumentType = _documentType,
            SortBy = sortDefinition?.SortBy,
            SortDescending = sortDefinition?.Descending ?? true,
            Skip = state.Page * state.PageSize,
            Take = state.PageSize
        }, ct);

        return new GridData<EmployeePerformanceDocumentItem>
        {
            Items = result.Items,
            TotalItems = result.TotalItems
        };
    }

    private async Task<IEnumerable<Warehouse>> SearchWarehousesAsync(
        string? searchText,
        CancellationToken ct)
    {
        var result = await WarehouseQueries.ListAsync(new ListQuery
        {
            SearchString = searchText,
            SortBy = "Name",
            ExcludeDeleted = false,
            Take = 10
        }, ct);

        return result.Items;
    }

    private Task OnSearchChangedAsync(string? value)
    {
        if (_searchString == value)
            return Task.CompletedTask;

        _searchString = value;
        return _dataGrid.ReloadServerData();
    }

    private Task OnWarehouseChangedAsync(Warehouse? value)
    {
        if (_warehouse?.Id == value?.Id)
            return Task.CompletedTask;

        _warehouse = value;
        return _dataGrid.ReloadServerData();
    }

    private Task OnDateFromChangedAsync(DateTime? value)
    {
        if (_dateFrom == value)
            return Task.CompletedTask;

        _dateFrom = value;
        return _dataGrid.ReloadServerData();
    }

    private Task OnDateToChangedAsync(DateTime? value)
    {
        if (_dateTo == value)
            return Task.CompletedTask;

        _dateTo = value;
        return _dataGrid.ReloadServerData();
    }

    private Task OnDocumentTypeChangedAsync(EmployeePerformanceDocumentType? value)
    {
        if (_documentType == value)
            return Task.CompletedTask;

        _documentType = value;
        return _dataGrid.ReloadServerData();
    }

    private string GetSummaryHref()
    {
        var parameters = new List<string>();

        if (SummaryAllWarehouses || _warehouse is null)
            parameters.Add("allWarehouses=true");
        else
            parameters.Add($"warehouseId={_warehouse.Id:D}");

        if (_dateFrom is DateTime dateFrom)
            parameters.Add($"dateFrom={dateFrom:yyyy-MM-dd}");

        if (_dateTo is DateTime dateTo)
            parameters.Add($"dateTo={dateTo:yyyy-MM-dd}");

        return $"reports/employee-performance?{string.Join('&', parameters)}";
    }

    private static string GetDocumentHref(EmployeePerformanceDocumentItem item) => item.DocumentType switch
    {
        EmployeePerformanceDocumentType.StoreReceiving => $"warehouse-queues/receiving/{item.DocumentId:D}",
        EmployeePerformanceDocumentType.StoreShipping => $"warehouse-queues/shipping/{item.DocumentId:D}",
        _ => $"picking-assemblies/{item.DocumentId:D}"
    };

    private static string GetDocumentTypeName(EmployeePerformanceDocumentType documentType) => documentType switch
    {
        EmployeePerformanceDocumentType.StoreReceiving => "Магазинная приёмка",
        EmployeePerformanceDocumentType.StoreShipping => "Магазинная отгрузка",
        _ => "Отбор"
    };

    private static string FormatTimestamp(DateTimeOffset? value) =>
        value?.ToLocalTime().ToString("dd.MM.yyyy HH:mm") ?? "—";
}
