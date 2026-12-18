using System.ComponentModel;
using System.Globalization;
using Wms.Mobile.Services;

namespace Wms.Mobile;

[ContentProperty(nameof(Input))]
public sealed class QuantityInput : Grid
{
    public static readonly BindableProperty MaximumProperty = BindableProperty.Create(
        nameof(Maximum), typeof(decimal), typeof(QuantityInput), decimal.MaxValue,
        propertyChanged: (bindable, _, _) => ((QuantityInput)bindable).UpdateButtons());

    private readonly Button _decrease;
    private readonly Button _increase;
    private Entry? _input;

    public QuantityInput()
    {
        ColumnDefinitions = new ColumnDefinitionCollection
        {
            new() { Width = GridLength.Auto },
            new() { Width = GridLength.Star },
            new() { Width = GridLength.Auto }
        };
        ColumnSpacing = 4;

        _decrease = CreateButton("−", "Уменьшить количество на один", -1);
        _increase = CreateButton("+", "Увеличить количество на один", 1);
        Grid.SetColumn((BindableObject)_increase, 2);
        Children.Add(_decrease);
        Children.Add(_increase);
    }

    public Entry? Input
    {
        get => _input;
        set
        {
            if (_input == value) return;
            if (_input is not null)
            {
                _input.PropertyChanged -= OnInputChanged;
                Children.Remove(_input);
            }

            _input = value;
            if (_input is not null)
            {
                _input.HorizontalTextAlignment = TextAlignment.Center;
                Grid.SetColumn((BindableObject)_input, 1);
                Children.Insert(1, _input);
                _input.PropertyChanged += OnInputChanged;
            }

            UpdateButtons();
        }
    }

    public event EventHandler? Stepped;

    public decimal Maximum
    {
        get => (decimal)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    private Button CreateButton(string symbol, string description, decimal step)
    {
        var button = new Button
        {
            Text = symbol,
            FontSize = 24,
            Padding = 0,
            WidthRequest = 44,
            HeightRequest = 44,
            VerticalOptions = LayoutOptions.Center,
            IsEnabled = false
        };
        button.SetDynamicResource(StyleProperty, "WorkflowSecondaryButton");
        SemanticProperties.SetDescription(button, description);
        button.Loaded += (_, _) => AndroidFocus.Suppress(button);
        button.Clicked += (_, _) => ChangeQuantity(step);
        return button;
    }

    private void OnInputChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Entry.Text) or nameof(Entry.IsEnabled) or nameof(Entry.IsReadOnly))
            UpdateButtons();
    }

    private void UpdateButtons()
    {
        _decrease.IsEnabled = TryStep(-1, out _);
        _increase.IsEnabled = TryStep(1, out _);
    }

    private bool TryStep(decimal step, out decimal quantity)
    {
        quantity = 0;
        if (!IsEnabled || _input is not { IsEnabled: true, IsReadOnly: false } input)
            return false;

        var text = input.Text?.Trim() ?? string.Empty;
        if (text.Length != 0 && (!decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out quantity) || !WarehouseQuantityInput.IsSupported(quantity)))
            return false;

        var next = Math.Max(0, quantity + step);
        if (!WarehouseQuantityInput.IsSupported(next) || step > 0 && next > Maximum
            || text.Length != 0 && next == quantity)
            return false;

        quantity = next;
        return true;
    }

    private void ChangeQuantity(decimal step)
    {
        if (_input is null || !TryStep(step, out var quantity))
            return;

        _input.Text = quantity.ToString("0.###", CultureInfo.CurrentCulture);
        Stepped?.Invoke(this, EventArgs.Empty);
    }
}
