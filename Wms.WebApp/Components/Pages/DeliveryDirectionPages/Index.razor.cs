using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Wms.Application.Authorization;
using Wms.Data;
using Wms.Domain;
using Wms.Application.Catalogs;

namespace Wms.WebApp.Components.Pages.DeliveryDirectionPages;

public partial class Index
{
    [Inject] private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = null!;
    [Inject] private WarehousePermission PermissionService { get; set; } = null!;

    [Inject] private DeliveryDirectionQueries DeliveryDirectionQueries { get; set; } = null!;
    [Inject] private ImportCatalog<DeliveryDirection> CatalogImportService { get; set; } = null!;
    private List<DeliveryDirection> _items = [];
    private bool _includeDeleted;
    private bool _isLoading = true;
    private bool _isImporting;
    private bool _importFailed;
    private bool _importSucceeded;
    private string? _importMessage;

    protected override Task OnInitializedAsync() => LoadAsync();

    private IEnumerable<DeliveryDirection> GetChildren(Guid? parentId) => _items
        .Where(x => x.ParentId == parentId)
        .OrderBy(x => x.Description);

    private async Task LoadAsync()
    {
        _isLoading = true;
        try { _items = await DeliveryDirectionQueries.ListTreeAsync(_includeDeleted); }
        finally { _isLoading = false; }
    }
    private async Task OnIncludeDeletedChangedAsync(bool value) { _includeDeleted = value; await LoadAsync(); }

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
                _importMessage = result.Error?.Message ?? "Не удалось обновить направления доставки из 1С.";
                return;
            }

            await LoadAsync();
            _importSucceeded = true;
            _importMessage = "Направления доставки успешно обновлены из 1С.";
        }
        catch
        {
            _importFailed = true;
            _importMessage = "Не удалось обновить направления доставки из 1С.";
        }
        finally
        {
            _isImporting = false;
        }
    }
}
