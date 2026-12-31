using WheelWizard.ApplicationData;
using WheelWizard.ApplicationLifecycle;
using WheelWizard.AutoUpdating;
using WheelWizard.Branding;
using WheelWizard.CustomCharacters;
using WheelWizard.Diagnostics;
using WheelWizard.DiscImages;
using WheelWizard.DolphinInstaller;
using WheelWizard.Emulators;
using WheelWizard.GameBanana;
using WheelWizard.GitHub;
using WheelWizard.Launching;
using WheelWizard.Localization;
using WheelWizard.MiiAnimations;
using WheelWizard.MiiImages;
using WheelWizard.ModPacks;
using WheelWizard.Onboarding;
using WheelWizard.Settings;
using WheelWizard.Storage;
using WheelWizard.Uninstall;
using WheelWizard.Views.Shell;
using WheelWizard.WiiManagement;

namespace WheelWizard;

public static class SetupExtensions
{
    /// <summary>Composes feature services and their desktop presentation adapters.</summary>
    public static void AddWheelWizardServices(this IServiceCollection services, IApplicationDataLocation? applicationData = null)
    {
        services.AddSharedServices();
        services.AddApplicationData(applicationData);
        services.AddApplicationLifecycle();
        services.AddLaunching();
        services.AddDolphinInstaller();
        services.AddLocalization();
        services.AddSettings();
        services.AddDiagnostics();
        services.AddEmulators();
        services.AddCustomCharacters();
        services.AddAutoUpdating();
        services.AddBranding();
        services.AddGitHub();
        services.AddDiscImages();
        services.AddWiiManagement();
        services.AddMiiImages();
        services.AddMiiAnimations();
        services.AddGameBanana();
        services.AddModPacks();
        services.AddSingleton<Discord.IDiscordPresence, Discord.DiscordPresence>();
        services.AddOnboarding();
        services.AddUninstall();
        services.AddSingleton<IStorageService, StorageService>();
        services.AddPresentation();
    }
}
