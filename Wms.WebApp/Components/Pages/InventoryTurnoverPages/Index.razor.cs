using Microsoft.AspNetCore.Components;
using MudBlazor;
using Wms.Application.Inventory.Turnovers;
using Wms.Application.StorageLocations;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.WebApp.Components.Pages.InventoryTurnoverPages;

public partial class Index
{
    [Inject] private InventoryTurnoverQueryService InventoryTurnoverQueryService { get; set; } = null!;
    [Inject] private WarehouseQueries WarehouseQueries { get; set; } = null!;
    [Inject] private StorageLocationLookup StorageLocationLookup { get; set; } = null!;
    [Inject] private StockKeepingUnitQueries StockKeepingUnitQueries { get; set; } = null!;
    [Inject] private CurrentUserWarehouse CurrentUserWarehouse { get; set; } = null!;

    private MudDataGrid<InventoryTurnoverListItem> _dataGrid = null!;
    private DateTime? _dateFrom = DateTime.Today;
    private DateTime? _dateTo = DateTime.Today;
    private string? _documentSearchString;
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

    private async Task<GridData<InventoryTurnoverListItem>> LoadServerDataAsync(
        GridState<InventoryTurnoverListItem> state,
        CancellationToken cancellationToken)
    {
        var sortDefinition = state.SortDefinitions.FirstOrDefault();
        var result = await InventoryTurnoverQueryService.ListAsync(new InventoryTurnoverListQuery
        {
            DateFrom = _dateFrom,
            DateTo = _dateTo,
            DocumentSearchString = _documentSearchString,
            WarehouseId = _warehouse?.Id,
            StorageLocationId = _storageLocation?.Id,
            StockKeepingUnitId = _stockKeepingUnit?.Id,
            SortBy = sortDefinition?.SortBy,
            SortDescending = sortDefinition?.Descending ?? true,
            Skip = state.Page * state.PageSize,
            Take = state.PageSize
        }, cancellationToken);

        return new GridData<InventoryTurnoverListItem>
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

    private Task OnDateFromChangedAsync(DateTime? dateFrom)
    {
        _dateFrom = dateFrom;
        return _dataGrid.ReloadServerData();
    }

    private Task OnDocumentSearchChangedAsync(string? documentSearchString)
    {
        _documentSearchString = documentSearchString;
        return _dataGrid.ReloadServerData();
    }

    private Task OnDateToChangedAsync(DateTime? dateTo)
    {
        _dateTo = dateTo;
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

    private static string? GetRecorderHref(InventoryTurnoverListItem item)
    {
        if (item.RecorderId is not Guid recorderId)
            return null;

        return item.RecorderType switch
        {
            RecorderType.ReceivingOrder => $"receiving-orders/{recorderId}",
            RecorderType.PickingAssembly => $"picking-assemblies/{recorderId}",
            RecorderType.InventoryCount => $"inventory-counts/{recorderId}",
            RecorderType.InventoryTransfer => $"inventory-transfers/{recorderId}",
            RecorderType.ReplenishmentTask => $"inventory-transfers/replenishment/{item.Turnover.InventoryMovementId:D}",
            _ => null
        };
    }

    private static string GetRecorderText(InventoryTurnoverListItem item) =>
        item.RecorderNumber is not null && item.RecorderDate is DateTime recorderDate
            ? $"{item.RecorderType.GetDisplayName()} №{item.RecorderNumber} от {recorderDate:dd.MM.yyyy}"
            : item.RecorderType.GetDisplayName();
}
