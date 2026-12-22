namespace Wms.Mobile;

internal static class ReplenishmentNumberText
{
    public static FormattedString Format(string? number, double fontSize,
        FontAttributes attributes = FontAttributes.None)
    {
        var formatted = new FormattedString();
        Append(formatted, number, fontSize, attributes);
        return formatted;
    }

    public static void Append(FormattedString formatted, string? number, double fontSize,
        FontAttributes attributes = FontAttributes.None)
    {
        if (string.IsNullOrWhiteSpace(number)) return;
        var split = Math.Max(0, number.Length - 4);
        if (split > 0)
            formatted.Spans.Add(new Span { Text = number[..split], FontSize = fontSize, FontAttributes = attributes });
        formatted.Spans.Add(new Span
        {
            Text = number[split..], FontSize = fontSize * 1.3, FontAttributes = attributes
        });
    }
}
