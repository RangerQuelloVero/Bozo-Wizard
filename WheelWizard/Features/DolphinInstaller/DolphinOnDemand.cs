using WheelWizard.Onboarding;
using WheelWizard.Settings;

namespace WheelWizard.DolphinInstaller;

/// <summary>Installs Dolphin for someone who set up the launcher without it, once they do need it.</summary>
public interface IDolphinOnDemand
{
    /// <summary>
    /// No Dolphin was ever picked. One that is only out of reach (an unplugged drive) is not missing, as installing another
    /// would replace it.
    /// </summary>
    bool IsMissing { get; }

    /// <summary>It goes on when its page is left.</summary>
    ManagedDolphinProgress? Running { get; }

    /// <summary>Cancelling it gives an <see cref="OperationCanceledException"/>.</summary>
    Task<OperationResult> InstallAsync();

    void Cancel();
}

public sealed class DolphinOnDemand(ISettingsManager settings, IManagedDolphinService managed, IOnboardingService onboarding)
    : IDolphinOnDemand
{
    private CancellationTokenSource? _cancellation;

    public bool IsMissing =>
        managed.Kind is ManagedDolphinKind.Portable or ManagedDolphinKind.Flatpak
        && string.IsNullOrWhiteSpace(settings.DOLPHIN_LOCATION.Get())
        && !settings.DOLPHIN_LOCATION.HasUnavailableValue;

    public ManagedDolphinProgress? Running { get; private set; }

    public async Task<OperationResult> InstallAsync()
    {
        if (Running != null)
            return Ok();
        using var cancellation = _cancellation = new();
        Running = new(t("onboarding.dolphin_downloading"), 0);
        try
        {
            var installed = managed.IsInstalled
                ? managed.Activate()
                : await managed.InstallAsync(new Reporter(value => Running = value), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            // What the first setup does once there is a Dolphin.
            return installed.IsFailure ? installed : onboarding.Finish();
        }
        finally
        {
            _cancellation = null;
            Running = null;
        }
    }

    public void Cancel() => _cancellation?.Cancel();

    private sealed class Reporter(Action<ManagedDolphinProgress> report) : IProgress<ManagedDolphinProgress>
    {
        public void Report(ManagedDolphinProgress value) => report(value);
    }
}
