using System.Globalization;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Scanning;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public enum TransitInventoryTransferMovementMode
{
    Pick,
    Put
}

public partial class TransitInventoryTransferMovementPage : ContentPage
{
    private readonly MobileInventoryTransferClient _transferClient;
    private readonly MobileReferenceDataClient _referenceDataClient;
    private readonly IOperationalBarcodeScanner _scanner;
    private readonly MobileInventoryTransferSummaryResponse _transfer;
    private readonly TransitInventoryTransferMovementMode _mode;
    private readonly Action<MobileTransferMovementResult> _completed;
    private MobileStorageLocationResponse? _storageLocation;
    private MobileDirectTransferSkuResponse? _sku;
    private decimal? _quantity;
    private Guid? _pendingRequestId;
    private CancellationTokenSource? _searchCancellation;
    private bool _scannerSubscribed;
    private bool _busy;

    public TransitInventoryTransferMovementPage(
        MobileInventoryTransferClient transferClient,
        MobileReferenceDataClient referenceDataClient,
        IOperationalBarcodeScanner scanner,
        MobileInventoryTransferSummaryResponse transfer,
        TransitInventoryTransferMovementMode mode,
        IReadOnlyList<MobileInventoryTransferSkuBalanceResponse> transitBalances,
        MobileInventoryTransferSkuBalanceResponse? selectedSku,
        Action<MobileTransferMovementResult> completed)
    {
        InitializeComponent();
        _transferClient = transferClient;
        _referenceDataClient = referenceDataClient;
        _scanner = scanner;
        _transfer = transfer;
        _mode = mode;
        _completed = completed;
        CameraScannerView.Configure(scanner);

        DocumentPageTitle.Set(HeaderTitleLabel, "Перемещение", transfer.Number);
        Title = $"Перемещение · {transfer.Number}";
        WarehouseLabel.Text = transfer.WarehouseName;
        TransferStatusLabel.Text = InventoryTransferDisplay.Status(transfer.Status);

        if (mode == TransitInventoryTransferMovementMode.Pick)
        {
            StepLabel.Text = "Исходная ячейка";
            InstructionLabel.Text = "Отсканируйте ячейку, из которой загружаете товар в транзит.";
        }
        else
        {
            ShowSkuStep();
            ShowTransitSkuChoices(transitBalances);
            if (selectedSku is not null)
            {
                ApplySku(ToSku(selectedSku));
            }
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_scannerSubscribed)
        {
            return;
        }

        _scanner.ScanReceived += OnScanReceived;
        _scannerSubscribed = true;
        _ = UpdateCameraAsync();
    }

    protected override void OnDisappearing()
    {
        _searchCancellation?.Cancel();
        SkuSearchEntry.Unfocus();
        CameraScannerView.Stop();
        if (_scannerSubscribed)
        {
            _scanner.ScanReceived -= OnScanReceived;
            _scannerSubscribed = false;
        }

        base.OnDisappearing();
    }

    private void OnScanReceived(object? sender, BarcodeScanEvent scanEvent) =>
        MainThread.BeginInvokeOnMainThread(async () => await ResolveScanAsync(scanEvent.Value));

    private bool IsScanExpected()
    {
        if (_busy
            || ConfirmButton.IsVisible
            || SkuSearchPanel.IsVisible
            || (_sku is not null && _quantity is null))
        {
            return false;
        }

        return _mode == TransitInventoryTransferMovementMode.Pick
            ? _storageLocation is null || _sku is null
            : _sku is null || (_quantity is not null && _storageLocation is null);
    }

    private async Task UpdateCameraAsync()
    {
        if (_scanner.ActiveSource is null)
        {
            CameraScannerView.Stop();
            ErrorLabel.Text = "На устройстве не найден доступный сканер.";
            return;
        }

        if (_scanner.ActiveSource == BarcodeScanSource.Camera && IsScanExpected())
        {
            await CameraScannerView.StartAsync();
        }
        else
        {
            CameraScannerView.Stop();
        }
    }

