using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using Wms.Application.WarehouseQueues;
using Wms.Common;
using Wms.Domain;
using Wms.WebApp.Barcodes;

namespace Wms.WebApp.Components.Pages.WarehouseQueuePages;

public partial class Order : IAsyncDisposable
{
    private const int BarcodeWidth = 320;
    private const int BarcodeHeight = 72;

    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<(int Number, Guid? Sku, Guid? Package), DraftLine> _draft = new();

    [Inject] private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = default!;
    [Inject] private GetWarehouseQueueOrders QueueOrders { get; set; } = default!;
    [Inject] private StartWarehouseQueueOrder StartQueueOrder { get; set; } = default!;
    [Inject] private CompleteWarehouseQueueOrder CompleteQueueOrder { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private ILogger<Order> Logger { get; set; } = default!;

    [Parameter] public string? Kind { get; set; }
    [Parameter] public Guid RefKey { get; set; }
    [SupplyParameterFromQuery(Name = "boardKind")] public string? BoardKind { get; set; }
    [SupplyParameterFromQuery(Name = "tab")] public string? Tab { get; set; }
    [SupplyParameterFromQuery(Name = "number")] public string? Number { get; set; }
    [SupplyParameterFromQuery(Name = "warehouse")] public Guid? WarehouseId { get; set; }

    private string? _userId;
    private WarehouseQueueOrderKind? _kind;
    private Guid _openedRefKey;
    private WarehouseQueueOrderDetails? _details;
    private string? _barcodeDataUrl;
    private string? _error;
    private string? _actionError;
    private string? _refreshError;
    private string? _reconciledVersion;
    private bool _draftPlanChanged;
    private bool _loading;
    private bool _submitting;
    private int _loadVersion;
    private Task? _refreshTask;

    private string Title => _details is { } details
        ? WarehouseQueueView.OrderTitle(details.Order)
        : "Ордер 1С";

    private WarehouseQueueOrderKind OriginKind => WarehouseQueueView.ParseKind(BoardKind)
        ?? _kind ?? WarehouseQueueOrderKind.Receiving;

    private string BackUrl => WarehouseQueueView.BoardUrl(OriginKind, WarehouseQueueView.ParseTab(Tab), Number, WarehouseId);

    private Task OpenScannedOrderAsync(WarehouseQueueOrderReference order)
    {
        if (_kind == order.Kind && RefKey == order.RefKey)
            return RefreshAsync();

        Navigation.NavigateTo(WarehouseQueueView.OrderUrl(order.Kind, order.RefKey,
            OriginKind, WarehouseQueueView.ParseTab(Tab), Number, WarehouseId));
        return Task.CompletedTask;
    }

    protected override async Task OnInitializedAsync()
    {
        var state = await AuthenticationStateProvider.GetAuthenticationStateAsync();
        _userId = state.User.FindFirstValue(ClaimTypes.NameIdentifier);
    }

    protected override Task OnParametersSetAsync()
    {
        var kind = WarehouseQueueView.ParseKind(Kind);
        if (_kind != kind || _openedRefKey != RefKey)
        {
            _draft.Clear();
            _draftPlanChanged = false;
            _reconciledVersion = null;
            _details = null;
            _refreshError = null;
            _kind = kind;
            _openedRefKey = RefKey;
            _barcodeDataUrl = kind is null ? null : "data:image/svg+xml;base64," + Convert.ToBase64String(
                Encoding.UTF8.GetBytes(OneSDocumentBarcode.RenderSvg(RefKey, width: BarcodeWidth, height: BarcodeHeight)));
        }
        return RefreshAsync();
    }

    protected override void OnAfterRender(bool firstRender)
    {
        if (firstRender)
            _refreshTask = RefreshPeriodicallyAsync(_lifetime.Token);
    }

    private Task RefreshAsync() => LoadAsync(refreshWorkingSource: true);

    private async Task LoadAsync(bool refreshWorkingSource = false, bool background = false)
    {
        if (!background)
            _actionError = null;
        var version = ++_loadVersion;
        if (_kind is not { } kind)
        {
            _loading = false;
            _error = "Неизвестный вид складского ордера.";
            return;
        }

        var ct = _lifetime.Token;
        _loading = !background;
        try
        {
            var result = await QueueOrders.FindAsync(_userId, kind, RefKey, ct, refreshWorkingSource);
            if (ct.IsCancellationRequested || version != _loadVersion || background && _submitting)
                return;

            if (result.Value is { } next)
            {
                if (_details is { } previous && previous.CycleNumber != next.CycleNumber)
                {
                    _draft.Clear();
                    _draftPlanChanged = false;
                    _reconciledVersion = null;
                    _refreshError = null;
                }
                else if (_details is { } sameCycle && sameCycle.SourceVersion != next.SourceVersion)
                {
                    _reconciledVersion = null;
                    if (_draft.Count > 0 && next.CompletionStage is null
                        && !sameCycle.Lines.Select(line => (LineKey(line), line.PlanQuantity))
                            .SequenceEqual(next.Lines.Select(line => (LineKey(line), line.PlanQuantity))))
                        _draftPlanChanged = true;
                    _refreshError = null;
                }
                if (!background || _details is not { } current
                    || !SameRenderedCard(current, next))
                    _details = next;
                if (!background)
                    _refreshError = next.RefreshError;
                _error = null;
            }
            else if (_details is null)
                _error = result.Error?.Message;
            else
                _refreshError = result.Error?.Message;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Failed to load warehouse queue order.");
            if (!ct.IsCancellationRequested && version == _loadVersion)
            {
                if (_details is null)
                    _error = "Не удалось загрузить ордер.";
                else
                    _refreshError = "Не удалось обновить ордер.";
            }
        }
        finally
        {
            if (version == _loadVersion)
                _loading = false;
        }
    }

    private async Task RefreshPeriodicallyAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                await InvokeAsync(async () =>
                {
                    if (ct.IsCancellationRequested || _loading || _submitting
                        || _details is not { } details
                        || !details.CanComplete && details.CompletionStage is (null or WarehouseQueueTransitionStage.Confirmed)
                            && details.PlanReviewError is null)
                        return;
                    await LoadAsync(background: true);
                    if (!ct.IsCancellationRequested)
                        StateHasChanged();
                });
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private async Task SubmitBadgeAsync(Guid badge)
    {
        if (_submitting)
            return;
        if (_loading)
        {
            _actionError = "Дождитесь загрузки ордера и отсканируйте бейдж ещё раз.";
            return;
        }

        if (_userId is null || _details is not { SourceVersion: { } sourceVersion } details
            || !details.CanStart && !details.CanComplete)
        {
            _actionError = "Для этой карточки сейчас нет операции по бейджу.";
            return;
        }
        if (CanEditFact(details) && NeedsReconciliation(details) && _reconciledVersion != sourceVersion)
        {
            _actionError = "Сначала подтвердите сверку актуального плана.";
            return;
        }

        var ct = _lifetime.Token;
        var version = _loadVersion;
        _submitting = true;
        _actionError = null;
        try
        {
            var order = details.Order;
            var result = details.CanComplete
                ? await CompleteQueueOrder.ExecuteAsync(new CompleteWarehouseQueueOrderRequest(Guid.NewGuid(), _userId, badge,
                    order.Kind, order.RefKey, order.WarehouseId, sourceVersion,
                    CanEditFact(details) ? details.Lines.Select(line => new WarehouseQueueLineFact(
                        line.LineNumber, ParseQuantity(QuantityText(line)), _draft.GetValueOrDefault(LineKey(line))?.ReasonId)).ToArray() : null,
                    _reconciledVersion, details.CycleNumber))
                : await StartQueueOrder.ExecuteAsync(new StartWarehouseQueueOrderRequest(Guid.NewGuid(), _userId, badge,
                    order.Kind, order.RefKey, order.WarehouseId, sourceVersion, details.CycleNumber));
            if (ct.IsCancellationRequested || version != _loadVersion)
                return;
            if (!result.IsSuccess)
            {
                _actionError = result.Error!.Message;
                return;
            }

            var exchange = result.Value!;
            if (exchange.Stage != WarehouseQueueTransitionStage.Confirmed)
            {
                _details = details.CanComplete ? details with
                {
                    CanComplete = exchange.Stage != WarehouseQueueTransitionStage.NeedsReview || exchange.CanRecheckPatch,
                    CompletionStage = exchange.Stage,
                    CompletionError = exchange.Error
                } : details with
                {
                    CanStart = exchange.Stage != WarehouseQueueTransitionStage.NeedsReview || exchange.CanRecheckPatch,
                    StartStage = exchange.Stage,
                    StartError = exchange.Error
                };
                if (details.CanComplete)
                    await LoadAsync();
                return;
            }

            if (!details.CanComplete && exchange.ConfirmedNow)
            {
                try
                {
                    await using var print = await JS.InvokeAsync<IJSObjectReference>("import", ct,
                        "./Components/Pages/WarehouseQueuePages/Order.razor.js");
                    if (ct.IsCancellationRequested || version != _loadVersion)
                        return;
                    await print.InvokeVoidAsync("printOrder", ct, WarehouseQueueView.PrintUrl(order));
                }
                catch (JSException exception)
                {
                    Logger.LogWarning(exception, "Failed to open the warehouse queue order print view.");
                    if (!ct.IsCancellationRequested && version == _loadVersion)
                    {
                        var reload = LoadAsync();
                        var reloadVersion = _loadVersion;
                        await reload;
                        if (!ct.IsCancellationRequested && reloadVersion == _loadVersion)
                            _actionError = "Ордер взят в работу. Не удалось открыть печать. Нажмите «Печать».";
                    }
                    return;
                }
            }

            if (!ct.IsCancellationRequested && version == _loadVersion)
                Navigation.NavigateTo(BackUrl, replace: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Failed to process a warehouse queue badge.");
            if (!ct.IsCancellationRequested && version == _loadVersion)
                _actionError = "Не удалось подтвердить операцию. Обновите карточку.";
        }
        finally
        {
            _submitting = false;
        }
    }

    private static bool SameRenderedCard(WarehouseQueueOrderDetails current, WarehouseQueueOrderDetails next) =>
        current.SourceVersion == next.SourceVersion && current.CycleNumber == next.CycleNumber && current.Order == next.Order
        && current.CanStart == next.CanStart && current.CanComplete == next.CanComplete && current.CompletionStage == next.CompletionStage
        && current.CompletionError == next.CompletionError && current.StartStage == next.StartStage
        && current.StartError == next.StartError && current.PlanReviewError == next.PlanReviewError
        && current.Lines.SequenceEqual(next.Lines) && current.PlanChanges.SequenceEqual(next.PlanChanges)
        && current.ReasonOptions.SequenceEqual(next.ReasonOptions) && current.SourceReturns.SequenceEqual(next.SourceReturns);

    private static bool CanEditFact(WarehouseQueueOrderDetails details) =>
        details.CanComplete && details.CompletionStage is null;

    private bool NeedsReconciliation(WarehouseQueueOrderDetails details) =>
        details.PlanChanges.Count > 0 || _draftPlanChanged;

    private void Reconcile(bool confirmed) => _reconciledVersion = confirmed ? _details?.SourceVersion : null;

    private static (int Number, Guid? Sku, Guid? Package) LineKey(WarehouseQueueOrderLine line) =>
        (line.LineNumber, line.SkuRefKey, line.PackageRefKey);

    private string? QuantityText(WarehouseQueueOrderLine line) =>
        _draft.GetValueOrDefault(LineKey(line))?.QuantityText ?? line.PlanQuantity?.ToString("0.###", CultureInfo.CurrentCulture);

    private void EditQuantity(WarehouseQueueOrderLine line, string? text)
    {
        var key = LineKey(line);
        var draft = _draft.GetValueOrDefault(key) ?? new DraftLine(ProductName(line), null, null, null);
        _draft[key] = draft with { QuantityText = text ?? string.Empty };
    }

    private bool TryStepQuantity(WarehouseQueueOrderLine line, decimal step, out decimal quantity)
    {
        quantity = 0;
        if (_submitting) return false;

        var text = QuantityText(line);
        var isEmpty = string.IsNullOrWhiteSpace(text);
        var value = isEmpty ? 0m : ParseQuantity(text);
        if (value is not decimal current || !WarehouseQuantity.IsNonNegative(current))
            return false;

        quantity = Math.Max(0, current + step);
        return WarehouseQuantity.IsNonNegative(quantity) && (isEmpty || current != quantity);
    }

    private void StepQuantity(WarehouseQueueOrderLine line, decimal step)
    {
        if (TryStepQuantity(line, step, out var quantity))
            EditQuantity(line, quantity.ToString("0.###", CultureInfo.CurrentCulture));
    }

    private void EditReason(WarehouseQueueOrderLine line, Guid? reasonId)
    {
        var key = LineKey(line);
        var draft = _draft.GetValueOrDefault(key) ?? new DraftLine(ProductName(line), null, null, null);
        var reasonName = _details?.ReasonOptions.FirstOrDefault(reason => reason.Id == reasonId)?.Name;
        _draft[key] = draft with { ReasonId = reasonId, ReasonName = reasonName };
    }

    private static decimal? ParseQuantity(string? text)
    {
        const NumberStyles styles = NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign
            | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
        return decimal.TryParse(text, styles, CultureInfo.CurrentCulture, out var amount)
            || decimal.TryParse(text?.Replace(',', '.'), styles, CultureInfo.InvariantCulture, out amount) ? amount : null;
    }

    private IEnumerable<KeyValuePair<(int Number, Guid? Sku, Guid? Package), DraftLine>> DisplacedDrafts(
        WarehouseQueueOrderDetails details)
    {
        var active = details.Lines.Select(LineKey).ToHashSet();
        return _draft.Where(item => !active.Contains(item.Key)).OrderBy(item => item.Key.Number);
    }

    private static string PlanChangeText(WarehouseQueuePlanChange change)
    {
        if (change.Before is null)
            return $"Строка {change.LineNumber} добавлена. {change.After!.Product}, {FormatQuantity(change.After.Quantity)}.";
        if (change.After is null)
            return $"Строка {change.LineNumber} удалена. {change.Before.Product}, {FormatQuantity(change.Before.Quantity)}.";
        var package = change.Before.PackageRefKey != change.After.PackageRefKey ? " Упаковка изменилась." : string.Empty;
        return $"Строка {change.LineNumber}. Было {change.Before.Product}, {FormatQuantity(change.Before.Quantity)}. "
            + $"Стало {change.After.Product}, {FormatQuantity(change.After.Quantity)}.{package}";
    }

    private static string ProductName(WarehouseQueueOrderLine line) =>
        line.SkuName ?? line.SkuRefKey?.ToString() ?? "Неизвестный товар";

    private static string FormatQuantity(decimal? quantity) => quantity?.ToString("0.###") ?? "—";

    private static string TotalWeight(WarehouseQueueOrderDetails order) => order.Lines.Any(line => line.WeightKg.HasValue)
        ? WeightDisplay.FormatTotal(order.KnownWeightKg, order.IsWeightComplete) : "неизвестен";

    public async ValueTask DisposeAsync()
    {
        await _lifetime.CancelAsync();
        if (_refreshTask is not null)
            await _refreshTask;
        _lifetime.Dispose();
    }

    private sealed record DraftLine(string Product, string? QuantityText, Guid? ReasonId, string? ReasonName);
}
