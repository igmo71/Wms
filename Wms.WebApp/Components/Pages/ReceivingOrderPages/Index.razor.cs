using Microsoft.AspNetCore.Components;
using Wms.Application.Receiving;
using Wms.Domain.Enums;

namespace Wms.WebApp.Components.Pages.ReceivingOrderPages;

public partial class Index
{
    [Inject] private IReceivingWorkQueryStore Orders { get; set; } = null!;
    [Inject] private GetReceivingSources Sources { get; set; } = null!;

    private IReadOnlyList<ReceivingWorkOrderListView> _orders = [];
    private IReadOnlyDictionary<Guid, string?> _sourceNumbers = new Dictionary<Guid, string?>();
    private string? _orderFilter;
    private DateTime? _dateFrom;
    private DateTime? _dateTo;
    private Guid? _warehouseId;
    private ReceivingOrderStatus? _statusFilter;
    private DiscrepancyFilter? _discrepancyFilter;
    private int _page;
    private string? _error;
    private bool _busy;

    private enum DiscrepancyFilter
    {
        With,
        Without,
        NewAfterCompletion
    }

    private IEnumerable<ReceivingWorkOrderListView> FilteredOrders
    {
        get
        {
            IEnumerable<ReceivingWorkOrderListView> matches = _orders;
            var filter = _orderFilter?.Trim();
            if (!string.IsNullOrEmpty(filter))
                matches = matches.Where(order =>
                    order.Number.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    || order.SourceRefKeys.Any(key =>
                        _sourceNumbers.GetValueOrDefault(key)?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true));

            if (_dateFrom is not null || _dateTo is not null)
                matches = matches.Where(order =>
                {
                    var date = order.CreatedAtUtc.ToLocalTime().Date;
                    return (_dateFrom is null || date >= _dateFrom.Value.Date)
                        && (_dateTo is null || date <= _dateTo.Value.Date);
                });

            if (_warehouseId is Guid warehouseId)
                matches = matches.Where(order => order.WarehouseId == warehouseId);

            if (_statusFilter is ReceivingOrderStatus status)
                matches = matches.Where(order => order.Status == status);

            return _discrepancyFilter switch
            {
                DiscrepancyFilter.With => matches.Where(order => order.CurrentDiscrepancyCount > 0),
                DiscrepancyFilter.Without => matches.Where(order => order.CurrentDiscrepancyCount == 0),
                DiscrepancyFilter.NewAfterCompletion => matches.Where(order => order.HasNewDiscrepancyAfterCompletion),
                _ => matches
            };
        }
    }

    private IEnumerable<(Guid Id, string Name)> WarehouseOptions => _orders
        .Select(order => (Id: order.WarehouseId, Name: order.WarehouseName ?? order.WarehouseId.ToString()))
        .DistinctBy(warehouse => warehouse.Id)
        .OrderBy(warehouse => warehouse.Name, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(warehouse => warehouse.Id);

    private void ResetPage() => _page = 0;

    private void ResetFilters()
    {
        _orderFilter = null;
        _dateFrom = null;
        _dateTo = null;
        _warehouseId = null;
        _statusFilter = null;
        _discrepancyFilter = null;
        ResetPage();
    }

    private static string OrderRowStyle(ReceivingWorkOrderListView order, int _) =>
        order.Status is ReceivingOrderStatus.ReadyForReceiving
            or ReceivingOrderStatus.Deleted ? ""
            : order.CurrentDiscrepancyCount > 0
                ? "background-color: var(--mud-palette-warning-hover);"
                : "background-color: var(--mud-palette-success-hover);";

    protected override Task OnInitializedAsync() => ReloadAsync();

    private async Task ReloadAsync()
    {
        _busy = true;
        _error = null;
        try
        {
            var orders = await Orders.ListOrdersAsync(null, CancellationToken.None);
            _sourceNumbers = await Sources.GetNumbersAsync(orders.SelectMany(order => order.SourceRefKeys),
                CancellationToken.None);
            _orders = orders;
            ResetPage();
        }
        catch (Exception exception)
        {
            _error = exception.Message;
        }
        finally { _busy = false; }
    }

}
