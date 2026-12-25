using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;
using Wms.Common;
using Wms.Application.Picking;
using Wms.Application.Replenishment;
using Wms.Data;
using Wms.Domain.Enums;

namespace Wms.WebApp.Components.Pages.PickingAssemblyPages;

public partial class Details
{
    private const string ReplenishmentAnchorPrefix = "#replenishment-";

    [Parameter] public Guid Id { get; set; }
    [Inject] private IPickingAssemblyQueryStore Assemblies { get; set; } = null!;
    [Inject] private CheckPickingClosure Checker { get; set; } = null!;
    [Inject] private CloseAndShipPickingAssembly Closer { get; set; } = null!;
    [Inject] private IShippingSourceReader ShippingSources { get; set; } = null!;
    [Inject] private ApproveShippingExchange Approver { get; set; } = null!;
    [Inject] private CancelPickingAssembly Canceller { get; set; } = null!;
    [Inject] private RestoreShippingSourceStatus RestoreSourceStatuses { get; set; } = null!;
    [Inject] private IReplenishmentStore Replenishments { get; set; } = null!;
    [Inject] private IDialogService DialogService { get; set; } = null!;
    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;
    [Inject] private ApplicationUserQueryService UserNames { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;

    private PickingAssemblyView? _assembly;
    private PickingWorkView? _work;
    private PickingClosureCheck? _check;
    private IReadOnlyList<PickingAllocationView> _postedAllocations = [];
    private IReadOnlyList<PickingShortageView> _shortages = [];
    private IReadOnlyList<ReplenishmentTaskSummary> _replenishmentTasks = [];
    private IReadOnlyDictionary<string, string> _performerNames = new Dictionary<string, string>();
    private IReadOnlyCollection<PickingAllocationInput>? _manualAllocations;
    private ClosePickingAssemblyRequest? _pendingCloseRequest;
    private CancelPickingAssemblyRequest? _pendingCancelRequest;
    private ApproveShippingExchangeRequest? _pendingExchangeApproval;
    private readonly Dictionary<Guid, ShippingSourceSnapshot> _reviewedExchangeSources = [];
    private readonly Dictionary<Guid, string> _exchangeReasons = [];
    private readonly Dictionary<Guid, string> _exchangeAttemptErrors = [];
    private readonly Dictionary<Guid, string> _returnAttemptErrors = [];
    private readonly HashSet<Guid> _expandedSkuIds = [];
    private readonly HashSet<Guid> _expandedSourceIds = [];
    private readonly HashSet<(Guid SourceId, Guid SkuId)> _expandedSourceSkuIds = [];
    private readonly HashSet<Guid> _expandedReplenishmentIds = [];
    private Guid? _replenishmentTargetId;
    private ElementReference _replenishmentTarget;
    private bool _focusReplenishmentTarget;
    private string? _userId;
    private bool _isManager;
    private string? _closeReason;
    private string? _cancelReason;
    private string? _error;
    private string? _message;
    private bool _busy;

    private sealed record SourceComparisonRow(Guid SkuId, string Name, string? SkuCode, decimal Plan,
        decimal? Current, decimal? Allocated, bool RequiresAllocation,
        IReadOnlyList<PickingSourceLineView> CurrentLines);

    protected override async Task OnParametersSetAsync()
    {
        var fragment = new Uri(Navigation.Uri).Fragment;
        _replenishmentTargetId = fragment.StartsWith(ReplenishmentAnchorPrefix, StringComparison.OrdinalIgnoreCase)
            && Guid.TryParse(fragment[ReplenishmentAnchorPrefix.Length..], out var taskId) ? taskId : null;
        _replenishmentTarget = default;
        _focusReplenishmentTarget = _replenishmentTargetId.HasValue;
        var principal = (await Authentication.GetAuthenticationStateAsync()).User;
        _userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        _isManager = principal.IsInRole("Manager");
        _check = null;
        _manualAllocations = null;
        _pendingCloseRequest = null;
        _pendingCancelRequest = null;
        _pendingExchangeApproval = null;
        _reviewedExchangeSources.Clear();
        _exchangeAttemptErrors.Clear();
        _expandedSkuIds.Clear();
        _expandedSourceIds.Clear();
        _expandedSourceSkuIds.Clear();
        _expandedReplenishmentIds.Clear();
        _closeReason = null;
        _cancelReason = null;
        await ReloadAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_focusReplenishmentTarget || _busy || string.IsNullOrEmpty(_replenishmentTarget.Id))
            return;

        _focusReplenishmentTarget = false;
        try { await _replenishmentTarget.FocusAsync(preventScroll: false); }
        catch (JSDisconnectedException) { }
    }

