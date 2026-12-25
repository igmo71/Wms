using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class AppShell : Shell
{
    internal string? VisibleEnvironmentLabel { get; }

    public AppShell(MainPage mainPage, IServiceProvider services)
    {
        VisibleEnvironmentLabel = services.GetRequiredService<MobileApiSettings>().VisibleEnvironmentLabel;
        InitializeComponent();
        MainContent.Content = mainPage;
    }

    protected override void OnNavigated(ShellNavigatedEventArgs args)
    {
        base.OnNavigated(args);
        if (VisibleEnvironmentLabel is not { } environmentLabel
            || CurrentPage is not ContentPage page || GetTitleView(page) is not null)
        {
            return;
        }

        // Android can already have attached the toolbar when Shell raises OnNavigated.
        var prefix = $"{environmentLabel} · ";
        if (string.IsNullOrEmpty(page.Title))
        {
            page.Title = environmentLabel;
        }
        else if (page.Title != environmentLabel && !page.Title.StartsWith(prefix, StringComparison.Ordinal))
        {
            page.Title = prefix + page.Title;
        }
    }
}
