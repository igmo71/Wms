using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Scanning;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class InventoryTransferPage : ContentPage
{
    private readonly MobileInventoryTransferClient _transfers;
    private readonly MobileReferenceDataClient _reference;
    private readonly MobileWarehouseSelection _warehouseSelection;
    private readonly IOperationalBarcodeScanner _scanner;
    private readonly IServiceProvider _services;
    private readonly List<InventoryTransferQuantityRow> _rows = [];
    private MobileInventoryTransferSource? _source;
    private MobileStorageLocationResponse? _destination;
    private MobileConfirmInventoryTransferRequest? _pending;
    private string? _sourceCode;
    private bool _visible;
    private bool _busy;
    private bool _refreshRequired;
    private long _scanGeneration;

    public InventoryTransferPage(MobileInventoryTransferClient transfers, MobileReferenceDataClient reference,
        MobileWarehouseSelection warehouseSelection, IOperationalBarcodeScanner scanner, IServiceProvider services)
    {
        InitializeComponent();
        _transfers = transfers;
        _reference = reference;
        _warehouseSelection = warehouseSelection;
        _scanner = scanner;
        _services = services;
        CameraScannerView.Configure(scanner);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _visible = true;
        _scanner.ScanReceived += OnScanReceived;
        if (WarehousePicker.ItemsSource is null)
        {
            await RunAsync(async () =>
            {
                var warehouses = await _reference.GetWarehousesAsync();
                WarehousePicker.IsVisible = warehouses.Count > 1;
                WarehousePicker.ItemsSource = warehouses.ToList();
                var (index, warning) = _warehouseSelection.Resolve(warehouses);
                var saved = _transfers.Pending;
                if (saved is not null && saved.UserId == _warehouseSelection.CurrentUserId)
                {
                    var pendingIndex = warehouses.ToList().FindIndex(x => x.Id == saved.Request.WarehouseId);
                    if (pendingIndex >= 0)
                    {
                        index = pendingIndex;
                        warning = "Результат не получен. Повторите подтверждение.";
                        ApplySource(saved.Source, saved.SourceCode);
                        _destination = saved.Destination;
                        _pending = saved.Request;
                        foreach (var row in _rows)
                            row.QuantityText = Format(saved.Request.Lines.FirstOrDefault(x =>
                                x.SkuId == row.Group.SkuId && x.ExpirationDate == row.Group.ExpirationDate)?.Quantity ?? 0m);
                    }
                }
                WarehousePicker.SelectedIndex = index;
                ErrorLabel.Text = warning ?? string.Empty;
            });
        }
        else
            await UpdateAsync();
    }

    protected override void OnDisappearing()
    {
        _visible = false;
        Interlocked.Increment(ref _scanGeneration);
        _scanner.ScanReceived -= OnScanReceived;
        CameraScannerView.Stop();
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed()
    {
        if (_pending is null && !_busy)
            return base.OnBackButtonPressed();

        ErrorLabel.Text = "Дождитесь результата или повторите подтверждение.";
        return true;
    }

    private async void OnWarehouseChanged(object? sender, EventArgs e)
    {
        if (WarehousePicker.SelectedItem is MobileWarehouseResponse warehouse)
            _warehouseSelection.Select(warehouse.Id);
        if (!_busy)
            await ResetAsync();
    }

    private void OnScanReceived(object? sender, BarcodeScanEvent e)
    {
        var generation = Volatile.Read(ref _scanGeneration);
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (_visible && generation == Volatile.Read(ref _scanGeneration))
                await ScanAsync(e.Value);
        });
    }

    private async Task ScanAsync(string code)
    {
        if (!_visible || _busy || _pending is not null || _destination is not null || _refreshRequired
            || WarehousePicker.SelectedItem is not MobileWarehouseResponse warehouse)
            return;

        if (_source is null)
        {
            StatusLabel.Text = string.Empty;
            await RunAsync(async () => ApplySource(await _transfers.GetSourceAsync(warehouse.Id, code), code));
            return;
        }

        if (!_rows.Any(x => x.Group.AvailableQuantity > 0))
            return;
        await RunAsync(async () =>
        {
            var destination = await _reference.ResolveStorageLocationAsync(code, warehouse.Id,
                MobileStorageLocationContext.TransferCell);
            if (destination.Id == _source!.LocationId)
            {
                ErrorLabel.Text = "Отсканируйте ячейку, отличную от исходной.";
                return;
            }

            _destination = destination;
        });
    }

    private void ApplySource(MobileInventoryTransferSource source, string code)
    {
        _source = source;
        _sourceCode = code;
        _refreshRequired = false;
        _rows.Clear();
        var cards = new List<InventoryTransferSkuCard>();
        foreach (var sku in source.Groups.GroupBy(x => x.SkuId))
        {
            var first = sku.First();
            var groups = sku.Select(group => new InventoryTransferQuantityRow(group,
                Format(group.AvailableQuantity))).ToArray();
            _rows.AddRange(groups);
            cards.Add(new(first.SkuId, first.SkuName, first.SkuCode, first.BaseUnit, groups));
        }
        BindableLayout.SetItemsSource(StockCards, cards);

        if (!_rows.Any(x => x.Group.AvailableQuantity > 0))
            ErrorLabel.Text = "В исходной ячейке нет доступного остатка.";
    }

    private async void OnSkuInfoClicked(object? sender, EventArgs e)
    {
        if (_busy || _pending is not null
            || WarehousePicker.SelectedItem is not MobileWarehouseResponse warehouse
            || sender is not Button { BindingContext: InventoryTransferSkuCard sku })
            return;

        var page = _services.GetRequiredService<SkuLocationsPage>();
        page.Show(warehouse.Id, sku.SkuId, sku.SkuName, sku.SkuCode, sku.BaseUnit);
        await Navigation.PushAsync(page);
    }

    private async void OnConfirmClicked(object? sender, EventArgs e)
    {
        if (_busy || _source is null || _destination is null || _refreshRequired
            || WarehousePicker.SelectedItem is not MobileWarehouseResponse warehouse)
            return;

        if (_pending is null)
        {
            var lines = new List<MobileInventoryTransferLine>();
            foreach (var row in _rows)
            {
                var group = row.Group;
                if (!decimal.TryParse(row.QuantityText?.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out var quantity)
                    || quantity < 0 || decimal.Round(quantity, 3) != quantity || quantity > group.AvailableQuantity)
                {
                    ErrorLabel.Text = $"Проверьте количество для «{group.SkuName}» в пределах доступного остатка.";
                    row.Input?.Focus();
                    return;
                }
                if (quantity > 0)
                    lines.Add(new(group.SkuId, group.ExpirationDate, quantity));
            }
            if (lines.Count == 0)
            {
                ErrorLabel.Text = "Укажите количество хотя бы для одной группы.";
                return;
            }

            _pending = new(Guid.NewGuid(), warehouse.Id, _source.LocationId, _source.Version, _destination.Id, lines);
            if (_warehouseSelection.CurrentUserId is { } userId)
                _transfers.Pending = new(userId, _pending, _source, _sourceCode!, _destination);
        }

        await RunAsync(async () =>
        {
            try
            {
                var result = await _transfers.ConfirmAsync(_pending!);
                ForgetPending();
                Clear();
                StatusLabel.Text = $"Перемещение №{result.Number} проведено.";
            }
            catch (MobileApiException e) when ((int)e.StatusCode is 400 or 404 or 409 or 422)
            {
                ForgetPending();
                _pending = null;
                _refreshRequired = e.Code != MobileProblemCodes.TransferDestinationRejected;
                ErrorLabel.Text = e.Message;
            }
        });
    }

    private async void OnRefreshSourceClicked(object? sender, EventArgs e)
    {
        if (_busy || _pending is not null || _sourceCode is not { } code
            || WarehousePicker.SelectedItem is not MobileWarehouseResponse warehouse)
            return;

        var entered = _rows.ToDictionary(x => (x.Group.SkuId, x.Group.ExpirationDate), x => x.QuantityText);
        await RunAsync(async () =>
        {
            ApplySource(await _transfers.GetSourceAsync(warehouse.Id, code), code);
            foreach (var row in _rows)
            {
                var group = row.Group;
                var old = entered.GetValueOrDefault((group.SkuId, group.ExpirationDate));
                row.QuantityText = decimal.TryParse(old?.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var value)
                    ? Format(Math.Clamp(value, 0, group.AvailableQuantity))
                    : "0";
            }
        });
    }

    private async void OnChangeDestinationClicked(object? sender, EventArgs e)
    {
        if (_busy || _pending is not null)
            return;

        _destination = null;
        ErrorLabel.Text = string.Empty;
        await UpdateAsync();
    }

    private async void OnResetClicked(object? sender, EventArgs e) => await ResetAsync();

    private async Task ResetAsync()
    {
        if (_pending is not null || _busy)
            return;
        Clear();
        StatusLabel.Text = string.Empty;
        ErrorLabel.Text = string.Empty;
        await UpdateAsync();
    }

    private void ForgetPending()
    {
        if (_transfers.Pending?.Request.ClientRequestId == _pending?.ClientRequestId)
            _transfers.Pending = null;
    }

    private void Clear()
    {
        _pending = null;
        _source = null;
        _sourceCode = null;
        _destination = null;
        _refreshRequired = false;
        _rows.Clear();
        BindableLayout.SetItemsSource(StockCards, null);
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy)
            return;
        _busy = true;
        ErrorLabel.Text = string.Empty;
        UpdateControls();
        CameraScannerView.Stop();
        try
        {
            await action();
        }
        catch (MobileApiException e)
        {
            ErrorLabel.Text = _pending is null ? e.Message : $"{e.Message} Повторите подтверждение.";
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
        {
            ErrorLabel.Text = _pending is null ? "Не удалось получить ответ WMS." : "Результат не получен. Повторите подтверждение.";
        }
        finally
        {
            _busy = false;
            await UpdateAsync();
        }
    }

    private void UpdateControls()
    {
        WarehousePicker.IsEnabled = !_busy && _pending is null;
        ProgressIndicator.IsRunning = ProgressIndicator.IsVisible = _busy;
        StockCards.IsEnabled = !_busy && _pending is null;
        ChangeDestinationButton.IsVisible = _destination is not null && _pending is null;
        ChangeDestinationButton.IsEnabled = !_busy;
        ResetButton.IsVisible = _source is not null && _pending is null;
        ResetButton.IsEnabled = !_busy;
        RefreshSourceButton.IsVisible = _refreshRequired && _source is not null;
        RefreshSourceButton.IsEnabled = !_busy;
        ConfirmButton.IsVisible = _destination is not null && !_refreshRequired;
        ConfirmButton.IsEnabled = !_busy;
        ConfirmButton.Text = _pending is null ? "Переместить" : "Повторить подтверждение";
        RouteCard.IsVisible = _source is not null;
        SourceLabel.Text = _source?.Address;
        DestinationRow.IsVisible = _destination is not null;
        DestinationLabel.Text = _destination?.Address;
        InstructionLabel.Text = WarehousePicker.SelectedItem is null ? "Выберите склад."
            : _source is null ? "Отсканируйте исходную ячейку."
            : _refreshRequired ? "Обновите содержимое ячейки перед подтверждением."
            : _destination is null ? "Отсканируйте ячейку назначения."
            : "Проверьте и подтвердите перемещение.";
    }

    private async Task UpdateAsync()
    {
        UpdateControls();
        if (_visible && !_busy && !_refreshRequired && _destination is null
            && WarehousePicker.SelectedItem is not null
            && (_source is null || _rows.Any(x => x.Group.AvailableQuantity > 0))
            && _scanner.ActiveSource == BarcodeScanSource.Camera)
            await CameraScannerView.StartAsync();
        else
            CameraScannerView.Stop();
    }

    private void OnQuantityContextChanged(object? sender, EventArgs e)
    {
        if (sender is Entry { BindingContext: InventoryTransferQuantityRow row } entry)
            row.Input = entry;
    }

    private static string Format(decimal quantity) => quantity.ToString("0.###", CultureInfo.CurrentCulture);
}