    private async Task ReloadAsync()
    {
        _busy = true;
        _error = null;
        _message = null;
        _returnAttemptErrors.Clear();
        _check = null;
        if (_pendingCloseRequest is null) _manualAllocations = null;
        try { await ReloadViewsAsync(); }
        catch (Exception exception) { _error = exception.Message; }
        finally { _busy = false; }
    }

    private async Task ReloadViewsAsync()
    {
        _assembly = await Assemblies.GetAsync(Id, CancellationToken.None);
        if (!_isManager && _assembly is not null
            && (_assembly.Status != PickingAssemblyStatus.Closed
                || _assembly.Sources.All(x =>
                    x.ExchangeStage == ShippingExchangeStage.PostConfirmed)))
        {
            _assembly = null;
            _error = "Эта сборка недоступна для повтора обмена.";
        }
        _work = _assembly is null ? null : await Assemblies.GetWorkAsync(Id, CancellationToken.None);
        _postedAllocations = _assembly is null ? [] : await Assemblies.GetPostedAllocationsAsync(Id, CancellationToken.None);
        _shortages = _assembly is null ? [] : await Assemblies.GetShortagesAsync(Id, CancellationToken.None);
        _replenishmentTasks = _assembly is null ? []
            : await Replenishments.ReadAssemblyTaskSummariesAsync(Id, CancellationToken.None);
        var pickerIds = _work?.Entries.Select(x => x.ConfirmedBy) ?? [];
        var replenisherIds = _replenishmentTasks.SelectMany(x => x.Transfers).Select(x => x.ConfirmedBy);
        _performerNames = await UserNames.GetUserNamesAsync(pickerIds.Concat(replenisherIds));
    }

    private async Task CheckAsync()
    {
        if (!_isManager || _userId is null || _pendingCancelRequest is not null || _pendingCloseRequest is not null
            || _assembly?.Status != PickingAssemblyStatus.InProgress) return;
        _busy = true;
        _error = null;
        _message = null;
        _check = null;
        try
        {
            var result = await Checker.ExecuteAsync(Id, _userId, _manualAllocations);
            if (!result.IsSuccess)
            {
                _error = result.Error!.Message;
                return;
            }
            _check = result.Value;
            await ReloadViewsAsync();
        }
        catch (Exception exception) { _error = exception.Message; }
        finally { _busy = false; }
    }

    private async Task OpenPlanAsync(Guid sourceId)
    {
        if (!_isManager || _userId is null || _pendingCloseRequest is not null || _pendingCancelRequest is not null
            || _assembly?.Status != PickingAssemblyStatus.InProgress) return;
        await CheckAsync();
        var source = _check?.Sources.SingleOrDefault(x => x.ShippingOrderId == sourceId);
        if (source?.CurrentSourceJson is null || _assembly is null) return;
        var parameters = new DialogParameters<PickingPlanDialog>
        {
            { x => x.Assembly, _assembly }, { x => x.Source, source }, { x => x.UserId, _userId }
        };
        var dialog = await DialogService.ShowAsync<PickingPlanDialog>(
            "Изменить план WMS", parameters,
            new DialogOptions { MaxWidth = MaxWidth.Large, FullWidth = true,
                BackdropClick = false, CloseOnEscapeKey = false });
        var result = await dialog.Result;
        if (result is { Canceled: false })
        {
            _manualAllocations = null;
            await ReloadAsync();
            _message = "План WMS изменён. Перед закрытием выполните новую сверку с 1С.";
        }
    }

    private async Task OpenAllocationAsync()
    {
        if (_pendingCloseRequest is not null || _pendingCancelRequest is not null
            || _assembly is null || _work is null
            || _check?.Allocation?.RequiresManagerDecision.Count is not > 0) return;
        var parameters = new DialogParameters<PickingAllocationDialog>
        {
            { x => x.Assembly, _assembly }, { x => x.Work, _work },
            { x => x.UnresolvedSkuIds, _check.Allocation.RequiresManagerDecision }
        };
        var dialog = await DialogService.ShowAsync<PickingAllocationDialog>(
            "Распределение общего SKU", parameters,
            new DialogOptions { MaxWidth = MaxWidth.Large, FullWidth = true });
        var result = await dialog.Result;
        if (result is { Canceled: false, Data: PickingAllocationInput[] allocations })
        {
            _manualAllocations = allocations;
            await CheckAsync();
        }
    }

