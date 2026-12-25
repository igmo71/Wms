using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;
using System.Security.Claims;
using Wms.Application.Commands;
using Wms.Application.StorageLocations;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.WebApp.Components.Pages.StorageLocationPages;

public partial class Index : IDisposable
{
    [Inject] private StorageLocationCommandService StorageLocationCommandService { get; set; } = null!;
    [Inject] private StorageLocationLockCommandService StorageLocationLockCommandService { get; set; } = null!;
    [Inject] private SetStorageLocationSkuMixing SetStorageLocationSkuMixing { get; set; } = null!;
    [Inject] private StorageLocationQueryService StorageLocationQueryService { get; set; } = null!;
    [Inject] private ApplicationUserQueryService ApplicationUserQueryService { get; set; } = null!;
    [Inject] private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = null!;
    [Inject] private WarehouseQueries WarehouseQueries { get; set; } = null!;
    [Inject] private IDialogService DialogService { get; set; } = null!;

    [Inject] private CurrentUserWarehouse CurrentUserWarehouse { get; set; } = null!;
    [Inject] private ILogger<Index> Logger { get; set; } = null!;

    private bool _warehouseInitialized;
    private Warehouse? _warehouse;
    private StorageLocation? _selectedLocation;
    private IReadOnlyCollection<ITreeItemData<StorageLocation>> _treeItems = [];
    private IReadOnlyDictionary<Guid, IReadOnlyList<StorageLocation>> _childrenByParent =
        new Dictionary<Guid, IReadOnlyList<StorageLocation>>();
    private bool _includeDeleted;
    private bool _onlyMultipleSkus;
    private bool _isLoading;
    private bool _isChangingLock;
    private bool _isChangingMixing;
    private int _mixingSwitchVersion;
    private (Guid LocationId, bool Allowed, CommandContext Context)? _pendingMixing;
    private bool MixingInputsLocked => _isChangingMixing || _pendingMixing is not null;
    private string _lockReason = string.Empty;
    private string? _errorMessage;
    private readonly Dictionary<string, string> _lockUserNames = new(StringComparer.Ordinal);
    private CancellationTokenSource? _treeRequest;
    private CancellationTokenSource? _lockNameRequest;

    protected override async Task OnInitializedAsync()
    {
        await OnWarehouseChangedAsync(await CurrentUserWarehouse.ReadAddressedAsync());
        _warehouseInitialized = true;
    }

    private string CoordinatesText => _selectedLocation is null
        ? "—"
        : $"X: {Format(_selectedLocation.Coordinates.X)}, Y: {Format(_selectedLocation.Coordinates.Y)}, Z: {Format(_selectedLocation.Coordinates.Z)}";

    private bool CanPrintChildren
    {
        get
        {
            if (_selectedLocation is not { IsFolder: true, DeletionMark: false } folder
                || !_childrenByParent.TryGetValue(folder.Id, out var children))
                return false;
            var printable = children.Where(x => !x.IsFolder && !x.DeletionMark).ToArray();
            return printable.Length is > 0 and <= 120
                && printable.All(x => x.Zone is { DeletionMark: false });
        }
    }

    private async Task<IEnumerable<Warehouse>> SearchWarehousesAsync(string? searchText, CancellationToken ct)
    {
        var result = await WarehouseQueries.ListAddressedAsync(new ListQuery
        {
            SearchString = searchText,
            SortBy = "Name",
            Take = 20
        }, ct);
        return result.Items;
    }

    private async Task OnWarehouseChangedAsync(Warehouse? warehouse)
    {
        _warehouse = warehouse;
        _selectedLocation = null;
        _lockReason = string.Empty;
        await LoadTreeAsync();
    }

    private async Task OnIncludeDeletedChangedAsync(bool includeDeleted)
    {
        _includeDeleted = includeDeleted;
        await LoadTreeAsync();
    }

    private async Task OnOnlyMultipleSkusChangedAsync(bool onlyMultipleSkus)
    {
        _onlyMultipleSkus = onlyMultipleSkus;
        await LoadTreeAsync();
    }

    private Task OnSelectedLocationChanged(StorageLocation? location)
    {
        _selectedLocation = location;
        _lockReason = string.Empty;
        return LoadSelectedLockNameAsync();
    }

    private Task CreateRootAsync() => ShowLocationDialogAsync(null, null);
    private Task CreateChildAsync() => ShowLocationDialogAsync(null, _selectedLocation);
    private Task EditSelectedAsync() => ShowLocationDialogAsync(_selectedLocation, null);

    private async Task GenerateChildrenAsync()
    {
        if (_warehouse is null || _selectedLocation is not { IsFolder: true, DeletionMark: false } parent)
            return;
        Zone? suggestedZone = null;
        if (_childrenByParent.TryGetValue(parent.Id, out var children))
            suggestedZone = children.FirstOrDefault(x => !x.IsFolder && !x.DeletionMark)?.Zone;
        var parameters = new DialogParameters<GenerateStorageLocationsDialog>
        {
            { x => x.Warehouse, _warehouse },
            { x => x.Parent, parent },
            { x => x.SuggestedZone, suggestedZone }
        };
        var dialog = await DialogService.ShowAsync<GenerateStorageLocationsDialog>(
            "Создать диапазон ячеек", parameters);
        var result = await dialog.Result;
        if (result is not null && !result.Canceled)
            await LoadTreeAsync();
    }

