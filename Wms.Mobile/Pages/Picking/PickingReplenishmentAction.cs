using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile;

public sealed record PickingReplenishmentAction(PickingReplenishmentState State, string Details = "",
    string? Number = null, bool HasRemainingPick = true)
{
    public static PickingReplenishmentAction Hidden { get; } = new(PickingReplenishmentState.Hidden);
    public bool IsVisible => State != PickingReplenishmentState.Hidden;
    public bool HasNumber => !string.IsNullOrWhiteSpace(Number);
    public FormattedString FormattedNumber => ReplenishmentNumberText.Format(Number, 12);

    private string StatusText => State switch
    {
        PickingReplenishmentState.Ordered => "Подпитка заказана",
        PickingReplenishmentState.InProgress => "Подпитка выполняется",
        PickingReplenishmentState.Ready => HasRemainingPick ? "Доступно к отбору" : "Подпитка выполнена",
        PickingReplenishmentState.Unavailable => "Сейчас подпитать нельзя",
        _ => string.Empty
    };

    public string Hint => HasNumber ? $"{StatusText} · {Number}" : StatusText;

    public Color BackgroundColor => State switch
    {
        PickingReplenishmentState.Ordered => Color.FromArgb("#93C5FD"),
        PickingReplenishmentState.InProgress => Color.FromArgb("#E9B949"),
        PickingReplenishmentState.Ready => Color.FromArgb("#358A4B"),
        _ => Color.FromArgb("#9E9E9E")
    };

    public static PickingReplenishmentAction ForSku(MobilePickingReplenishmentsResponse? list, Guid skuId,
        decimal remaining, bool retainCovered = false)
    {
        if (list is null || (remaining <= 0 && !retainCovered)) return Hidden;
        remaining = Math.Max(0, remaining);
        var free = list.StockBySku.GetValueOrDefault(skuId)?.FreeStorageQuantity;
        if (remaining > 0 && free is null) return Hidden;
        var pickable = Math.Min(remaining, list.PickableBySku.GetValueOrDefault(skuId) + (free ?? 0));
        var reference = list.ReplenishmentBySku.GetValueOrDefault(skuId);
        var task = pickable < remaining ? reference?.CurrentTask : reference?.CoveredTask;
        var state = pickable >= remaining
            ? task is null ? PickingReplenishmentState.Hidden : PickingReplenishmentState.Ready
            : task?.Status switch
            {
                MobileReplenishmentTaskStatus.Ordered => PickingReplenishmentState.Ordered,
                MobileReplenishmentTaskStatus.InProgress => PickingReplenishmentState.InProgress,
                _ => PickingReplenishmentState.Unavailable
            };
        if (state == PickingReplenishmentState.Hidden) return Hidden;

        var tasks = list.Tasks.Where(x => x.SkuId == skuId).ToArray();
        var ordered = tasks.Where(x => x.Status == MobileReplenishmentTaskStatus.Ordered).Sum(x => x.RemainingQuantity);
        var inProgress = tasks.Where(x => x.Status == MobileReplenishmentTaskStatus.InProgress).Sum(x => x.RemainingQuantity);
        var lack = list.Deficits.FirstOrDefault(x => x.SkuId == skuId)?.Quantity ?? 0;
        var details = $"Доступно к отбору {pickable:0.###}\nЗаказано {ordered:0.###}\n"
            + $"В работе {inProgress:0.###}\nБез покрытия {lack:0.###}";
        if (pickable < remaining && task is not null && !tasks.Any(x => x.Id == task.Id && x.RemainingQuantity > 0))
            details += "\nОжидается результат общей подпитки.";
        return new(state, details, state == PickingReplenishmentState.Unavailable ? null : task?.Number,
            HasRemainingPick: remaining > 0);
    }

    public Task ShowAsync(Page page, bool historical = false) => page.DisplayAlertAsync(
        HasNumber ? $"Подпитка · {Number}" : "Подпитка",
        (historical ? "На момент закрытия\n" : string.Empty) + $"{StatusText}\n{Details}", "Закрыть");
}

public enum PickingReplenishmentState
{
    Hidden, Ordered, InProgress, Ready, Unavailable
}