    private async Task ResolveScanAsync(string barcode)
    {
        if (_busy || ConfirmButton.IsVisible)
        {
            return;
        }

        if (_sku is not null && _quantity is null)
        {
            ErrorLabel.Text = "Сначала укажите количество.";
            return;
        }

        SetBusy(true);
        ErrorLabel.Text = string.Empty;

        try
        {
            if (_mode == TransitInventoryTransferMovementMode.Pick
                && _storageLocation is null)
            {
                _storageLocation = await ResolveStorageLocationAsync(barcode);
                ShowMovementSelection();
                ShowSkuStep();
            }
            else if (_sku is null)
            {
                var groups = _mode == TransitInventoryTransferMovementMode.Pick
                    ? await _transferClient.ResolveDirectSkuAsync(
                        _transfer.Id,
                        _storageLocation!.Id,
                        barcode)
                    : await _transferClient.ResolveTransitSkuAsync(_transfer.Id, barcode);
                if (groups.Count == 0)
                    ErrorLabel.Text = "В источнике нет доступного остатка этого товара.";
                else if (await InventoryTransferDisplay.SelectGroupAsync(this, groups) is { } sku)
                    ApplySku(sku);
            }
            else if (_mode == TransitInventoryTransferMovementMode.Put
                && _storageLocation is null)
            {
                _storageLocation = await ResolveStorageLocationAsync(barcode);
                ShowMovementSelection();
                ShowReview();
            }
        }
        catch (MobileApiException exception)
        {
            ErrorLabel.Text = exception.Message;
        }
        catch (HttpRequestException)
        {
            ErrorLabel.Text = "Сервер WMS недоступен.";
        }
        finally
        {
            SetBusy(false);
            await UpdateCameraAsync();
        }
    }

    private Task<MobileStorageLocationResponse> ResolveStorageLocationAsync(string barcode) =>
        _referenceDataClient.ResolveStorageLocationAsync(
            barcode,
            _transfer.WarehouseId,
            MobileStorageLocationContext.TransferCell);

    private void ShowSkuStep()
    {
        StepLabel.Text = "Товар";
        InstructionLabel.Text = _mode == TransitInventoryTransferMovementMode.Put
            ? "Отсканируйте товар или выберите его из содержимого транзита."
            : "Отсканируйте штрихкод товара.";
        SkuSearchPrompt.IsVisible = true;
        TransitSkuChoices.IsVisible = _mode == TransitInventoryTransferMovementMode.Put
            && TransitSkuChoices.Children.Count > 0;
    }

    private void ShowTransitSkuChoices(
        IReadOnlyList<MobileInventoryTransferSkuBalanceResponse> balances)
    {
        TransitSkuChoices.Children.Clear();
        foreach (var balance in balances)
        {
            var layout = new VerticalStackLayout { Spacing = 3 };
            var name = new Label
            {
                Text = InventoryTransferDisplay.Sku(balance.SkuName, balance.SkuCode, balance.ExpirationDate),
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.WordWrap
            };
            var quantityRow = new Grid { ColumnSpacing = 8 };
            quantityRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            quantityRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            quantityRow.Children.Add(new Label
            {
                Text = $"{balance.Quantity:0.###}",
                FontAttributes = FontAttributes.Bold
            });
            var unit = new Label
            {
                Text = InventoryTransferDisplay.Unit(balance.UnitOfMeasure),
                FontSize = 13,
                HorizontalTextAlignment = TextAlignment.End,
                VerticalTextAlignment = TextAlignment.Center
            };
            Grid.SetColumn(unit, 1);
            quantityRow.Children.Add(unit);
            layout.Children.Add(name);
            layout.Children.Add(quantityRow);

            var card = new Border { Padding = 9, Content = layout };
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => ApplySku(ToSku(balance));
            card.GestureRecognizers.Add(tap);
            TransitSkuChoices.Children.Add(card);
        }

        TransitSkuChoices.IsVisible = balances.Count > 0;
    }

