namespace Wms.Mobile;

public sealed class SkuCodeText : Label
{
    public static readonly BindableProperty CodeProperty = BindableProperty.Create(
        nameof(Code), typeof(string), typeof(SkuCodeText), propertyChanged: OnCodeChanged);

    public SkuCodeText()
    {
        FontSize = 12;
        IsVisible = false;
    }

    public string? Code
    {
        get => (string?)GetValue(CodeProperty);
        set => SetValue(CodeProperty, value);
    }

    private static void OnCodeChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var label = (SkuCodeText)bindable;
        var code = (string?)newValue;
        label.IsVisible = !string.IsNullOrWhiteSpace(code);
        label.Text = label.IsVisible ? $"Код: {code}" : null;
    }
}
