using System.IO.Abstractions;
using System.IO.Compression;
using System.Security.Cryptography;
using WheelWizard.Shared.Downloads;
using WheelWizard.Shared.IO;

namespace WheelWizard.ModPacks;

/// <summary>One of the downloads a build needs. All are exactly the versions the build was tried with.</summary>
public sealed record WiiCompiledTool(string Id, string Url, long Size, string Sha256)
{
    /// <summary>MKW100 changes the libraries it builds with git.</summary>
    public static readonly WiiCompiledTool Git = new(
        "git",
        "https://github.com/git-for-windows/git/releases/download/v2.56.1.windows.2/MinGit-2.56.1.2-64-bit.zip",
        52_686_313,
        "e9a9cad9be796c049d2bf709aadb728d85615011675b8e0c67548bda66f30d28"
    );

    /// <summary>MKW100 converts the mod's code with Python.</summary>
    public static readonly WiiCompiledTool Python = new(
        "python",
        "https://www.python.org/ftp/python/3.13.9/python-3.13.9-embed-amd64.zip",
        10_926_675,
        "91d828c2da3a029b41699e918674a0cb379c02cf20dab9c501306885f837402a"
    );

    /// <summary>MKW100's translator is built from source.</summary>
    public static readonly WiiCompiledTool DotNet = new(
        "dotnet",
        "https://builds.dotnet.microsoft.com/dotnet/Sdk/8.0.428/dotnet-sdk-8.0.428-win-x64.zip",
        285_304_526,
        "3528049a139fa0e336e340c82c1266532f497a4ba439747eca647078691c49c5"
    );

    /// <summary>WiiCompiled itself: the compiler, and the way to get everything out of the game's file.</summary>
    public static readonly WiiCompiledTool Setup = new(
        "setup",
        "https://github.com/patchzyy/Wiicompiled/releases/download/v0.9.14/WiiCompiled-Setup.exe",
        294_350_243,
        "9db3592c34f2b3546aa9ccf61152b860a88e7f620b98a9c8411f01844abbb53d"
    );

    public static readonly IReadOnlyList<WiiCompiledTool> Archives = [Git, Python, DotNet];
    public static readonly long TotalSize = Archives.Sum(tool => tool.Size) + Setup.Size;
}

/// <summary>Downloads the tools and keeps them inside the launcher's folder; nothing is installed in Windows.</summary>
public sealed class WiiCompiledToolStore(IFileSystem files, IDownloadService downloads, string rootFolder)
{
    private const string ReadyFileName = "ready.txt";

    public string GetFolder(WiiCompiledTool tool) => files.Path.Combine(rootFolder, "tools", tool.Id);

    public bool IsReady(WiiCompiledTool tool)
    {
        var ready = files.Path.Combine(GetFolder(tool), ReadyFileName);
        return files.File.Exists(ready) && files.File.ReadAllText(ready).Trim() == tool.Sha256;
    }

    /// <summary>The checked download. One that is still there is used again.</summary>
    public async Task<OperationResult<string>> DownloadAsync(WiiCompiledTool tool, Action<int> report, CancellationToken cancellationToken)
    {
        var path = files.Path.Combine(rootFolder, "downloads", files.Path.GetFileName(new Uri(tool.Url).AbsolutePath));
        if (files.File.Exists(path) && await HasChecksumAsync(path, tool.Sha256, cancellationToken))
            return path;

        var downloaded = await downloads.DownloadAsync(tool.Url, path, true, new Reporter(report), cancellationToken);
        if (downloaded.IsFailure)
            return downloaded;
        if (await HasChecksumAsync(path, tool.Sha256, cancellationToken))
            return path;
        files.File.Delete(path);
        return Fail(t("mod_packs.native.damaged"));
    }

    public async Task<OperationResult> InstallAsync(WiiCompiledTool tool, Action<int> report, CancellationToken cancellationToken)
    {
        if (IsReady(tool))
            return Ok();
        var archive = await DownloadAsync(tool, report, cancellationToken);
        if (archive.IsFailure)
            return archive.Error;

        var folder = GetFolder(tool);
        files.DeleteFolder(folder);
        await ExtractAsync(archive.Value, folder, cancellationToken);
        // Last, so a folder that was only half unpacked is never used.
        files.File.WriteAllText(files.Path.Combine(folder, ReadyFileName), tool.Sha256);
        files.File.Delete(archive.Value);
        return Ok();
    }

    public Task ExtractAsync(string archivePath, string folder, CancellationToken cancellationToken) =>
        Task.Run(() => Extract(archivePath, folder, cancellationToken), cancellationToken);

    private void Extract(string archivePath, string folder, CancellationToken cancellationToken)
    {
        using var stream = files.File.OpenRead(archivePath);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.FullName.EndsWith('/'))
                continue;
            if (!PathSafety.TryGetPathWithinDirectory(folder, entry.FullName, out var target))
                throw new InvalidDataException(entry.FullName);
            files.Directory.CreateDirectory(files.Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = files.File.Create(target);
            input.CopyTo(output);
        }
    }

    private async Task<bool> HasChecksumAsync(string path, string expected, CancellationToken cancellationToken)
    {
        await using var stream = files.File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Unlike <see cref="Progress{T}"/>, reports at once, so nothing arrives after the download is done.</summary>
    private sealed class Reporter(Action<int> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value.Percentage);
    }
}

internal static class WiiCompiledFiles
{
    /// <summary>Also deletes files git made read-only. Folders that are links only lose the link.</summary>
    public static void DeleteFolder(this IFileSystem files, string folder)
    {
        if (!files.Directory.Exists(folder))
            return;
        var ownFiles = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in files.DirectoryInfo.New(folder).EnumerateFiles("*", ownFiles))
        {
            if (file.IsReadOnly)
                file.IsReadOnly = false;
        }
        files.Directory.Delete(folder, recursive: true);
    }

    public static void CopyFolder(this IFileSystem files, string source, string destination)
    {
        files.Directory.CreateDirectory(destination);
        foreach (var folder in files.Directory.EnumerateDirectories(source))
            files.CopyFolder(folder, files.Path.Combine(destination, files.Path.GetFileName(folder)));
        foreach (var file in files.Directory.EnumerateFiles(source))
            files.File.Copy(file, files.Path.Combine(destination, files.Path.GetFileName(file)), overwrite: true);
    }
}