    private async Task CloseAsync()
    {
        if (_pendingCancelRequest is not null || _userId is null
            || !_isManager && _assembly?.Status != PickingAssemblyStatus.Closed
            || (_assembly?.Status is not (PickingAssemblyStatus.InProgress
                or PickingAssemblyStatus.Closed)
            && _pendingCloseRequest is null))
            return;
        if (_pendingCloseRequest is null)
        {
            if (_assembly?.Status == PickingAssemblyStatus.Closed)
                _pendingCloseRequest = new ClosePickingAssemblyRequest(
                    Guid.NewGuid(), Id, _assembly.Revision, _userId);
            else
            {
                if (string.IsNullOrWhiteSpace(_closeReason))
                {
                    _error = "Укажите причину решения руководителя.";
                    return;
                }
                if (_check is not { CanManagerClose: true } reviewed) return;
                _pendingCloseRequest = new ClosePickingAssemblyRequest(Guid.NewGuid(), Id,
                    reviewed.Revision, _userId, ManagerOverride: true,
                    DecisionReason: _closeReason.Trim(), ManagerAllocations: _manualAllocations,
                    ReviewedSourcesById: reviewed.Sources.ToDictionary(
                        x => x.ShippingOrderId, x => x.CurrentSourceJson!),
                    ReviewedCoverageHash: reviewed.CoverageHash);
            }
        }
        _busy = true;
        _error = null;
        try
        {
            var request = _pendingCloseRequest!;
            var result = await Closer.ExecuteAsync(request);
            if (!result.IsSuccess)
            {
                _pendingCloseRequest = null;
                var rejection = result.Error!;
                if (rejection.Type == OperationErrorType.Conflict && _assembly?.Status == PickingAssemblyStatus.InProgress)
                {
                    _check = null;
                    _assembly = await Assemblies.GetAsync(Id, CancellationToken.None);
                    if (_assembly?.Revision != request.ExpectedRevision) _manualAllocations = null;
                    if (_assembly?.Status == PickingAssemblyStatus.InProgress)
                        await CheckAsync();
                    else
                        await ReloadViewsAsync();
                    _error = string.IsNullOrEmpty(_error) ? rejection.Message : $"{rejection.Message} {_error}";
                }
                else _error = rejection.Message;
                return;
            }
            await ReloadViewsAsync();
            _exchangeAttemptErrors.Clear();
            foreach (var document in result.Value!.Documents.Where(x => x.Error is not null))
                _exchangeAttemptErrors[document.ShippingOrderId] = document.Error!;
            _pendingCloseRequest = null;
            _check = null;
            _message = result.Value!.AllConfirmed
                ? "Складской факт проведён. Обмен всех РО 1С подтверждён."
                : "Складской факт проведён. По неподтверждённым РО 1С показаны ошибки и доступен повтор.";
        }
        catch (Exception exception)
        {
            _error = $"Ответ на закрытие не получен: {exception.Message} Повторите той же кнопкой.";
        }
        finally { _busy = false; }
    }

    private async Task ReviewExchangeAsync(Guid sourceId)
    {
        if (!_isManager || _busy || _pendingCloseRequest is not null
            || _pendingExchangeApproval is not null || _userId is null
            || _assembly?.Status != PickingAssemblyStatus.Closed) return;
        _busy = true;
        _error = null;
        _reviewedExchangeSources.Remove(sourceId);
        try
        {
            var result = await ShippingSources.ReadAsync(sourceId, CancellationToken.None);
            if (!result.IsSuccess) _error = result.Error!.Message;
            else _reviewedExchangeSources[sourceId] = result.Value!;
        }
        catch (Exception exception) { _error = exception.Message; }
        finally { _busy = false; }
    }

