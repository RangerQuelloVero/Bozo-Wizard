using System.Text.Json;
using WheelWizard.ModPacks.Friends;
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
        services.AddSingleton<MyStuff.IMyStuffAssembler, MyStuff.MyStuffAssembler>();
        services.AddSingleton<MyStuff.IMyStuffService, MyStuff.MyStuffService>();
        services.AddSingleton<IModPackLaunchService, ModPackLaunchService>();
        services.AddSingleton<IModPackSaves, ModPackSaves>();
        services.AddSingleton<IGameSaves>(provider => provider.GetRequiredService<IModPackSaves>());
        services.AddSingleton<IWiiCompiledBuilder, WiiCompiledBuilder>();
        services.AddSingleton<IWiiCompiledSaveSync, WiiCompiledSaveSync>();
        services.AddSingleton<IWiiCompiledService, WiiCompiledService>();
        services.AddSingleton<INativeModService, NativeModService>();
        services.AddSingleton<Views.GameBananaDownload>();
        services.AddSingleton<ILicenseSync, LicenseSync>();
        services.AddSingleton<IQuickOnline, QuickOnline>();
        services.AddSingleton<IPlayTime, PlayTime>();
        services.AddWhWzRefitApi<IWiiLinkApi>("https://api.wfc.wiilink24.com", new(JsonSerializerDefaults.Web));
        services.AddWhWzRefitApi<IBozoWfcApi>(IBozoWfcApi.Address, new(JsonSerializerDefaults.Web));
        services.AddWhWzRefitApi<IUgpWfcApi>(IUgpWfcApi.Address, new(JsonSerializerDefaults.Web));
        services.AddWhWzRefitApi<IRetroWfcApi>(IRetroWfcApi.Address, new(JsonSerializerDefaults.Web));
        services.AddSingleton<ISaveFriendWriter, SaveFriendWriter>();
        services.AddSingleton<IFriendJoin, FriendJoin>();
        services.AddSingleton<ISaveFriendReader, SaveFriendReader>();
        services.AddSingleton<IFriendList, FriendList>();
        services.AddSingleton<OnlineStatusService>();
        return services;
    }
}
