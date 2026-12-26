namespace Wms.Mobile;

public partial class App : Application
{
    private readonly IServiceProvider _services;

    public App(IServiceProvider services)
    {
        InitializeComponent();
        UserAppTheme = AppTheme.Light;
        _services = services;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var shell = _services.GetRequiredService<AppShell>();
        var window = new Window(shell);
        window.Resumed += (_, _) =>
        {
            if (shell.CurrentPage is MainPage mainPage)
                _ = mainPage.RefreshUpdateAsync();
        };
        return window;
    }
}
