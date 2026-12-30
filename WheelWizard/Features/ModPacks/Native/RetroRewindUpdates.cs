using System.IO.Abstractions;
using System.IO.Compression;
using Microsoft.Extensions.Logging;
using WheelWizard.ModPacks.Domain;
using WheelWizard.Shared.Downloads;
using WheelWizard.Shared.IO;

namespace WheelWizard.ModPacks.Native;

/// <summary>
/// Installs and updates Retro Rewind the way its own launchers do: one large download, then one small one for every
/// version that came after it, with a list of the files to take away. Its server gives no checksums, so what protects a
/// download is HTTPS and a zip that opens.
/// </summary>
public sealed class RetroRewindUpdates(IDownloadService downloads, IModPackPaths paths, IFileSystem files, ILogger logger)
{
    private const string PackFolder = "RetroRewind6";
    private const string XmlFile = "RetroRewind6.xml";
    private static readonly string[] Hosts = ["https://update.rwfc.net/", "https://cdn.update.rwfc.net/"];

    /// <summary>About what the first download is.</summary>
    public const long InstallSize = 2_100_000_000;

    // Older ones cannot be updated from.
    private static readonly Version OldestUpdatable = new(3, 2, 6);

    public sealed record Update(Version Version, string Url);

    public async Task<OperationResult<IReadOnlyList<Update>>> ReadUpdatesAsync(NativeMod mod, CancellationToken token)
    {
        var list = await ReadAsync(mod, "RetroRewindVersion.txt", token);
        if (list.IsFailure)
            return list.Error;
        var updates = Lines(list.Value)
            .Where(parts => parts.Length >= 2 && Version.TryParse(parts[0], out _) && IsOfRetroRewind(parts[1]))
            .Select(parts => new Update(Version.Parse(parts[0]), parts[1]))
            .OrderBy(update => update.Version)
            .ToArray();
        return updates.Length > 0 ? Ok<IReadOnlyList<Update>>(updates) : Fail(t("mod_packs.native.unavailable"));
    }

    /// <summary>The version of what is in that folder, or null when there is no Retro Rewind in it.</summary>
    public Version? ReadVersion(string packFolder)
    {
        var file = files.Path.Combine(packFolder, PackFolder, "version.txt");
        return files.File.Exists(file) && Version.TryParse(files.File.ReadAllText(file).Trim(), out var version) ? version : null;
    }

    /// <param name="report">The percentage of a download, or null while files are being put in place.</param>
    public async Task<OperationResult> InstallAsync(NativeMod mod, Action<int?> report, CancellationToken token)
    {
        var updates = await ReadUpdatesAsync(mod, token);
        if (updates.IsFailure)
            return updates.Error;

        var target = paths.GetPackFolderPath(mod.Id);
        var work = files.Path.Combine(paths.StagingFolderPath, "retro-rewind");
        try
        {
            if (ReadVersion(target) is not { } installed || installed < OldestUpdatable)
            {
                var full = await InstallFullAsync(mod, target, work, report, token);
                if (full.IsFailure)
                    return full;
            }

            var current = ReadVersion(target)!;
            var pending = updates.Value.Where(update => update.Version > current).ToArray();
            if (pending.Length == 0)
                return Ok();
            var deletions = await ReadAsync(mod, "RetroRewindDelete.txt", token);
            if (deletions.IsFailure)
                return deletions.Error;

            foreach (var update in pending)
            {
                var removed = Lines(deletions.Value)
                    .Where(parts =>
                        parts.Length >= 2 && Version.TryParse(parts[0], out var version) && version > current && version <= update.Version
                    )
                    .Select(parts => parts[1])
                    .ToArray();
                var applied = await ApplyAsync(update, removed, target, work, report, token);
                if (applied.IsFailure)
                    return applied;
                current = update.Version;
            }
            return Ok();
        }
        finally
        {
            var cleanup = TryCatch(() => Delete(work));
            if (cleanup.IsFailure)
                logger.LogWarning(cleanup.Error.Exception, "Could not clean up {Folder}", work);
        }
    }

