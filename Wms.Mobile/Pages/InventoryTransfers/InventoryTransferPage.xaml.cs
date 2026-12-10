using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Scanning;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class InventoryTransferPage : ContentPage
{
    private readonly MobileInventoryTransferClient _transferClient;
    private readonly MobileReferenceDataClient _referenceDataClient;
    private readonly MobileWarehouseSelection _warehouseSelection;
    private readonly IOperationalBarcodeScanner _scanner;
    private bool _warehousesLoaded;
    private bool _busy;
    private Guid? _pendingCreateRequestId;
    private Guid? _pendingCreateWarehouseId;
    private MobileInventoryTransferMode? _pendingCreateMode;

    public InventoryTransferPage(
        MobileInventoryTransferClient transferClient,
        MobileReferenceDataClient referenceDataClient,
        MobileWarehouseSelection warehouseSelection,
        IOperationalBarcodeScanner scanner)
    {
        InitializeComponent();
        _transferClient = transferClient;
        _referenceDataClient = referenceDataClient;
        _warehouseSelection = warehouseSelection;
        _scanner = scanner;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshAsync();
    }

    private async Task LoadWarehousesAsync()
    {
        var warehouses = await _referenceDataClient.GetWarehousesAsync();
        WarehousePicker.ItemsSource = warehouses.ToList();
        var (index, warning) = _warehouseSelection.Resolve(warehouses);
        WarehousePicker.SelectedIndex = index;
        if (warning is not null)
            ErrorLabel.Text = warning;
        _warehousesLoaded = true;
    }

    private async void OnWarehouseChanged(object? sender, EventArgs e)
    {
        if (WarehousePicker.SelectedItem is MobileWarehouseResponse warehouse)
            _warehouseSelection.Select(warehouse.Id);

        await RefreshAsync();
    }

    private async void OnRefreshing(object? sender, EventArgs e)
    {
        try
        {
            await RefreshAsync();
        }
        finally
        {
            TransfersRefreshView.IsRefreshing = false;
        }
    }

    private async void OnCreateDirectClicked(object? sender, EventArgs e) =>
        await OpenAsync(MobileInventoryTransferMode.Direct);

    private async void OnOpenTransitClicked(object? sender, EventArgs e) =>
        await OpenAsync(MobileInventoryTransferMode.Transit);

    private async Task OpenAsync(MobileInventoryTransferMode mode)
    {
        if (_busy || (_pendingCreateMode is { } pendingMode && pendingMode != mode))
            return;
        if (WarehousePicker.SelectedItem is not MobileWarehouseResponse selectedWarehouse)
        {
            ErrorLabel.Text = "Выберите склад.";
            return;
        }

        var warehouseId = _pendingCreateWarehouseId ?? selectedWarehouse.Id;
        _pendingCreateRequestId ??= Guid.NewGuid();
        _pendingCreateWarehouseId ??= warehouseId;
        _pendingCreateMode ??= mode;

        SetBusy(true);
        ErrorLabel.Text = string.Empty;

        try
        {
            var transfer = await _transferClient.CreateAsync(
                warehouseId,
                _pendingCreateRequestId.Value, mode);
            ClearPendingCreate();
            await OpenTransferAsync(transfer);
        }
        catch (MobileApiException exception)
        {
            ClearPendingCreate();
            ErrorLabel.Text = exception.Message;
        }
        catch (HttpRequestException)
        {
            ErrorLabel.Text = "Ответ сервера не получен. Нажмите «Повторить».";
            var button = mode == MobileInventoryTransferMode.Direct ? NewDirectTransferButton : TransitButton;
            button.Text = "Повторить";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task RefreshAsync()
    {
        if (_busy)
            return;

        SetBusy(true);
        ErrorLabel.Text = string.Empty;

        try
        {
            if (!_warehousesLoaded)
                await LoadWarehousesAsync();
            if (WarehousePicker.SelectedItem is not MobileWarehouseResponse warehouse)
            {
                TransfersView.ItemsSource = null;
                return;
            }

            var transfers = await _transferClient.GetListAsync(warehouse.Id);
            TransfersView.ItemsSource = transfers.Select(x => new TransferListItem(
                x,
                x.Number,
                x.Date.ToString("dd.MM.yyyy"),
                DocumentStatusSymbols.ForTransfer(x.Status).Format(),
                x.Mode == MobileInventoryTransferMode.Direct ? "Напрямую" : "Через транзит"))
                .ToList();
        }
        catch (MobileApiException exception)
        {
            ErrorLabel.Text = exception.Message;
            TransfersView.ItemsSource = null;
        }
        catch (HttpRequestException)
        {
            ErrorLabel.Text = "Сервер WMS недоступен.";
            TransfersView.ItemsSource = null;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool isBusy)
    {
        _busy = isBusy;
        ProgressIndicator.IsRunning = isBusy && !TransfersRefreshView.IsRefreshing;
        ProgressIndicator.IsVisible = ProgressIndicator.IsRunning;
        WarehousePicker.IsEnabled = !isBusy && _pendingCreateRequestId is null;
        NewDirectTransferButton.IsEnabled = !isBusy && _pendingCreateMode is null or MobileInventoryTransferMode.Direct;
        TransitButton.IsEnabled = !isBusy && _pendingCreateMode is null or MobileInventoryTransferMode.Transit;
    }

    private void ClearPendingCreate()
    {
        _pendingCreateRequestId = null;
        _pendingCreateWarehouseId = null;
        _pendingCreateMode = null;
        NewDirectTransferButton.Text = "Напрямую";
        TransitButton.Text = "Через транзит";
    }

    private async void OnTransferTapped(object? sender, TappedEventArgs e)
    {
        if (_busy || e.Parameter is not MobileInventoryTransferSummaryResponse transfer)
            return;

        SetBusy(true);
        try
        {
            await OpenTransferAsync(transfer);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private Task OpenTransferAsync(MobileInventoryTransferSummaryResponse transfer) =>
        Navigation.PushAsync(new InventoryTransferDetailsPage(
            _transferClient,
            _referenceDataClient,
            _scanner,
            transfer));

    private sealed record TransferListItem(
        MobileInventoryTransferSummaryResponse Transfer,
        string Number,
        string Date,
        FormattedString Status,
        string Context);
}
