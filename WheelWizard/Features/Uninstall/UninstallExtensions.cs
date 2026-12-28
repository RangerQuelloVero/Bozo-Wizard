using WheelWizard.ProgramInstallation;

namespace WheelWizard.Uninstall;

public static class UninstallExtensions
{
    public static IServiceCollection AddUninstall(this IServiceCollection services)
    {
        services.AddSingleton<IProgramInstallation, ProgramInstallation.ProgramInstallation>();
        services.AddSingleton<IUninstallService, UninstallService>();
        return services;
    }
}
