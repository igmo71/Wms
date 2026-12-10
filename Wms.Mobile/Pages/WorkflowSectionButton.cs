using System.Runtime.CompilerServices;

namespace Wms.Mobile;

public sealed class WorkflowSectionButton : Button
{
    public static readonly BindableProperty EnabledIconProperty =
        BindableProperty.Create(nameof(EnabledIcon), typeof(string), typeof(WorkflowSectionButton));

    public static readonly BindableProperty DisabledIconProperty =
        BindableProperty.Create(nameof(DisabledIcon), typeof(string), typeof(WorkflowSectionButton));

    public string? EnabledIcon
    {
        get => (string?)GetValue(EnabledIconProperty);
        set => SetValue(EnabledIconProperty, value);
    }

    public string? DisabledIcon
    {
        get => (string?)GetValue(DisabledIconProperty);
        set => SetValue(DisabledIconProperty, value);
    }

    protected override void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (propertyName is nameof(IsEnabled) or nameof(EnabledIcon) or nameof(DisabledIcon))
            UpdateIcon();
    }

    private void UpdateIcon()
    {
        var icon = IsEnabled ? EnabledIcon : DisabledIcon;
        if ((ImageSource as FileImageSource)?.File != icon)
            ImageSource = icon is null ? null : new FileImageSource { File = icon };
    }
}