public sealed record InventoryTransferSkuCard(Guid SkuId, string SkuName, string? SkuCode, string? BaseUnit,
    IReadOnlyList<InventoryTransferQuantityRow> Groups)
{
    public string Unit => BaseUnit ?? "Ед. изм. не указана";
}

public sealed class InventoryTransferQuantityRow(MobileInventoryTransferStockGroup group, string quantityText)
    : BindableObject
{
    private string? _quantityText = quantityText;

    internal MobileInventoryTransferStockGroup Group { get; } = group;
    internal Entry? Input { get; set; }
    public decimal AvailableQuantity => Group.AvailableQuantity;
    public bool CanEdit => Group.AvailableQuantity > 0;
    public string ExpirationText => $"Срок {Group.ExpirationDate?.ToString("dd.MM.yyyy") ?? "не указан"}";
    public string AccountingText => $"Остаток {Group.AccountingQuantity:0.###}";
    public string AvailableText => $"Доступно {Group.AvailableQuantity:0.###}";
    public string QuantityDescription => $"К переносу. {Group.SkuName}. {ExpirationText}.";

    public string? QuantityText
    {
        get => _quantityText;
        set
        {
            if (_quantityText == value)
                return;
            _quantityText = value;
            OnPropertyChanged();
        }
    }
}
