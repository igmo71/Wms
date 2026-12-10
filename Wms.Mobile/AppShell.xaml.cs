using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class AppShell : Shell
{
    internal string EnvironmentLabel { get; }

    public AppShell(MainPage mainPage, IServiceProvider services)
    {
        EnvironmentLabel = services.GetRequiredService<MobileApiSettings>().EnvironmentLabel;
        InitializeComponent();
        MainContent.Content = mainPage;
    }

    protected override void OnNavigated(ShellNavigatedEventArgs args)
    {
        base.OnNavigated(args);
        if (CurrentPage is not ContentPage page || GetTitleView(page) is not null)
        {
            return;
        }

        // Android can already have attached the toolbar when Shell raises OnNavigated.
        var prefix = $"{EnvironmentLabel} · ";
        if (string.IsNullOrEmpty(page.Title))
        {
            page.Title = EnvironmentLabel;
        }
        else if (page.Title != EnvironmentLabel && !page.Title.StartsWith(prefix, StringComparison.Ordinal))
        {
            page.Title = prefix + page.Title;
        }
    }
}
