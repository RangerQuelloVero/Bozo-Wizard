using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using WheelWizard.ApplicationLifecycle;
using WheelWizard.AutoUpdating;
using WheelWizard.Discord;
using WheelWizard.Onboarding;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.Views.Shell.Startup;

public interface IDesktopStartup
{
    Task StartAsync(IClassicDesktopStyleApplicationLifetime desktop, CancellationToken cancellationToken);
}

public sealed class DesktopStartup(
    IBundleExtractionCleanupService cleanup,
    IMainWindowService windows,
    IGameLicenseSingletonService licenses,
    IAutoUpdaterSingletonService updates,
    IStartupMaintenance maintenance,
    IOnboardingService onboarding,
    IManagedDolphinUpdatePrompt dolphinUpdates,
    IInstanceActivations activations,
    IDiscordPresence discord,
    ILogger<DesktopStartup> logger
) : IDesktopStartup
{
    public async Task StartAsync(IClassicDesktopStyleApplicationLifetime desktop, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = cleanup.CleanupStaleExtractionsAsync();
            await maintenance.RunAsync(cancellationToken);
            await windows.ShowAsync(desktop, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            activations.Listen(_ => Dispatcher.UIThread.Post(() => Activate(desktop, cancellationToken)));
            licenses.LoadLicense();
            discord.Start();
            await updates.CheckForUpdatesAsync().WaitAsync(cancellationToken);
            if (!onboarding.IsRequired)
                await dolphinUpdates.OfferUpdateAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to initialize desktop application: {Message}", exception.Message);
            desktop.Shutdown();
        }
    }

    private void Activate(IClassicDesktopStyleApplicationLifetime desktop, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return;

        logger.LogInformation("Another launch of Bozo Wizard was handed to this instance");
        if (desktop.MainWindow is { } window)
        {
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            window.Activate();
        }
    }
}
