namespace Wms.Mobile;

public partial class InventoryCountItemSummary : ContentView
{
    public static readonly BindableProperty IsCompactProperty = BindableProperty.Create(
        nameof(IsCompact), typeof(bool), typeof(InventoryCountItemSummary), false,
        propertyChanged: (bindable, _, value) =>
        {
            var summary = (InventoryCountItemSummary)bindable;
            var compact = (bool)value;
            summary.Resources["CountFontSize"] = compact ? 12d : 14d;
            summary.Resources["CountCaptionFontSize"] = compact ? 11d : 12d;
        });

    public InventoryCountItemSummary()
    {
        InitializeComponent();
        InfoButton.Loaded += (_, _) => AndroidFocus.Suppress(InfoButton);
    }

    public event EventHandler? SkuInfoClicked;

    private void OnSkuInfoClicked(object? sender, EventArgs e) => SkuInfoClicked?.Invoke(this, e);

    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }
}
