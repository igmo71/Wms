using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile;

internal static class InventoryTransferDisplay
{
    public static string Expiration(DateOnly? expirationDate) =>
        expirationDate?.ToString("dd.MM.yyyy") ?? "Срок неизвестен";

    public static string Unit(string? description) =>
        string.IsNullOrWhiteSpace(description) ? "—" : description;

    public static string Sku(string name, string code, DateOnly? expirationDate)
    {
        var title = string.IsNullOrWhiteSpace(code) ? name : $"{name} · {code}";
        return $"{title} · {Expiration(expirationDate)}";
    }

    public static string Status(MobileInventoryTransferStatus status) => status switch
    {
        MobileInventoryTransferStatus.Draft => "Черновик",
        MobileInventoryTransferStatus.InProgress => "В работе",
        MobileInventoryTransferStatus.Completed => "Завершено",
        _ => status.ToString()
    };

    public static async Task<MobileDirectTransferSkuResponse?> SelectGroupAsync(Page page,
        IReadOnlyList<MobileDirectTransferSkuResponse> groups)
    {
        if (groups.Count <= 1)
            return groups.SingleOrDefault();

        var choices = groups.Select(x => $"{Expiration(x.ExpirationDate)} · {x.AvailableQuantity:0.###}").ToArray();
        var chosen = await page.DisplayActionSheetAsync("Срок годности", "Отмена", null, choices);
        var index = Array.IndexOf(choices, chosen);
        return index >= 0 ? groups[index] : null;
    }
}
