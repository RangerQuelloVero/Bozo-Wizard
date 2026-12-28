using Avalonia;
using Avalonia.Controls;
using WheelWizard.Views.Components;

namespace WheelWizard.Views.Shell.Controls;

/// <summary>A page you can go to from the header.</summary>
public class NavigationTab : ToggleRadioButton
{
    public static readonly StyledProperty<string?> TextProperty = TextBlock.TextProperty.AddOwner<NavigationTab>();

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public Type PageType { get; set; }

    public event EventHandler<Type>? NavigationRequested;

    protected override void OnClick()
    {
        base.OnClick();
        NavigationRequested?.Invoke(this, PageType);
    }
}
