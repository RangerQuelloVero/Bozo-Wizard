using Microsoft.Extensions.Logging;
using Semver;
using WheelWizard.AutoUpdating.Platforms;
using WheelWizard.Branding;
using WheelWizard.GitHub;
using WheelWizard.GitHub.Domain;
using WheelWizard.Shared.Platform;

namespace WheelWizard.AutoUpdating;

public interface IAutoUpdaterSingletonService
{
    bool IsUpdateAvailable { get; }
    event EventHandler? UpdateAvailable;

    /// <summary>Looks for a newer version and offers it. Being offline is no reason to bother anyone, so failing is silent.</summary>
    Task CheckForUpdatesAsync();

    /// <summary>Looks for a newer version, for who asked. Gives its number, or null when this is the newest.</summary>
    Task<OperationResult<string?>> FindUpdateAsync();
    Task ShowAvailableUpdateAsync();
}

public class AutoUpdaterSingletonService(
    IUpdatePlatform updatePlatform,
    IBrandingSingletonService brandingService,
    IGitHubSingletonService gitHubService,
    IUpdatePresentation presentation,
    IRuntimeEnvironment environment,
    TimeProvider time,
    ILogger<AutoUpdaterSingletonService> logger
) : IAutoUpdaterSingletonService
{
    private bool _manualUpdateShown;
    private bool _updatePromptOpen;
    private GithubRelease? _availableRelease;
    public bool IsUpdateAvailable => _availableRelease is not null;
    public event EventHandler? UpdateAvailable;
    private string CurrentVersion => brandingService.Branding.Version;

    public async Task CheckForUpdatesAsync()
    {
        var found = await FindUpdateAsync();
        if (found.IsFailure || found.Value == null)
            return;
        if (!updatePlatform.SupportsAutomaticUpdate && _manualUpdateShown)
            return;

        await ShowAvailableUpdateAsync();
    }

    public async Task<OperationResult<string?>> FindUpdateAsync()
    {
        var releases = await gitHubService.GetReleasesAsync();
        if (releases.IsFailure)
        {
            logger.LogWarning(releases.Error.Exception, "Could not look for a newer version: {Message}", releases.Error.Message);
            return Fail(t("updates.check_failed"));
        }

        _availableRelease = FindNewest(releases.Value);
        UpdateAvailable?.Invoke(this, EventArgs.Empty);
        return Ok(_availableRelease == null ? null : VersionOf(_availableRelease));
    }

    public async Task ShowAvailableUpdateAsync()
    {
        if (_availableRelease is not { } latestRelease || _updatePromptOpen)
            return;

        _updatePromptOpen = true;
        try
        {
            var latestVersion = VersionOf(latestRelease);
            if (!updatePlatform.SupportsAutomaticUpdate)
            {
                _manualUpdateShown = true;
                await presentation.ShowManualUpdateAsync(latestVersion, CurrentVersion);
                return;
            }

            var asset = updatePlatform.GetAssetForCurrentPlatform(latestRelease);
            if (asset is null || !await presentation.ConfirmUpdateAsync(latestVersion, CurrentVersion))
                return;

            var updateResult = await presentation.RunUpdateAsync(
                (progress, cancellation) => updatePlatform.ExecuteUpdateAsync(asset, progress, cancellation)
            );
            if (updateResult.IsFailure)
                await presentation.ShowUpdateFailureAsync(updateResult.Error.Message);
        }
        finally
        {
            _updatePromptOpen = false;
        }
    }

    private static string VersionOf(GithubRelease release) => release.TagName.TrimStart('v');

    private GithubRelease? FindNewest(IReadOnlyList<GithubRelease> releases)
    {
        var currentVersion = SemVersion.Parse(CurrentVersion, SemVersionStyles.Any);

        // The newest one that has a file for this platform.
        GithubRelease? bestMatch = null;
        SemVersion? bestVersion = null;
        foreach (var release in releases)
        {
            if (release.TagName == null! || release.Prerelease)
                continue;
            if (!SemVersion.TryParse(VersionOf(release), SemVersionStyles.Any, out var releaseVersion))
                continue;
            if (releaseVersion.ComparePrecedenceTo(currentVersion) <= 0)
                continue;

            if (
                environment.IsLinux && (release.PublishedAt is not { } publishedAt || time.GetUtcNow() - publishedAt < TimeSpan.FromDays(1))
            )
                continue;

            if (updatePlatform.SupportsAutomaticUpdate && updatePlatform.GetAssetForCurrentPlatform(release) is null)
                continue;

            if (bestVersion is null || releaseVersion.ComparePrecedenceTo(bestVersion) > 0)
            {
                bestMatch = release;
                bestVersion = releaseVersion;
            }
        }

        return bestMatch;
    }
}
