using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Wms.Application.Reports;
using Wms.Data;

namespace Wms.WebApp.Components.Pages.ReportPages.EmployeeMotivation;

public partial class Details
{
    private const int PageSize = 25;

    [Parameter] public string UserId { get; set; } = string.Empty;
    [SupplyParameterFromQuery(Name = "from")] public DateTime? From { get; set; }
    [SupplyParameterFromQuery(Name = "to")] public DateTime? To { get; set; }
    [SupplyParameterFromQuery(Name = "warehouse")] public string? Warehouse { get; set; }
    [SupplyParameterFromQuery(Name = "employee")] public string? Employee { get; set; }
    [SupplyParameterFromQuery(Name = "metric")] public string? Metric { get; set; }
    [SupplyParameterFromQuery(Name = "sort")] public string? Sort { get; set; }
    [SupplyParameterFromQuery(Name = "descending")] public bool? Descending { get; set; }

    [Inject] private GetEmployeeMotivationReport Report { get; set; } = null!;
    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;
    [Inject] private ILogger<Details> Logger { get; set; } = null!;

    private DateTime? _from;
    private DateTime? _to;
    private EmployeeMotivationWarehouse? _warehouse;
    private EmployeeMotivationViewer? _viewer;
    private EmployeeMotivationDetails? _details;
    private EmployeeMotivationMetric _metric;
    private bool _metricValid;
    private bool _loading;
    private int _page;
    private int _loadVersion;
    private string? _error;

    private int PageCount => (_details!.TotalItems - 1) / PageSize + 1;

    private string Title => _metricValid ? EmployeeMotivationNavigation.MetricTitle(_metric) : "Расшифровка отчёта";

    private string PeriodLabel => $"{_from:dd.MM.yyyy} – {_to:dd.MM.yyyy}";

    private string BackHref => EmployeeMotivationNavigation.ReportUrl(_from, _to,
        _warehouse?.Id.ToString("D") ?? EmployeeMotivationNavigation.AllWarehouses, Employee,
        EmployeeMotivationNavigation.TryParseName<EmployeeMotivationSort>(Sort, out var sort) ? sort : EmployeeMotivationSort.Total,
        Descending ?? true);

    protected override async Task OnParametersSetAsync()
    {
        ++_loadVersion;
        _page = 0;
        _details = null;
        _loading = false;
        _error = null;

        var month = EmployeeMotivationNavigation.CurrentMonth(Report.Today);
        _from = From ?? month.From;
        _to = To ?? month.To;
        _metricValid = EmployeeMotivationNavigation.TryParseName(Metric, out _metric);
        if (!_metricValid || string.IsNullOrWhiteSpace(UserId) || UserId.Length > 36
            || !EmployeeMotivationNavigation.IsValidPeriod(_from, _to))
        {
            _error = "Проверьте показатель, исполнителя и даты в ссылке на расшифровку.";
            return;
        }

        var principal = (await Authentication.GetAuthenticationStateAsync()).User;
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            _error = "Для просмотра расшифровки войдите в систему.";
            return;
        }

        var manager = principal.IsInRole(ApplicationRoles.Manager);
        _viewer = new EmployeeMotivationViewer(userId, manager || principal.IsInRole(ApplicationRoles.Operator), manager);
        var (warehouse, valid) = await EmployeeMotivationNavigation.GetWarehouseAsync(Report, Warehouse, userId);
        _warehouse = warehouse;
        if (!valid)
        {
            _error = "Склад из ссылки недоступен.";
            return;
        }

        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        _loading = true;
        _details = null;
        try
        {
            var period = new EmployeeMotivationPeriod(DateOnly.FromDateTime(_from!.Value),
                DateOnly.FromDateTime(_to!.Value), _warehouse?.Id, UserId);
            var details = await Report.ReadDetailsAsync(period, _metric, _viewer!, _page * PageSize, PageSize);
            if (version == _loadVersion)
                _details = details;
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Unable to load employee motivation report details.");
            if (version == _loadVersion)
                _error = "Не удалось загрузить расшифровку. Обновите страницу или вернитесь к сводке.";
        }
        finally
        {
            if (version == _loadVersion)
                _loading = false;
        }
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

    private string DateLabel(DateTimeOffset value) => Report.ToLocalTime(value).ToString("dd.MM.yyyy HH:mm:ss");

    private string ValueLabel(int count, double weight, bool complete) => _metric == EmployeeMotivationMetric.PickingKg
        ? WeightDisplay.FormatTotal(weight, complete) : count.ToString("N0");

    private string FactLabel(EmployeeMotivationFactDetail fact)
    {
        var address = fact.SourceLocation is not null && fact.DestinationLocation is not null
            ? $"{fact.SourceLocation} → {fact.DestinationLocation}" : fact.SourceLocation ?? fact.DestinationLocation;
        var parts = new List<string?> { fact.Sku, address };
        if (fact.Quantity is decimal quantity)
        {
            parts.Add(quantity.ToString("0.###"));
            parts.Add(fact.ExpirationDate is DateOnly date ? $"Срок {date:dd.MM.yyyy}" : "Срок не указан");
        }
        if (_metric != EmployeeMotivationMetric.Receiving)
        {
            parts.Add(fact.UserName);
            parts.Add(DateLabel(fact.OccurredAtUtc));
        }
        return string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private static string DocumentHref(EmployeeMotivationDocument document, string? reference) => document.Kind switch
    {
        EmployeeMotivationDocumentKind.ReceivingOrder => $"/receiving-orders/{document.Id:D}",
        EmployeeMotivationDocumentKind.InventoryTransfer => $"/inventory-transfers/{document.Id:D}",
        EmployeeMotivationDocumentKind.InventoryCount => $"/inventory-counts/{document.Id:D}",
        EmployeeMotivationDocumentKind.Replenishment => $"/picking-assemblies/{document.Id:D}#replenishment-{reference}",
        _ => $"/picking-assemblies/{document.Id:D}"
    };

    private static string DocumentLabel(EmployeeMotivationDocument document)
    {
        var kind = document.Kind switch
        {
            EmployeeMotivationDocumentKind.ReceivingOrder => "Приходный ордер",
            EmployeeMotivationDocumentKind.InventoryTransfer => "Перемещение",
            EmployeeMotivationDocumentKind.InventoryCount => "Инвентаризация",
            EmployeeMotivationDocumentKind.Replenishment => "Подпитка в сборке",
            _ => "Сборка"
        };
        return $"{kind} {document.Number ?? document.Id.ToString()}";
    }
}
