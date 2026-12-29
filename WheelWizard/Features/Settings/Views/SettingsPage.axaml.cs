using Avalonia.Controls;
using Avalonia.Interactivity;
using WheelWizard.Settings;
using WheelWizard.Settings.Views;
using WheelWizard.Shared;
using WheelWizard.Views.Components;
using WheelWizard.Views.DesignTime;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell.Navigation;
using WheelWizard.WiiManagement.GameLicense.Views;

namespace WheelWizard.Settings.Views;

public partial class SettingsPage : UserControl
{
    // Reveal the navigation by clipping; keep the settings content stationary during the shell resize.
    public void UpdateLayoutWidth(double availableWidth) => SettingsRoot.Width = availableWidth;

    private IModalFactory Popups { get; }

    private IPageFactory Pages { get; }
    private INavigationService Navigation { get; }
    private bool _navigationReady;

    public SettingsPage(IModalFactory popups, IPageFactory pages, INavigationService navigation, Type? initialPage = null)
    {
        Navigation = navigation;
        Popups = popups;
        Pages = pages;
        InitializeComponent();
        VersionInfoSidebar.Content = Pages.Create<SettingsVersionInfo>();

        DevButton.IsVisible = DevelopmentMode.IsEnabled;

        var initialSettingsPage = Pages.Create(initialPage ?? typeof(WhWzSettings));
        SettingsContent.Content = initialSettingsPage;
        SetCheckedSidebarButton(initialSettingsPage);
        _navigationReady = true;
    }

    private void SettingsNavigation_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_navigationReady || SettingsContent is null || SettingPages.SelectedItem is not SegmentOption radioButton)
            return;

        // The profiles take a page of their own, as they need its whole width.
        if (radioButton.Tag as string == nameof(LicensePage))
        {
            Navigation.NavigateTo<LicensePage>();
            return;
        }

        // Settings sub-pages stay in the nested Settings namespace.
        var settingsSubPagesNamespace = typeof(WhWzSettings).Namespace;
        var typeName = $"{settingsSubPagesNamespace}.{radioButton.Tag}";
        var type = Type.GetType(typeName);
        if (type == null || !typeof(UserControl).IsAssignableFrom(type) || SettingsContent.Content?.GetType() == type)
            return;

        SettingsContent.Content = Pages.Create(type);
    }

    private void SetCheckedSidebarButton(UserControl settingsPage)
    {
        foreach (var child in SettingPages.Items)
        {
            if (child is not SegmentOption radioButton)
                continue;

            if (radioButton.Tag?.ToString() == settingsPage.GetType().Name)
                SettingPages.SelectedItem = radioButton;
        }
    }

    private void DevButton_OnClick(object? sender, RoutedEventArgs e) => Popups.Create<DevToolWindow>().Show();

    public void HideDevelopmentFeatures()
    {
        DevButton.IsVisible = false;
        if (SettingsContent.Content is AppInfo)
            SettingsContent.Content = Pages.Create<AppInfo>();
    }
}
