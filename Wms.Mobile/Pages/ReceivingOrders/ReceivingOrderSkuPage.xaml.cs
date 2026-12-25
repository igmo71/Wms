using Microsoft.Extensions.DependencyInjection;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Scanning;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class ReceivingOrderSkuPage : ContentPage
{
    private ReceivingOrderReceivingProcess _process;
    private readonly MobileReceivingOrderClient _orders;
    private readonly IOperationalBarcodeScanner _scanner;
    private readonly IServiceProvider _services;
    private MobileReceivingWorkOrderResponse? _order;
    private IReadOnlyList<ReceivingWorkItemRow> _allItemRows = [];
    private Guid? _pendingSkuId;
    private Guid? _barcodeSkuId;
    private string? _barcodeValue;
    private bool _barcodePanelOpen;
    private bool _showMatchedSkus;
    private bool _visible;
    private bool _busy;
    private bool _useSuppliedOrderOnNextAppearance;
    private long _scanGeneration;

    public ReceivingOrderSkuPage(ReceivingOrderReceivingProcess process,
        MobileReceivingOrderClient orders, IOperationalBarcodeScanner scanner,
        IServiceProvider services)
    {
        InitializeComponent();
        _process = process;
        _orders = orders;
        _scanner = scanner;
        _services = services;
        BindingContext = this;
        CameraScannerView.Configure(scanner);
        BarcodeCameraScannerView.Configure(scanner);
    }

    public IReadOnlyList<ReceivingWorkItemRow> ItemRows { get; private set; } = [];

    public void Show(MobileReceivingWorkOrderResponse order,
        ReceivingOrderReceivingProcess? process = null)
    {
        if (process is not null) _process = process;
        Apply(order);
        _useSuppliedOrderOnNextAppearance = true;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _visible = true;
        _scanner.ScanReceived += OnScanReceived;
        if (_useSuppliedOrderOnNextAppearance)
            _useSuppliedOrderOnNextAppearance = false;
        else
            await RefreshAsync();
        await UpdateCameraAsync();
    }

    protected override void OnDisappearing()
    {
        _visible = false;
        Interlocked.Increment(ref _scanGeneration);
        _scanner.ScanReceived -= OnScanReceived;
        CameraScannerView.Stop();
        BarcodeCameraScannerView.Stop();
        base.OnDisappearing();
    }

    private async void OnRefreshing(object? sender, EventArgs e)
    {
        await RefreshAsync();
        OrderRefreshView.IsRefreshing = false;
    }

    private async Task RefreshAsync()
    {
        if (_busy || _order is null) return;
        SetBusy(true);
        try { Apply(await _orders.GetAsync(_order.Id)); }
        catch (MobileApiException ex) { ErrorLabel.Text = ex.Message; }
        catch (HttpRequestException) { ErrorLabel.Text = "Не удалось обновить ордер."; }
        finally { SetBusy(false); }
    }

    private async void OnInfoClicked(object? sender, EventArgs e)
    {
        if (_order is null || _busy || _process.HasPendingAction
            || sender is not Button { CommandParameter: Guid skuId }) return;
        var row = ItemRows.FirstOrDefault(x => x.SkuId == skuId);
        var page = _services.GetRequiredService<SkuLocationsPage>();
        page.Show(_order.WarehouseId, skuId, row?.Name, row?.SkuCode,
            _order.Items.FirstOrDefault(x => x.SkuId == skuId)?.UnitOfMeasure);
        await Navigation.PushAsync(page);
    }

    private void Apply(MobileReceivingWorkOrderResponse order)
    {
        _order = order;
        DocumentPageTitle.Set(this, HeaderTitleLabel, "Приёмка", order.Number);
        StatusLabel.FormattedText = DocumentStatusSymbols.ForOrder(order.Status).Format();
        LocationLabel.Text = order.ReceivingLocationAddress;
        JoinButton.Text = order.Status == MobileReceivingOrderStatus.ReadyForReceiving
            ? "Начать" : "Присоединиться";
        JoinButton.IsVisible = !order.IsParticipant
            && order.Status is (MobileReceivingOrderStatus.ReadyForReceiving
                or MobileReceivingOrderStatus.InReceiving);
        CompleteButton.IsVisible = order.MayCompleteOrder;
        var currentItems = order.Items.Where(item => item.IsCurrent).ToArray();
        var recordedItems = currentItems.Count(item => item.FactQuantity.HasValue);
        OrderProgress.IsVisible = currentItems.Length > 0;
        OrderProgressLabel.Text = $"Принято: {recordedItems} из {currentItems.Length} строк";
        OrderProgressBar.Progress = currentItems.Length > 0 ? (double)recordedItems / currentItems.Length : 0;

        _allItemRows = currentItems
            .OrderBy(DisplayName, StringComparer.Create(
                System.Globalization.CultureInfo.GetCultureInfo("ru-RU"), ignoreCase: true))
            .ThenBy(item => item.SkuCode ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.SkuId)
            .Select(item =>
            {
                var matched = item.PlanQuantity is decimal plan
                    && item.FactQuantity is decimal fact && plan == fact;
                var different = item.PlanQuantity is decimal expected
                    && item.FactQuantity is decimal actual && expected != actual;
                var activeLpn = order.Lpns.Any(x =>
                    (x.Status is MobileLicensePlateNumberStatus.Open or MobileLicensePlateNumberStatus.Closed)
                    && x.Items.Any(y => y.SkuId == item.SkuId));
                var unit = string.IsNullOrWhiteSpace(item.UnitOfMeasure) ? "—" : item.UnitOfMeasure;
                return new ReceivingWorkItemRow(item.SkuId, DisplayName(item), item.SkuCode,
                    $"{Format(item.PlanQuantity)} {unit}",
                    DocumentStatusSymbols.FactText(item.PlanQuantity, item.FactQuantity),
                    DocumentStatusSymbols.FactDescription(item.PlanQuantity, item.FactQuantity),
                    DocumentStatusSymbols.FactColor(item.PlanQuantity, item.FactQuantity),
                    order.IsParticipant && !activeLpn && item.FactQuantity is null,
                    item.FactQuantity is null, matched, different,
                    order.IsParticipant && order.Status == MobileReceivingOrderStatus.InReceiving,
                    item.HasBarcode ? 1d : 0.35d,
                    item.HasBarcode
                        ? "Добавить штрихкод SKU. Штрихкоды уже есть."
                        : "Добавить штрихкод SKU. Штрихкодов пока нет.");
            }).ToArray();
        UpdateItemRows();
        UpdateRecovery();
    }

    private void OnMatchedSkuToggleClicked(object? sender, EventArgs e)
    {
        _showMatchedSkus = !_showMatchedSkus;
        VisibilityEyeSlash.IsVisible = _showMatchedSkus;
        SemanticProperties.SetDescription(MatchedSkuToggleButton, _showMatchedSkus
            ? "Скрыть принятые SKU" : "Показать принятые SKU");
        UpdateItemRows();
    }

    private void UpdateItemRows()
    {
        ItemRows = _showMatchedSkus ? _allItemRows : _allItemRows.Where(row => !row.IsMatched).ToArray();
        OnPropertyChanged(nameof(ItemRows));
    }

    private void OnScanReceived(object? sender, BarcodeScanEvent scan)
    {
        var generation = Volatile.Read(ref _scanGeneration);
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (_visible && generation == Volatile.Read(ref _scanGeneration))
                await HandleScanAsync(scan.Value);
        });
    }

    private async Task HandleScanAsync(string code)
    {
        if (!_visible || _busy || _process.HasPendingAction || _order is null) return;
        var scannedCode = code.Trim();
        if (_barcodePanelOpen)
        {
            if (scannedCode.Length == 0)
            {
                ErrorLabel.Text = "Штрихкод пуст. Отсканируйте товар ещё раз.";
                return;
            }
            _barcodeValue = scannedCode;
            BarcodeValueLabel.Text = scannedCode;
            BarcodeRescanButton.IsVisible = true;
            ErrorLabel.Text = string.Empty;
            UpdateRecovery();
            await UpdateCameraAsync();
            return;
        }
        if (!scannedCode.StartsWith("LPN", StringComparison.OrdinalIgnoreCase))
        {
            await OpenScannedSkuAsync(scannedCode);
            return;
        }
        var closedLpn = _order.Lpns.FirstOrDefault(x =>
            x.Status == MobileLicensePlateNumberStatus.Closed
            && string.Equals(x.Code, scannedCode, StringComparison.OrdinalIgnoreCase));
        if (closedLpn is not null)
        {
            await OpenLpnPageAsync(closedLpn.Id);
            return;
        }
        if (!_order.IsParticipant)
        {
            ErrorLabel.Text = "Сначала присоединитесь к приёмке.";
            return;
        }
        await ExecuteAsync(async () => Apply(await _process.OpenLpnAsync(_order, scannedCode)));
        if (!_process.HasPendingAction && _process.LastResourceId is Guid id)
            await OpenLpnPageAsync(id, justOpened: true);
    }

    private async Task OpenScannedSkuAsync(string barcode)
    {
        if (_order is null) return;
        SetBusy(true);
        ErrorLabel.Text = string.Empty;
        Guid? skuToOpen = null;
        try
        {
            var sku = await _orders.ResolveSkuAsync(_order.Id, barcode);
            if (!_visible) return;
            if (!sku.IsInOrder)
            {
                if (_order is not { IsParticipant: true,
                        Status: MobileReceivingOrderStatus.InReceiving })
                {
                    ErrorLabel.Text = "Чтобы добавить SKU, присоединитесь к действующей приёмке.";
                    return;
                }
                var skuName = !string.IsNullOrWhiteSpace(sku.Name) ? sku.Name
                    : !string.IsNullOrWhiteSpace(sku.Code) ? sku.Code : sku.SkuId.ToString();
                if (!await DisplayAlertAsync("Нет в ордере", skuName,
                        "Добавить с планом 0", "Назад")) return;
                if (!_visible || _process.HasPendingAction) return;
                _pendingSkuId = sku.SkuId;
                Apply(await _process.AddSkuAsync(_order.Id, sku.SkuId));
                _pendingSkuId = null;
            }
            skuToOpen = sku.SkuId;
        }
        catch (MobileApiException ex)
        {
            if (!_process.NeedsRefresh) _pendingSkuId = null;
            ErrorLabel.Text = ex.Message;
        }
        catch (HttpRequestException)
        {
            if (!_process.HasPendingAction) _pendingSkuId = null;
            ErrorLabel.Text = _process.HasPendingAction
                ? _process.RecoveryMessage
                : "Не удалось определить SKU. Повторите сканирование.";
        }
        catch (InvalidOperationException ex)
        {
            _pendingSkuId = null;
            ErrorLabel.Text = ex.Message;
        }
        finally { SetBusy(false); await UpdateCameraAsync(); }
        if (skuToOpen is Guid skuId && _visible) await OpenSkuDetailsAsync(skuId);
    }

    private async void OnJoinClicked(object? sender, EventArgs e)
    {
        if (_order is null || _busy || _process.HasPendingAction) return;
        var page = _services.GetRequiredService<ReceivingOrderJoinPage>();
        page.Show(_order, _process);
        await Navigation.PushAsync(page);
    }

    private async void OnCompleteClicked(object? sender, EventArgs e)
    {
        if (_order is not { MayCompleteOrder: true } order || HasOpenLpn(order)
            || _busy || _process.HasPendingAction) return;
        if (!await DisplayAlertAsync(ReceivingOrderReceivingProcess.CompleteOrderLabel,
            $"Завершить приёмку ордера {order.Number}? Текущий план и факт будут сохранены.",
            "Завершить", "Отмена")) return;
        if (_busy || _process.HasPendingAction
            || _order is not { MayCompleteOrder: true } current || HasOpenLpn(current)) return;
        await ExecuteAsync(async () => Apply(await _process.CompleteOrderAsync(current.Id)));
        if (_order?.Status == MobileReceivingOrderStatus.Received)
            await Navigation.PopAsync();
    }

    private async void OnZeroClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: Guid skuId } || _order is null) return;
        if (!await DisplayAlertAsync("Проверено: 0", "Подтвердить отсутствие этого SKU?", "Да", "Нет")) return;
        await ExecuteAsync(async () => Apply(await _process.ConfirmZeroAsync(_order.Id, skuId)));
    }

    private async void OnBarcodeClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: Guid skuId }
            || _order is not { IsParticipant: true,
                Status: MobileReceivingOrderStatus.InReceiving }
            || _busy || _process.HasPendingAction || _barcodePanelOpen)
            return;
        var row = ItemRows.FirstOrDefault(x => x.SkuId == skuId);
        if (row is null || !row.CanAddBarcode) return;
        Interlocked.Increment(ref _scanGeneration);
        _barcodeSkuId = skuId;
        _barcodeValue = null;
        _barcodePanelOpen = true;
        BarcodeSkuLabel.Text = row.Name;
        BarcodeSkuCodeLabel.Code = row.SkuCode;
        BarcodeValueLabel.Text = "Штрихкод ещё не считан";
        BarcodeRescanButton.IsVisible = false;
        BarcodePanel.IsVisible = true;
        ItemList.IsVisible = false;
        ErrorLabel.Text = string.Empty;
        UpdateRecovery();
        await UpdateCameraAsync();
    }

    private async void OnBarcodeCancelClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction) return;
        await CloseBarcodePanelAsync();
    }

    private async void OnBarcodeRescanClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction) return;
        _barcodeValue = null;
        BarcodeValueLabel.Text = "Штрихкод ещё не считан";
        BarcodeRescanButton.IsVisible = false;
        ErrorLabel.Text = string.Empty;
        UpdateRecovery();
        await UpdateCameraAsync();
    }

    private async void OnBarcodeSaveClicked(object? sender, EventArgs e)
    {
        if (_order is null || _barcodeSkuId is not Guid skuId
            || string.IsNullOrWhiteSpace(_barcodeValue)
            || _busy || _process.HasPendingAction) return;
        var orderId = _order.Id;
        var barcode = _barcodeValue;
        await ExecuteAsync(async () =>
        {
            Apply(await _process.AddSkuBarcodeAsync(orderId, skuId, barcode));
            await CloseBarcodePanelAsync();
        });
    }

    private async Task CloseBarcodePanelAsync()
    {
        if (!_barcodePanelOpen) return;
        Interlocked.Increment(ref _scanGeneration);
        _barcodePanelOpen = false;
        _barcodeSkuId = null;
        _barcodeValue = null;
        BarcodeCameraScannerView.Stop();
        BarcodePanel.IsVisible = false;
        ItemList.IsVisible = true;
        ErrorLabel.Text = string.Empty;
        UpdateRecovery();
        await UpdateCameraAsync();
    }

    private async Task OpenLpnPageAsync(Guid id, bool justOpened = false)
    {
        if (_order is null || _busy || _process.HasPendingAction) return;
        var page = _services.GetRequiredService<ReceivingOrderLicensePlateNumberPage>();
        page.Show(_order.Id, id, _process, suppliedOrder: justOpened ? _order : null);
        await Navigation.PushAsync(page);
    }

    private async void OnSkuTapped(object? sender, TappedEventArgs e)
    {
        if (_order is null || _busy || _process.HasPendingAction
            || e.Parameter is not Guid skuId) return;
        await OpenSkuDetailsAsync(skuId);
    }

    private async Task OpenSkuDetailsAsync(Guid skuId)
    {
        if (_order is null || _busy || _process.HasPendingAction) return;
        var page = _services.GetRequiredService<ReceivingOrderSkuDistributionPage>();
        page.Show(_order.Id, skuId, _process);
        await Navigation.PushAsync(page);
    }

    private async void OnLpnsClicked(object? sender, EventArgs e)
    {
        if (_order is null || _busy || _process.HasPendingAction) return;
        var page = _services.GetRequiredService<ReceivingOrderLpnListPage>();
        page.Show(_order, _process);
        await Navigation.PushAsync(page);
        Navigation.RemovePage(this);
    }

    private async void OnSourcesClicked(object? sender, EventArgs e)
    {
        if (_order is null || _busy || _process.HasPendingAction) return;
        var page = _services.GetRequiredService<ReceivingOrderSourcesPage>();
        page.Show(_order, _process);
        await Navigation.PushAsync(page);
        Navigation.RemovePage(this);
    }

    private async Task ExecuteAsync(Func<Task> action)
    {
        if (_busy || _process.HasPendingAction) return;
        SetBusy(true);
        ErrorLabel.Text = string.Empty;
        try { await action(); }
        catch (MobileApiException ex) { ErrorLabel.Text = ex.Message; }
        catch (HttpRequestException) { ErrorLabel.Text = _process.RecoveryMessage; }
        catch (InvalidOperationException ex) { ErrorLabel.Text = ex.Message; }
        finally { SetBusy(false); await UpdateCameraAsync(); }
    }

    private async void OnRetryClicked(object? sender, EventArgs e)
    {
        if (_busy || !_process.HasPendingAction) return;
        SetBusy(true);
        Guid? openedId = null;
        var completing = _process.PendingLabel == ReceivingOrderReceivingProcess.CompleteOrderLabel;
        var addingSku = _process.PendingLabel == "Добавить SKU";
        var addingBarcode = _process.PendingLabel == "Добавить штрихкод";
        var succeeded = false;
        try
        {
            var opening = _process.PendingLabel == "Открыть LPN";
            Apply(await _process.RetryAsync());
            if (opening) openedId = _process.LastResourceId;
            ErrorLabel.Text = string.Empty;
            succeeded = true;
        }
        catch (MobileApiException ex)
        {
            if (!_process.NeedsRefresh) _pendingSkuId = null;
            ErrorLabel.Text = ex.Message;
        }
        catch (HttpRequestException) { ErrorLabel.Text = _process.RecoveryMessage; }
        finally { SetBusy(false); await UpdateCameraAsync(); }
        if (succeeded && completing && _order?.Status == MobileReceivingOrderStatus.Received)
            await Navigation.PopAsync();
        else if (succeeded && openedId is Guid id) await OpenLpnPageAsync(id, justOpened: true);
        else if (succeeded && addingSku && _pendingSkuId is Guid skuId)
        {
            _pendingSkuId = null;
            await OpenSkuDetailsAsync(skuId);
        }
        else if (succeeded && addingBarcode) await CloseBarcodePanelAsync();
    }

    private void UpdateRecovery()
    {
        RetryButton.IsVisible = _process.HasPendingAction;
        RetryButton.Text = _process.RecoveryButtonText;
        JoinButton.IsVisible = !_barcodePanelOpen && _order is { IsParticipant: false,
            Status: MobileReceivingOrderStatus.ReadyForReceiving
                or MobileReceivingOrderStatus.InReceiving };
        JoinButton.IsEnabled = !_busy && !_process.HasPendingAction;
        CompleteButton.IsVisible = !_barcodePanelOpen && _order?.MayCompleteOrder == true;
        CompleteButton.IsEnabled = !_busy && !_process.HasPendingAction
            && _order is { MayCompleteOrder: true } order && !HasOpenLpn(order);
        MatchedSkuToggle.IsVisible = !_barcodePanelOpen && _allItemRows.Any(row => row.IsMatched);
        SectionButtons.IsVisible = !_barcodePanelOpen;
        LpnsButton.IsEnabled = !_busy && !_process.HasPendingAction;
        SourcesButton.IsEnabled = !_busy && !_process.HasPendingAction;
        BarcodeSaveButton.IsEnabled = _barcodePanelOpen && !_busy
            && !_process.HasPendingAction && !string.IsNullOrEmpty(_barcodeValue);
        BarcodeCancelButton.IsEnabled = _barcodePanelOpen && !_busy
            && !_process.HasPendingAction;
        BarcodeRescanButton.IsEnabled = BarcodeCancelButton.IsEnabled;
        NavigationPage.SetHasBackButton(this, !_busy && !_process.HasPendingAction);
    }

    protected override bool OnBackButtonPressed()
    {
        if (_barcodePanelOpen && !_busy && !_process.HasPendingAction)
        {
            _ = CloseBarcodePanelAsync();
            return true;
        }
        if (!_busy && !_process.HasPendingAction) return base.OnBackButtonPressed();
        ErrorLabel.Text = _busy ? "Дождитесь завершения операции." : _process.RecoveryMessage;
        return true;
    }

    private void SetBusy(bool busy)
    {
        Interlocked.Increment(ref _scanGeneration);
        _busy = busy;
        ProgressIndicator.IsRunning = busy;
        ProgressIndicator.IsVisible = busy;
        UpdateRecovery();
    }

    private async Task UpdateCameraAsync()
    {
        var cameraReady = _visible && !_busy && !_process.HasPendingAction
            && _scanner.ActiveSource == BarcodeScanSource.Camera;
        if (_barcodePanelOpen)
        {
            CameraScannerView.Stop();
            if (cameraReady && _barcodeValue is null)
                await BarcodeCameraScannerView.StartAsync();
            else BarcodeCameraScannerView.Stop();
        }
        else
        {
            BarcodeCameraScannerView.Stop();
            if (cameraReady) await CameraScannerView.StartAsync();
            else CameraScannerView.Stop();
        }
    }

    private static string DisplayName(MobileReceivingWorkItemResponse item) =>
        !string.IsNullOrWhiteSpace(item.SkuName) ? item.SkuName
        : !string.IsNullOrWhiteSpace(item.SkuCode) ? item.SkuCode
        : item.SkuId.ToString();

    private static string Format(decimal? value) => value?.ToString("0.###") ?? "?";

    private static bool HasOpenLpn(MobileReceivingWorkOrderResponse order) =>
        order.Lpns.Any(x => x.Status == MobileLicensePlateNumberStatus.Open);
}

public sealed record ReceivingWorkItemRow(Guid SkuId, string Name, string? SkuCode,
    string PlanText, string FactText, string FactDescription, Color FactColor, bool CanConfirmZero,
    bool IsUnchecked, bool IsMatched, bool IsDifferent, bool CanAddBarcode,
    double BarcodeOpacity, string BarcodeDescription);
