using WheelWizard.Branding;
using WheelWizard.GitHub.Domain;
using WheelWizard.Shared.Services;

namespace WheelWizard.GitHub;

public interface IGitHubSingletonService
{
    /// <summary>
    /// Get Bozo Wizard's own releases.
    /// </summary>
    Task<OperationResult<List<GithubRelease>>> GetReleasesAsync();

    /// <summary>
    /// Get the releases for any GitHub repository.
    /// </summary>
    Task<OperationResult<List<GithubRelease>>> GetReleasesAsync(string owner, string repository, int count = 3);
}

public class GitHubSingletonService(IApiCaller<IGitHubApi> apiService, IApiCaller<IGitHubDownloadsApi> downloads) : IGitHubSingletonService
{
    public async Task<OperationResult<List<GithubRelease>>> GetReleasesAsync() =>
        await GetReleasesAsync(LauncherRepository.Owner, LauncherRepository.Name, 10);

    public async Task<OperationResult<List<GithubRelease>>> GetReleasesAsync(string owner, string repository, int count = 3)
    {
        // The API is only for a repository that does not publish its own list.
        var published = await downloads.CallApiAsync(gitHub => gitHub.GetLatestReleaseAsync(owner, repository));
        if (published.IsSuccess && published.Value.Count > 0)
            return published;

        return await apiService.CallApiAsync(gitHubApi => gitHubApi.GetReleasesAsync(owner, repository, count));
    }
}
