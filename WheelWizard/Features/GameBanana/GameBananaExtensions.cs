namespace WheelWizard.GameBanana;

public static class GameBananaExtensions
{
    public static IServiceCollection AddGameBanana(this IServiceCollection services)
    {
        services.AddWhWzRefitApi<IGameBananaApi>("https://gamebanana.com/apiv12");
        services.AddHttpClient(
            GameBananaService.ClientName,
            (provider, client) =>
            {
                client.ConfigureWheelWizardClient(provider);
                // Large mods on a slow connection; the player can cancel.
                client.Timeout = TimeSpan.FromMinutes(20);
            }
        );
        services.AddSingleton<IGameBananaService, GameBananaService>();
        return services;
    }
}
