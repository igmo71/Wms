using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;
using Wms.Application.Picking;
using Wms.Domain.Enums;

namespace Wms.WebApp.Components.Pages.ShippingSourcePages;

public partial class Index
{
    [SupplyParameterFromQuery(Name = "document")] public Guid? DocumentId { get; set; }
    [Inject] private IShippingSourceQueryStore Sources { get; set; } = null!;
    [Inject] private IPickingAssemblyQueryStore Assemblies { get; set; } = null!;
    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;

    private IReadOnlyList<ShippingSourceListItem> _items = [];
    private HashSet<Guid> _accessibleAssemblyIds = [];
    private Guid? _selectedId;
    private Guid? _appliedDocumentId;
    private string? _filter;
    private string? _receiverFilter;
    private DateTime? _dateFrom;
    private DateTime? _dateTo;
    private Guid? _warehouseId;
    private ShippingOrderQueue? _queueFilter;
    private ShippingOrderStatus? _statusFilter;
    private int _page;
    private string? _error;
    private bool _busy;

    private IEnumerable<ShippingSourceListItem> Filtered
    {
        get
        {
            IEnumerable<ShippingSourceListItem> matches = _items;
            var filter = _filter?.Trim();
            if (!string.IsNullOrEmpty(filter))
                matches = matches.Where(x =>
                    x.Number?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true
                    || x.Id.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase));

            var receiverFilter = _receiverFilter?.Trim();
            if (!string.IsNullOrEmpty(receiverFilter))
                matches = matches.Where(x => x.ReceiverName?.Contains(
                    receiverFilter, StringComparison.CurrentCultureIgnoreCase) == true);

            if (_dateFrom is not null || _dateTo is not null)
                matches = matches.Where(x =>
                    (_dateFrom is null || x.Date.Date >= _dateFrom.Value.Date)
                    && (_dateTo is null || x.Date.Date <= _dateTo.Value.Date));

            if (_warehouseId is Guid warehouseId)
                matches = matches.Where(x => x.WarehouseId == warehouseId);

            if (_queueFilter is ShippingOrderQueue queue)
                matches = matches.Where(x => x.Queue == queue);

            if (_statusFilter is ShippingOrderStatus status)
                matches = matches.Where(x => x.Status == status);

            return matches;
        }
    }

    private IEnumerable<(Guid Id, string Name)> WarehouseOptions => _items
        .Select(x => (Id: x.WarehouseId, Name: x.WarehouseName ?? x.WarehouseId.ToString()))
        .DistinctBy(warehouse => warehouse.Id)
        .OrderBy(warehouse => warehouse.Name, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(warehouse => warehouse.Id);

    private IEnumerable<ShippingOrderQueue> QueueOptions => _items.Select(x => x.Queue)
        .Distinct().OrderBy(x => x);

    private IEnumerable<ShippingOrderStatus> StatusOptions => _items.Select(x => x.Status)
        .Distinct().OrderBy(x => x);

    private void ResetPage() => _page = 0;

    private void ResetFilters()
    {
        _filter = null;
        _receiverFilter = null;
        _dateFrom = null;
        _dateTo = null;
        _warehouseId = null;
        _queueFilter = null;
        _statusFilter = null;
        ResetPage();
    }

    private ShippingSourceListItem? ActiveSource => _selectedId is Guid id
        ? _items.FirstOrDefault(x => x.Id == id) : null;

    protected override Task OnInitializedAsync() => ReloadAsync();

    protected override void OnParametersSet()
    {
        if (DocumentId == _appliedDocumentId)
            return;
        _appliedDocumentId = DocumentId;
        _selectedId = DocumentId;
        ResetFilters();
    }

    private async Task ReloadAsync()
    {
        _busy = true;
        _error = null;
        try
        {
            var user = (await Authentication.GetAuthenticationStateAsync()).User;
            var assemblies = await Assemblies.ListForManagerAsync(CancellationToken.None);
            _accessibleAssemblyIds = assemblies.Where(x => user.IsInRole("Manager")
                || x.Status == PickingAssemblyStatus.Closed
                    && x.Sources.Any(source =>
                        source.ExchangeStage != ShippingExchangeStage.PostConfirmed))
                .Select(x => x.Id).ToHashSet();
            _items = await Sources.ListAsync(CancellationToken.None);
            ResetPage();
        }
        catch (Exception exception) { _error = exception.Message; }
        finally { _busy = false; }
    }

    private void OnSourceRowClick(TableRowClickEventArgs<ShippingSourceListItem> args)
    {
        if (args.Item is not null) _selectedId = args.Item.Id;
    }

    private string SourceRowStyle(ShippingSourceListItem source, int _) =>
        _selectedId == source.Id
            ? "background-color: var(--mud-palette-background-gray);" : "";
}
