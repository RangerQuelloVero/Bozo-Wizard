using Avalonia.Controls;
using WheelWizard.Branding;
using WheelWizard.Shared;

namespace WheelWizard.Settings.Views;

public partial class SettingsVersionInfo : UserControl
{
    public SettingsVersionInfo(IBrandingSingletonService branding)
    {
        InitializeComponent();
        VersionText.Text = $"v{branding.Branding.Version}{(DevelopmentMode.IsEnabled ? " Dev" : "")}";
    }
}