    private static MobileDirectTransferSkuResponse ToSku(
        MobileInventoryTransferSkuBalanceResponse balance) => new(
        balance.StockKeepingUnitId,
        balance.SkuCode,
        balance.SkuName,
        balance.UnitOfMeasure,
        balance.ExpirationDate,
        balance.Quantity);

    private void ApplySku(MobileDirectTransferSkuResponse sku)
    {
        if (_sku is not null)
        {
            return;
        }

        if (sku.AvailableQuantity <= 0)
        {
            ErrorLabel.Text = "В исходной ячейке этого товара нет. Отсканируйте или выберите другой товар.";
            return;
        }

        _sku = sku;
        CameraScannerView.Stop();
        CloseSkuSearch(showPrompt: false);
        AvailableQuantityLabel.Text =
            $"Доступно: {sku.AvailableQuantity:0.###} {InventoryTransferDisplay.Unit(sku.UnitOfMeasure)}";
        ShowMovementSelection();
        StepLabel.Text = "Количество";
        InstructionLabel.Text = "Введите количество перемещения.";
    }

    private async void OnAcceptQuantityClicked(object? sender, EventArgs e)
    {
        if (_busy || _sku is null || _quantity is not null)
        {
            return;
        }

        var value = QuantityEntry.Text?.Trim().Replace(',', '.');
        QuantityErrorLabel.Text = string.Empty;
        if (!decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var quantity)
            || !WarehouseQuantityInput.IsSupported(quantity)
            || quantity <= 0)
        {
            QuantityErrorLabel.Text = "Введите количество больше нуля.";
            return;
        }

        if (quantity > _sku.AvailableQuantity)
        {
            QuantityErrorLabel.Text = $"Недостаточно товара. Доступно: {_sku.AvailableQuantity:0.###}.";
            return;
        }

        _quantity = quantity;
        ErrorLabel.Text = string.Empty;
        QuantityEntry.Unfocus();
        ShowMovementSelection();

