using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Scanning;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class LicensePlateNumberPutawayQuantityPage : ContentPage
{
    private readonly MobileLicensePlateNumberPutawayClient _client;
    private readonly MobileReferenceDataClient _reference;
    private readonly IOperationalBarcodeScanner _scanner;
    private readonly IServiceProvider _services;
    private MobileReceivingWorkLpnResponse? _details;
    private MobileReceivingWorkLpnItemResponse? _item;
    private IReadOnlyList<MobileReceivingPutawayRecommendationResponse> _recommendations = [];
    private bool _isVisible;
    private bool _busy;
    private bool _scannerSubscribed;
    private long _scanGeneration;
    private decimal _quantity;
    private bool _quantityConfirmed;
    private PendingPutaway? _pending;
    private bool _refreshRequired;

    public LicensePlateNumberPutawayQuantityPage(
        MobileLicensePlateNumberPutawayClient client,
        MobileReferenceDataClient reference,
        IOperationalBarcodeScanner scanner, IServiceProvider services)
    {
        InitializeComponent();
        _client = client;
        _reference = reference;
        _scanner = scanner;
        _services = services;
        ErrorLabel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(Label.Text))
                ErrorLabel.IsVisible = !string.IsNullOrWhiteSpace(ErrorLabel.Text);
        };
        CameraScannerView.Configure(scanner);
    }

    public IReadOnlyList<MobileReceivingPutawayRecommendationResponse> CurrentSkuStockRecommendations =>
        Recommendations(MobileReceivingPutawayRecommendationKind.CurrentSkuStock);
    public IReadOnlyList<MobileReceivingPutawayRecommendationResponse> EmptyWithSkuHistoryRecommendations =>
        Recommendations(MobileReceivingPutawayRecommendationKind.EmptyWithSkuBalanceHistory);
    public IReadOnlyList<ReceivingPutawayHistoryRow> History { get; private set; } = [];

    public void Show(MobileReceivingPutawayResponse response)
    {
        ApplyDetails(response);
        ResetQuantity();
        UpdateControls();
    }

    private void ApplyDetails(MobileReceivingPutawayResponse response)
    {
        _details = response.Lpn;
        DocumentPageTitle.Set(this, HeaderTitleLabel, "Размещение", _details.Code);
        _item = _details.Items.SingleOrDefault();
        _recommendations = response.Recommendations;
        History = _details.Putaways.Select(x => new ReceivingPutawayHistoryRow(
            $"{x.Quantity:0.###} → {x.DestinationAddress ?? "Адрес не указан"} · {x.CreatedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm}")).ToArray();
        OnPropertyChanged(nameof(CurrentSkuStockRecommendations));
        OnPropertyChanged(nameof(EmptyWithSkuHistoryRecommendations));
        OnPropertyChanged(nameof(History));
        SelectedSkuLabel.Text = _item is null ? "SKU не выбран" : _item.SkuName ?? _item.SkuId.ToString();
        SelectedSkuCodeLabel.Code = _item?.SkuCode;
        InfoButton.IsVisible = _item is not null;
        StatusLabel.Text = _details.Status switch
        {
            MobileLicensePlateNumberStatus.Closed when HasRemaining => string.Empty,
            MobileLicensePlateNumberStatus.Closed when _item is { Quantity: > 0 } => "LPN полностью размещён.",
            MobileLicensePlateNumberStatus.Closed => "Нет остатка к размещению.",
            MobileLicensePlateNumberStatus.Cancelled => "LPN отменён.",
            MobileLicensePlateNumberStatus.Deleted => "LPN удалён.",
            _ => "Размещение доступно только после закрытия LPN."
        };
        StatusLabel.IsVisible = !string.IsNullOrEmpty(StatusLabel.Text);
        CurrentStockHeadingLabel.Text = $"Ячейки с текущим остатком SKU ({_item?.UnitOfMeasure ?? "—"})";
        UpdateRemainder();
    }

    private void ResetQuantity()
    {
        _quantity = 0;
        QuantityEntry.Text = string.Empty;
        InvalidateQuantity();
    }

    private async void OnInfoClicked(object? sender, EventArgs e)
    {
        if (_busy || _pending is not null || _refreshRequired || _details is null || _item is null) return;
        var page = _services.GetRequiredService<SkuLocationsPage>();
        page.Show(_details.WarehouseId, _item.SkuId, SelectedSkuLabel.Text, _item.SkuCode,
            _item.UnitOfMeasure);
        await Navigation.PushAsync(page);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _isVisible = true;
        if (!_scannerSubscribed)
        {
            _scanner.ScanReceived += OnScanReceived;
            _scannerSubscribed = true;
        }
        await UpdateCameraAsync();
    }

    protected override void OnDisappearing()
    {
        _isVisible = false;
        Interlocked.Increment(ref _scanGeneration);
        CameraScannerView.Stop();
        if (_scannerSubscribed)
        {
            _scanner.ScanReceived -= OnScanReceived;
            _scannerSubscribed = false;
        }
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed()
    {
        if (!_busy && _pending is null) return base.OnBackButtonPressed();
        ErrorLabel.Text = "Сначала завершите повтор текущего размещения.";
        return true;
    }

    private void OnScanReceived(object? sender, BarcodeScanEvent scanEvent)
    {
        long generation = Volatile.Read(ref _scanGeneration);
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (_isVisible && generation == Volatile.Read(ref _scanGeneration))
                await HandleScanAsync(scanEvent.Value);
        });
    }

    private async Task HandleScanAsync(string barcode)
    {
        if (!_isVisible || _busy || _pending is not null || _refreshRequired || !HasRemaining) return;
        if (CanScanDestination)
            await PutawayAsync(barcode);
        else
            ErrorLabel.Text = "Завершите ввод количества или нажмите кнопку с остатком, затем повторите скан ячейки.";
    }

    private bool HasRemaining => _details?.Status == MobileLicensePlateNumberStatus.Closed
        && _item is { RemainingQuantity: > 0 };

    private bool CanScanDestination => !_refreshRequired && HasRemaining
        && _quantityConfirmed && !QuantityEntry.IsFocused && _item is not null
        && _quantity > 0 && _quantity <= _item.RemainingQuantity;

    private async void OnQuantityFocused(object? sender, FocusEventArgs e)
    {
        InvalidateQuantity();
        await UpdateCameraAsync();
    }

    private async void OnQuantityTextChanged(object? sender, TextChangedEventArgs e)
    {
        InvalidateQuantity();
        await UpdateCameraAsync();
    }

    private void InvalidateQuantity()
    {
        _quantityConfirmed = false;
        Interlocked.Increment(ref _scanGeneration);
        UpdateQuantityStatus();
    }

    private async void OnQuantityCompleted(object? sender, EventArgs e)
    {
        QuantityEntry.Unfocus();
        await ConfirmQuantityAsync();
    }

    private async void OnQuantityUnfocused(object? sender, FocusEventArgs e) =>
        await ConfirmQuantityAsync();

    private async void OnQuantityStepped(object? sender, EventArgs e)
    {
        QuantityEntry.Unfocus();
        await ConfirmQuantityAsync();
    }

    private async void OnEntireRemainderClicked(object? sender, EventArgs e)
    {
        if (_busy || _pending is not null || _refreshRequired || !HasRemaining || _item is null) return;
        QuantityEntry.Text = _item.RemainingQuantity.ToString("0.###", CultureInfo.CurrentCulture);
        QuantityEntry.Unfocus();
        await ConfirmQuantityAsync();
    }

    private async Task ConfirmQuantityAsync()
    {
        if (!_isVisible || _busy || _pending is not null || _refreshRequired
            || !HasRemaining || _item is null || QuantityEntry.IsFocused)
            return;
        InvalidateQuantity();
        var text = (QuantityEntry.Text ?? string.Empty).Trim().Replace(',', '.');
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity)
            || !WarehouseQuantityInput.IsSupported(quantity)
            || quantity <= 0 || quantity > _item.RemainingQuantity)
        {
            ErrorLabel.Text = $"Введите количество больше нуля, не более {_item.RemainingQuantity:0.###} и не более трёх знаков после запятой.";
        }
        else
        {
            _quantity = quantity;
            _quantityConfirmed = true;
            ErrorLabel.Text = string.Empty;
        }
        UpdateQuantityStatus();
        await QuantityEntry.HideSoftInputAsync(CancellationToken.None);
        await UpdateCameraAsync();
    }

    private void UpdateQuantityStatus()
    {
        QuantityStatusLabel.IsVisible = _quantityConfirmed;
        QuantityStatusLabel.Text = _quantityConfirmed ? $"Подтверждено: {_quantity:0.###}" : string.Empty;
        ScanCellHintLabel.IsVisible = _quantityConfirmed;
    }

    private void UpdateRemainder()
    {
        if (_item is null) return;
        ReceivedPlacedLabel.Text = $"Принято {_item.Quantity:0.###} · размещено {_item.PlacedQuantity:0.###}";
        ExpirationLabel.Text = $"Срок годности: {_item.ExpirationDate?.ToString("dd.MM.yyyy") ?? "не указан"}";
        QuantityInputView.Maximum = _item.RemainingQuantity;
        RemainingLabel.Text = $"Осталось {_item.RemainingQuantity:0.###} {_item.UnitOfMeasure ?? "—"}";
        EntireRemainderButton.Text = _item.RemainingQuantity.ToString("0.###");
    }

    private async Task PutawayAsync(string barcode)
    {
        if (!_isVisible || _busy || _pending is not null || !CanScanDestination
            || _details is null || _item is null) return;
        SetBusy(true);
        try
        {
            var location = await _reference.ResolveStorageLocationAsync(
                barcode, _details.WarehouseId, MobileStorageLocationContext.PutawayDestination);
            _pending = new(_details.Id, _item.Id, _quantity, location.Id, Guid.NewGuid());
        }
        catch (MobileApiException exception) { ErrorLabel.Text = exception.Message; }
        catch (HttpRequestException) { ErrorLabel.Text = "Не удалось проверить ячейку размещения."; }
        finally { SetBusy(false); }
        if (_pending is null) return;
        await ExecutePendingPutawayAsync();
    }

    private async void OnRetryClicked(object? sender, EventArgs e) =>
        await ExecutePendingPutawayAsync();

    private async Task ExecutePendingPutawayAsync()
    {
        if (_busy || _pending is not { } pending) return;
        SetBusy(true);
        ErrorLabel.Text = string.Empty;
        try
        {
            await _client.PutawayAsync(
                pending.LpnId, pending.ItemId, pending.Quantity,
                pending.DestinationLocationId, pending.RequestId);
            _pending = null;
            _refreshRequired = true;
            ResetQuantity();
            UpdateControls();
            await ReloadAfterPutawayAsync();
        }
        catch (MobileApiException exception)
        {
            _pending = null;
            ErrorLabel.Text = exception.Message;
            if (exception.StatusCode == System.Net.HttpStatusCode.Conflict)
                await RefreshConflictStateAsync();
        }
        catch (HttpRequestException)
        {
            ErrorLabel.Text = "Ответ сервера не получен. Повторите то же размещение.";
        }
        finally { SetBusy(false); await UpdateCameraAsync(); }
    }

    private async void OnRefreshClicked(object? sender, EventArgs e)
    {
        if (_busy || !_refreshRequired) return;
        SetBusy(true);
        try { await ReloadAfterPutawayAsync(); }
        finally { SetBusy(false); await UpdateCameraAsync(); }
    }

    private async Task ReloadAfterPutawayAsync()
    {
        if (_details is null) return;
        try
        {
            var response = await _client.GetAsync(_details.Id);
            _refreshRequired = false;
            Show(response);
            ErrorLabel.Text = string.Empty;
            if (_details.Status == MobileLicensePlateNumberStatus.Closed && !HasRemaining)
                await Navigation.PopAsync();
            else
                await PageScroll.ScrollToAsync(0, 0, false);
        }
        catch (MobileApiException exception)
        {
            ErrorLabel.Text = $"Размещение выполнено. Не удалось обновить LPN. {exception.Message}";
        }
        catch (HttpRequestException)
        {
            ErrorLabel.Text = "Размещение выполнено. Не удалось обновить LPN.";
        }
    }

    private async Task RefreshConflictStateAsync()
    {
        if (_details is null || _item is null) return;
        try
        {
            ApplyDetails(await _client.GetAsync(_details.Id));
            if (!HasRemaining || _item is null)
                ResetQuantity();
            else if (_quantity > _item.RemainingQuantity)
                InvalidateQuantity();
            UpdateControls();
        }
        catch
        {
            // Keep the original business error when refreshing the state fails.
        }
    }

    private async void OnNextLpnClicked(object? sender, EventArgs e)
    {
        if (!_busy && _pending is null)
            await Navigation.PopAsync();
    }

    private async Task UpdateCameraAsync()
    {
        if (_isVisible && !_busy && _pending is null && CanScanDestination
            && _scanner.ActiveSource == BarcodeScanSource.Camera)
            await CameraScannerView.StartAsync();
        else
            CameraScannerView.Stop();
    }

    private void SetBusy(bool busy)
    {
        Interlocked.Increment(ref _scanGeneration);
        _busy = busy;
        ProgressIndicator.IsRunning = busy;
        ProgressIndicator.IsVisible = busy;
        UpdateControls();
    }

    private void UpdateControls()
    {
        SkuSummary.IsVisible = _item is not null && !_refreshRequired;
        HistoryPanel.IsVisible = History.Count > 0 && !_refreshRequired;
        PutawayControls.IsVisible = HasRemaining && !_refreshRequired;
        RetryButton.IsVisible = _pending is not null;
        RetryButton.IsEnabled = !_busy;
        RefreshButton.IsVisible = _refreshRequired;
        RefreshButton.IsEnabled = !_busy;
        NextLpnButton.IsVisible = !HasRemaining && !_refreshRequired;
        NextLpnButton.IsEnabled = !_busy;
        InfoButton.IsEnabled = !_busy && _pending is null && !_refreshRequired;
        QuantityEntry.IsEnabled = !_busy && _pending is null && !_refreshRequired && HasRemaining;
        EntireRemainderButton.IsEnabled = QuantityEntry.IsEnabled;
        NavigationPage.SetHasBackButton(this, !_busy && _pending is null);
    }

    private IReadOnlyList<MobileReceivingPutawayRecommendationResponse> Recommendations(
        MobileReceivingPutawayRecommendationKind category) =>
        _recommendations.Where(x => x.Kind == category).ToList();

    private void OnNonScanControlLoaded(object? sender, EventArgs e)
    {
        if (sender is VisualElement element)
            AndroidFocus.Suppress(element);
    }

    private sealed record PendingPutaway(
        Guid LpnId, Guid ItemId, decimal Quantity, Guid DestinationLocationId, Guid RequestId);
}

public sealed record ReceivingPutawayHistoryRow(string Description);
