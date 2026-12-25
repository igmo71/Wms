namespace Wms.Mobile;

internal static class DocumentPageTitle
{
    public static void Set(ContentPage page, Label label, string section, string? number,
        bool highlightReplenishmentNumber = false)
    {
        var title = new FormattedString();
        if (Shell.Current is AppShell shell && shell.VisibleEnvironmentLabel is { } environmentLabel)
        {
            title.Spans.Add(new Span
            {
                Text = environmentLabel + " · ",
                FontSize = 12,
                FontAttributes = FontAttributes.Bold
            });
        }

        title.Spans.Add(new Span
        {
            Text = section,
            FontSize = 16,
            FontAttributes = FontAttributes.Bold
        });
        var suffix = string.IsNullOrWhiteSpace(number) ? string.Empty : $" · {number}";
        if (suffix.Length > 0)
        {
            if (highlightReplenishmentNumber)
            {
                title.Spans.Add(new Span { Text = "\n", FontSize = 13 });
                ReplenishmentNumberText.Append(title, number, 13);
            }
            else title.Spans.Add(new Span { Text = suffix, FontSize = 13 });
        }
        label.FormattedText = title;
        page.Title = section + suffix;
    }
}
