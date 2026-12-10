using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;
using Wms.Application.Authorization;
using Wms.Application.Inventory.Transfers;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.WebApp.Components.Pages.InventoryTransferPages;

public partial class Index
{
    [Inject] private TransferInventoryQueries Queries { get; set; } = null!;
    [Inject] private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = null!;
    [Inject] private ApplicationUserQueryService ApplicationUserQueryService { get; set; } = null!;
    [Inject] private WarehouseQueries WarehouseQueries { get; set; } = null!;
    [Inject] private CurrentUserWarehouse CurrentUserWarehouse { get; set; } = null!;

    private MudDataGrid<InventoryTransfer> _dataGrid = null!;
    private string? _searchString;
    private string? _operatorSearch;
    private string? _errorMessage;
    private string? _userId;
    private bool _canOperate;
    private DateTime? _dateFrom;
    private DateTime? _dateTo;
    private Warehouse? _warehouse;
    private bool _warehouseInitialized;
    private InventoryTransferStatus? _status;
    private IReadOnlyDictionary<string, string> _userNames = new Dictionary<string, string>();

    protected override async Task OnInitializedAsync()
    {
        var principal = (await AuthenticationStateProvider.GetAuthenticationStateAsync()).User;
        _userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        _canOperate = principal.IsInRole(WarehousePermission.OperatorRole);
        _warehouse = await CurrentUserWarehouse.ReadAsync();
        _warehouseInitialized = true;
    }

    private string GetTransferHref(InventoryTransfer transfer) => _canOperate
        && transfer.Status != InventoryTransferStatus.Completed
        && (transfer.TransitStorageLocationId is null || transfer.CreatedBy == _userId)
        ? $"inventory-transfers/{transfer.Id}/work" : $"inventory-transfers/{transfer.Id}";

    private async Task<GridData<InventoryTransfer>> LoadServerDataAsync(
        GridState<InventoryTransfer> state,
        CancellationToken ct)
    {
        var sortDefinition = state.SortDefinitions.FirstOrDefault();
        if (_userId is null)
            return new GridData<InventoryTransfer> { Items = [], TotalItems = 0 };

        var result = await Queries.ListAsync(new TransferInventoryListQuery
        {
            SearchString = _searchString,
            OperatorSearch = _operatorSearch,
            DateFrom = _dateFrom,
            DateTo = _dateTo,
            WarehouseId = _warehouse?.Id,
            Status = _status,
            SortBy = sortDefinition?.SortBy,
            SortDescending = sortDefinition?.Descending ?? true,
            Skip = state.Page * state.PageSize,
            Take = state.PageSize
        }, _userId, ct, allowManager: true);
        _errorMessage = result.Error?.Message;
        if (!result.IsSuccess)
            return new GridData<InventoryTransfer> { Items = [], TotalItems = 0 };

        var list = result.Value!;
        _userNames = await ApplicationUserQueryService.GetUserNamesAsync(
            list.Items.SelectMany(x => new[] { x.CreatedBy, x.CompletedBy }), ct);

        return new GridData<InventoryTransfer>
        {
            Items = list.Items,
            TotalItems = list.TotalItems
        };
    }

    private string GetUserName(string? userId) => string.IsNullOrWhiteSpace(userId)
        ? "—"
        : _userNames.TryGetValue(userId, out var userName)
            ? userName
            : "Пользователь не найден";

    private Task OnSearchChangedAsync(string searchString)
    {
        _searchString = searchString;
        return _dataGrid.ReloadServerData();
    }

    private Task OnOperatorChangedAsync(string search)
    {
        _operatorSearch = search;
        return _dataGrid.ReloadServerData();
    }

    private Task OnDateFromChangedAsync(DateTime? value)
    {
        _dateFrom = value;
        return _dataGrid.ReloadServerData();
    }

    private Task OnDateToChangedAsync(DateTime? value)
    {
        _dateTo = value;
        return _dataGrid.ReloadServerData();
    }

    private async Task<IEnumerable<Warehouse>> SearchWarehousesAsync(string? searchText, CancellationToken ct)
    {
        var result = await WarehouseQueries.ListAsync(new ListQuery
        {
            SearchString = searchText,
            SortBy = "Name",
            Take = 10
        }, ct);

        return result.Items;
    }

    private Task OnWarehouseChangedAsync(Warehouse? value)
    {
        _warehouse = value;
        return _dataGrid.ReloadServerData();
    }

    private Task OnStatusChangedAsync(InventoryTransferStatus? value)
    {
        _status = value;
        return _dataGrid.ReloadServerData();
    }
}
