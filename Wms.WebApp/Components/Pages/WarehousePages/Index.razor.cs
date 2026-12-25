using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Wms.Application.Authorization;
using MudBlazor;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Application.Catalogs;

namespace Wms.WebApp.Components.Pages.WarehousePages;

public partial class Index
{
    [Inject] private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = null!;
    [Inject] private WarehousePermission PermissionService { get; set; } = null!;

    [Inject]
    private WarehouseQueries WarehouseQueries { get; set; } = null!;

    [Inject]
    private ImportCatalog<Warehouse> CatalogImportService { get; set; } = null!;

    [Inject] private IDialogService Dialogs { get; set; } = null!;

    private async Task EditAsync(Warehouse warehouse)
    {
        var dialog = await Dialogs.ShowAsync<WarehouseSettingsDialog>(
            warehouse.Name ?? "Настройки склада",
            new DialogParameters<WarehouseSettingsDialog> { { x => x.Original, warehouse } });
        if (await dialog.Result is { Canceled: false })
        {
            _importFailed = _importSucceeded = false;
            await _dataGrid.ReloadServerData();
        }
    }

    private MudDataGrid<Warehouse> _dataGrid = null!;
    private string? _searchString;
    private bool _includeDeleted;
    private bool _isImporting;
    private bool _importFailed;
    private bool _importSucceeded;
    private string? _importMessage;

    private async Task<GridData<Warehouse>> LoadServerDataAsync(
        GridState<Warehouse> state,
        CancellationToken cancellationToken)
    {
        var sortDefinition = state.SortDefinitions.FirstOrDefault();
        var query = new ListQuery
        {
            SearchString = _searchString,
            ExcludeDeleted = !_includeDeleted,
            SortBy = sortDefinition?.SortBy,
            SortDescending = sortDefinition?.Descending ?? false,
            Skip = state.Page * state.PageSize,
            Take = state.PageSize
        };

        var result = await WarehouseQueries.ListAsync(query, cancellationToken);

        return new GridData<Warehouse>
        {
            Items = result.Items,
            TotalItems = result.TotalItems
        };
    }

    private Task OnSearchChangedAsync(string? searchString)
    {
        _searchString = searchString;
        return _dataGrid.ReloadServerData();
    }

    private Task OnIncludeDeletedChangedAsync(bool includeDeleted)
    {
        _includeDeleted = includeDeleted;
        return _dataGrid.ReloadServerData();
    }

    private async Task RefreshFromOneCAsync()
    {
        if (_isImporting)
        {
            return;
        }

        _isImporting = true;
        _importFailed = false;
        _importSucceeded = false;
        _importMessage = null;

        try
        {
            var actorId = (await AuthenticationStateProvider.GetAuthenticationStateAsync())
                .User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var permission = await PermissionService.RequireManagerAsync(actorId);
            if (!permission.IsSuccess)
            {
                _importFailed = true;
                _importMessage = permission.Error!.Message;
                return;
            }

            var result = await CatalogImportService.ImportListAsync();
            if (!result.IsSuccess)
            {
                _importFailed = true;
                _importMessage = result.Error?.Message ?? "Не удалось обновить склады из 1С.";
                return;
            }

            await _dataGrid.ReloadServerData();
            _importSucceeded = true;
            _importMessage = "Склады успешно обновлены из 1С.";
        }
        catch
        {
            _importFailed = true;
            _importMessage = "Не удалось обновить склады из 1С.";
        }
        finally
        {
            _isImporting = false;
        }
    }
}
