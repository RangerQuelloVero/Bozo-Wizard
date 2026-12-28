namespace WheelWizard.Launching;

public static class LaunchingExtensions
{
    public static IServiceCollection AddLaunching(this IServiceCollection services)
    {
        services.AddSingleton<IDolphinLaunchService, DolphinLaunchService>();
        return services;
    }
}
