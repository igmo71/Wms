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
    private string? _error;
    private bool _busy;

    private IEnumerable<ReceivingWorkOrderListView> FilteredOrders
    {
        get
        {
            var filter = _orderFilter?.Trim();
            return string.IsNullOrEmpty(filter) ? _orders : _orders.Where(order =>
                order.Number.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || order.SourceRefKeys.Any(key =>
                    _sourceNumbers.GetValueOrDefault(key)?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true));
        }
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
        }
        catch (Exception exception)
        {
            _error = exception.Message;
        }
        finally { _busy = false; }
    }

}
