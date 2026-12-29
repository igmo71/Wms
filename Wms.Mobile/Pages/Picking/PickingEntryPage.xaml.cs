using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Scanning;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class PickingEntryPage : ContentPage
{
    private readonly MobilePickingClient _client;
    private readonly IOperationalBarcodeScanner _scanner;
    private readonly IServiceProvider _services;
    private PickingAssemblyProcess _process;
    private MobilePickingAssemblyResponse? _assembly;
    private MobilePickingEntryResponse? _entry;
    private MobilePickingScannedSourceResponse? _source;
    private MobilePickingSourceSelectionResponse? Selection => _process.ActiveSelection;
    private MobilePickingWorkEntryResponse? _returnEntry;
    private Guid _skuId;
    private MobilePickingRouteStepResponse? _recommendedStep;
    private string? _scannedLocationCode;
    private string? _initialScanCode;
    private PickingEntryOrigin _origin;
    private bool _scanRejected;
    private bool _returnLocationChecked;
    private bool _needsPalletReturn;
    private bool _visible;
    private bool _busy;
    private long _scanGeneration;
    private PendingAction? _pendingAction;

    public PickingEntryPage(MobilePickingClient client,
        IOperationalBarcodeScanner scanner, PickingAssemblyProcess process,
        IServiceProvider services)
    {
        InitializeComponent();
        _client = client;
        _scanner = scanner;
        _services = services;
        _process = process;
        CameraScannerView.Configure(scanner);
    }

    public void ShowPick(MobilePickingAssemblyResponse assembly,
        PickingAssemblyProcess process, Guid skuId, PickingEntryOrigin origin,
        MobilePickingRouteStepResponse? recommendedStep = null, string? initialScanCode = null)
    {
        _assembly = assembly;
        _process = process;
        _skuId = skuId;
        _recommendedStep = recommendedStep;
        _origin = origin;
        QuantityCaptionLabel.IsVisible = origin != PickingEntryOrigin.Route;
        _initialScanCode = initialScanCode;
        _entry = null;
        _returnEntry = null;
        _source = null;
        _process.ClearSelection();
        _returnLocationChecked = false;
        _scanRejected = false;
        _needsPalletReturn = false;
        _scannedLocationCode = null;
        QuantityEntry.Text = string.Empty;
    }

    public void ShowReturn(MobilePickingAssemblyResponse assembly,
        PickingAssemblyProcess process, MobilePickingWorkEntryResponse entry)
    {
        ShowPick(assembly, process, entry.SkuId, PickingEntryOrigin.Sku);
        _returnEntry = entry;
        QuantityEntry.Text = entry.Quantity.ToString("0.###", CultureInfo.CurrentCulture);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        using var measurement = MobilePerformanceDiagnostics.Load("Карточка отбора");
        _visible = true;
        _scanner.ScanReceived += OnScanReceived;
        await RefreshAsync();
        if (_visible && _entry is not null && _initialScanCode is { } code)
        {
            _initialScanCode = null;
            await CheckLocationAsync(code);
        }
        await UpdateCameraAsync();
    }

    protected override void OnDisappearing()
    {
        _visible = false;
        Interlocked.Increment(ref _scanGeneration);
        _scanner.ScanReceived -= OnScanReceived;
        CameraScannerView.Stop();
        base.OnDisappearing();
    }

    private async Task RefreshAsync()
    {
        if (_busy || _assembly is null || _process.HasPendingAction) return;
        using var measurement = MobilePerformanceDiagnostics.Load("Карточка отбора");
        SetBusy(true);
        try
        {
            var entry = await _process.ReadEntryAsync(_assembly, _skuId);
            if (_returnEntry is { } returning && !_needsPalletReturn)
            {
                var current = entry.Entries.SingleOrDefault(x => x.Id == returning.Id);
                if (current is null)
                    throw new MobileApiException(System.Net.HttpStatusCode.Conflict, "picking-return-changed",
                        "Отбор изменился. Вернитесь к списку SKU.");
                _returnEntry = current;
            }
            else if (_returnEntry is null && Selection is null)
                ClearSelection();
            _assembly = _assembly with { Revision = entry.Revision, RouteRevision = entry.RouteRevision };
            _entry = entry;
            if (_origin == PickingEntryOrigin.Sku && _returnEntry is null)
                SetLocationChoices(entry);
            ErrorLabel.Text = string.Empty;
        }
        catch (Exception ex) when (ex is MobileApiException or HttpRequestException)
        {
            _entry = null;
            _initialScanCode = null;
            if (_returnEntry is null) ClearSelection();
            ErrorLabel.Text = ex is MobileApiException ? ex.Message : "Не удалось обновить карточку Отбора.";
        }
        finally { SetBusy(false); }
    }

    private async void OnInfoClicked(object? sender, EventArgs e)
    {
        if (_busy || _assembly is null || _skuId == Guid.Empty || _process.HasPendingAction)
            return;
        var page = _services.GetRequiredService<SkuLocationsPage>();
        page.Show(_assembly.WarehouseId, _skuId, SkuLabel.Text, SkuCodeLabel.Code,
            _entry?.Sku?.Unit, fromPicking: true);
        await Navigation.PushAsync(page);
    }

    private void Apply()
    {
        if (_assembly is null) return;
        var routeStep = _origin == PickingEntryOrigin.Route;
        var sku = _entry?.Sku;
        SkuLabel.Text = sku?.Name ?? sku?.Code ?? _skuId.ToString();
        SkuCodeLabel.Code = sku?.Code;
        var unit = sku?.Unit ?? "—";
        PlanLabel.FormattedText = PickingQuantityText.Format(sku is null ? "—" : $"{sku.PlannedQuantity:0.###}", unit);
        FactLabel.Text = sku is null ? "—" : $"{sku.ConfirmedQuantity:0.###}";
        var receivingQuantity = sku?.ReceivingAccountingQuantity ?? 0;
        ReceivingStockLabel.Text = $"Ожидает размещения {receivingQuantity:0.###}";
        ReceivingStockLabel.IsVisible = !routeStep && receivingQuantity > 0;
        SkuCard.BackgroundColor = sku is null ? Colors.White
            : sku.ConfirmedQuantity == sku.PlannedQuantity ? Color.FromArgb("#E4F5E7")
            : sku.ConfirmedQuantity > 0 ? Color.FromArgb("#FFF1CF") : Colors.White;
        var canInteract = !_busy && !_process.HasPendingAction && _entry is not null;
        var choosingLocation = !routeStep && _returnEntry is null;
        RouteAddressCard.IsVisible = routeStep && _recommendedStep is not null;
        ReturnAddressCard.IsVisible = _returnEntry is not null;
        if (routeStep && _entry is { TotalSkuCount: > 0 } progress)
        {
            var total = progress.TotalSkuCount;
            var picked = progress.FullyPickedSkuCount;
            AssemblyProgressBar.Progress = (double)picked / total;
            AssemblyProgressLabel.Text = $"{picked}/{total}";
            SemanticProperties.SetDescription(AssemblyProgressLabel, $"Полностью отобрано {picked} из {total} SKU");
            AssemblyProgress.IsVisible = true;
        }
        else AssemblyProgress.IsVisible = false;
        LocationChoices.IsVisible = choosingLocation && _entry is not null && _source is null;
        LocationChoices.IsEnabled = canInteract;
        QuantityPanel.IsVisible = !choosingLocation || _source is not null;
        ConfirmButton.IsVisible = QuantityPanel.IsVisible;
        InfoButton.IsEnabled = canInteract;
        QuantityEntry.IsEnabled = canInteract && !_needsPalletReturn
            && (_returnEntry is not null || _source is not null);
        QuantityInputView.Maximum = _returnEntry?.Quantity ?? _source?.MaximumQuantity ?? decimal.MaxValue;
        HoldPalletButton.IsEnabled = canInteract;
        ReturnPalletButton.IsEnabled = canInteract && _scannedLocationCode is not null;
        ReturnPalletButton.Text = _scannedLocationCode is null
            ? "Сканируйте исходную ячейку для возврата поддона" : "Вернуть поддон в исходную ячейку";
        SelectionDetails.IsVisible = !routeStep && Selection is not null;
        SelectedQuantityLabel.FormattedText = Selection is { } selected
            ? PickingQuantityText.Format($"Закреплено для отбора {selected.SelectedQuantity:0.###}", unit) : null;
        SelectQuantityButton.IsVisible = Selection is { } accepted && _source is { FromReserve: false } shelf
            && shelf.MaximumQuantity > accepted.SelectedQuantity;
        SelectQuantityButton.IsEnabled = canInteract;
        QuantityCaptionLabel.Text = _returnEntry is null ? "Количество" : "Количество к возврату";
        SourceAddressBlock.IsVisible = !routeStep && _source is not null;
        AvailableBlock.IsVisible = _source is not null;
        AvailableLabel.Text = _source is null ? "—" : $"{_source.AvailableQuantity:0.###}";
        var sourceAddress = _source is null ? null
            : string.IsNullOrWhiteSpace(_source.LocationName) ? _source.LocationCode : _source.LocationName;
        SourceAddressLabel.Text = sourceAddress;
        if (routeStep && _recommendedStep is { } recommended)
        {
            var fromReserve = _source?.FromReserve ?? recommended.DirectPalletPick;
            RouteZoneIcon.Source = fromReserve ? "picking_pallet.png" : "picking_shelf.png";
            SemanticProperties.SetDescription(RouteZoneIcon,
                fromReserve ? "Палетный отбор" : "Отбор из комплектации");
            RouteAddressLabel.Text = sourceAddress ?? (string.IsNullOrWhiteSpace(recommended.LocationName)
                ? recommended.LocationCode : recommended.LocationName);
            RouteAddressCard.BackgroundColor = sourceAddress is not null ? Color.FromArgb("#E4F5E7")
                : _scanRejected ? Color.FromArgb("#FCE3E3") : Colors.White;
            RoutePalletHint.Text = _source?.FromRouteTap == true ? "Адрес выбран вручную"
                : "Нажмите адрес, чтобы выбрать ячейку Хранения";
            RoutePalletHint.IsVisible = _source?.FromRouteTap == true || _source is null && recommended.DirectPalletPick;
        }
        var takeQuantity = routeStep
            ? _source?.SuggestedQuantity ?? _recommendedStep?.Quantity : null;
        TakeQuantityLabel.IsVisible = takeQuantity.HasValue;
        TakeQuantityLabel.FormattedText = takeQuantity is { } quantity
            ? PickingQuantityText.Format($"Взять {quantity:0.###}", sku?.Unit) : null;
        if (_returnEntry is { } entry)
        {
            SourceCaptionLabel.Text = "Считанный код ячейки";
            SourceAddressBlock.IsVisible = _scannedLocationCode is not null;
            SourceAddressLabel.Text = _scannedLocationCode;
            DocumentPageTitle.Set(this, HeaderTitleLabel, "Отбор › Возврат", _assembly.Number);
            RemainingCaptionLabel.Text = "К возврату";
            RemainingLabel.Text = $"{entry.Quantity:0.###}";
            ReturnAddressLabel.Text = string.IsNullOrWhiteSpace(entry.LocationName) ? entry.LocationCode : entry.LocationName;
            ExpiryLabel.Text = entry.ExpirationDate is DateOnly date
                ? $"Срок: {date:dd.MM.yyyy}" : "Срок не указан";
            StockLabel.Text = _returnLocationChecked
                ? "Подтвердите, что возвращаемый товар находится в исходной ячейке."
                : "Сканируйте исходную ячейку для возврата.";
            ConfirmButton.Text = "Подтвердить возврат";
            ConfirmButton.IsEnabled = canInteract && _returnLocationChecked
                && !_needsPalletReturn;
            HoldPalletButton.IsVisible = false;
            ReturnPalletButton.IsVisible = _needsPalletReturn;
        }
        else
        {
            SourceCaptionLabel.Text = "Считанная ячейка";
            DocumentPageTitle.Set(this, HeaderTitleLabel, "Отбор › Факт", _assembly.Number);
            RemainingCaptionLabel.Text = "Осталось";
            RemainingLabel.Text = sku is null ? "—"
                : $"{Math.Max(0, sku.PlannedQuantity - sku.ConfirmedQuantity):0.###}";
            StockLabel.Text = _source is null
                ? "Сканируйте ячейку."
                : $"Остаток {_source.AccountingQuantity:0.###}, резерв {_source.ReservedQuantity:0.###}, "
                    + $"спорное {_source.BlockedQuantity:0.###}";
            ExpiryLabel.Text = _source?.ExpirationDate is DateOnly expiry
                ? $"Срок: {expiry:dd.MM.yyyy}"
                : _source?.RequiresVisualExpiryCheck == true
                    ? "Срок не указан: проверьте его визуально до подтверждения."
                    : _source is null ? string.Empty : "Срок не указан";
            ConfirmButton.Text = routeStep && _source?.RequiresVisualExpiryCheck == true
                ? "Проверьте срок и подтвердите отбор"
                : "Подтвердить Отбор";
            ConfirmButton.IsEnabled = canInteract && Selection is { State: MobilePickingSourceSelectionState.Active };
            HoldPalletButton.IsVisible = _source is { FromReserve: true, PalletHeld: false };
            HoldPalletButton.Text = _source?.FromRouteTap == true ? "Подтвердить снятие поддона" : "Снять весь поддон";
            ReturnPalletButton.IsVisible = _source is { FromReserve: true, PalletHeld: true } pallet
                && _entry?.Entries.Any(x => x.StorageLocationId == pallet.StorageLocationId) != true;
        }
        StockLabel.IsVisible = !string.IsNullOrEmpty(StockLabel.Text);
        ExpiryLabel.IsVisible = !string.IsNullOrEmpty(ExpiryLabel.Text);
        SourceDetails.IsVisible = !routeStep &&
            (AvailableBlock.IsVisible || StockLabel.IsVisible || ExpiryLabel.IsVisible);
    }

    private void SetLocationChoices(MobilePickingEntryResponse entry)
    {
        var sku = entry.Sku!;
        var remaining = Math.Max(0, sku.PlannedQuantity - sku.ConfirmedQuantity);
        BindableLayout.SetItemsSource(LocationChoices, entry.Locations
            .Where(IsOfferedForSelection)
            .Select(x => new PickingLocationChoice(x, remaining)).ToArray());
    }

    private static bool IsOfferedForSelection(MobilePickingAvailabilityResponse location) =>
        location.OfferedForSelection ?? (!location.FromReserve || location.CanPickNow);

    private async void OnRouteAddressTapped(object? sender, TappedEventArgs e)
    {
        if (!_visible || _busy || _process.HasPendingAction || _assembly is null || _entry is null
            || _origin != PickingEntryOrigin.Route || _returnEntry is not null || _source is not null
            || _recommendedStep is not { DirectPalletPick: true } step) return;
        _scannedLocationCode = null;
        _scanRejected = false;
        ClearSelection();
        await RunActionAsync(PendingAction.RouteTap, () => _process.ChooseRoutePalletAsync(_assembly, step));
    }

    private void OnScanReceived(object? sender, BarcodeScanEvent scan)
    {
        var generation = Volatile.Read(ref _scanGeneration);
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (_visible && generation == Volatile.Read(ref _scanGeneration))
                await CheckLocationAsync(scan.Value);
        });
    }

    private async Task CheckLocationAsync(string? code)
    {
        if (!_visible || _busy || _process.HasPendingAction || _assembly is null
            || _entry is null || string.IsNullOrWhiteSpace(code)) return;
        Interlocked.Increment(ref _scanGeneration);
        var scanned = code.Trim();
        _scannedLocationCode = scanned;
        ErrorLabel.Text = string.Empty;
        if (_returnEntry is not null)
        {
            _returnLocationChecked = true;
            Apply();
            return;
        }
        using var measurement = MobilePerformanceDiagnostics.Load("Проверка ячейки");
        _scanRejected = false;
        ClearSelection();
        await RunActionAsync(PendingAction.Scan,
            () => _process.ChooseLocationAsync(_assembly, _entry, scanned));
    }

    private Task SelectSourceAsync(MobilePickingScannedSourceResponse source, decimal? quantity = null) =>
        RunActionAsync(PendingAction.Select, () => _process.SelectSourceAsync(_assembly!,
            source.LocationCode, source.SkuId, source.ExpirationDate, dateGroupSelected: true,
            quantity: quantity, fromRouteTap: source.FromRouteTap));

    private async void OnSelectQuantityClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction || Selection is not { } choice
            || _source is not { FromReserve: false } source || !TryQuantity(out var quantity)) return;
        if (quantity <= choice.SelectedQuantity || quantity > source.MaximumQuantity)
        {
            ErrorLabel.Text = $"Укажите больше закреплённого количества, до {source.MaximumQuantity:0.###}.";
            return;
        }
        await SelectSourceAsync(source, quantity);
    }

    private async void OnConfirmClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction || _assembly is null) return;
        if (!TryQuantity(out var quantity, allowZero: _returnEntry is null)) return;
        if (_returnEntry is { } entry)
        {
            if (!_returnLocationChecked || quantity > entry.Quantity)
            {
                ErrorLabel.Text = "Укажите количество не больше подтверждённого факта.";
                return;
            }
            if (!await DisplayAlertAsync("Возврат в ячейку",
                $"Подтверждаете, что {quantity:0.###} находится в исходной ячейке {(string.IsNullOrWhiteSpace(entry.LocationName) ? entry.LocationCode : entry.LocationName)}?",
                "Подтвердить", "Отмена")) return;
            await RunActionAsync(PendingAction.Return,
                () => _process.ReducePickAsync(_assembly.Id,
                    _assembly.WarehouseId, entry.Id, _assembly.Revision,
                    _scannedLocationCode ?? "", quantity, null));
        }
        else if (_source is { } source && Selection is { State: MobilePickingSourceSelectionState.Active } choice)
        {
            if (quantity > choice.SelectedQuantity)
            {
                ErrorLabel.Text = source.FromReserve ? "Подтвердите закреплённую группу срока."
                    : "Перед отбором большего количества нажмите «Закрепить больше».";
                return;
            }
            if (source.FromReserve && !source.PalletHeld)
            {
                ErrorLabel.Text = "Сначала снимите весь поддон и подтвердите удержание.";
                return;
            }
            if (quantity < choice.SelectedQuantity)
            {
                var address = string.IsNullOrWhiteSpace(source.LocationName)
                    ? source.LocationCode : source.LocationName;
                var missing = source.ExpectedPhysicalQuantity - quantity;
                var unit = _entry?.Sku?.Unit ?? "ед.";
                var shortageHint = _origin == PickingEntryOrigin.Route
                    ? "Найденное количество — весь остаток этого SKU и срока в ячейке. "
                    : string.Empty;
                if (!await DisplayAlertAsync("Недостача в ячейке",
                    $"В ячейке {address} закреплено для отбора {choice.SelectedQuantity:0.###} {unit}. "
                    + $"Ожидается в ячейке {source.ExpectedPhysicalQuantity:0.###} {unit}; найдено {quantity:0.###} {unit}. "
                    + shortageHint
                    + $"Отобрать найденное и заблокировать недостачу {missing:0.###} {unit} до решения руководителя?",
                    "Подтвердить недостачу", "Отмена")) return;
                await RunActionAsync(PendingAction.Shortage,
                    () => _process.ReportShortageAsync(_assembly, quantity, _origin == PickingEntryOrigin.Route));
            }
            else
                await RunActionAsync(PendingAction.Pick,
                    () => _process.ConfirmPickAsync(_assembly, quantity, _origin == PickingEntryOrigin.Route));
        }
    }

    private async void OnHoldPalletClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction || _assembly is null
            || _source is not { } source) return;
        await RunActionAsync(PendingAction.Hold,
            () => _process.HoldPalletAsync(_assembly.Id, _assembly.WarehouseId,
                _assembly.Revision, source));
    }

    private async void OnReturnPalletClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction || _assembly is null
            || string.IsNullOrWhiteSpace(_scannedLocationCode)
            || _returnEntry is not null && !_returnLocationChecked) return;
        await RunActionAsync(PendingAction.PalletReturn,
            () => _process.ReturnPalletAsync(_assembly.Id,
                _assembly.WarehouseId, _assembly.Revision,
                _scannedLocationCode ?? ""));
    }

    private bool TryQuantity(out decimal quantity, bool allowZero = false)
    {
        var text = (QuantityEntry.Text ?? "").Trim().Replace(',', '.');
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out quantity)
            || !WarehouseQuantityInput.IsSupported(quantity)
            || quantity < 0 || !allowZero && quantity == 0)
        {
            ErrorLabel.Text = "Укажите количество с точностью до трёх знаков после запятой.";
            return false;
        }
        return true;
    }

    private async Task RunActionAsync(PendingAction action,
        Func<Task<MobilePickingAssemblyResponse>> execute, bool retry = false)
    {
        if (_busy || _process.HasPendingAction && !retry) return;
        var choosingSource = action is PendingAction.Scan or PendingAction.RouteTap or PendingAction.Select;
        var fromRouteTap = action == PendingAction.RouteTap
            || action is (PendingAction.Hold or PendingAction.Select) && _source?.FromRouteTap == true;
        using var measurement = MobilePerformanceDiagnostics.Action(action switch
        {
            PendingAction.Pick => "Подтверждение отбора",
            PendingAction.Return => "Возврат товара",
            PendingAction.Hold => "Снятие поддона",
            PendingAction.Scan or PendingAction.RouteTap or PendingAction.Select => "Выбор источника",
            PendingAction.PalletReturn => "Возврат поддона",
            PendingAction.Shortage => "Сообщение о нехватке",
            _ => "Команда отбора"
        });
        _pendingAction = action;
        SetBusy(true);
        ErrorLabel.Text = string.Empty;
        string? conflict = null;
        var completed = false;
        try
        {
            _assembly = await execute();
            await _process.RefreshEntryAsync(_assembly, () => AfterActionAsync(action));
            _pendingAction = null;
            completed = true;
        }
        catch (MobileApiException exception) when (_process.NeedsRefresh)
        {
            ErrorLabel.Text = exception.Message;
        }
        catch (MobileApiException exception)
        {
            _pendingAction = null;
            if (choosingSource || action is PendingAction.Pick or PendingAction.Shortage)
                ClearSelection();
            if (action == PendingAction.Scan && exception.Code is
                (MobileProblemCodes.InvalidCommand or MobileProblemCodes.ResourceNotFound or MobileProblemCodes.RequestConflict))
                _scanRejected = true;
            if ((choosingSource || action is PendingAction.Pick or PendingAction.Shortage or PendingAction.Hold)
                && exception.StatusCode == System.Net.HttpStatusCode.Conflict)
            {
                if (action == PendingAction.Hold) ClearSelection();
                conflict = exception.Message;
            }
            ErrorLabel.Text = exception.Message;
        }
        catch (HttpRequestException)
        {
            ErrorLabel.Text = _process.HasPendingAction
                ? _process.RecoveryMessage
                : fromRouteTap ? "Не удалось проверить шаг маршрута. Нажмите адрес ещё раз или сканируйте ячейку."
                : choosingSource ? "Не удалось проверить ячейку. Сканируйте её заново."
                : "Действие выполнено, но экран не обновился. Вернитесь к списку и обновите его.";
        }
        finally
        {
            if (_process.NeedsRefresh && action is PendingAction.Pick or PendingAction.Shortage)
                ClearCompletedPick();
            SetBusy(false);
        }
        if (conflict is not null)
        {
            if (fromRouteTap)
            {
                SetBusy(true);
                try
                {
                    await DisplayAlertAsync("Палетный отбор", conflict, "К маршруту");
                    await Navigation.PopAsync();
                }
                finally { SetBusy(false); }
                return;
            }
            await RefreshAsync();
            ErrorLabel.Text = conflict;
        }
        if (completed && action == PendingAction.Hold && _source is { FromReserve: true, PalletHeld: true } source
            && !_process.HasPendingAction && !_needsPalletReturn)
            await SelectSourceAsync(source);
        else await UpdateCameraAsync();
    }

    private void ClearCompletedPick()
    {
        ClearSelection();
        _entry = null;
        _scannedLocationCode = null;
        _recommendedStep = null;
        _scanRejected = false;
    }

    private async Task AfterActionAsync(PendingAction action)
    {
        if (_assembly is null) return;
        if (action is PendingAction.Scan or PendingAction.RouteTap or PendingAction.Select)
        {
            _source = Selection?.Source ?? _process.PalletPreview;
            Apply();
            return;
        }
        if (action is PendingAction.Pick or PendingAction.Shortage)
            ClearCompletedPick();
        if (_origin == PickingEntryOrigin.Sku
            && action is (PendingAction.Pick or PendingAction.Shortage))
        {
            await ReturnAfterActionAsync();
            return;
        }
        if (action == PendingAction.Hold)
        {
            if (_source is { } source)
                _source = source.FromRouteTap ? source with { PalletHeld = true } : await _client.ScanSourceAsync(_assembly.Id,
                    new(_assembly.WarehouseId, _skuId, source.LocationCode,
                        ExpirationDate: source.ExpirationDate, DateGroupSelected: true));
        }
        else if (action is PendingAction.Pick or PendingAction.Shortage)
        {
            if (_process.NextEntry is not { } entry)
            {
                await Navigation.PopAsync();
                return;
            }
            if (entry.Next is { } next)
            {
                _entry = entry;
                _skuId = next.SkuId;
                _recommendedStep = next;
                Apply();
                return;
            }
            var previous = Navigation.NavigationStack.Count >= 2
                ? Navigation.NavigationStack[^2] as PickingRoutePage : null;
            if (previous is not null && entry.HasGaps)
            {
                await Navigation.PopAsync();
                return;
            }
            await PickingSectionNavigation.SwitchAsync(this, _services, _assembly,
                _process, PickingSection.Sku);
            if (previous is not null)
                Navigation.RemovePage(previous);
        }
        else if (action == PendingAction.Return)
        {
            var work = await _client.WorkAsync(_assembly.Id, _assembly.WarehouseId);
            var remaining = work.Entries.SingleOrDefault(x => x.Id == _returnEntry?.Id);
            if (remaining is null && _returnEntry?.FromReserve == true
                && !work.Entries.Any(x =>
                    x.StorageLocationId == _returnEntry.StorageLocationId))
            {
                _needsPalletReturn = true;
                Apply();
                ErrorLabel.Text = "Подтвердите возврат поддона в исходную ячейку.";
            }
            else await ReturnAfterActionAsync();
        }
        else if (action == PendingAction.PalletReturn)
            await ReturnAfterActionAsync();
    }

    private async Task ReturnAfterActionAsync()
    {
        if (_assembly is not null && Navigation.NavigationStack.Count >= 2
            && Navigation.NavigationStack[^2] is PickingSkuPage skuPage)
            skuPage.UseFreshAssemblyOnReturn(_assembly);
        await Navigation.PopAsync();
    }

    private async void OnRetryClicked(object? sender, EventArgs e)
    {
        if (!_busy && !_process.HasPendingAction && _entry is null)
        {
            await RefreshAsync();
            await UpdateCameraAsync();
            return;
        }
        if (_busy || !_process.HasPendingAction || _pendingAction is null) return;
        await RunActionAsync(_pendingAction.Value, _process.RetryAsync, retry: true);
    }

    private async Task UpdateCameraAsync()
    {
        if (_visible && !_busy && _entry is not null && !_process.HasPendingAction
            && _scanner.ActiveSource == BarcodeScanSource.Camera)
            await CameraScannerView.StartAsync();
        else CameraScannerView.Stop();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Interlocked.Increment(ref _scanGeneration);
        ProgressIndicator.IsVisible = busy;
        ProgressIndicator.IsRunning = busy;
        RetryButton.IsVisible = !busy && (_process.HasPendingAction || _entry is null);
        if (RetryButton.IsVisible)
            RetryButton.Text = _process.HasPendingAction ? _process.RecoveryButtonText : "Обновить карточку";
        NavigationPage.SetHasBackButton(this, !busy && !_process.HasPendingAction);
        if (busy) CameraScannerView.Stop();
        Apply();
    }

    protected override bool OnBackButtonPressed()
    {
        if (!_busy && !_process.HasPendingAction) return base.OnBackButtonPressed();
        ErrorLabel.Text = _busy ? "Дождитесь завершения операции." : _process.RecoveryMessage;
        return true;
    }

    private void ClearSelection()
    {
        _source = null;
        _process.ClearSelection();
        QuantityEntry.Text = string.Empty;
    }

    private enum PendingAction { Pick, Return, Hold, PalletReturn, Shortage, Scan, RouteTap, Select }
}

public enum PickingEntryOrigin { Sku, Route }

public sealed record PickingLocationChoice(MobilePickingAvailabilityResponse Location,
    decimal RemainingQuantity)
{
    public string Address => string.IsNullOrWhiteSpace(Location.LocationName)
        ? Location.LocationCode : Location.LocationName;
    public string Expiry => Location.ExpirationDate is DateOnly date
        ? date.ToString("dd.MM.yyyy", CultureInfo.CurrentCulture) : "Срок не указан";
    public string Stock => $"Остаток {Location.AccountingQuantity:0.###}";
    public string Available => $"Доступно {Location.AvailableQuantity:0.###}";
    public bool HasExpiredStock => Location.HasExpiredStock;
    public string ZoneIcon => Location.FromReserve ? "picking_pallet.png" : "picking_shelf.png";
    public string ZoneName => Location.FromReserve ? "Хранение" : "Комплектация";
    public Color AvailableColor => Location.CanPickNow && Location.AvailableQuantity < RemainingQuantity
        ? Colors.DarkRed : Color.FromArgb("#202124");
}