    private async Task ShowLocationDialogAsync(StorageLocation? location, StorageLocation? parent)
    {
        if (_warehouse is null)
            return;

        var parameters = new DialogParameters<StorageLocationDialog>
        {
            { x => x.Warehouse, _warehouse },
            { x => x.Parent, parent },
            { x => x.StorageLocation, location }
        };
        var dialog = await DialogService.ShowAsync<StorageLocationDialog>(
            location is null ? "Создать складскую позицию" : "Изменить складскую позицию", parameters);
        var result = await dialog.Result;
        if (result is not null && !result.Canceled)
            await LoadTreeAsync();
    }

    private async Task DeactivateSelectedAsync()
    {
        if (_selectedLocation is null)
            return;
        var result = await StorageLocationCommandService.MarkDeleteAsync(_selectedLocation.Id);
        await HandleActionResultAsync(result);
    }

    private async Task ActivateSelectedAsync()
    {
        if (_selectedLocation is null)
            return;
        var result = await StorageLocationCommandService.UnMarkDeleteAsync(_selectedLocation.Id);
        await HandleActionResultAsync(result);
    }

    private async Task ChangeMixingAsync(bool allowed)
    {
        if (_isChangingMixing || _isChangingLock || _selectedLocation is not { } location)
            return;

        _isChangingMixing = true;
        _errorMessage = null;
        try
        {
            var authenticationState = await AuthenticationStateProvider.GetAuthenticationStateAsync();
            var userId = authenticationState.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(userId))
            {
                _errorMessage = "Не удалось определить текущего пользователя.";
                return;
            }
            _pendingMixing ??= (location.Id, allowed, new(Guid.NewGuid(), userId));
            var pending = _pendingMixing.Value;
            if (pending.Context.UserId != userId)
            {
                _errorMessage = "Повторите операцию под пользователем, который её начал.";
                return;
            }
            var result = await SetStorageLocationSkuMixing.ExecuteAsync(pending.LocationId, pending.Allowed, pending.Context);
            if (result.IsSuccess || result.Error?.Type != OperationErrorType.Failure)
                _pendingMixing = null;
            if (result.IsSuccess)
                await LoadTreeAsync();
            else
                _errorMessage = result.Error?.Message ?? "Не удалось изменить разрешение смешения.";
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Failed to change SKU mixing for {StorageLocationId}.", location.Id);
            _errorMessage = "Не удалось изменить разрешение смешения.";
        }
        finally
        {
            _isChangingMixing = false;
            _mixingSwitchVersion++;
        }
    }

    private async Task LockSelectedAsync()
    {
        if (_selectedLocation is null)
            return;

        _isChangingLock = true;
        _errorMessage = null;
        try
        {
            var result = await RunAsCurrentUserAsync(userId =>
                StorageLocationLockCommandService.LockManuallyAsync(
                    _selectedLocation.Id,
                    _lockReason,
                    userId));
            await HandleActionResultAsync(result);
        }
        catch
        {
            _errorMessage = "Не удалось заблокировать ячейку.";
        }
        finally
        {
            _isChangingLock = false;
        }
    }

    private async Task UnlockSelectedAsync()
    {
        if (_selectedLocation is null)
            return;

        var confirmed = await DialogService.ShowMessageBoxAsync(
            "Разблокировать ячейку",
            $"Разблокировать ячейку {_selectedLocation.DisplayAddress}?",
            yesText: "Разблокировать",
            cancelText: "Отмена");
        if (confirmed != true)
            return;

        _isChangingLock = true;
        _errorMessage = null;
        try
        {
            var result = await RunAsCurrentUserAsync(userId =>
                StorageLocationLockCommandService.UnlockManualAsync(
                    _selectedLocation.Id,
                    userId));
            await HandleActionResultAsync(result);
        }
        catch
        {
            _errorMessage = "Не удалось разблокировать ячейку.";
        }
        finally
        {
            _isChangingLock = false;
        }
    }

    private async Task HandleActionResultAsync(OperationResult result)
    {
        if (!result.IsSuccess)
        {
            _errorMessage = result.Error?.Message ?? "Операция не выполнена.";
            return;
        }
        await LoadTreeAsync();
    }

    private async Task LoadTreeAsync()
    {
        CancelLockNameRequest();
        var previousRequest = _treeRequest;
        _treeRequest = null;
        previousRequest?.Cancel();

        _errorMessage = null;
        if (_warehouse is not { } warehouse)
        {
            ResetTree();
            _isLoading = false;
            return;
        }

        var selectedLocationId = _selectedLocation?.Id;
        using var request = new CancellationTokenSource();
        _treeRequest = request;
        _isLoading = true;
        try
        {
            var locations = await StorageLocationQueryService.GetTreeAsync(
                warehouse.Id, _includeDeleted, request.Token);
            if (!ReferenceEquals(_treeRequest, request))
                return;

            var ordered = locations.OrderBy(location => location.Code).ToArray();
            var visible = _onlyMultipleSkus ? FilterMultipleSkuLocations(ordered) : ordered;
            _treeItems = StorageLocationTree.Build(visible, location => location.Id, location => location.ParentId,
                expand: _onlyMultipleSkus);
            _childrenByParent = ordered.Where(location => location.ParentId.HasValue)
                .GroupBy(location => location.ParentId!.Value)
                .ToDictionary(group => group.Key, group => (IReadOnlyList<StorageLocation>)group.ToArray());
            _selectedLocation = selectedLocationId is Guid id
                ? visible.FirstOrDefault(location => location.Id == id)
                : null;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            if (!ReferenceEquals(_treeRequest, request))
                return;

            Logger.LogError(exception, "Failed to load warehouse topology.");
            ResetTree();
            _errorMessage = "Не удалось загрузить дерево складских позиций.";
            return;
        }
        finally
        {
            if (ReferenceEquals(_treeRequest, request))
            {
                _treeRequest = null;
                _isLoading = false;
            }
        }

        if (_selectedLocation?.ActiveLock is not null)
        {
            StateHasChanged();
            await LoadSelectedLockNameAsync();
        }
    }

    private void ResetTree()
    {
        _treeItems = [];
        _childrenByParent = new Dictionary<Guid, IReadOnlyList<StorageLocation>>();
        _selectedLocation = null;
    }

    private static StorageLocation[] FilterMultipleSkuLocations(StorageLocation[] locations)
    {
        var byId = locations.ToDictionary(location => location.Id);
        var visibleIds = new HashSet<Guid>();
        foreach (var location in locations.Where(location => !location.IsFolder && location.AllowsMultipleSkus
            && location.Zone?.Type is ZoneType.Storage or ZoneType.Reserve))
        {
            var current = location;
            while (visibleIds.Add(current.Id) && current.ParentId is Guid parentId
                && byId.TryGetValue(parentId, out var parent))
                current = parent;
        }

        return locations.Where(location => visibleIds.Contains(location.Id)).ToArray();
    }

    private async Task LoadSelectedLockNameAsync()
    {
        CancelLockNameRequest();
        if (_selectedLocation?.ActiveLock is not { } locationLock
            || _lockUserNames.ContainsKey(locationLock.LockedBy))
            return;

        using var request = new CancellationTokenSource();
        _lockNameRequest = request;
        var userId = locationLock.LockedBy;
        try
        {
            var names = await ApplicationUserQueryService.GetUserNamesAsync([userId], request.Token);
            if (ReferenceEquals(_lockNameRequest, request))
                _lockUserNames[userId] = names.GetValueOrDefault(userId) ?? userId;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (ReferenceEquals(_lockNameRequest, request))
                Logger.LogWarning(exception, "Failed to resolve the selected location lock owner.");
        }
        finally
        {
            if (ReferenceEquals(_lockNameRequest, request))
                _lockNameRequest = null;
        }
    }

    private void CancelLockNameRequest()
    {
        var request = _lockNameRequest;
        _lockNameRequest = null;
        request?.Cancel();
    }

    private static string Format(double? value) => value?.ToString("0.###") ?? "—";

    private static string LocationLabel(StorageLocation location)
    {
        if (location.IsFolder)
            return location.Name;

        var address = location.DisplayAddress;
        return string.Equals(location.Name, address, StringComparison.OrdinalIgnoreCase)
            ? address
            : $"{address} · {location.Name}";
    }

    private static string LocationIcon(StorageLocation location) => location.IsFolder
        ? Icons.Material.Filled.Folder
        : location.ActiveLock is null ? Icons.Material.Filled.Inventory2 : Icons.Material.Filled.Lock;

    private static Color LocationIconColor(StorageLocation location) => location.DeletionMark
        ? Color.Default
        : location.ActiveLock is null ? Color.Primary : Color.Warning;

    private string GetLockOwnerText(StorageLocationLock locationLock)
    {
        var userName = _lockUserNames.GetValueOrDefault(locationLock.LockedBy) ?? locationLock.LockedBy;
        return $"{locationLock.OwnerType.GetDisplayName()} · {userName} · {locationLock.LockedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm}";
    }

    public void Dispose()
    {
        CancelLockNameRequest();
        var request = _treeRequest;
        _treeRequest = null;
        request?.Cancel();
    }

    private async Task<OperationResult> RunAsCurrentUserAsync(
        Func<string, Task<OperationResult>> action)
    {
        var authenticationState = await AuthenticationStateProvider.GetAuthenticationStateAsync();
        var userId = authenticationState.User.FindFirstValue(ClaimTypes.NameIdentifier);
        return userId is null
            ? OperationError.Invalid("Не удалось определить текущего пользователя.")
            : await action(userId);
    }
}
