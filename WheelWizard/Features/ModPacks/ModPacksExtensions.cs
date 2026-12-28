using System.Text.Json;
using WheelWizard.ModPacks.Native;
using WheelWizard.ModPacks.Online;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks;

public static class ModPacksExtensions
{
    public static IServiceCollection AddModPacks(this IServiceCollection services)
    {
        services.AddSingleton<IModPackPaths, ModPackPaths>();
        services.AddSingleton<IModPackLibrary, ModPackLibrary>();
        services.AddSingleton<IModPackLaunchService, ModPackLaunchService>();
        services.AddSingleton<IModPackSaves, ModPackSaves>();
        services.AddSingleton<IGameSaves>(provider => provider.GetRequiredService<IModPackSaves>());
        services.AddSingleton<IWiiCompiledBuilder, WiiCompiledBuilder>();
        services.AddSingleton<IWiiCompiledService, WiiCompiledService>();
        services.AddSingleton<INativeModService, NativeModService>();
        services.AddWhWzRefitApi<IWiiLinkApi>("https://api.wfc.wiilink24.com", new(JsonSerializerDefaults.Web));
        services.AddSingleton<ISaveFriendReader, SaveFriendReader>();
        services.AddSingleton<OnlineStatusService>();
        return services;
    }
}
