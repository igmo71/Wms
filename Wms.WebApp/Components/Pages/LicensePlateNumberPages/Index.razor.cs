using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;
using Wms.Application.Commands;
using Wms.Application.LicensePlateNumbers;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;
using Wms.WebApp.Components.Pages.ReceivingOrderPages;

namespace Wms.WebApp.Components.Pages.LicensePlateNumberPages;

public partial class Index
{
    [Inject] private IssueLicensePlateNumberBatch IssueBatch { get; set; } = null!;
    [Inject] private LicensePlateNumberQueries Labels { get; set; } = null!;
    [Inject] private WarehouseQueries Warehouses { get; set; } = null!;
    [Inject] private ApplicationUserQueryService Users { get; set; } = null!;
    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;
    [Inject] private IDialogService DialogService { get; set; } = null!;
    [Inject] private ILogger<Index> Logger { get; set; } = null!;

    private MudTable<IGrouping<Guid, LicensePlateNumberListRow>> _table = null!;
    private int _quantity = 10;
    private bool _busy;
    private bool InputsLocked => _busy || _pending is not null;
    private (int Quantity, CommandContext Context)? _pending;
    private bool _issued;
    private string? _error;
    private string? _userId;
    private bool _canManage;

    private string? _search;
    private LicensePlateNumberStatus? _status;
    private string? _orderNumber;
    private Guid? _warehouseId;
    private string? _responsibleUserId;
    private string? _skuSearch;
    private LicensePlateNumberPlacement? _placement;
    private DateTime? _closedFrom;
    private DateTime? _closedTo;
    private IReadOnlyList<Warehouse> _warehouses = [];
    private IReadOnlyList<KeyValuePair<string, string>> _responsibleUsers = [];
    private IReadOnlyDictionary<string, string> _userNames = new Dictionary<string, string>();

    protected override async Task OnInitializedAsync()
    {
        var user = (await Authentication.GetAuthenticationStateAsync()).User;
        _userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        _canManage = user.IsInRole(ApplicationRoles.Manager);
        try
        {
            await LoadFilterOptionsAsync();
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Failed to load LPN filter options");
            _error = "Не удалось загрузить параметры фильтров.";
        }
    }

    private async Task LoadFilterOptionsAsync()
    {
        _warehouses = (await Warehouses.ListAsync(new ListQuery
        {
            SortBy = "Name", Take = int.MaxValue, ExcludeDeleted = false
        })).Items.ToArray();

        var ids = await Labels.ListResponsibleUserIdsAsync();
        var names = await Users.GetUserNamesAsync(ids);
        _responsibleUsers = ids.Select(id => new KeyValuePair<string, string>(id,
                names.GetValueOrDefault(id) ?? id))
            .OrderBy(x => x.Value, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.Key, StringComparer.Ordinal).ToArray();
    }

    private async Task<TableData<IGrouping<Guid, LicensePlateNumberListRow>>> LoadAsync(
        TableState state, CancellationToken ct)
    {
        var filter = new LicensePlateNumberListFilter(_search, _status, _orderNumber,
            _warehouseId, _responsibleUserId, _skuSearch, _placement, _closedFrom, _closedTo);
        var result = await Labels.ListByBatchAsync(filter, state.Page * state.PageSize, state.PageSize, ct);
        var names = await Users.GetUserNamesAsync(result.Items.SelectMany(x =>
            new[] { x.IssuedBy, x.ResponsibleUserId, x.ClosedBy }), ct);
        ct.ThrowIfCancellationRequested();
        _userNames = names;
        return new() { Items = result.Items.GroupBy(x => x.BatchId), TotalItems = result.TotalBatches };
    }

    private string UserName(string? id) => string.IsNullOrWhiteSpace(id) ? "—"
        : _userNames.GetValueOrDefault(id) ?? id;

    private static string SkuName(LicensePlateNumberListItem item) =>
        !string.IsNullOrWhiteSpace(item.SkuName) ? item.SkuName
            : !string.IsNullOrWhiteSpace(item.SkuCode) ? item.SkuCode : item.SkuId.ToString();

    private static string PlacementName(LicensePlateNumberPlacement? placement) => placement switch
    {
        LicensePlateNumberPlacement.NotPlaced => "Не размещён",
        LicensePlateNumberPlacement.PartiallyPlaced => "Частично размещён",
        LicensePlateNumberPlacement.FullyPlaced => "Полностью размещён",
        _ => "—"
    };