        if (_mode == TransitInventoryTransferMovementMode.Pick)
        {
            ShowReview();
        }
        else
        {
            StepLabel.Text = "Ячейка назначения";
            InstructionLabel.Text = "Отсканируйте штрихкод ячейки назначения.";
            await UpdateCameraAsync();
        }
    }

    private void ShowReview()
    {
        StepLabel.Text = "Проверьте перемещение";
        InstructionLabel.Text = "До подтверждения складские остатки не изменены.";
        ConfirmButton.Text = _mode == TransitInventoryTransferMovementMode.Pick
            ? "В транзит"
            : "Из транзита";
        ConfirmButton.IsEnabled = !_busy;
        ConfirmButton.Unfocus();
    }

    private async void OnConfirmClicked(object? sender, EventArgs e)
    {
        if (_busy || _storageLocation is null || _sku is null || _quantity is not decimal quantity)
        {
            return;
        }

        _pendingRequestId ??= Guid.NewGuid();
        SetBusy(true);
        ErrorLabel.Text = string.Empty;

        try
        {
            var result = _mode == TransitInventoryTransferMovementMode.Pick
                ? await _transferClient.PickToTransitAsync(
                    _transfer.Id,
                    _storageLocation.Id,
                    _sku.Id,
                    _sku.ExpirationDate,
                    quantity,
                    _pendingRequestId.Value)
                : await _transferClient.PutFromTransitAsync(
                    _transfer.Id,
                    _storageLocation.Id,
                    _sku.Id,
                    _sku.ExpirationDate,
                    quantity,
                    _pendingRequestId.Value);
            _pendingRequestId = null;
            _completed(result);
            await Navigation.PopAsync();
        }
        catch (MobileApiException exception)
        {
            _pendingRequestId = null;
            ErrorLabel.Text = exception.Message;
        }
        catch (HttpRequestException)
        {
            ErrorLabel.Text = "Ответ сервера не получен. Повторите подтверждение.";
            ConfirmButton.Text = "Повторить";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ShowMovementSelection()
    {
        MovementCard.IsVisible = _storageLocation is not null || _sku is not null;
        SkuLabel.IsVisible = _sku is not null;
        ChangeSkuButton.IsVisible = _sku is not null;
        QuantityPanel.IsVisible = _sku is not null && _quantity is null;
        AcceptQuantityButton.IsVisible = QuantityPanel.IsVisible;
        ConfirmButton.IsVisible = _storageLocation is not null && _sku is not null && _quantity is not null;
        SelectedQuantityRow.IsVisible = _quantity is not null;

        if (_sku is { } sku)
        {
            SkuLabel.Text = InventoryTransferDisplay.Sku(sku.Name, sku.Code, sku.ExpirationDate);
            SelectedUnitLabel.Text = InventoryTransferDisplay.Unit(sku.UnitOfMeasure);
        }

        RouteLabel.Text = _storageLocation is not { } location
            ? "Транзит"
            : _mode == TransitInventoryTransferMovementMode.Pick
                ? $"{location.Address} → Транзит"
                : $"Транзит → {location.Address}";
        SelectedQuantityLabel.Text = _quantity?.ToString("0.###");
    }

    private void OnOpenSkuSearchTapped(object? sender, TappedEventArgs e)
    {
        if (_sku is not null || _busy)
        {
            return;
        }

        SkuSearchPrompt.IsVisible = false;
        SkuSearchPanel.IsVisible = true;
        TransitSkuChoices.IsVisible = false;
        CameraScannerView.Stop();
        InstructionLabel.Text = "Введите наименование, код или штрихкод.";
        SkuSearchStatusLabel.Text = "Введите не менее двух символов.";
    }

    private async void OnCancelSkuSearchTapped(object? sender, TappedEventArgs e)
    {
        CloseSkuSearch(showPrompt: true);
        await UpdateCameraAsync();
    }

    private async void OnSkuSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        _searchCancellation?.Cancel();
        _searchCancellation = null;
        SkuSearchResults.Children.Clear();

        var query = e.NewTextValue?.Trim() ?? string.Empty;
        if (_sku is not null || query.Length < 2)
        {
            SetSearchBusy(false);
            InstructionLabel.Text = "Введите наименование, код или штрихкод.";
            SkuSearchStatusLabel.Text = "Введите не менее двух символов.";
            return;
        }

        if (_mode == TransitInventoryTransferMovementMode.Pick && _storageLocation is null)
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        InstructionLabel.Text = "Ищем товар...";
        SkuSearchStatusLabel.Text = string.Empty;

        try
        {
            await Task.Delay(300, cancellation.Token);
            SetSearchBusy(true);
            var results = _mode == TransitInventoryTransferMovementMode.Pick
                ? await _transferClient.SearchDirectSkusAsync(
                    _transfer.Id,
                    _storageLocation!.Id,
                    query,
                    cancellation.Token)
                : await _transferClient.SearchTransitSkusAsync(
                    _transfer.Id,
                    query,
                    cancellation.Token);
            if (!cancellation.IsCancellationRequested
                && ReferenceEquals(_searchCancellation, cancellation)
                && _sku is null)
            {
                ShowSearchResults(results);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (MobileApiException exception)
        {
            SkuSearchStatusLabel.Text = exception.Message;
        }
        catch (HttpRequestException)
        {
            SkuSearchStatusLabel.Text = "Сервер WMS недоступен.";
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine(exception);
            SkuSearchStatusLabel.Text = "Не удалось выполнить поиск товара.";
        }
        finally
        {
            if (ReferenceEquals(_searchCancellation, cancellation))
            {
                _searchCancellation = null;
                SetSearchBusy(false);
            }

            cancellation.Dispose();
        }
    }

    private void ShowSearchResults(IReadOnlyList<MobileDirectTransferSkuSearchResponse> results)
    {
        SkuSearchResults.Children.Clear();
        InstructionLabel.Text = results.Count == 10
            ? "Найдено: 10. Уточните запрос, если вариантов слишком много."
            : $"Найдено: {results.Count}.";
        if (results.Count == 0)
        {
            SkuSearchStatusLabel.Text = "В исходной ячейке товар не найден.";
            return;
        }

        SkuSearchStatusLabel.Text = string.Empty;
        foreach (var result in results)
        {
            var layout = new VerticalStackLayout { Spacing = 3 };
            layout.Children.Add(new Label
            {
                Text = result.Name,
                LineBreakMode = LineBreakMode.WordWrap,
                FontAttributes = result.IsExactMatch ? FontAttributes.Bold : FontAttributes.None
            });
            layout.Children.Add(new Label
            {
                Text = $"{result.Code} · {InventoryTransferDisplay.Expiration(result.ExpirationDate)} · {result.AvailableQuantity:0.###} {InventoryTransferDisplay.Unit(result.UnitOfMeasure)}",
                FontSize = 13
            });
            var card = new Border { Padding = 9, Content = layout };
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) => await SelectSearchResultAsync(result);
            card.GestureRecognizers.Add(tap);
            SkuSearchResults.Children.Add(card);
        }
    }

    private async Task SelectSearchResultAsync(MobileDirectTransferSkuSearchResponse result)
    {
        if (_sku is not null || _busy)
        {
            return;
        }

        SkuSearchEntry.Unfocus();
        await SkuSearchEntry.HideSoftInputAsync(CancellationToken.None);
        ApplySku(new MobileDirectTransferSkuResponse(
            result.Id,
            result.Code,
            result.Name,
            result.UnitOfMeasure,
            result.ExpirationDate,
            result.AvailableQuantity));
    }

    private async void OnChangeSkuClicked(object? sender, EventArgs e)
    {
        if (_busy || _pendingRequestId is not null)
            return;

        _sku = null;
        _quantity = null;
        if (_mode == TransitInventoryTransferMovementMode.Put)
            _storageLocation = null;

        QuantityEntry.Unfocus();
        QuantityEntry.Text = string.Empty;
        QuantityErrorLabel.Text = string.Empty;
        ErrorLabel.Text = string.Empty;
        ShowMovementSelection();
        CloseSkuSearch(showPrompt: true);
        SetBusy(false);
        await UpdateCameraAsync();
    }

    private void CloseSkuSearch(bool showPrompt)
    {
        _searchCancellation?.Cancel();
        _searchCancellation = null;
        SetSearchBusy(false);
        SkuSearchEntry.Unfocus();
        SkuSearchEntry.Text = string.Empty;
        SkuSearchResults.Children.Clear();
        SkuSearchPanel.IsVisible = false;
        SkuSearchPrompt.IsVisible = false;
        TransitSkuChoices.IsVisible = false;
        if (showPrompt)
        {
            ShowSkuStep();
        }
    }

    private void SetSearchBusy(bool isBusy)
    {
        SkuSearchIndicator.IsVisible = isBusy;
        SkuSearchIndicator.IsRunning = isBusy;
    }

    private void SetBusy(bool isBusy)
    {
        _busy = isBusy;
        ChangeSkuButton.IsEnabled = !isBusy && _pendingRequestId is null;
        ProgressIndicator.IsVisible = isBusy;
        ProgressIndicator.IsRunning = isBusy;
        AcceptQuantityButton.IsEnabled = !isBusy && _quantity is null;
        ConfirmButton.IsEnabled = !isBusy && ConfirmButton.IsVisible;
    }

    private void OnActionButtonLoaded(object? sender, EventArgs e)
    {
        if (sender is VisualElement element)
        {
            AndroidFocus.Suppress(element);
        }
    }
}
