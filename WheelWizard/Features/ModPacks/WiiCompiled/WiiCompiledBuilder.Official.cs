using System.Diagnostics;
using WheelWizard.GitHub;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;
using WheelWizard.Shared.IO;

namespace WheelWizard.ModPacks;

/// <summary>
/// Retro Rewind is what WiiCompiled was made for: its own setup compiles it, with what it needs to play online.
/// </summary>
public sealed partial class WiiCompiledBuilder
{
    private const string OfficialOwner = "patchzyy";
    private const string OfficialRepository = "Wiicompiled";

    private string ReadModVersion(ModPack pack) =>
        new RetroRewindUpdates(downloads, null!, files, logger).ReadVersion(pack.RootFolderPath)?.ToString() ?? "";

    // Its code is part of the program, so another version of the mod needs another program.
    private bool IsOfficialBuildOutdated(ModPack pack) =>
        FindGame(pack.Id) != null && files.File.ReadAllText(BuiltFile(pack.Id)).Trim() != ReadModVersion(pack);

    private async Task<OperationResult> BuildOfficialAsync(ModPack pack, string game, CancellationToken token)
    {
        // The newest one, as playing online can stop working with an older one.
        var releases = await gitHub.GetReleasesAsync(OfficialOwner, OfficialRepository, 5);
        if (releases.IsFailure)
            return Fail(t("mod_packs.wiicompiled.source_failed"));
        var setup = releases
            .Value.Where(release => !release.Prerelease)
            .OrderByDescending(release => release.PublishedAt)
            .SelectMany(release => release.Assets)
            .Where(asset => asset.Name == "WiiCompiled-Setup.exe" && asset.GetSha256() != null)
            .Select(asset => new WiiCompiledTool("official", asset.BrowserDownloadUrl, asset.Size, asset.GetSha256()!))
            .FirstOrDefault();
        if (setup == null)
            return Fail(t("mod_packs.wiicompiled.source_failed"));

        var downloaded = await Tools.DownloadAsync(
            setup,
            percentage => Report(pack, WiiCompiledPhase.Downloading, percentage * PreparingStart / 100),
            token
        );
        if (downloaded.IsFailure)
            return downloaded.Error;

        Report(pack, WiiCompiledPhase.Preparing, PreparingStart);
        var folder = SourceFolder(pack.Id);
        files.Directory.CreateDirectory(folder);
        files.File.Delete(BuiltFile(pack.Id));
        // Before the setup runs, as it makes a UserData of its own when there is none.
        RestoreUserData(pack.Id);
        var start = new ProcessStartInfo(downloaded.Value) { WorkingDirectory = folder };
        foreach (
            var argument in new[]
            {
                "--silent",
                "--portable",
                "--install-dir",
                files.Path.Combine(folder, "Install"),
                "--progress-json",
                "--game",
                files.Path.GetFullPath(game),
                "--retro-dir",
                files.Path.GetFullPath(files.Path.Combine(pack.RootFolderPath, "RetroRewind6")),
                "--download-retro-wfc-payload",
            }
        )
            start.ArgumentList.Add(argument);
        string? error = null;
        var exitCode = await RunAsync(
            start,
            line =>
            {
                if (WiiCompiledOutput.ReadSetup(line) is not { } message)
                    return;
                if (message.Percentage is { } percentage)
                    Report(pack, WiiCompiledPhase.Compiling, PreparingStart + percentage * (99 - PreparingStart) / 100);
                error ??= message.Error;
            },
            token
        );
        if (exitCode != 0 || error != null)
            return Failed(error ?? $"WiiCompiled-Setup.exe: {exitCode}");
        if (!files.File.Exists(files.Path.Combine(folder, WiiCompiledGame.For(pack.Id).Program)))
            return Failed(WiiCompiledGame.For(pack.Id).Program);
        files.File.WriteAllText(BuiltFile(pack.Id), ReadModVersion(pack));
        return Ok();
    }
}