    private bool CanDelete(LicensePlateNumberListRow label) =>
        _canManage && label.Status == LicensePlateNumberStatus.Closed
        && label.OrderId is not null && label.OrderStatus is not (null or ReceivingOrderStatus.Deleted);

    private Task SearchAsync(string? value)
    {
        _search = value;
        var code = value?.Trim();
        if (code is { Length: 15 } && code.StartsWith("LPN", StringComparison.OrdinalIgnoreCase)
            && code.Skip(3).All(char.IsAsciiDigit))
        {
            ResetFilters();
            _search = code.ToUpperInvariant();
        }
        return ReloadFirstPageAsync();
    }

    private void ResetFilters()
    {
        _search = null;
        _status = null;
        _orderNumber = null;
        _warehouseId = null;
        _responsibleUserId = null;
        _skuSearch = null;
        _placement = null;
        _closedFrom = null;
        _closedTo = null;
    }

    private Task ClearFiltersAsync()
    {
        ResetFilters();
        return ReloadFirstPageAsync();
    }

    private Task ReloadFirstPageAsync()
    {
        if (_table.CurrentPage == 0)
            return _table.ReloadServerData();

        _table.NavigateTo(Page.First);
        return Task.CompletedTask;
    }

    private async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        _error = null;
        try
        {
            await LoadFilterOptionsAsync();
            await ReloadFirstPageAsync();
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Failed to refresh the LPN list");
            _error = "Не удалось обновить список LPN.";
        }
        finally { _busy = false; }
    }

    private async Task OpenDeletionAsync(LicensePlateNumberListRow label)
    {
        if (InputsLocked || !CanDelete(label) || _userId is null || label.OrderId is not Guid orderId)
            return;
        _busy = true;
        _error = null;
        _issued = false;
        try
        {
            var skuNames = new Dictionary<Guid, string>();
            var skuCodes = new Dictionary<Guid, string?>();
            if (label.Item is { } item)
            {
                skuNames.Add(item.SkuId, SkuName(item));
                skuCodes.Add(item.SkuId, item.SkuCode);
            }
            var parameters = new DialogParameters<ReceivingLpnDeletionDialog>
            {
                { x => x.OrderId, orderId },
                { x => x.LpnId, label.Id },
                { x => x.LpnCode, label.Code },
                { x => x.UserId, _userId },
                { x => x.SkuNames, skuNames },
                { x => x.SkuCodes, skuCodes }
            };
            var dialog = await DialogService.ShowAsync<ReceivingLpnDeletionDialog>(
                $"Удалить LPN {label.Code}", parameters,
                new DialogOptions { MaxWidth = MaxWidth.Large, FullWidth = true,
                    BackdropClick = false, CloseOnEscapeKey = false });
            var result = await dialog.Result;
            if (result is { Canceled: false })
                await ReloadFirstPageAsync();
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Failed to open LPN deletion for {LpnId}", label.Id);
            _error = exception.Message;
        }
        finally { _busy = false; }
    }

    private async Task IssueAsync()
    {
        if (InputsLocked) return;
        _busy = true;
        try
        {
            var user = (await Authentication.GetAuthenticationStateAsync()).User;
            _pending = (_quantity, new(Guid.NewGuid(), user.FindFirstValue(ClaimTypes.NameIdentifier) ?? ""));
        }
        finally { _busy = false; }
        await ExecuteAsync();
    }

    private async Task ExecuteAsync()
    {
        if (_busy || _pending is not { } attempt) return;
        _busy = true;
        _error = null;
        _issued = false;
        try
        {
            var result = await IssueBatch.ExecuteAsync(attempt.Quantity, attempt.Context);
            _pending = null;
            _issued = result.IsSuccess;
            if (!_issued)
                _error = result.Error!.Message;
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "LPN label issuance failed for request {RequestId}", attempt.Context.RequestId);
            _error = "Результат выпуска неизвестен. Нажмите «Повторить выпуск»: исходное количество сохранено, второй пакет не появится.";
        }
        finally { _busy = false; }

        if (_issued)
        {
            ResetFilters();
            try { await ReloadFirstPageAsync(); }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Failed to refresh issued LPN labels");
                _error = "Пакет выпущен, но список не обновился. Обновите страницу для печати.";
            }
        }
    }
}
