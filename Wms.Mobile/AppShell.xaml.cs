using Wms.Mobile.Services;

namespace Wms.Mobile;

public partial class AppShell : Shell
{
    private const string EnvironmentTitleStyleId = "WmsEnvironmentTitle";
    private readonly string _environmentLabel;

    public AppShell(MainPage mainPage, IServiceProvider services)
    {
        _environmentLabel = services.GetRequiredService<MobileApiSettings>().EnvironmentLabel;
        InitializeComponent();
        AddEnvironmentToTitle(mainPage);
        MainContent.Content = mainPage;
    }

    protected override void OnNavigated(ShellNavigatedEventArgs args)
    {
        base.OnNavigated(args);
        if (CurrentPage is ContentPage page)
        {
            AddEnvironmentToTitle(page);
        }
    }

    private void AddEnvironmentToTitle(ContentPage page)
    {
        var titleView = GetTitleView(page);
        if (titleView?.StyleId == EnvironmentTitleStyleId)
        {
            return;
        }

        if (titleView is null)
        {
            var title = new Label
            {
                FontSize = 16,
                MaxLines = 1,
                LineBreakMode = LineBreakMode.TailTruncation,
                VerticalTextAlignment = TextAlignment.Center
            };
            title.SetBinding(Label.TextProperty, new Binding(nameof(Page.Title), source: page));
            titleView = title;
        }
        else
        {
            page.ClearValue(TitleViewProperty);
        }

        var header = new Grid
        {
            StyleId = EnvironmentTitleStyleId,
            HorizontalOptions = LayoutOptions.Fill,
            ColumnSpacing = 8,
            ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }
        };
        header.Add(new Label
        {
            Text = _environmentLabel,
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            VerticalTextAlignment = TextAlignment.Center
        });
        header.Add(titleView, 1, 0);
        SetTitleView(page, header);
    }
}
