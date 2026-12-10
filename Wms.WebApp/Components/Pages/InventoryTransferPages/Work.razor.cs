using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Wms.Application.Authorization;
using Wms.Application.Commands;
using Wms.Application.Inventory.Transfers;
using Wms.Application.StorageLocations;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Domain.Enums;

namespace Wms.WebApp.Components.Pages.InventoryTransferPages;

public partial class Work
{
    [Parameter] public Guid? Id { get; set; }

    [Inject] private TransferInventoryQueries Queries { get; set; } = null!;
    [Inject] private TransferInventoryCommands Commands { get; set; } = null!;
    [Inject] private WarehouseQueries WarehouseQueries { get; set; } = null!;
    [Inject] private StorageLocationLookup StorageLocationLookup { get; set; } = null!;
    [Inject] private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = null!;
    [Inject] private NavigationManager NavigationManager { get; set; } = null!;
    [Inject] private CurrentUserWarehouse CurrentUserWarehouse { get; set; } = null!;

    private InventoryTransfer? _transfer;
    private Warehouse? _warehouse;
    private bool _startWithTransit;
    private string? _userId;
    private bool _isOperator;
    private Guid? _loadedId;
    private bool _parametersInitialized;
    private IReadOnlyList<TransferStockGroup> _transitBalances = [];
    private IReadOnlyList<InventoryMovement> _movements = [];

    private StorageLocation? _pickSource;
    private IReadOnlyList<TransferStockGroup> _pickSourceBalances = [];
    private TransferStockGroup? _pickGroup;
    private decimal _pickQuantity;
    private TransferStockGroup? _putGroup;
    private StorageLocation? _putDestination;
    private decimal _putQuantity;
    private StorageLocation? _directSource;
    private IReadOnlyList<TransferStockGroup> _directSourceBalances = [];
    private StorageLocation? _directDestination;
    private TransferStockGroup? _directGroup;
    private decimal _directQuantity;

    private bool _isLoading = true;
    private bool _isSaving;
    private PendingTransferOperation? _pendingOperation;
    private bool InputsLocked => _isSaving || _pendingOperation is not null;
    private bool _operationFailed;
    private string? _errorMessage;
    private IReadOnlyDictionary<string, string> _userNames = new Dictionary<string, string>();

    private string Title => _transfer is null
        ? "Новое перемещение"
        : $"Перемещение №{_transfer.Number} от {_transfer.CreatedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm}";
    private bool IsStarted => _transfer is not null;
    private bool HasTransit => _transfer?.TransitStorageLocationId is not null;
    private bool CanEdit => _isOperator && _transfer is not null && _transfer.Status != InventoryTransferStatus.Completed
        && (!HasTransit || _transfer.CreatedBy == _userId);
    private bool CanUseTransit => CanEdit && _transfer!.TransitStorageLocationId.HasValue;
    private bool CanPutAnything => CanUseTransit && _transitBalances.Count > 0;
    private bool CanDelete => CanEdit && _transfer?.Status == InventoryTransferStatus.Draft;
    private bool CanComplete => CanEdit && _transfer?.Status == InventoryTransferStatus.InProgress && _transitBalances.Count == 0;
    private bool ShowComplete => CanEdit;
    private string CompleteTooltip => _transfer?.Status == InventoryTransferStatus.Draft
        ? "Сначала выполните хотя бы одно перемещение."
        : HasTransit && _transitBalances.Count > 0
            ? "Чтобы завершить, полностью разгрузите транзит."
            : "Завершить перемещение.";
    private bool CanPick => CanUseTransit && _pickSource is not null && CanMoveGroup(_pickGroup, _pickQuantity);
    private bool CanPut => CanPutAnything && _putDestination is not null && CanMoveGroup(_putGroup, _putQuantity);
    private bool CanMoveDirect => CanEdit && _directSource is not null && _directDestination is not null
        && _directSource.Id != _directDestination.Id && CanMoveGroup(_directGroup, _directQuantity);

