using Microsoft.AspNetCore.Components;
using MudBlazor;
using Wms.Application.Inventory.Balances;
using Wms.Application.StorageLocations;
using Wms.Common;
using Wms.Data;
using Wms.Domain;

namespace Wms.WebApp.Components.Pages.InventoryBalancePages;

public partial class Index
{
    [Inject]
    private InventoryBalanceQueryService InventoryBalanceQueryService { get; set; } = null!;

    [Inject]
    private WarehouseQueries WarehouseQueries { get; set; } = null!;

    [Inject]
    private StorageLocationLookup StorageLocationLookup { get; set; } = null!;

    [Inject]
    private StockKeepingUnitQueries StockKeepingUnitQueries { get; set; } = null!;
    [Inject] private CurrentUserWarehouse CurrentUserWarehouse { get; set; } = null!;

    private MudDataGrid<InventoryBalance> _dataGrid = null!;
    private string? _searchString;
    private bool _warehouseInitialized;
    private Warehouse? _warehouse;
    private StorageLocation? _storageLocation;
    private StockKeepingUnit? _stockKeepingUnit;
    private string? SkuCodeHint => _stockKeepingUnit?.Code is { Length: > 0 } code ? $"Код: {code}" : null;

    protected override async Task OnInitializedAsync()
    {
        _warehouse = await CurrentUserWarehouse.ReadAsync();
        _warehouseInitialized = true;
    }

    private async Task<GridData<InventoryBalance>> LoadServerDataAsync(
        GridState<InventoryBalance> state,
        CancellationToken cancellationToken)
    {
        var sortDefinition = state.SortDefinitions.FirstOrDefault();
        var query = new InventoryBalanceListQuery
        {
            SearchString = _searchString,
            WarehouseId = _warehouse?.Id,
            StorageLocationId = _storageLocation?.Id,
            StockKeepingUnitId = _stockKeepingUnit?.Id,
            SortBy = sortDefinition?.SortBy,
            SortDescending = sortDefinition?.Descending ?? false,
            Skip = state.Page * state.PageSize,
            Take = state.PageSize
        };

        var result = await InventoryBalanceQueryService.ListAsync(query, cancellationToken);

        return new GridData<InventoryBalance>
        {
            Items = result.Items,
            TotalItems = result.TotalItems
        };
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

    private async Task<IEnumerable<StorageLocation>> SearchStorageLocationsAsync(string? searchText, CancellationToken ct)
    {
        var result = await StorageLocationLookup.ListAsync(new StorageLocationListQuery
        {
            SearchString = searchText,
            WarehouseId = _warehouse?.Id,
            SortBy = "Name",
            Take = 10
        }, ct);

        return result.Items;
    }

    private async Task<IEnumerable<StockKeepingUnit>> SearchStockKeepingUnitsAsync(string? searchText, CancellationToken ct)
    {
        var result = await StockKeepingUnitQueries.ListAsync(new ListQuery
        {
            SearchString = searchText,
            SortBy = "Name",
            Take = 10
        }, ct);

        return result.Items;
    }

    private Task OnSearchChangedAsync(string? searchString)
    {
        _searchString = searchString;
        return _dataGrid.ReloadServerData();
    }

    private Task OnWarehouseChangedAsync(Warehouse? warehouse)
    {
        _warehouse = warehouse;
        _storageLocation = null;
        return _dataGrid.ReloadServerData();
    }

    private Task OnStorageLocationChangedAsync(StorageLocation? storageLocation)
    {
        _storageLocation = storageLocation;
        if (storageLocation?.Warehouse is not null)
            _warehouse = storageLocation.Warehouse;

        return _dataGrid.ReloadServerData();
    }

    private Task OnStockKeepingUnitChangedAsync(StockKeepingUnit? stockKeepingUnit)
    {
        _stockKeepingUnit = stockKeepingUnit;
        return _dataGrid.ReloadServerData();
    }
}
