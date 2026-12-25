namespace Wms.Mobile;

internal static class PickingQuantityText
{
    public static FormattedString Format(string quantityText, string? unit)
    {
        var result = new FormattedString();
        result.Spans.Add(new Span { Text = quantityText + " " });
        var unitSpan = new Span { Text = string.IsNullOrWhiteSpace(unit) ? "—" : unit };
        var background = (unit ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant() switch
        {
            "кг" or "килограмм" or "килограммы" or "килограммов"
                or "шт" or "штука" or "штуки" or "штук" => Color.FromArgb("#FFDAD6"),
            "уп" or "упак" or "упаковка" or "упаковки" or "упаковок" => Color.FromArgb("#D6EED8"),
            _ => null
        };
        if (background is not null)
        {
            unitSpan.BackgroundColor = background;
            unitSpan.TextColor = Color.FromArgb("#202124");
            unitSpan.FontAttributes = FontAttributes.Bold;
        }
        result.Spans.Add(unitSpan);
        return result;
    }
}
