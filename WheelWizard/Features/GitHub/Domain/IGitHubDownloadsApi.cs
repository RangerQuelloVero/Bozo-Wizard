using Refit;

namespace WheelWizard.GitHub.Domain;

/// <summary>
/// Files of a release, which GitHub gives to anyone as often as they ask. Its API answers only 60 times an hour for
/// everyone behind the same internet connection.
/// </summary>
public interface IGitHubDownloadsApi
{
    /// <summary>The list the release workflow puts next to a release, in the shape of the API's answer.</summary>
    [Get("/{owner}/{repository}/releases/latest/download/releases.json")]
    Task<List<GithubRelease>> GetLatestReleaseAsync(string owner, string repository);
}
