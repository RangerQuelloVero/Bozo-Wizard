using WheelWizard.ApplicationData;
using WheelWizard.ApplicationData.Presentation;
using WheelWizard.AutoUpdating;
using WheelWizard.AutoUpdating.Presentation;
using WheelWizard.Launching;
using WheelWizard.Launching.Presentation;
using WheelWizard.MiiImages.Views;
using WheelWizard.Shared.Desktop.Polling;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Shared.Polling;
using WheelWizard.Shared.Services;
using WheelWizard.Views.DesignTime.Diagnostics;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;
using WheelWizard.Views.Shell.Navigation;
using WheelWizard.Views.Shell.Startup;

namespace WheelWizard.Views.Shell;

public static class PresentationExtensions
{
    public static IServiceCollection AddPresentation(this IServiceCollection services)
    {
        services.AddSingleton<IPollingScheduler, AvaloniaPollingScheduler>();
        services.AddSingleton<DevelopmentRefreshService>();
        services.AddSingleton<IStorageProviderAccessor, DesktopStorageProviderAccessor>();
        services.AddSingleton<IFilePickerService, FilePickerService>();
        services.AddSingleton<IApplicationDataRelocation, ApplicationDataRelocation>();
        services.AddSingleton<IDolphinLaunchPresentation, DolphinLaunchPresentation>();
        services.AddSingleton<IUpdatePresentation, UpdatePresentation>();
        services.AddSingleton<IPageFactory, PageFactory>();
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IModalFactory, ModalFactory>();
        services.AddSingleton<MiiControlThemes>();
        services.AddTransient<Layout>();
        services.AddSingleton<Func<Layout>>(provider => () => provider.GetRequiredService<Layout>());
        services.AddSingleton<IMainWindowService, MainWindowService>();
        services.AddSingleton<WindowAppearance>();
        services.AddSingleton<IDesktopStartup, DesktopStartup>();
        services.AddSingleton<IManagedDolphinUpdatePrompt, ManagedDolphinUpdatePrompt>();
        services.AddTransient<AvaloniaLoggerAdapter>();
        return services;
    }
}
