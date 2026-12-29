using Microsoft.Extensions.DependencyInjection;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Scanning;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class PickingAssemblyPage : ContentPage
{
    private readonly MobilePickingClient _client;
    private readonly MobileReferenceDataClient _references;
    private readonly MobileWarehouseSelection _selection;
    private readonly IOperationalBarcodeScanner _scanner;
    private readonly PickingAssemblyProcess _process;
    private readonly IServiceProvider _services;
    private bool _loaded;
    private bool _visible;
    private bool _busy;
    private bool _cameraRequested;
    private long _scanGeneration;

    public PickingAssemblyPage(MobilePickingClient client,
        MobileReferenceDataClient references, MobileWarehouseSelection selection,
        IOperationalBarcodeScanner scanner, PickingAssemblyProcess process,
        IServiceProvider services)
    {
        InitializeComponent();
        _client = client;
        _references = references;
        _selection = selection;
        _scanner = scanner;
        _process = process;
        _services = services;
        BindingContext = this;
        CameraScannerView.Configure(scanner);
    }

    public IReadOnlyList<PickingAssemblyQueueRow> AssemblyRows { get; private set; } = [];
    private MobileWarehouseResponse? Warehouse => WarehousePicker.SelectedItem as MobileWarehouseResponse;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        using var measurement = MobilePerformanceDiagnostics.Load("Список сборок");
        _visible = true;
        _scanner.ScanReceived += OnScanReceived;
        CameraButton.IsVisible = _scanner.ActiveSource == BarcodeScanSource.Camera;
        if (!_loaded)
        {
            try
            {
                var warehouses = await _references.GetWarehousesAsync();
                WarehousePicker.IsVisible = warehouses.Count > 1;
                WarehousePicker.ItemsSource = warehouses.ToList();
                var (index, warning) = _selection.Resolve(warehouses);
                if (index >= 0) WarehousePicker.SelectedIndex = index;
                ErrorLabel.Text = warning ?? string.Empty;
                _loaded = true;
            }
            catch (MobileApiException exception) { ErrorLabel.Text = exception.Message; }
            catch (HttpRequestException) { ErrorLabel.Text = "Сервер WMS недоступен."; }
        }
        await RefreshAsync();
        await UpdateCameraAsync();
    }

    protected override void OnDisappearing()
    {
        _visible = false;
        _cameraRequested = false;
        Interlocked.Increment(ref _scanGeneration);
        _scanner.ScanReceived -= OnScanReceived;
        CameraScannerView.Stop();
        base.OnDisappearing();
    }

    private async void OnWarehouseChanged(object? sender, EventArgs e)
    {
        if (Warehouse is { } warehouse) _selection.Select(warehouse.Id);
        await RefreshAsync();
    }

    private async void OnRefreshing(object? sender, EventArgs e)
    {
        await RefreshAsync();
        QueueRefreshView.IsRefreshing = false;
    }

    private async Task RefreshAsync()
    {
        if (_busy || Warehouse is not { } warehouse) return;
        using var measurement = MobilePerformanceDiagnostics.Load("Список сборок");
        SetBusy(true);
        try
        {
            var items = await _client.ListAsync(warehouse.Id);
            AssemblyRows = items.Select(x => new PickingAssemblyQueueRow(
                x.Id, x.Number, x.Status,
                x.Sources.Select(source => new PickingAssemblyQueueSourceRow(
                    string.IsNullOrWhiteSpace(source.Number) ? "без номера" : source.Number,
                    source.Queue, source.ReceiverName, source.DeliveryDirection, source.Comment)).ToArray(),
                x.HasWarning ? "Требуется внимание к документам 1С" : null)).ToArray();
            OnPropertyChanged(nameof(AssemblyRows));
            ErrorLabel.Text = string.Empty;
        }
        catch (MobileApiException exception) { ErrorLabel.Text = exception.Message; }
        catch (HttpRequestException) { ErrorLabel.Text = "Не удалось обновить список сборок."; }
        finally
        {
            SetBusy(false);
            if (Warehouse is { } current && current.Id != warehouse.Id)
                await RefreshAsync();
            await UpdateCameraAsync();
        }
    }

    private void OnScanReceived(object? sender, BarcodeScanEvent scan)
    {
        var generation = Volatile.Read(ref _scanGeneration);
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (_visible && generation == Volatile.Read(ref _scanGeneration))
                await ResolveAsync(scan.Value);
        });
    }

    private async Task ResolveAsync(string barcode)
    {
        if (!_visible || _busy || _process.HasPendingAction
            || Warehouse is not { } warehouse) return;
        SetBusy(true);
        ErrorLabel.Text = string.Empty;
        try
        {
            var resolved = await _client.ResolveAsync(warehouse.Id, barcode);
            if (resolved.Assembly is { } existing)
            {
                await OpenAssemblyAsync(existing);
                return;
            }
            if (resolved.FreeSource is null)
            {
                ErrorLabel.Text = "РО 1С не найден.";
                return;
            }
            var created = await _process.CreateAsync(warehouse.Id, barcode);
            await OpenSourcesAsync(created);
        }
        catch (MobileApiException exception) { ErrorLabel.Text = exception.Message; }
        catch (HttpRequestException)
        {
            ErrorLabel.Text = _process.HasPendingAction
                ? _process.RecoveryMessage
                : "Сервер WMS недоступен. Повторите сканирование.";
        }
        finally { SetBusy(false); await UpdateCameraAsync(); }
    }

    private async void OnAssemblyTapped(object? sender, TappedEventArgs e)
    {
        if (_busy || _process.HasPendingAction || Warehouse is not { } warehouse
            || e.Parameter is not Guid id) return;
        using var measurement = MobilePerformanceDiagnostics.Load("Открытие сборки");
        SetBusy(true);
        try { await OpenAssemblyAsync(await _client.GetAsync(id, warehouse.Id)); }
        catch (MobileApiException exception) { ErrorLabel.Text = exception.Message; }
        catch (HttpRequestException) { ErrorLabel.Text = "Не удалось открыть сборку."; }
        finally { SetBusy(false); }
    }

    private async void OnCreateClicked(object? sender, EventArgs e)
    {
        if (_busy || _process.HasPendingAction || Warehouse is not { } warehouse) return;
        var page = _services.GetRequiredService<PickingSourcesPage>();
        page.ShowForCreation(warehouse.Id, _process);
        await Navigation.PushAsync(page);
    }

    private async void OnRetryClicked(object? sender, EventArgs e)
    {
        if (_busy || !_process.HasPendingAction) return;
        SetBusy(true);
        try { await OpenSourcesAsync(await _process.RetryAsync()); }
        catch (MobileApiException exception) { ErrorLabel.Text = exception.Message; }
        catch (HttpRequestException)
        { ErrorLabel.Text = _process.RecoveryMessage; }
        finally { SetBusy(false); await UpdateCameraAsync(); }
    }

    private Task OpenAssemblyAsync(MobilePickingAssemblyResponse assembly) =>
        Navigation.PushAsync(PickingSectionNavigation.Create(_services, assembly, _process,
            PickingSectionNavigation.DefaultFor(assembly, _selection.CurrentUserId), useSuppliedAssembly: true));

    private async Task OpenSourcesAsync(MobilePickingAssemblyResponse assembly)
    {
        var page = _services.GetRequiredService<PickingSourcesPage>();
        page.Show(assembly, _process);
        await Navigation.PushAsync(page);
    }

    private async void OnCameraClicked(object? sender, EventArgs e)
    {
        if (_busy || Warehouse is null || _scanner.ActiveSource != BarcodeScanSource.Camera)
            return;
        _cameraRequested = !_cameraRequested;
        await UpdateCameraAsync();
    }

    private async Task UpdateCameraAsync()
    {
        CameraButton.Text = _cameraRequested ? "Закрыть камеру" : "Сканировать РО 1С";
        if (_visible && !_busy && !_process.HasPendingAction && _cameraRequested
            && Warehouse is not null && _scanner.ActiveSource == BarcodeScanSource.Camera)
            await CameraScannerView.StartAsync();
        else CameraScannerView.Stop();
    }

    private void SetBusy(bool busy)
    {
        Interlocked.Increment(ref _scanGeneration);
        _busy = busy;
        ProgressIndicator.IsRunning = busy && !QueueRefreshView.IsRefreshing;
        ProgressIndicator.IsVisible = ProgressIndicator.IsRunning;
        RetryButton.IsVisible = !busy && _process.HasPendingAction;
        if (RetryButton.IsVisible) RetryButton.Text = _process.RecoveryButtonText;
        CreateButton.IsEnabled = !busy && !_process.HasPendingAction && Warehouse is not null;
        WarehousePicker.IsEnabled = !busy && !_process.HasPendingAction;
        CameraButton.IsEnabled = !busy && !_process.HasPendingAction && Warehouse is not null;
        NavigationPage.SetHasBackButton(this, !busy && !_process.HasPendingAction);
        if (busy) CameraScannerView.Stop();
    }

    protected override bool OnBackButtonPressed()
    {
        if (!_busy && !_process.HasPendingAction) return base.OnBackButtonPressed();
        ErrorLabel.Text = _busy ? "Дождитесь завершения операции." : _process.RecoveryMessage;
        return true;
    }

}

public sealed record PickingAssemblyQueueRow(
    Guid Id, string Number, MobilePickingAssemblyStatus Status,
    IReadOnlyList<PickingAssemblyQueueSourceRow> Sources, string? WarningText)
{
    public FormattedString Heading => DocumentStatusSymbols.ForPicking(Status).FormatHeading(Number);

    public bool HasDocuments => Sources.Count > 0;
    public bool HasWarning => WarningText is not null;
}

public sealed record PickingAssemblyQueueSourceRow(
    string Number, MobileShippingOrderQueue Queue, string? ReceiverName,
    string? DeliveryDirection, string? Comment)
{
    public string QueueIcon => Queue.GetIcon();
    public string QueueText => Queue.GetDisplayText();

    public string DocumentLine => string.IsNullOrWhiteSpace(DeliveryDirection)
        ? Number : $"{Number} · {DeliveryDirection}";
    public bool HasReceiver => !string.IsNullOrWhiteSpace(ReceiverName);
    public bool HasWarehouseTask => !string.IsNullOrWhiteSpace(Comment);
}
