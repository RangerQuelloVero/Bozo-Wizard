using Microsoft.Extensions.Logging;
using WheelWizard.DolphinInstaller;
using WheelWizard.Onboarding;

namespace WheelWizard.ApplicationLifecycle;

/// <summary>Every-start housekeeping that has to finish before the first page decides what to show.</summary>
public interface IStartupMaintenance
{
    Task RunAsync(CancellationToken cancellationToken = default);
}

public sealed class StartupMaintenance(
    IManagedDolphinService managedDolphin,
    IOnboardingService onboarding,
    ILogger<StartupMaintenance> logger
) : IStartupMaintenance
{
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // A relocated data folder moves the managed Dolphin with it; the settings follow before anything reads them.
            await Task.Run(managedDolphin.SyncSettings, cancellationToken);
            onboarding.MarkCompletedIfAlreadySetUp();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Startup maintenance failed: {Message}", exception.Message);
        }
    }
}