    protected override async Task OnParametersSetAsync()
    {
        if (_pendingOperation is { } pending && pending.PageId != Id)
            _pendingOperation = null;
        if (!_parametersInitialized || _loadedId != Id)
        {
            _parametersInitialized = true;
            if (Id is null)
                _warehouse = await CurrentUserWarehouse.ReadAsync();
            _loadedId = Id;
            _pickSource = null;
            _pickGroup = null;
            _pickQuantity = 0;
            _pickSourceBalances = [];
            _putDestination = null;
            _putGroup = null;
            _putQuantity = 0;
            _directSource = null;
            _directDestination = null;
            _directGroup = null;
            _directQuantity = 0;
            _directSourceBalances = [];
        }
        var principal = (await AuthenticationStateProvider.GetAuthenticationStateAsync()).User;
        _userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        _isOperator = principal.IsInRole(WarehousePermission.OperatorRole);
        if (!_isOperator && Id is null)
        {
            NavigationManager.NavigateTo("inventory-transfers");
            return;
        }
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        _isLoading = true;

        if (Id is Guid id)
        {
            var result = _userId is null ? null : await Queries.GetDetailsAsync(id, _userId, allowManager: true);
            var details = result?.Value;
            _transfer = details?.Transfer;
            _warehouse = _transfer?.Warehouse;
            _movements = details?.Movements ?? [];
            _transitBalances = details?.TransitBalances ?? [];
            if (_transfer is not null && !CanEdit)
            {
                NavigationManager.NavigateTo($"inventory-transfers/{id}");
                return;
            }
            _userNames = details?.UserNames ?? new Dictionary<string, string>();
            if (_putGroup is { } selected)
                _putGroup = _transitBalances.FirstOrDefault(x => x.Sku.Id == selected.Sku.Id
                    && x.ExpirationDate == selected.ExpirationDate);
        }
        else
        {
            _transfer = null;
            _startWithTransit = false;
            _movements = [];
            _transitBalances = [];
            _pickSourceBalances = [];
            _directSourceBalances = [];
            _userNames = new Dictionary<string, string>();
        }

        _isLoading = false;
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
        if (_transfer is null)
            return [];

        var result = await StorageLocationLookup.ListAsync(new StorageLocationListQuery
        {
            SearchString = searchText,
            WarehouseId = _transfer.WarehouseId,
            PhysicalTransferCells = true,
            ExcludeLocked = true,
            SortBy = "Name",
            Take = 10
        }, ct);
        return result.Items;
    }

    private async Task SetPickSourceAsync(StorageLocation? location)
    {
        _pickSource = location;
        _pickGroup = null;
        _pickSourceBalances = [];
        var groups = await ReadSourceAsync(location);
        if (_pickSource?.Id == location?.Id)
            _pickSourceBalances = groups;
    }

    private async Task SetDirectSourceAsync(StorageLocation? location)
    {
        _directSource = location;
        _directGroup = null;
        _directSourceBalances = [];
        var groups = await ReadSourceAsync(location);
        if (_directSource?.Id == location?.Id)
            _directSourceBalances = groups;
    }

    private async Task<IReadOnlyList<TransferStockGroup>> ReadSourceAsync(StorageLocation? location)
    {
        if (location is null || _transfer is null || _userId is null)
            return [];
        var result = await Queries.GetPhysicalSourceGroupsAsync(_transfer.Id, location.Id, _userId, limit: 200);
        if (!result.IsSuccess)
            SetError(result.Error!.Message);
        return result.Value ?? [];
    }

    private Task StartAsync()
    {
        if (!_isOperator || InputsLocked || _warehouse is null)
            return Task.CompletedTask;
        var warehouseId = _warehouse.Id;
        var useTransit = _startWithTransit;
        return RunAsync("Открыть перемещение",
            context => useTransit ? Commands.OpenTransitAsync(warehouseId, context) : Commands.CreateDirectAsync(warehouseId, context),
            transferId =>
            {
                NavigationManager.NavigateTo($"inventory-transfers/{transferId}/work");
                return Task.CompletedTask;
            });
    }

    private Task PickAsync()
    {
        if (InputsLocked || !CanPick)
            return Task.CompletedTask;
        var command = new TransitTransferMovementCommand(_transfer!.Id, _pickSource!.Id, _pickGroup!.Sku.Id,
            _pickGroup.ExpirationDate, _pickQuantity);
        return RunAsync("Загрузить транзит",
            context => Commands.LoadTransitAsync(command, context),
            async _ =>
            {
                _pickQuantity = 0;
                await RefreshStockAsync();
            });
    }

    private Task PutAsync()
    {
        if (InputsLocked || !CanPut)
            return Task.CompletedTask;
        var command = new TransitTransferMovementCommand(_transfer!.Id, _putDestination!.Id, _putGroup!.Sku.Id,
            _putGroup.ExpirationDate, _putQuantity);
        return RunAsync("Разместить из транзита",
            context => Commands.UnloadTransitAsync(command, context),
            async _ =>
            {
                _putDestination = null;
                _putQuantity = 0;
                await RefreshStockAsync();
            });
    }

    private Task MoveDirectAsync()
    {
        if (InputsLocked || !CanMoveDirect)
            return Task.CompletedTask;
        var command = new MoveDirectTransferCommand(_transfer!.Id, _directSource!.Id,
            _directDestination!.Id, _directGroup!.Sku.Id, _directGroup.ExpirationDate, _directQuantity);
        return RunAsync("Выполнить прямое перемещение",
            context => Commands.MoveDirectAsync(command, context, allowTransitDocument: true),
            async _ =>
            {
                _directDestination = null;
                _directQuantity = 0;
                await RefreshStockAsync();
            });
    }

    private Task CompleteAsync()
    {
        if (InputsLocked || !CanComplete)
            return Task.CompletedTask;
        var transferId = _transfer!.Id;
        return RunAsync("Завершить перемещение",
            context => Commands.CompleteAsync(transferId, context),
            completedId =>
            {
                NavigationManager.NavigateTo($"inventory-transfers/{completedId}");
                return Task.CompletedTask;
            });
    }

