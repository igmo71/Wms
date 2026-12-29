using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile;

public partial class OrderProgressView : ContentView
{
    public OrderProgressView() => InitializeComponent();

    internal void SetPickingReceivers(IReadOnlyList<MobilePickingSourceResponse> sources)
    {
        var receivers = sources.Select(x => x.ReceiverName?.Trim()).OfType<string>()
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => new OrderProgressCounterparty(name, "Получатель"))
            .ToArray();
        SetCounterparties(receivers);
    }

    internal void SetPickingProgress(int picked, int total) =>
        SetProgress(picked, total, $"Полностью отобрано {picked} из {total} SKU");

    internal void ShowReceivingOrder(MobileReceivingWorkOrderResponse order)
    {
        SetCounterparties(string.IsNullOrWhiteSpace(order.SenderName)
            ? [] : [new OrderProgressCounterparty(order.SenderName.Trim(), "Отправитель")]);
        var current = order.Items.Where(item => item.IsCurrent);
        var total = current.Count();
        var recorded = current.Count(item => item.FactQuantity.HasValue);
        SetProgress(recorded, total, $"Проверено {recorded} из {total} SKU");
    }

    private void SetCounterparties(IReadOnlyList<OrderProgressCounterparty> counterparties)
    {
        BindableLayout.SetItemsSource(CounterpartyList, counterparties);
        CounterpartyList.IsVisible = counterparties.Count > 0;
        IsVisible = CounterpartyList.IsVisible || ProgressRow.IsVisible;
    }

    private void SetProgress(int completed, int total, string description)
    {
        ProgressRow.IsVisible = total > 0;
        if (total > 0)
        {
            OrderProgressBar.Progress = (double)completed / total;
            OrderProgressLabel.Text = $"{completed}/{total}";
            SemanticProperties.SetDescription(OrderProgressLabel, description);
        }
        IsVisible = CounterpartyList.IsVisible || ProgressRow.IsVisible;
    }
}

public sealed record OrderProgressCounterparty(string Name, string Role);
