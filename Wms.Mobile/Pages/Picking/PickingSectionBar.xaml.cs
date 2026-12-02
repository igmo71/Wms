using System.Globalization;

namespace Wms.Mobile;

public partial class PickingSectionBar : ContentView
{
    private bool _shortagesSelected;
    private int? _shortageCount;

    public PickingSectionBar() => InitializeComponent();

    internal event EventHandler<PickingSection>? SectionSelected;

    internal void Update(PickingSection current, bool canNavigate, bool canWork)
    {
        _shortagesSelected = current == PickingSection.Shortages;
        SetButton(SkuButton, current == PickingSection.Sku, canNavigate, "SKU");
        SetButton(RouteButton, current == PickingSection.Route, canNavigate && canWork, "Маршрут");
        SetButton(ShortagesButton, _shortagesSelected, canNavigate && canWork, ShortagesDescription);
        SetButton(SourcesButton, current == PickingSection.Sources, canNavigate, "Документы 1С");
    }

    internal void SetShortageCount(int? count)
    {
        _shortageCount = count;
        ShortagesButton.Text = count is > 0 ? count.Value.ToString(CultureInfo.CurrentCulture) : string.Empty;
        SemanticProperties.SetDescription(ShortagesButton, Describe(ShortagesDescription, _shortagesSelected));
    }

    private string ShortagesDescription => _shortageCount is int count
        ? $"Недостачи, позиций с дефицитом: {count}" : "Недостачи";

    private static string Describe(string name, bool selected) =>
        selected ? $"Текущий раздел: {name}" : name;

    private static void SetButton(Button button, bool selected, bool enabled, string name)
    {
        button.IsEnabled = enabled && !selected;
        button.Opacity = enabled || selected ? 1 : 0.5;
        button.BorderWidth = selected ? 2 : 0;
        SemanticProperties.SetDescription(button, Describe(name, selected));
    }

    private void OnSkuClicked(object? sender, EventArgs e) =>
        SectionSelected?.Invoke(this, PickingSection.Sku);

    private void OnRouteClicked(object? sender, EventArgs e) =>
        SectionSelected?.Invoke(this, PickingSection.Route);

    private void OnShortagesClicked(object? sender, EventArgs e) =>
        SectionSelected?.Invoke(this, PickingSection.Shortages);

    private void OnSourcesClicked(object? sender, EventArgs e) =>
        SectionSelected?.Invoke(this, PickingSection.Sources);
}