    private Task DeleteAsync()
    {
        if (InputsLocked || !CanDelete)
            return Task.CompletedTask;
        var transferId = _transfer!.Id;
        return RunAsync("Удалить черновик",
            context => Commands.DeleteDraftAsync(transferId, context),
            _ =>
            {
                NavigationManager.NavigateTo("inventory-transfers");
                return Task.CompletedTask;
            });
    }

    private async Task RefreshStockAsync()
    {
        await ReloadAsync();
        await SetPickSourceAsync(_pickSource);
        await SetDirectSourceAsync(_directSource);
    }

    private async Task RunAsync(
        string label,
        Func<CommandContext, Task<OperationResult<Guid>>> execute,
        Func<Guid, Task> onSuccess)
    {
        if (InputsLocked)
            return;
        var pageId = Id;
        _isSaving = true;
        _operationFailed = false;
        try
        {
            var userId = await GetCurrentUserIdAsync();
            if (userId is null)
            {
                SetError("Не удалось определить текущего пользователя.");
                return;
            }
            if (Id != pageId)
                return;
            // Each delegate captures an immutable command (or transfer id), never editable fields.
            _pendingOperation = new(pageId, label, new CommandContext(Guid.NewGuid(), userId), execute, onSuccess);
        }
        catch
        {
            SetError("Не удалось определить текущего пользователя.");
        }
        finally
        {
            _isSaving = false;
        }
        if (_pendingOperation is not null)
            await RetryAsync();
    }

    private async Task RetryAsync()
    {
        if (_isSaving || _pendingOperation is not { } pending)
            return;
        _isSaving = true;
        _operationFailed = false;
        try
        {
            if (await GetCurrentUserIdAsync() != pending.Context.UserId)
            {
                SetError("Повторите операцию под пользователем, который её начал.");
                return;
            }
            var result = await pending.Execute(pending.Context);
            if (_pendingOperation != pending)
                return;
            if (result.IsSuccess || result.Error?.Type != OperationErrorType.Failure)
                _pendingOperation = null;
            if (!result.IsSuccess)
            {
                SetError(result.Error?.Message ?? "Не удалось выполнить операцию перемещения.");
                return;
            }
            await pending.OnSuccess(result.Value);
        }
        catch
        {
            SetError("Не удалось выполнить операцию перемещения.");
        }
        finally
        {
            _isSaving = false;
        }
    }

    private sealed record PendingTransferOperation(
        Guid? PageId,
        string Label,
        CommandContext Context,
        Func<CommandContext, Task<OperationResult<Guid>>> Execute,
        Func<Guid, Task> OnSuccess);

    private async Task<string?> GetCurrentUserIdAsync()
    {
        var authenticationState = await AuthenticationStateProvider.GetAuthenticationStateAsync();
        return authenticationState.User.FindFirstValue(ClaimTypes.NameIdentifier);
    }

    private void SetError(string message)
    {
        _operationFailed = true;
        _errorMessage = message;
    }

    private static string FormatDateTimeOffset(DateTimeOffset? value) =>
        value?.ToLocalTime().ToString("dd.MM.yyyy HH:mm") ?? "—";

    private static string FormatQuantity(decimal value) => value.ToString("N3");

    private static string FormatExpiration(DateOnly? date) => date?.ToString("dd.MM.yyyy") ?? "Неизвестен";

    private static string FormatGroup(TransferStockGroup? group) => group is null ? string.Empty
        : $"{group.Sku.Name} · {FormatExpiration(group.ExpirationDate)} · {FormatQuantity(group.AvailableQuantity)} {group.Sku.BaseUnitOfMeasure?.Description ?? "—"}";

    private static bool CanMoveGroup(TransferStockGroup? group, decimal quantity) =>
        group is not null && quantity > 0 && quantity <= group.AvailableQuantity;

    private string GetUserName(string? userId) => string.IsNullOrWhiteSpace(userId)
        ? "—"
        : _userNames.TryGetValue(userId, out var userName)
            ? userName
            : "Пользователь не найден";

    private double KnownPlacedWeightKg => _movements
        .Where(IsPlacedInStorage)
        .Sum(x => x.WeightKg ?? 0);

    private bool IsPlacedWeightComplete => _movements
        .Where(IsPlacedInStorage)
        .All(x => x.Quantity == 0 || x.WeightKg.HasValue);

    private static bool IsPlacedInStorage(InventoryMovement movement) =>
        movement.DestinationStorageLocation?.Zone?.Type is ZoneType.Storage or ZoneType.Reserve;

    private double? GetPickWeightKg() => WeightCalculation.CalculateKg(
        _pickQuantity,
        _pickGroup?.Sku);

    private double? GetPutWeightKg() => WeightCalculation.CalculateKg(
        _putQuantity,
        _putGroup?.Sku);

    private double? GetDirectWeightKg() => WeightCalculation.CalculateKg(
        _directQuantity,
        _directGroup?.Sku);
}
