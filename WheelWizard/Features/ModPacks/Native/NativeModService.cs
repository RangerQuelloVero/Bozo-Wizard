using System.IO.Abstractions;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using WheelWizard.GitHub;
using WheelWizard.ModPacks.Domain;
using WheelWizard.Shared.Downloads;

namespace WheelWizard.ModPacks.Native;

/// <summary>What is being installed. The percentage is null once the download is done and its files are put in place.</summary>
public sealed record NativeModInstall(string ModId, int? Percentage);

public interface INativeModService
{
    /// <summary>One at a time. It goes on when its page is left.</summary>
    NativeModInstall? Running { get; }

    /// <summary>The newest release that has the mod in it, asked only once unless that failed or <paramref name="refresh"/>.</summary>
    Task<OperationResult<NativeModRelease>> GetLatestAsync(NativeMod mod, bool refresh = false);

    /// <summary>Every release that has the mod in it, newest first, pre-releases too.</summary>
    Task<OperationResult<IReadOnlyList<NativeModRelease>>> GetVersionsAsync(NativeMod mod);

    /// <summary>The release the player asked to stay on, or null to have the newest.</summary>
    NativeModRelease? GetChosen(string modId);

    /// <summary>Stays on this release from the next install on, or follows the newest again with null.</summary>
    void Choose(string modId, NativeModRelease? release);

    /// <summary>The version that is installed, or null when the mod was added by hand.</summary>
    string? GetInstalledVersion(ModPack pack);

    /// <summary>Whether another release is installed, or the mod was added by hand and nobody knows which one it is.</summary>
    bool IsOutdated(ModPack pack, NativeModRelease latest);

    /// <summary>Installs the newest release, or updates to it. Cancelling it gives an <see cref="OperationCanceledException"/>.</summary>
    Task<OperationResult<ModPack>> InstallAsync(NativeMod mod);

    /// <summary>
    /// To call before a mod is played or compiled: asks again whether something newer is out and installs it first.
    /// Gives the pack as it then is, which is the given one when there was nothing to do or nobody to ask. Cancelling it
    /// gives an <see cref="OperationCanceledException"/>.
    /// </summary>
    Task<OperationResult<ModPack>> UpdateAsync(ModPack pack);

    void Cancel();
}

