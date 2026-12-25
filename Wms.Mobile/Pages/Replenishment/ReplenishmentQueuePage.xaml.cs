using Microsoft.Extensions.DependencyInjection;
using Wms.Contracts.Mobile.V1;
using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class ReplenishmentQueuePage : ContentPage
{
    private readonly MobileReplenishmentClient _client;
    private readonly MobileReferenceDataClient _references;
    private readonly MobileWarehouseSelection _selection;
    private readonly IServiceProvider _services;
    private bool _loaded;
    private bool _busy;
    private bool _returningFromSkuInfo;

    public ReplenishmentQueuePage(MobileReplenishmentClient client,
        MobileReferenceDataClient references, MobileWarehouseSelection selection,
        IServiceProvider services)
    {
        InitializeComponent();
        _client = client;
        _references = references;
        _selection = selection;
        _services = services;
        BindingContext = this;
    }

    public IReadOnlyList<ReplenishmentQueueRow> TaskRows { get; private set; } = [];
    private MobileWarehouseResponse? Warehouse =>
        WarehousePicker.SelectedItem as MobileWarehouseResponse;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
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
        if (_returningFromSkuInfo)
            _returningFromSkuInfo = false;
        else
            await RefreshAsync();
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
        SetBusy(true);
        try
        {
            var tasks = await _client.QueueAsync(warehouse.Id);
            TaskRows = tasks.Select(x => new ReplenishmentQueueRow(x.Id, x.SkuId, x.Number,
                string.Join(", ", x.AssemblyNumbers), x.SkuName ?? x.SkuCode ?? x.SkuId.ToString(), x.SkuCode,
                x.PriorityQueue, x.OrderedQuantity, x.TransferredQuantity, x.RemainingQuantity,
                x.Status, x.AssigneeDisplayName,
                string.IsNullOrWhiteSpace(x.RecommendedSourceName)
                    ? x.RecommendedSourceCode : x.RecommendedSourceName,
                string.IsNullOrWhiteSpace(x.RecommendedDestinationName)
                    ? x.RecommendedDestinationCode : x.RecommendedDestinationName)).ToArray();
            OnPropertyChanged(nameof(TaskRows));
            EmptyLabel.IsVisible = TaskRows.Count == 0;
            ErrorLabel.Text = string.Empty;
        }
        catch (MobileApiException exception) { ErrorLabel.Text = exception.Message; }
        catch (HttpRequestException) { ErrorLabel.Text = "Не удалось обновить очередь Подпитки."; }
        finally
        {
            SetBusy(false);
            if (Warehouse is { } current && current.Id != warehouse.Id)
                await RefreshAsync();
        }
    }

    private async void OnTaskTapped(object? sender, TappedEventArgs e)
    {
        if (_busy || _returningFromSkuInfo || Warehouse is not { } warehouse || e.Parameter is not Guid id) return;
        var page = _services.GetRequiredService<ReplenishmentTaskPage>();
        page.Show(id, warehouse.Id);
        await Navigation.PushAsync(page);
    }

    private async void OnSkuInfoClicked(object? sender, EventArgs e)
    {
        if (_busy || _returningFromSkuInfo || Warehouse is not { } warehouse
            || sender is not Button { BindingContext: ReplenishmentQueueRow row }) return;
        var page = _services.GetRequiredService<SkuLocationsPage>();
        page.Show(warehouse.Id, row.SkuId, row.SkuName, row.SkuCode);
        _returningFromSkuInfo = true;
        await Navigation.PushAsync(page);
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ProgressIndicator.IsRunning = busy;
        ProgressIndicator.IsVisible = busy;
        WarehousePicker.IsEnabled = !busy;
        TaskCards.IsEnabled = !busy;
    }
}

public sealed record ReplenishmentQueueRow(Guid Id, Guid SkuId, string Number, string AssemblyNumbers, string SkuName, string? SkuCode,
    string Priority, decimal Ordered, decimal Transferred, decimal Remaining,
    MobileReplenishmentTaskStatus Status, string? AssigneeDisplayName,
    string? Source, string? Destination)
{
    public FormattedString FormattedNumber => ReplenishmentNumberText.Format(Number, 13, FontAttributes.Bold);

    public string PriorityIcon => Enum.TryParse<MobileShippingOrderQueue>(Priority, out var queue)
        ? queue.GetIcon() : MobileShippingOrderQueue.Unknown.GetIcon();

    public string PriorityText => Priority switch
    {
        "LiveQueue" => "Живая очередь",
        "CollectByDate" => "К дате",
        "OwnDelivery" => "Самовывоз",
        _ => "Не указан"
    };
    public bool HasAssemblyNumbers => !string.IsNullOrWhiteSpace(AssemblyNumbers);
    public string AssemblyNumbersText => $"Сборки {AssemblyNumbers}";
    public string ProgressText => $"Заказано {Ordered:0.###} · Перенесено {Transferred:0.###} · Осталось {Remaining:0.###}";
    public string SourceAddress => Source ?? "выбрать по скану";
    public string DestinationAddress => Destination ?? "выбрать по скану";
    public FormattedString State => DocumentStatusSymbols.ForReplenishment(Status)
        .Format(Status == MobileReplenishmentTaskStatus.Ordered ? "Ожидает начала" : null);
    public string? OperatorText => Status == MobileReplenishmentTaskStatus.InProgress ? AssigneeDisplayName : null;
}
