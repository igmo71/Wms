using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Wms.Application.Picking;
using Wms.Domain.Enums;

namespace Wms.WebApp.Components.Pages.PickingAssemblyPages;

public partial class Index
{
    [Inject] private IPickingAssemblyQueryStore Assemblies { get; set; } = null!;
    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;
    private IReadOnlyList<PickingAssemblyListItem> _items = [];
    private string? _filter;
    private DateTime? _dateFrom;
    private DateTime? _dateTo;
    private Guid? _warehouseId;
    private PickingAssemblyStatus? _statusFilter;
    private string? _responsibleFilter;
    private WarningFilter? _warningFilter;
    private int _page;
    private string? _error;
    private bool _busy;
    private bool _isManager;

    private enum WarningFilter
    {
        With,
        Without,
        PendingExchange
    }

    private IEnumerable<PickingAssemblyListItem> Filtered
    {
        get
        {
            IEnumerable<PickingAssemblyListItem> matches = _items;
            var filter = _filter?.Trim();
            if (!string.IsNullOrEmpty(filter))
                matches = matches.Where(x =>
                    x.Number.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    || x.Sources.Any(s => s.Number?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true));

            if (_dateFrom is not null || _dateTo is not null)
                matches = matches.Where(x =>
                {
                    var date = x.CreatedAtUtc.ToLocalTime().Date;
                    return (_dateFrom is null || date >= _dateFrom.Value.Date)
                        && (_dateTo is null || date <= _dateTo.Value.Date);
                });

            if (_warehouseId is Guid warehouseId)
                matches = matches.Where(x => x.WarehouseId == warehouseId);

            if (_statusFilter is PickingAssemblyStatus status)
                matches = matches.Where(x => x.Status == status);

            var responsibleFilter = _responsibleFilter?.Trim();
            if (!string.IsNullOrEmpty(responsibleFilter))
                matches = matches.Where(x => x.ResponsibleDisplayName.Contains(
                    responsibleFilter, StringComparison.CurrentCultureIgnoreCase));

            return _warningFilter switch
            {
                WarningFilter.With => matches.Where(x => x.HasWarning),
                WarningFilter.Without => matches.Where(x => !x.HasWarning),
                WarningFilter.PendingExchange => matches.Where(IsAwaitingExchange),
                _ => matches
            };
        }
    }

    private IEnumerable<(Guid Id, string Name)> WarehouseOptions => _items
        .Select(x => (Id: x.WarehouseId, Name: x.WarehouseName ?? x.WarehouseId.ToString()))
        .DistinctBy(warehouse => warehouse.Id)
        .OrderBy(warehouse => warehouse.Name, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(warehouse => warehouse.Id);

    private IEnumerable<PickingAssemblyStatus> StatusOptions => _items.Select(x => x.Status)
        .Distinct().OrderBy(x => x);

    private void ResetPage() => _page = 0;

    private void ResetFilters()
    {
        _filter = null;
        _dateFrom = null;
        _dateTo = null;
        _warehouseId = null;
        _statusFilter = null;
        _responsibleFilter = null;
        _warningFilter = null;
        ResetPage();
    }

    private static bool IsAwaitingExchange(PickingAssemblyListItem order) =>
        order.Status == PickingAssemblyStatus.Closed
        && order.Sources.Any(source => source.ExchangeStage != ShippingExchangeStage.PostConfirmed);

    protected override async Task OnInitializedAsync()
    {
        var principal = (await Authentication.GetAuthenticationStateAsync()).User;
        _isManager = principal.IsInRole("Manager");
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        _busy = true;
        _error = null;
        try
        {
            var items = await Assemblies.ListForManagerAsync(CancellationToken.None);
            _items = _isManager ? items : items.Where(IsAwaitingExchange).ToArray();
            ResetPage();
        }
        catch (Exception exception) { _error = exception.Message; }
        finally { _busy = false; }
    }

    private static string OrderRowStyle(PickingAssemblyListItem order, int _) => order switch
    {
        { Status: PickingAssemblyStatus.Cancelled } => string.Empty,
        { HasWarning: true } => "background-color: var(--mud-palette-warning-hover);",
        { Status: PickingAssemblyStatus.Closed } => "background-color: var(--mud-palette-success-hover);",
        { Status: PickingAssemblyStatus.Preparing or PickingAssemblyStatus.InProgress
            or PickingAssemblyStatus.CancellationPending } => "background-color: var(--mud-palette-warning-hover);",
        _ => string.Empty
    };

    internal static string StatusText(PickingAssemblyStatus status) => status switch
    {
        PickingAssemblyStatus.Draft => "Черновик",
        PickingAssemblyStatus.Preparing => "Подготовка 1С",
        PickingAssemblyStatus.InProgress => "Отбор",
        PickingAssemblyStatus.Closed => "Закрыт",
        PickingAssemblyStatus.CancellationPending => "Отменяется",
        PickingAssemblyStatus.Cancelled => "Отменён",
        _ => status.ToString()
    };
}