    private async Task ApproveExchangeAsync(Guid sourceId)
    {
        if (!_isManager || _busy || _userId is null || _assembly?.Status != PickingAssemblyStatus.Closed)
            return;
        if (_pendingExchangeApproval is null)
        {
            var source = _assembly.Sources.FirstOrDefault(x => x.SourceRefKey == sourceId);
            if (source?.ExchangeStage != ShippingExchangeStage.NeedsReview
                || source.ExchangeRevision is null
                || !_reviewedExchangeSources.TryGetValue(sourceId, out var reviewed)
                || !_exchangeReasons.TryGetValue(sourceId, out var reason)
                || string.IsNullOrWhiteSpace(reason))
            {
                _error = "Прочитайте текущий РО 1С и укажите причину решения.";
                return;
            }
            _pendingExchangeApproval = new ApproveShippingExchangeRequest(
                Guid.NewGuid(), Id, sourceId, source.ExchangeRevision.Value,
                reviewed.RawDocumentJson, reason.Trim(), _userId);
        }
        else if (_pendingExchangeApproval.ShippingOrderId != sourceId) return;
        _busy = true;
        _error = null;
        try
        {
            var result = await Approver.ExecuteAsync(_pendingExchangeApproval);
            if (!result.IsSuccess)
            {
                _pendingExchangeApproval = null;
                _error = result.Error!.Message;
                return;
            }
            _pendingExchangeApproval = null;
            _reviewedExchangeSources.Remove(sourceId);
            _exchangeReasons.Remove(sourceId);
            await ReloadViewsAsync();
            _message = "Новое состояние РО 1С рассмотрено. Повторите обмен кнопкой «Закрыть и отгрузить».";
        }
        catch (Exception exception)
        {
            _error = $"Ответ на решение не получен: {exception.Message} Повторите решение тем же запросом.";
        }
        finally { _busy = false; }
    }

    private async Task OpenShortageAsync(PickingShortageView shortage)
    {
        if (!_isManager || _userId is null || _busy || shortage.ResolvedAtUtc is not null) return;
        var parameters = new DialogParameters<ShortageResolutionDialog>
        {
            { x => x.Shortage, shortage }, { x => x.UserId, _userId }
        };
        var dialog = await DialogService.ShowAsync<ShortageResolutionDialog>(
            "Разобрать недостачу", parameters,
            new DialogOptions { MaxWidth = MaxWidth.Medium, FullWidth = true,
                BackdropClick = false, CloseOnEscapeKey = false });
        var result = await dialog.Result;
        if (result is { Canceled: false })
        {
            _check = null;
            await ReloadViewsAsync();
            _message = "Решение по остатку ячейки сохранено. Если факт ниже плана, отдельно сверьте 1С и закройте сборку с решением руководителя.";
        }
    }

    private async Task OpenReplenishmentCorrectionAsync(ReplenishmentTransferView transfer)
    {
        if (!_isManager || _userId is null || _busy || _pendingCloseRequest is not null
            || _pendingCancelRequest is not null) return;
        var parameters = new DialogParameters<ReplenishmentCorrectionDialog>
        {
            { x => x.Transfer, transfer }, { x => x.UserId, _userId }
        };
        var dialog = await DialogService.ShowAsync<ReplenishmentCorrectionDialog>(
            "Исправить проведённую Подпитку", parameters,
            new DialogOptions { MaxWidth = MaxWidth.Medium, FullWidth = true,
                BackdropClick = false, CloseOnEscapeKey = false });
        var result = await dialog.Result;
        if (result is { Canceled: false })
        {
            _check = null;
            await ReloadViewsAsync();
            _message = "Корректирующее движение сохранено. Перед закрытием выполните новую сверку.";
        }
    }

    private async Task CancelAsync()
    {
        if (!_isManager || _busy || _userId is null || _pendingCloseRequest is not null)
            return;
        if (_pendingCancelRequest is null && _assembly?.Status != PickingAssemblyStatus.CancellationPending)
        {
            if (_assembly?.Status is not (PickingAssemblyStatus.Draft
                or PickingAssemblyStatus.Preparing or PickingAssemblyStatus.InProgress))
                return;
            if (_work?.Entries.Any(x => x.Quantity > 0) == true)
            {
                _error = "Верните весь отобранный товар в исходные ячейки через ТСД.";
                return;
            }
            if (string.IsNullOrWhiteSpace(_cancelReason))
            {
                _error = "Укажите причину отмены.";
                return;
            }
            _pendingCancelRequest = new CancelPickingAssemblyRequest(
                Guid.NewGuid(), Id, _assembly!.Revision, _userId, _cancelReason.Trim());
        }
        _busy = true;
        _error = null;
        _message = null;
        _returnAttemptErrors.Clear();
        try
        {
            if (_pendingCancelRequest is not null)
            {
                var accepted = await Canceller.ExecuteAsync(_pendingCancelRequest);
                _pendingCancelRequest = null;
                if (!accepted.IsSuccess)
                {
                    _error = accepted.Error!.Message;
                    return;
                }
            }
            _check = null;
            var restored = await RestoreSourceStatuses.ExecuteAsync(Id, _userId);
            if (restored.IsSuccess)
            {
                foreach (var error in restored.Value!)
                    _returnAttemptErrors[error.ShippingOrderId] = error.Error;
            }
            else _error = restored.Error!.Message;

            await ReloadViewsAsync();
            if (_assembly?.Status == PickingAssemblyStatus.Cancelled)
                _message = "Сборка отменена.";
        }
        catch (Exception exception)
        {
            _error = _pendingCancelRequest is not null
                ? $"Ответ на запрос отмены не получен. {exception.Message} Нажмите «Повторить отмену»."
                : $"Не удалось обновить результат отмены. {exception.Message} Обновите карточку сборки.";
        }
        finally { _busy = false; }
    }