    private async Task<OperationResult> InstallFullAsync(
        NativeMod mod,
        string target,
        string work,
        Action<int?> report,
        CancellationToken token
    )
    {
        var address = await ReadAsync(mod, "RetroRewindInstall.txt", token);
        if (address.IsFailure)
            return address.Error;
        var url = address.Value.Trim();
        if (!IsOfRetroRewind(url))
            return Fail(t("mod_packs.native.unavailable"));

        Delete(work);
        var archive = files.Path.Combine(work, "full.zip");
        var downloaded = await downloads.DownloadAsync(url, archive, true, new Reporter(value => report(value)), token);
        if (downloaded.IsFailure)
            return downloaded.Error;
        report(null);

        var staged = files.Path.Combine(work, "pack");
        var extracted = await Task.Run(() => Extract(archive, staged, token), token);
        if (extracted.IsFailure)
            return extracted;
        files.File.Delete(archive);

        var riivolution = files.Path.Combine(staged, "riivolution");
        if (ReadVersion(staged) == null || !files.File.Exists(files.Path.Combine(riivolution, XmlFile)))
            return Fail(t("mod_packs.native.damaged"));
        // The launcher takes the first one it finds.
        foreach (var other in files.Directory.GetFiles(riivolution, "*.xml"))
        {
            if (!files.Path.GetFileName(other).Equals(XmlFile, StringComparison.OrdinalIgnoreCase))
                files.File.Delete(other);
        }

        files.Directory.CreateDirectory(paths.RootFolderPath);
        if (!files.Directory.Exists(target))
        {
            files.Directory.Move(staged, target);
            return Ok();
        }
        // What belongs to the player moves along.
        foreach (
            var kept in new[]
            {
                files.Path.Combine("riivolution", "save"),
                files.Path.Combine(PackFolder, "My Stuff"),
                files.Path.Combine(PackFolder, "MyStuff"),
            }
        )
        {
            var from = files.Path.Combine(target, kept);
            var to = files.Path.Combine(staged, kept);
            if (!files.Directory.Exists(from))
                continue;
            Delete(to);
            files.Directory.CreateDirectory(files.Path.GetDirectoryName(to)!);
            files.Directory.Move(from, to);
        }
        files.Directory.Move(target, files.Path.Combine(work, "previous"));
        files.Directory.Move(staged, target);
        return Ok();
    }

    private async Task<OperationResult> ApplyAsync(
        Update update,
        string[] removed,
        string target,
        string work,
        Action<int?> report,
        CancellationToken token
    )
    {
        var archive = files.Path.Combine(work, "update.zip");
        var downloaded = await downloads.DownloadAsync(update.Url, archive, true, new Reporter(value => report(value)), token);
        if (downloaded.IsFailure)
            return downloaded.Error;
        report(null);

        var staged = files.Path.Combine(work, "update");
        Delete(staged);
        var extracted = await Task.Run(() => Extract(archive, staged, token), token);
        if (extracted.IsFailure)
            return extracted;

        foreach (var path in removed)
        {
            if (!PathSafety.TryGetPathWithinDirectory(target, path.TrimStart('/', '\\'), out var file))
                return Fail(t("mod_packs.native.damaged"));
            if (files.File.Exists(file))
                files.File.Delete(file);
        }
        foreach (var file in files.Directory.GetFiles(staged, "*", SearchOption.AllDirectories))
        {
            var destination = files.Path.Combine(target, files.Path.GetRelativePath(staged, file));
            files.Directory.CreateDirectory(files.Path.GetDirectoryName(destination)!);
            files.File.Move(file, destination, true);
        }
        // Only now, so a version that was applied halfway is applied again.
        files.File.WriteAllText(files.Path.Combine(target, PackFolder, "version.txt"), update.Version.ToString());
        Delete(staged);
        return Ok();
    }

    private OperationResult Extract(string archivePath, string destination, CancellationToken token)
    {
        using var stream = files.File.OpenRead(archivePath);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        if (files.LacksSpace(paths.StagingFolderPath, archive.Entries.Sum(entry => entry.Length)))
            return DriveExtensions.DiskFull();
        files.Directory.CreateDirectory(destination);
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.FullName.EndsWith('/'))
                continue;
            if (!PathSafety.TryGetPathWithinDirectory(destination, entry.FullName, out var target))
                return Fail(t("mod_packs.install_error.unsafe_archive"));
            files.Directory.CreateDirectory(files.Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = files.File.Create(target);
            input.CopyTo(output);
        }
        return Ok();
    }

    private async Task<OperationResult<string>> ReadAsync(NativeMod mod, string name, CancellationToken token)
    {
        var file = files.Path.Combine(paths.StagingFolderPath, "lists", name);
        var downloaded = await downloads.DownloadAsync(mod.UpdateServer + name, file, true, null, token);
        // Not in one expression: a string also converts to an error.
        if (downloaded.IsFailure)
            return downloaded.Error;
        return files.File.ReadAllText(file);
    }

    private static IEnumerable<string[]> Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static bool IsOfRetroRewind(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && Hosts.Any(host => uri.AbsoluteUri.StartsWith(host, StringComparison.Ordinal));

    private void Delete(string folder)
    {
        if (files.Directory.Exists(folder))
            files.Directory.Delete(folder, recursive: true);
    }

    private sealed class Reporter(Action<int> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value.Percentage);
    }
}
