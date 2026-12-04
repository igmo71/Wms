namespace Wms.Mobile;

internal static class DocumentPageTitle
{
    public static void Set(Label label, string section, string? number)
    {
        var title = new FormattedString();
        title.Spans.Add(new Span
        {
            Text = section,
            FontSize = 16,
            FontAttributes = FontAttributes.Bold
        });
        if (!string.IsNullOrWhiteSpace(number))
            title.Spans.Add(new Span { Text = $" · {number}", FontSize = 13 });
        label.FormattedText = title;
    }
}
