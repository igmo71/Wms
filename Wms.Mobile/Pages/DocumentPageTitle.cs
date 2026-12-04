namespace Wms.Mobile;

internal static class DocumentPageTitle
{
    public static void Set(ContentPage page, Label label, string section, string? number)
    {
        var title = new FormattedString();
        title.Spans.Add(new Span
        {
            Text = section,
            FontSize = 16,
            FontAttributes = FontAttributes.Bold
        });
        var suffix = string.IsNullOrWhiteSpace(number) ? string.Empty : $" · {number}";
        if (suffix.Length > 0)
            title.Spans.Add(new Span { Text = suffix, FontSize = 13 });
        label.FormattedText = title;
        page.Title = section + suffix;
    }
}
