using Microsoft.Extensions.DependencyInjection;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Scanning;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class StockInformationPage : ContentPage
{
    private readonly MobileStockInformationClient _client;
    private readonly MobileReferenceDataClient _referenceData;
    private readonly MobileWarehouseSelection _warehouseSelection;
    private readonly IOperationalBarcodeScanner _scanner;
    private readonly IServiceProvider _services;
    private CancellationTokenSource? _pageLifetime;
    private MobileStockInformationResponse? _information;
    private bool _warehousesLoaded;
    private bool _busy;
    private int _scanGeneration;

    public StockInformationPage(MobileStockInformationClient client, MobileReferenceDataClient referenceData,
        MobileWarehouseSelection warehouseSelection, IOperationalBarcodeScanner scanner, IServiceProvider services)
    {
        InitializeComponent();
        _client = client;
        _referenceData = referenceData;
        _warehouseSelection = warehouseSelection;
        _scanner = scanner;
        _services = services;
        CameraScannerView.Configure(scanner);
    }

    private MobileWarehouseResponse? Warehouse => WarehousePicker.SelectedItem as MobileWarehouseResponse;
    private bool CanScan => !_busy && _pageLifetime is not null && Warehouse is not null;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_pageLifetime is not null)
            return;

        Interlocked.Increment(ref _scanGeneration);
        var lifetime = new CancellationTokenSource();
        _pageLifetime = lifetime;
        _scanner.ScanReceived += OnScanReceived;
        UpdateControls();
        if (!_warehousesLoaded)
            await LoadWarehousesAsync(lifetime.Token);
    }

    protected override void OnDisappearing()
    {
        Interlocked.Increment(ref _scanGeneration);
        _scanner.ScanReceived -= OnScanReceived;
        CameraScannerView.Stop();
        var lifetime = _pageLifetime;
        _pageLifetime = null;
        lifetime?.Cancel();
        lifetime?.Dispose();
        SetBusy(false);
        base.OnDisappearing();
    }

    private async Task LoadWarehousesAsync(CancellationToken ct)
    {
        SetError(null);
        SetBusy(true);
        try
        {
            var warehouses = await _referenceData.GetWarehousesAsync(ct);
            if (ct.IsCancellationRequested)
                return;

            WarehousePicker.IsVisible = warehouses.Count > 1;
            WarehousePicker.ItemsSource = warehouses.ToList();
            _warehousesLoaded = true;
            var (index, warning) = _warehouseSelection.Resolve(warehouses);
            WarehousePicker.SelectedIndex = index;
            SetError(warning ?? (warehouses.Count == 0 ? "Нет доступных складов." : null));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (MobileApiException exception)
        {
            if (!ct.IsCancellationRequested)
                SetError(exception.Message);
        }
        catch (HttpRequestException)
        {
            if (!ct.IsCancellationRequested)
                SetError("Не удалось загрузить список складов.");
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                SetBusy(false);
        }
    }

    private void OnWarehouseChanged(object? sender, EventArgs e)
    {
        Interlocked.Increment(ref _scanGeneration);
        CameraScannerView.Stop();
        if (Warehouse is { } warehouse)
            _warehouseSelection.Select(warehouse.Id);

        ClearResult();
        SetError(null);
        UpdateControls();
    }

    private async void OnCameraClicked(object? sender, EventArgs e)
    {
        if (!CanScan)
            return;

        ClearResult();
        SetError(null);
        await CameraScannerView.StartAsync();
    }

    private void OnScanReceived(object? sender, BarcodeScanEvent scan)
    {
        var generation = Volatile.Read(ref _scanGeneration);
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (generation == Volatile.Read(ref _scanGeneration))
                await ReadStockAsync(scan.Value);
        });
    }

    private async Task ReadStockAsync(string barcode)
    {
        if (!CanScan || Warehouse is not { } warehouse || _pageLifetime is not { } lifetime)
            return;

        var ct = lifetime.Token;
        CameraScannerView.Stop();
        ClearResult();
        SetError(null);
        SetBusy(true);
        try
        {
            var information = await _client.ReadAsync(warehouse.Id, barcode, ct);
            if (ct.IsCancellationRequested)
                return;

            _information = information;
            ChoicePanel.IsVisible = information.Cell is not null && information.Sku is not null;
            if (!ChoicePanel.IsVisible)
                ShowResult(information.Cell ?? information.Sku, isCell: information.Cell is not null);
            if (information.SkuBarcodeAmbiguous)
                SetError("Штрихкод соответствует нескольким SKU. Показаны остатки ячейки.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (MobileApiException exception)
        {
            if (!ct.IsCancellationRequested)
                SetError(exception.Message);
        }
        catch (HttpRequestException)
        {
            if (!ct.IsCancellationRequested)
                SetError("Не удалось получить остатки. Повторите сканирование.");
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                Interlocked.Increment(ref _scanGeneration);
                SetBusy(false);
            }
        }
    }

    private void OnShowCellClicked(object? sender, EventArgs e) => ShowResult(_information?.Cell, isCell: true);

    private void OnShowSkuClicked(object? sender, EventArgs e) => ShowResult(_information?.Sku, isCell: false);

    private async void OnSkuInfoClicked(object? sender, EventArgs e)
    {
        if (_busy || _pageLifetime is not { } lifetime || Warehouse is not { } warehouse
            || sender is not Button { CommandParameter: StockInformationDisplayRow row } || !row.HasSku)
            return;

        SetBusy(true);
        try
        {
            var page = _services.GetRequiredService<SkuLocationsPage>();
            page.Show(warehouse.Id, row.SkuId, row.Title, row.SkuCode, row.Unit);
            await Navigation.PushAsync(page);
        }
        finally
        {
            if (ReferenceEquals(_pageLifetime, lifetime))
                SetBusy(false);
        }
    }

    private void ShowResult(MobileStockInformationResult? result, bool isCell)
    {
        if (result is null)
            return;

        ResultTitle.Text = isCell
            ? $"Ячейка {Describe(result.Code, result.Name)}"
            : result.Name;
        ResultSkuCodeLabel.Code = isCell ? null : result.Code;
        QuantityLabel.Text = isCell ? "Учётный остаток" : $"Учётный остаток · {UnitName(result.Unit)}";
        ResultRows.ItemsSource = result.Rows.Select(row => new StockInformationDisplayRow(
            isCell ? row.Name : Describe(row.Code, row.Name),
            isCell ? row.Code : null,
            isCell ? $"{row.Quantity:0.###}\n{UnitName(row.Unit)}" : $"{row.Quantity:0.###}",
            isCell ? row.Id : Guid.Empty, row.Unit)).ToArray();
        ResultHeader.IsVisible = true;
        ResultRows.IsVisible = true;
    }

    private void ClearResult()
    {
        _information = null;
        ChoicePanel.IsVisible = false;
        ResultHeader.IsVisible = false;
        ResultRows.IsVisible = false;
        ResultRows.ItemsSource = null;
    }

    private void SetError(string? error)
    {
        ErrorLabel.Text = error;
        ErrorLabel.IsVisible = !string.IsNullOrEmpty(error);
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ProgressIndicator.IsRunning = busy;
        ProgressIndicator.IsVisible = busy;
        UpdateControls();
    }

    private void UpdateControls()
    {
        WarehousePicker.IsEnabled = !_busy;
        CameraButton.IsVisible = CanScan && _scanner.ActiveSource == BarcodeScanSource.Camera;
        InstructionLabel.Text = Warehouse is null ? "Выберите склад для просмотра остатков."
            : _scanner.ActiveSource is null ? "Сканер недоступен."
            : "Отсканируйте штрихкод ячейки или SKU.";
    }

    private static string Describe(string primary, string secondary)
    {
        if (string.IsNullOrWhiteSpace(primary))
            return secondary;
        return string.IsNullOrWhiteSpace(secondary) || primary == secondary ? primary : $"{primary} · {secondary}";
    }

    private static string UnitName(string? unit) => string.IsNullOrWhiteSpace(unit) ? "ед. не указана" : unit;
}

public sealed record StockInformationDisplayRow(string Title, string? SkuCode, string Quantity, Guid SkuId, string? Unit)
{
    public bool HasSku => SkuId != Guid.Empty;
}
