using Microsoft.Extensions.DependencyInjection;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Scanning;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class ReceivingOrderSourcesPage : ContentPage
{
    private readonly MobileReceivingOrderClient _orders;
    private readonly IOperationalBarcodeScanner _scanner;
    private readonly IServiceProvider _services;
    private ReceivingOrderReceivingProcess _process;
    private MobileReceivingWorkOrderResponse? _order;
    private Guid? _warehouseId;
    private Guid? _initialSourceRefKey;
    private bool _creating;
    private IReadOnlyList<MobileReceivingLinkedSourceResponse> _sources = [];
    private HashSet<Guid> _beforeChange = [];
    private Guid? _newSourceRefKey;
    private bool _visible;
    private bool _busy;
    private bool _useSuppliedOrderOnNextAppearance;
    private long _scanGeneration;

    public ReceivingOrderSourcesPage(MobileReceivingOrderClient orders,
        IOperationalBarcodeScanner scanner, ReceivingOrderReceivingProcess process,
        IServiceProvider services)
    {
        InitializeComponent();
        _orders = orders;
        _scanner = scanner;
        _process = process;
        _services = services;
        BindingContext = this;
        CameraScannerView.Configure(scanner);
    }

    public IReadOnlyList<ReceivingSourceCompactRow> SourceRows { get; private set; } = [];

    public void Show(MobileReceivingWorkOrderResponse order,
        ReceivingOrderReceivingProcess process)
    {
        _creating = false;
        _order = order;
        UpdateHeader();
        _process = process;
        _newSourceRefKey = null;
        _useSuppliedOrderOnNextAppearance = true;
    }

    public void ShowForCreation(Guid warehouseId, Guid? initialSourceRefKey = null)
    {
        _creating = true;
        _warehouseId = warehouseId;
        _initialSourceRefKey = initialSourceRefKey;
        _order = null;
        _newSourceRefKey = null;
        _useSuppliedOrderOnNextAppearance = false;
        ShowEmptyState();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _visible = true;
        _scanner.ScanReceived += OnScanReceived;
        if (_initialSourceRefKey is { } sourceRefKey)
        {
            _initialSourceRefKey = null;
            await CreateInitialSourceAsync(sourceRefKey);
        }
        else
        {
            var useSuppliedOrder = _useSuppliedOrderOnNextAppearance;
            _useSuppliedOrderOnNextAppearance = false;
            await RefreshAsync(useSuppliedOrder);
        }
        await UpdateCameraAsync();
    }

    private async Task CreateInitialSourceAsync(Guid sourceRefKey)
    {
        SetBusy(true);
        ErrorLabel.Text = string.Empty;
        try
        {
            _order = await _process.CreateAsync(sourceRefKey);
            _newSourceRefKey = sourceRefKey;
            await RefreshAfterChangeAsync();
        }
        catch (MobileApiException ex) { ErrorLabel.Text = ex.Message; }
        catch (HttpRequestException)
        {
            ErrorLabel.Text = _process.HasPendingAction
                ? _process.RecoveryMessage
                : _order is not null
                    ? "Ордер создан, но список документов не обновился. Потяните вниз для обновления."
                    : "Сервер WMS недоступен. Повторите сканирование.";
        }
        finally { SetBusy(false); }
    }

    protected override void OnDisappearing()
    {
        _visible = false;
        Interlocked.Increment(ref _scanGeneration);
        _scanner.ScanReceived -= OnScanReceived;
        CameraScannerView.Stop();
        base.OnDisappearing();
    }

    private async void OnRefreshing(object? sender, EventArgs e)
    {
        await RefreshAsync();
        SourcesRefreshView.IsRefreshing = false;
    }

    private async Task RefreshAsync(bool useSuppliedOrder = false)
    {
        if (_busy) return;
        if (_order is null)
        {
            ShowEmptyState();
            await UpdateCameraAsync();
            return;
        }
        SetBusy(true);
        try
        {
            if (!useSuppliedOrder)
                _order = await _orders.GetAsync(_order.Id);
            await RefreshSourcesAsync();
            ErrorLabel.Text = string.Empty;
        }
        catch (MobileApiException ex) { ErrorLabel.Text = ex.Message; }
        catch (HttpRequestException) { ErrorLabel.Text = "Не удалось обновить документы 1С."; }
        finally { SetBusy(false); await UpdateCameraAsync(); }
    }

    private async Task RefreshSourcesAsync()
    {
        if (_order is null) return;
        _sources = await _orders.GetLinkedSourcesAsync(_order.Id);
        var canDetach = CanAttach && _order.Lpns.All(x => x.Status is not
            (MobileLicensePlateNumberStatus.Closed or MobileLicensePlateNumberStatus.Deleted));
        SourceRows = _sources
            .OrderBy(source => string.IsNullOrWhiteSpace(source.Number))
            .ThenBy(source => source.Number, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(source => source.RefKey)
            .Select(source =>
            {
                var check = DocumentStatusSymbols.ForDocumentCheck(source.LastAttemptError is not null);
                return new ReceivingSourceCompactRow(source.RefKey,
                    $"{source.Number ?? source.RefKey.ToString()} · {SourceDate(source.Date)}",
                    $"{source.SenderName ?? source.Sender ?? "—"} · {source.WarehouseOperation ?? "—"}",
                    check.Glyph, check.Description, check.TextColor, canDetach,
                    source.RefKey == _newSourceRefKey ? Colors.LightGray : Colors.White);
            }).ToArray();
        OnPropertyChanged(nameof(SourceRows));
        EmptyLabel.IsVisible = SourceRows.Count == 0;
        EmptyLabel.Text = "В ордере нет документов 1С.";
        UpdateRecovery();
        ScanHintLabel.Text = CanAttach
            ? "Сканируйте документ 1С. Он сразу прикрепится к ордеру."
            : "Прикрепление документов в текущем статусе недоступно.";
    }

    private void ShowEmptyState()
    {
        SourceRows = [];
        OnPropertyChanged(nameof(SourceRows));
        EmptyLabel.IsVisible = true;
        EmptyLabel.Text = "Документы 1С ещё не добавлены.";
        ScanHintLabel.Text = "Сканируйте первый документ 1С, чтобы создать ордер.";
        UpdateRecovery();
    }

    private bool CanAttach => (_creating && _order is null)
        || _order?.Status is (MobileReceivingOrderStatus.ReadyForReceiving
            or MobileReceivingOrderStatus.InReceiving);

    private void OnScanReceived(object? sender, BarcodeScanEvent scan)
    {
        var generation = Volatile.Read(ref _scanGeneration);
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (_visible && generation == Volatile.Read(ref _scanGeneration))
                await HandleScanAsync(scan.Value);
        });
    }

    private async Task HandleScanAsync(string barcode)
    {
        if (!_visible || _busy || _process.HasPendingAction || !CanAttach)
            return;
        if (_order is null)
        {
            await CreateFromScanAsync(barcode);
            return;
        }
        _beforeChange = _order.SourceRefKeys.ToHashSet();
        await ExecuteAsync(async () =>
        {
            _order = await _process.AttachSourceAsync(_order.Id, barcode);
            MarkNewSource();
            await RefreshAfterChangeAsync();
        });
    }

    private async Task CreateFromScanAsync(string barcode)
    {
        if (_warehouseId is not { } warehouseId) return;
        SetBusy(true);
        ErrorLabel.Text = string.Empty;
        try
        {
            var resolved = await _orders.ResolveDocumentAsync(warehouseId, barcode);
            if (resolved.Order is { } linkedOrder)
            {
                if (await DisplayAlertAsync("Документ уже прикреплён",
                    $"Документ находится в ордере {linkedOrder.Number}. Открыть его?",
                    "Открыть", "Остаться"))
                    await OpenOrderAsync(linkedOrder);
                return;
            }
            if (resolved.Source is not { } source) return;
            _order = await _process.CreateAsync(source.RefKey);
            _newSourceRefKey = source.RefKey;
            await RefreshAfterChangeAsync();
        }
        catch (MobileApiException ex) { ErrorLabel.Text = ex.Message; }
        catch (HttpRequestException)
        {
            ErrorLabel.Text = _process.HasPendingAction
                ? _process.RecoveryMessage
                : _order is not null
                    ? "Ордер создан, но список документов не обновился. Потяните вниз для обновления."
                    : "Сервер WMS недоступен. Повторите сканирование.";
        }
        finally { SetBusy(false); await UpdateCameraAsync(); }
    }

    private Task RefreshAfterChangeAsync()
    {
        var orderId = _order!.Id;
        return _process.UpdateScreenAsync(RefreshSourcesAsync, () => _orders.GetAsync(orderId));
    }

    private async Task OpenOrderAsync(MobileReceivingWorkOrderResponse order)
    {
        var page = _services.GetRequiredService<ReceivingOrderSkuPage>();
        page.Show(order, _process);
        await Navigation.PushAsync(page);
        Navigation.RemovePage(this);
    }

    private void MarkNewSource()
    {
        _newSourceRefKey = _order?.SourceRefKeys.FirstOrDefault(x => !_beforeChange.Contains(x));
        if (_newSourceRefKey == Guid.Empty) _newSourceRefKey = null;
    }

    private async void OnDetachClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction || _order is null
            || sender is not Button { CommandParameter: Guid refKey }
            || !SourceRows.Any(x => x.RefKey == refKey && x.CanDetach)) return;
        if (!await DisplayAlertAsync("Открепить документ 1С",
            "Документ будет исключён из текущего плана. Продолжить?",
            "Открепить", "Отмена")) return;
        await ExecuteAsync(async () =>
        {
            _order = await _process.DetachSourceAsync(_order.Id, refKey);
            if (_newSourceRefKey == refKey) _newSourceRefKey = null;
            await RefreshAfterChangeAsync();
        });
    }

    private async void OnSourceTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not Guid refKey || _busy) return;
        var source = _sources.FirstOrDefault(x => x.RefKey == refKey);
        if (source is null) return;
        await DisplayAlertAsync("Документ 1С", string.Join("\n", new[]
        {
            $"{source.Number ?? "—"} · {SourceDate(source.Date)}",
            source.SenderName ?? source.Sender ?? "—",
            source.WarehouseOperation ?? "—",
            $"Хозяйственная операция: {source.BusinessOperation ?? "—"}",
            $"Количество строк: {source.LineCount?.ToString() ?? "—"}",
            source.LastAttemptError is null ? string.Empty
                : $"Ошибка сверки: {source.LastAttemptError}"
        }), "Закрыть");
    }

    private async void OnRetryClicked(object? sender, EventArgs e)
    {
        if (_busy || !_process.HasPendingAction) return;
        await ExecuteAsync(async () =>
        {
            var attaching = _process.PendingLabel is "Добавить источник" or "Создать ордер";
            _order = await _process.RetryAsync();
            if (attaching) MarkNewSource();
            await RefreshAfterChangeAsync();
        }, retry: true);
    }

    private async void OnJoinClicked(object? sender, EventArgs e)
    {
        if (_order is null || _busy || _process.HasPendingAction) return;
        var page = _services.GetRequiredService<ReceivingOrderJoinPage>();
        page.Show(_order, _process);
        await Navigation.PushAsync(page);
    }

    private async void OnSkuClicked(object? sender, EventArgs e)
    {
        if (_order is null || _busy || _process.HasPendingAction) return;
        var page = _services.GetRequiredService<ReceivingOrderSkuPage>();
        page.Show(_order, _process);
        await Navigation.PushAsync(page);
        Navigation.RemovePage(this);
    }

    private async void OnLpnsClicked(object? sender, EventArgs e)
    {
        if (_order is null || _busy || _process.HasPendingAction) return;
        var page = _services.GetRequiredService<ReceivingOrderLpnListPage>();
        page.Show(_order, _process);
        await Navigation.PushAsync(page);
        Navigation.RemovePage(this);
    }

    private async Task ExecuteAsync(Func<Task> action, bool retry = false)
    {
        if (_busy || _process.HasPendingAction && !retry) return;
        SetBusy(true);
        ErrorLabel.Text = string.Empty;
        try { await action(); }
        catch (MobileApiException ex) { ErrorLabel.Text = ex.Message; }
        catch (HttpRequestException)
        {
            ErrorLabel.Text = _process.HasPendingAction
                ? _process.RecoveryMessage
                : "Изменение выполнено, но список документов не обновился. Потяните вниз для обновления.";
        }
        catch (InvalidOperationException ex) { ErrorLabel.Text = ex.Message; }
        finally { SetBusy(false); await UpdateCameraAsync(); }
    }

    private void UpdateHeader()
    {
        DocumentPageTitle.Set(this, HeaderTitleLabel, "Приёмка", _order?.Number);
        StatusLabel.FormattedText = _order is null
            ? new FormattedString { Spans = { new Span { Text = "Новый ордер" } } }
            : DocumentStatusSymbols.ForOrder(_order.Status).Format();
        LocationLabel.Text = _order?.ReceivingLocationAddress;
    }

    private void UpdateRecovery()
    {
        UpdateHeader();
        JoinButton.Text = _order?.Status == MobileReceivingOrderStatus.ReadyForReceiving
            ? "Начать" : "Присоединиться";
        RetryButton.IsVisible = _process.HasPendingAction;
        if (RetryButton.IsVisible) RetryButton.Text = _process.RecoveryButtonText;
        SectionsGrid.IsVisible = _order is not null;
        SkuButton.IsEnabled = !_busy && !_process.HasPendingAction;
        LpnsButton.IsEnabled = !_busy && !_process.HasPendingAction;
        JoinButton.IsVisible = _order is { IsParticipant: false,
            Status: MobileReceivingOrderStatus.ReadyForReceiving or MobileReceivingOrderStatus.InReceiving };
        JoinButton.IsEnabled = !_busy && !_process.HasPendingAction;
        NavigationPage.SetHasBackButton(this, !_busy && !_process.HasPendingAction);
    }

    protected override bool OnBackButtonPressed()
    {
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
        if (_visible && !_busy && !_process.HasPendingAction && CanAttach
            && _scanner.ActiveSource == BarcodeScanSource.Camera)
            await CameraScannerView.StartAsync();
        else CameraScannerView.Stop();
    }

    private static string SourceDate(string? value) =>
        DateTime.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var date)
            ? date.ToString("dd.MM.yyyy") : value ?? "—";
}

public sealed record ReceivingSourceCompactRow(Guid RefKey, string FirstLine,
    string SecondLine, string WarningGlyph, string WarningDescription, Color WarningColor,
    bool CanDetach, Color BackgroundColor)
{
    public bool HasWarning => !string.IsNullOrEmpty(WarningGlyph);
}