public sealed class NativeModService(
    IGitHubSingletonService gitHub,
    IDownloadService downloads,
    IModPackLibrary library,
    IModPackPaths paths,
    IFileSystem fileSystem,
    ILogger<NativeModService> logger
) : INativeModService
{
    // Not every release has the mod itself in it.
    private const int ReleasesToSearch = 15;
    internal const string ReleaseFileName = "release.txt";

    // Long enough that clicking again does not ask again: GitHub only answers so often in an hour.
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(2);

    // How long playing waits for an answer.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly Dictionary<string, NativeModRelease> _latest = [];
    private readonly Dictionary<string, DateTime> _checkedAt = [];
    private CancellationTokenSource? _cancellation;
    private readonly Dictionary<string, (DateTime At, IReadOnlyList<NativeModRelease> Releases)> _versions = [];

    // The list is long and seldom changes.
    private static readonly TimeSpan VersionsFresh = TimeSpan.FromMinutes(10);
    private const int VersionsToList = 30;

    private RetroRewindUpdates RetroRewind => new(downloads, paths, fileSystem, logger);

    public NativeModInstall? Running { get; private set; }

    public async Task<OperationResult<NativeModRelease>> GetLatestAsync(NativeMod mod, bool refresh = false)
    {
        if (!refresh && _latest.TryGetValue(mod.Id, out var known))
            return known;

        if (mod.UpdateServer != null)
        {
            var updates = await RetroRewind.ReadUpdatesAsync(mod, CancellationToken.None);
            if (updates.IsFailure)
                return updates.Error;
            // Its version is read from the mod itself, so there is no file or checksum to name.
            _checkedAt[mod.Id] = DateTime.UtcNow;
            return _latest[mod.Id] = new($"rr-{updates.Value[^1].Version}", "", RetroRewindUpdates.InstallSize, "");
        }

        // A feed of the author's answers as often as it is asked; GitHub's API only 60 times an hour for everyone behind
        // the same connection, so it is for when the feed cannot be read.
        if (mod.BuildFeedUrl != null && await ReadFeedAsync(mod) is { } published)
        {
            _checkedAt[mod.Id] = DateTime.UtcNow;
            return _latest[mod.Id] = published;
        }

        var releases = await gitHub.GetReleasesAsync(mod.Owner, mod.Repository, ReleasesToSearch);
        if (releases.IsFailure)
        {
            logger.LogWarning(releases.Error.Exception, "Could not read the releases of {Mod}: {Message}", mod.Id, releases.Error.Message);
            return Fail(t("mod_packs.native.unavailable"));
        }
        foreach (var release in releases.Value.Where(release => !release.Prerelease).OrderByDescending(release => release.PublishedAt))
        {
            // Without a checksum there is no telling whether the download is what the author published.
            if (release.Assets.FirstOrDefault(asset => mod.IsAsset(asset.Name)) is { } asset && asset.GetSha256() is { } checksum)
            {
                _checkedAt[mod.Id] = DateTime.UtcNow;
                return _latest[mod.Id] = new(release.TagName, asset.BrowserDownloadUrl, asset.Size, checksum);
            }
        }
        return Fail(t("mod_packs.native.unavailable"));
    }

    public async Task<OperationResult<IReadOnlyList<NativeModRelease>>> GetVersionsAsync(NativeMod mod)
    {
        if (_versions.TryGetValue(mod.Id, out var known) && DateTime.UtcNow - known.At < VersionsFresh)
            return OperationResult.Ok(known.Releases);

        var releases = await gitHub.GetReleasesAsync(mod.Owner, mod.Repository, VersionsToList);
        if (releases.IsFailure)
            return Fail(t("mod_packs.native.unavailable"));
        var found = new List<NativeModRelease>();
        foreach (var release in releases.Value.OrderByDescending(release => release.PublishedAt))
            if (release.Assets.FirstOrDefault(asset => mod.IsAsset(asset.Name)) is { } asset && asset.GetSha256() is { } checksum)
                found.Add(new(release.TagName, asset.BrowserDownloadUrl, asset.Size, checksum, release.Prerelease));
        _versions[mod.Id] = (DateTime.UtcNow, found);
        return found;
    }

    // Next to the pack, so it holds through installing another release.
    private string GetChosenFilePath(string modId) => fileSystem.Path.Combine(paths.RootFolderPath, $"{modId}.version.json");

    public NativeModRelease? GetChosen(string modId)
    {
        if (NativeMod.Find(modId) is not { CanChooseVersion: true } mod)
            return null;
        try
        {
            var file = GetChosenFilePath(mod.Id);
            return fileSystem.File.Exists(file) ? JsonSerializer.Deserialize<NativeModRelease>(fileSystem.File.ReadAllText(file)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(ex, "Could not read which version of {Mod} to stay on", modId);
            return null;
        }
    }

    public void Choose(string modId, NativeModRelease? release)
    {
        var file = GetChosenFilePath(modId);
        if (release == null)
        {
            if (fileSystem.File.Exists(file))
                fileSystem.File.Delete(file);
            return;
        }
        fileSystem.Directory.CreateDirectory(paths.RootFolderPath);
        fileSystem.File.WriteAllText(file, JsonSerializer.Serialize(release));
    }

    // The release to have installed.
    private async Task<OperationResult<NativeModRelease>> GetTargetAsync(NativeMod mod) =>
        GetChosen(mod.Id) is { } chosen ? chosen : await GetRecentAsync(mod);

    /// <summary>The mod as its author's feed names it, or null when that cannot be read or is not understood.</summary>
    private async Task<NativeModRelease?> ReadFeedAsync(NativeMod mod)
    {
        var path = fileSystem.Path.Combine(paths.StagingFolderPath, $"{mod.Id}-release.json");
        try
        {
            var downloaded = await downloads.DownloadAsync(mod.BuildFeedUrl!, path, true, null, CancellationToken.None);
            if (downloaded is not { IsSuccess: true })
                return null;
            using var feed = JsonDocument.Parse(fileSystem.File.ReadAllText(path));
            var part = feed.RootElement;
            if (mod.FeedSection != null && !part.TryGetProperty(mod.FeedSection, out part))
                return null;
            if (
                !part.TryGetProperty("Mod", out var file)
                || !file.TryGetProperty("Url", out var urlElement)
                || !file.TryGetProperty("Sha256", out var shaElement)
                || urlElement.GetString() is not { } url
                || shaElement.GetString() is not { } sha
                || !Regex.IsMatch(sha, "^[0-9A-Fa-f]{64}$")
            )
                return null;
            // What is downloaded goes into the game, so it only comes from the releases of the mod's author.
            var releases = $"https://github.com/{mod.Owner}/{mod.Repository}/releases/download/";
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.AbsoluteUri.StartsWith(releases, StringComparison.Ordinal))
                return null;
            // The rest of the address is the release's tag and the file.
            return uri.AbsoluteUri[releases.Length..].Split('/') is [var tag, var name] && mod.IsAsset(name)
                ? new(tag, uri.AbsoluteUri, 0, sha)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Could not read the feed of {Mod}", mod.Id);
            return null;
        }
    }

    private async Task<OperationResult<NativeModRelease>> GetRecentAsync(NativeMod mod)
    {
        var recent = _checkedAt.TryGetValue(mod.Id, out var checkedAt) && DateTime.UtcNow - checkedAt < Fresh;
        var latest = await GetLatestAsync(mod, refresh: !recent);
        // What was known before still holds while nobody can be asked.
        return latest.IsFailure && _latest.TryGetValue(mod.Id, out var known) ? known : latest;
    }

    public async Task<OperationResult<ModPack>> UpdateAsync(ModPack pack)
    {
        if (NativeMod.Find(pack.Id) is not { } mod)
            return pack;
        try
        {
            var latest = await GetTargetAsync(mod).WaitAsync(Patience);
            // Without an answer the mod is played as it is.
            if (latest.IsFailure || !IsOutdated(pack, latest.Value))
                return pack;
        }
        catch (TimeoutException)
        {
            return pack;
        }
        return await InstallAsync(mod);
    }

    public bool IsOutdated(ModPack pack, NativeModRelease latest)
    {
        try
        {
            if (RetroRewind.ReadVersion(pack.RootFolderPath) is { } version)
                return $"rr-{version}" != latest.Tag;
            return ReadInstalledTag(pack) != (GetChosen(pack.Id) ?? latest).Tag;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public string? GetInstalledVersion(ModPack pack)
    {
        try
        {
            if (RetroRewind.ReadVersion(pack.RootFolderPath) is { } version)
                return version.ToString();
            return ReadInstalledTag(pack) is { } tag ? NativeModRelease.VersionOf(tag) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string? ReadInstalledTag(ModPack pack)
    {
        var file = GetReleaseFilePath(pack);
        return fileSystem.File.Exists(file) ? fileSystem.File.ReadAllText(file).Trim() : null;
    }

    public async Task<OperationResult<ModPack>> InstallAsync(NativeMod mod)
    {
        if (Running != null)
            return Fail(t("mod_packs.native.busy"));

        Running = new(mod.Id, 0);
        using var cancellation = _cancellation = new();
        var folder = fileSystem.Path.Combine(paths.StagingFolderPath, "download");
        try
        {
            if (mod.UpdateServer != null)
                return await InstallRetroRewindAsync(mod, cancellation.Token);

            var latest = await GetTargetAsync(mod);
            if (latest.IsFailure)
                return latest.Error;
            var release = latest.Value;

            // Left over when the launcher was closed during a download.
            DeleteFolder(folder);
            var file = fileSystem.Path.Combine(folder, mod.FileName);
            var progress = new DownloadReporter(value => Running = new(mod.Id, value.Percentage));
            var downloaded = await downloads.DownloadAsync(release.Url, file, true, progress, cancellation.Token);
            if (downloaded.IsFailure)
                return downloaded.Error;

            // From here on it takes seconds, and stopping halfway would help nobody.
            Running = new(mod.Id, null);
            _cancellation = null;
            if (!await Task.Run(() => fileSystem.HasSha256(file, release.Sha256)))
                return Fail(t("mod_packs.native.damaged"));

            var installed = await library.ImportAsync(file);
            if (installed.IsSuccess)
                fileSystem.File.WriteAllText(GetReleaseFilePath(installed.Value), release.Tag);
            return installed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new OperationError { Message = t("mod_packs.install_error.failed", new { error = ex.Message }), Exception = ex };
        }
        finally
        {
            _cancellation = null;
            Running = null;
            var cleanup = TryCatch(() => DeleteFolder(folder));
            if (cleanup.IsFailure)
                logger.LogWarning(cleanup.Error.Exception, "Could not clean up {Folder}", folder);
        }
    }

    private async Task<OperationResult<ModPack>> InstallRetroRewindAsync(NativeMod mod, CancellationToken token)
    {
        var installed = await RetroRewind.InstallAsync(mod, percentage => Running = new(mod.Id, percentage), token);
        if (installed.IsFailure)
            return installed.Error;
        // What is newest may have changed while it was busy.
        _latest.Remove(mod.Id);
        return library.GetPacks().FirstOrDefault(pack => pack.Id == mod.Id) is { } pack ? pack : Fail(t("mod_packs.native.damaged"));
    }

    public void Cancel() => _cancellation?.Cancel();

    // Inside the mod's folder, so replacing the mod by hand forgets it.
    private string GetReleaseFilePath(ModPack pack) => fileSystem.Path.Combine(pack.RootFolderPath, ReleaseFileName);

    private void DeleteFolder(string folder)
    {
        if (fileSystem.Directory.Exists(folder))
            fileSystem.Directory.Delete(folder, recursive: true);
    }

    /// <summary>Unlike <see cref="Progress{T}"/>, reports at once, so nothing arrives after the download is done.</summary>
    private sealed class DownloadReporter(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }
}
