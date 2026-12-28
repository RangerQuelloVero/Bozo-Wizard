using System.Linq.Expressions;
using System.Net;
using System.Text;
using System.Text.Json;
using Refit;
using WheelWizard.GitHub;
using WheelWizard.GitHub.Domain;
using WheelWizard.Shared;
using WheelWizard.Shared.Services;

namespace WheelWizard.Test.Features;

public sealed class GitHubReleasesTests
{
    private const string List = """
        [{"tag_name":"v9.0.0","prerelease":false,"published_at":"2026-12-28T21:00:00Z","assets":[
          {"name":"BozoWizard-Setup.exe","size":5,"digest":"sha256:ab","browser_download_url":"https://example/setup.exe"}]}]
        """;

    private readonly IApiCaller<IGitHubApi> _api = Substitute.For<IApiCaller<IGitHubApi>>();

    private GitHubSingletonService Create(string? list)
    {
        _api.CallApiAsync(Arg.Any<Expression<Func<IGitHubApi, Task<List<GithubRelease>>>>>())
            .Returns(Task.FromResult<OperationResult<List<GithubRelease>>>(new List<GithubRelease> { new() { TagName = "v1.0.0" } }));
        return new(_api, new Downloads(list));
    }

    [Fact]
    public async Task ThePublishedList_IsReadWithoutTheApi()
    {
        var release = Assert.Single((await Create(List).GetReleasesAsync()).Value);

        Assert.Equal("v9.0.0", release.TagName);
        Assert.Equal("sha256:ab", Assert.Single(release.Assets).Digest);
        Assert.Empty(_api.ReceivedCalls());
    }

    [Fact]
    public async Task WithoutAList_TheApiIsAsked()
    {
        var release = Assert.Single((await Create(null).GetReleasesAsync()).Value);

        Assert.Equal("v1.0.0", release.TagName);
    }

    /// <summary>Runs the real definition, so its address and JSON are covered as well.</summary>
    private sealed class Downloads(string? list) : HttpMessageHandler, IApiCaller<IGitHubDownloadsApi>
    {
        public async Task<OperationResult<TResult>> CallApiAsync<TResult>(Expression<Func<IGitHubDownloadsApi, Task<TResult>>> apiCall)
        {
            using var client = new HttpClient(this, false) { BaseAddress = new("https://github.example") };
            var settings = new RefitSettings(
                new SystemTextJsonContentSerializer(new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })
            );
            try
            {
                return await apiCall.Compile()(RestService.For<IGitHubDownloadsApi>(client, settings));
            }
            catch (Exception exception)
            {
                return exception;
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var found = list != null && request.RequestUri!.AbsolutePath.EndsWith("/releases/latest/download/releases.json");
            var response = new HttpResponseMessage(found ? HttpStatusCode.OK : HttpStatusCode.NotFound);
            response.Content = new StringContent(found ? list! : "", Encoding.UTF8, "application/json");
            return Task.FromResult(response);
        }
    }
}
