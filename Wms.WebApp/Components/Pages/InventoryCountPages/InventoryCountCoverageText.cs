using Wms.Application.Reports;

namespace Wms.WebApp.Components.Pages.InventoryCountPages;

internal static class InventoryCountCoverageText
{
    public static string DraftActivity(InventoryCountCoverageDraft draft, Func<DateTimeOffset?, string> formatDate) =>
        $"Открыт {formatDate(draft.OpenedAtUtc)} · последнее действие {formatDate(draft.LastActionAtUtc)} · {draft.LastActionBy}";

    public static string Shortage(InventoryCountCoverageShortage shortage) =>
        $"Неразрешённая недостача: {shortage.SkuName} ({shortage.ExpirationDate?.ToString("dd.MM.yyyy") ?? "без срока"}) — {shortage.Quantity:0.###} {shortage.Unit ?? "ед."}";

    public static IEnumerable<string> StatusLines(InventoryCountCoverageRow row, Func<DateTimeOffset?, string> formatDate)
    {
        if (row.Draft is { } draft)
            yield return $"Черновик №{draft.Number}. {DraftActivity(draft, formatDate)}";
        if (row.OtherHoldReason is { } hold)
            yield return $"Удержание: {hold}";
        foreach (var shortage in row.Shortages)
            yield return Shortage(shortage);
        if (row.Draft is null && !row.HasBlocker)
            yield return "Доступна";
    }
}
