namespace WheelWizard.Emulators;

public static class EmulatorsExtensions
{
    public static IServiceCollection AddEmulators(this IServiceCollection services)
    {
        services.AddSingleton<IDolphinTuning, DolphinTuning>();
        services.AddSingleton<IGamepadDetector, SdlGamepadDetector>();
        services.AddSingleton<IWiiCompiledOptions, WiiCompiledOptions>();
        return services;
    }
}
