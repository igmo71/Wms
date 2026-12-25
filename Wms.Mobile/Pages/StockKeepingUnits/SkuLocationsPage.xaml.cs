using System.Globalization;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class SkuLocationsPage : ContentPage
{
    private readonly MobileStockAvailabilityClient _client;
    private Guid _warehouseId;
    private Guid _skuId;
    private bool _busy;
    private bool _fromPicking;

    public SkuLocationsPage(MobileStockAvailabilityClient client)
    {
        InitializeComponent();
        _client = client;
        BindingContext = this;
    }

    public IReadOnlyList<SkuLocationRow> Locations { get; private set; } = [];

    public void Show(Guid warehouseId, Guid skuId, string? skuName, string? skuCode,
        string? unit = null, bool fromPicking = false)
    {
        _warehouseId = warehouseId;
        _skuId = skuId;
        _fromPicking = fromPicking;
        SkuNameLabel.Text = skuName ?? skuId.ToString();
        SkuCodeLabel.Code = skuCode;
        UnitLabel.Text = string.IsNullOrWhiteSpace(unit)
            ? "Ед. изм. неизвестна" : $"Ед. изм.: {unit}";
        Locations = [];
        OnPropertyChanged(nameof(Locations));
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshAsync();
    }

    private async void OnRefreshing(object? sender, EventArgs e)
    {
        await RefreshAsync();
        LocationsRefreshView.IsRefreshing = false;
    }

    private async Task RefreshAsync()
    {
        if (_busy || _warehouseId == Guid.Empty || _skuId == Guid.Empty) return;
        _busy = true;
        ProgressIndicator.IsRunning = true;
        ProgressIndicator.IsVisible = true;
        ErrorLabel.Text = string.Empty;
        try
        {
            var response = await _client.GetAsync(_warehouseId, _skuId);
            if (response.WarehouseId != _warehouseId || response.SkuId != _skuId
                || response.Locations is null)
                throw new HttpRequestException("Сервер вернул остатки другого SKU или склада.");
            Locations = response.Locations.Select(x =>
            {
                var address = string.IsNullOrWhiteSpace(x.LocationName) ? x.LocationCode : x.LocationName;
                var expiration = x.ExpirationDate?.ToString("dd.MM.yyyy") ?? "Срок не указан";
                var accounting = x.AccountingQuantity.ToString("0.###", CultureInfo.CurrentCulture);
                if (_fromPicking && x.IsReceiving)
                    return new SkuLocationRow(address, $"Приёмка · {expiration}",
                        $"Учёт {accounting}", string.Empty, false);

                var available = x.AvailableQuantity.ToString("0.###", CultureInfo.CurrentCulture);
                var differs = x.AccountingQuantity != x.AvailableQuantity;
                return new SkuLocationRow(address, expiration,
                    $"Доступно {available}", differs ? $"Учёт {accounting}" : string.Empty, differs);
            }).ToArray();
            OnPropertyChanged(nameof(Locations));
            EmptyLabel.IsVisible = Locations.Count == 0;
        }
        catch (MobileApiException exception) { ErrorLabel.Text = exception.Message; }
        catch (HttpRequestException) { ErrorLabel.Text = "Не удалось загрузить остатки SKU."; }
        finally
        {
            _busy = false;
            ProgressIndicator.IsRunning = ProgressIndicator.IsVisible = false;
        }
    }
}

public sealed record SkuLocationRow(string LocationAddress, string ExpirationText,
    string AvailableText, string AccountingText, bool HasDifferentAccounting);