    private string SkuName(Guid skuId) =>
        _work?.Skus.FirstOrDefault(x => x.SkuId == skuId) is { } sku
            ? sku.Name ?? sku.Code ?? skuId.ToString() : skuId.ToString();

    private string PerformerName(string userId) =>
        _performerNames.TryGetValue(userId, out var name) && name != userId
            ? name : "Пользователь не найден";

    private static void ToggleDetails<T>(HashSet<T> expandedRows, T id) where T : notnull
    {
        if (!expandedRows.Add(id))
            expandedRows.Remove(id);
    }

    private static string ReplenishmentStatusText(ReplenishmentTaskStatus status) => status switch
    {
        ReplenishmentTaskStatus.Ordered => "Заказана",
        ReplenishmentTaskStatus.InProgress => "В работе",
        ReplenishmentTaskStatus.Completed => "Завершена",
        ReplenishmentTaskStatus.Cancelled => "Отменена",
        _ => "Неизвестен"
    };

    private static string ExchangeText(ShippingExchangeStage? stage) => stage switch
    {
        ShippingExchangeStage.PostConfirmed => "Подтверждён",
        ShippingExchangeStage.PatchConfirmed => "Ожидается проведение в 1С",
        ShippingExchangeStage.NeedsReview => "Требуется решение руководителя",
        _ => "Ожидается запись в 1С"
    };

    private IReadOnlyList<SourceComparisonRow> SourceRows(PickingAssemblySourceView source)
    {
        if (_assembly is null) return [];
        var plan = _assembly.PlanLines.Where(x => x.SourceRefKey == source.SourceRefKey)
            .ToDictionary(x => x.SkuId);
        var current = source.CurrentLines.ToLookup(x => x.SkuId);
        var allocationPreview = _check?.Allocation;
        var allocated = allocationPreview is null
            ? _postedAllocations.Where(x => x.ShippingOrderId == source.SourceRefKey)
                .ToDictionary(x => x.SkuId, x => x.Quantity)
            : allocationPreview.Allocations.Where(x => x.ShippingOrderId == source.SourceRefKey)
                .ToDictionary(x => x.StockKeepingUnitId, x => x.Quantity);
        return plan.Keys.Union(current.Select(x => x.Key)).Union(allocated.Keys)
            .Select(id =>
            {
                var row = plan.GetValueOrDefault(id);
                var lines = current[id].ToArray();
                var firstLine = lines.FirstOrDefault();
                return new SourceComparisonRow(
                    id,
                    row?.SkuName ?? firstLine?.SkuName ?? row?.SkuCode ?? firstLine?.SkuCode ?? SkuName(id),
                    row?.SkuCode ?? firstLine?.SkuCode ?? _work?.Skus.FirstOrDefault(x => x.SkuId == id)?.Code,
                    row?.Quantity ?? 0,
                    source.CurrentSourceJson is null ? null : lines.Sum(x => x.Quantity),
                    allocated.TryGetValue(id, out var quantity) ? quantity
                        : _assembly.Status == PickingAssemblyStatus.Closed ? 0 : null,
                    row is not null && allocationPreview?.RequiresManagerDecision.Contains(id) == true,
                    lines);
            })
            .OrderBy(x => x.Name).ToArray();
    }

    private string WorkRowStyle(PickingWorkSkuView row, int _) =>
        _assembly?.Status is PickingAssemblyStatus.Draft or PickingAssemblyStatus.Preparing
            ? ""
            : row.PlannedQuantity == row.ConfirmedQuantity
                ? "background-color: var(--mud-palette-success-hover);"
                : "background-color: var(--mud-palette-warning-hover);";

    private string SourceComparisonStyle(SourceComparisonRow row, int _) =>
        _assembly?.Status != PickingAssemblyStatus.Closed || row.Allocated is null
            ? ""
            : row.Plan == row.Allocated
                ? "background-color: var(--mud-palette-success-hover);"
                : "background-color: var(--mud-palette-warning-hover);";
}
