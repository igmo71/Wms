using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile;

public sealed record PickingReplenishmentAction(PickingReplenishmentState State, string Details = "")
{
    public static PickingReplenishmentAction Hidden { get; } = new(PickingReplenishmentState.Hidden);
    public bool IsVisible => State != PickingReplenishmentState.Hidden;
    public bool IsUnavailable => State == PickingReplenishmentState.Unavailable;

    public string Hint => State switch
    {
        PickingReplenishmentState.Ordered => "Подпитка заказана",
        PickingReplenishmentState.InProgress => "Подпитка выполняется",
        PickingReplenishmentState.Ready => "Доступно к отбору",
        PickingReplenishmentState.Unavailable => "Сейчас подпитать нельзя",
        _ => string.Empty
    };

    public Color BackgroundColor => State switch
    {
        PickingReplenishmentState.Ordered => Color.FromArgb("#E9B949"),
        PickingReplenishmentState.InProgress => Color.FromArgb("#E87924"),
        PickingReplenishmentState.Ready => Color.FromArgb("#358A4B"),
        _ => Color.FromArgb("#9E9E9E")
    };

    public static PickingReplenishmentAction ForSku(MobilePickingReplenishmentsResponse? list, Guid skuId, decimal remaining)
    {
        if (list is null || remaining <= 0) return Hidden;
        var tasks = list.Tasks.Where(x => x.SkuId == skuId).ToArray();
        var ordered = tasks.Where(x => x.Status == MobileReplenishmentTaskStatus.Ordered).Sum(x => x.RemainingQuantity);
        var inProgress = tasks.Where(x => x.Status == MobileReplenishmentTaskStatus.InProgress).Sum(x => x.RemainingQuantity);
        var free = list.StockBySku.GetValueOrDefault(skuId)?.FreeStorageQuantity ?? 0;
        var pickable = Math.Min(remaining, list.PickableBySku.GetValueOrDefault(skuId) + free);
        var lack = list.Deficits.FirstOrDefault(x => x.SkuId == skuId)?.Quantity ?? 0;
        var state = pickable >= remaining
            ? tasks.Any(x => x.OrderedQuantity > 0 && x.Status != MobileReplenishmentTaskStatus.Cancelled)
                ? PickingReplenishmentState.Ready : PickingReplenishmentState.Hidden
            : inProgress > 0 ? PickingReplenishmentState.InProgress
            : ordered > 0 ? PickingReplenishmentState.Ordered : PickingReplenishmentState.Unavailable;
        return new(state, $"Доступно к отбору {pickable:0.###}\nЗаказано {ordered:0.###}\n"
            + $"В работе {inProgress:0.###}\nБез покрытия {lack:0.###}");
    }

    public Task ShowAsync(Page page) => page.DisplayAlertAsync("Подпитка", Details, "Закрыть");
}

public enum PickingReplenishmentState
{
    Hidden, Ordered, InProgress, Ready, Unavailable
}
