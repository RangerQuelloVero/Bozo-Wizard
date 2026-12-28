using System.ComponentModel;
using System.Diagnostics;
using System.IO.Abstractions;
using System.IO.Compression;
using WheelWizard.GitHub;
using WheelWizard.GitHub.Domain;
using WheelWizard.ProgramInstallation;
using WheelWizard.Shared.Downloads;
using WheelWizard.Shared.Processes;

namespace WheelWizard.AutoUpdating.Platforms;

/// <summary>An installed copy runs the new installer; a portable one replaces its own file.</summary>
public class WindowsUpdatePlatform(
    IFileSystem fileSystem,
    IDownloadService downloads,
    IApplicationProcess application,
    IProcessLauncher processes,
    IProgramInstallation installation
) : IUpdatePlatform
{
    public const string SetupName = "BozoWizard-Setup.exe";
    public const string PortableName = "BozoWizard-Portable.zip";

    /// <summary>In the temporary folder. The installer is still running from it when the launcher closes.</summary>
    public const string FolderName = "BozoWizard-Update";
    private const string ProgramName = "BozoWizard.exe";

    // What Windows answers when someone presses No on its administrator question.
    private const int ElevationDeclined = 1223;

    public bool SupportsAutomaticUpdate => true;

    private bool IsInstalled => installation.Kind == ProgramKind.Installed;

    public GithubAsset? GetAssetForCurrentPlatform(GithubRelease release)
    {
        var name = IsInstalled ? SetupName : PortableName;
        return release.Assets.FirstOrDefault(asset => asset.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<OperationResult> ExecuteUpdateAsync(
        GithubAsset asset,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        // Portable programs may be anywhere, the temporary folder is always writable.
        var folder = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), FolderName);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = fileSystem.Path.Combine(folder, asset.Name);
            progress?.Report(new DownloadProgress(0, null));
            var downloaded = await downloads.DownloadAsync(asset.BrowserDownloadUrl, file, true, progress, cancellationToken);
            if (downloaded.IsFailure)
                return downloaded.Error;
            cancellationToken.ThrowIfCancellationRequested();
            if (asset.GetSha256() is not { } checksum || !fileSystem.HasSha256(file, checksum))
            {
                fileSystem.File.Delete(file);
                return Fail(t("updates.damaged"));
            }

            if (IsInstalled)
                StartSetup(file);
            else if (application.ExecutablePath is { } program)
                StartReplacing(program, file);
            else
                return Fail(t("message_warning.unable_update_wh_wz.extra.reason_location"));
            application.Exit(0);
            return Ok();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ElevationDeclined)
        {
            return Fail(t("updates.declined"));
        }
        catch (UnauthorizedAccessException ex)
        {
            return new OperationError { Message = t("message_warning.unable_update_wh_wz.extra.reason_location"), Exception = ex };
        }
        catch (Exception ex)
        {
            return new OperationError { Message = $"Failed to prepare application update: {ex.Message}", Exception = ex };
        }
    }

    // It waits for this program to close, and opens the new one.
    private void StartSetup(string setup) =>
        processes.Start(
            new ProcessStartInfo
            {
                FileName = setup,
                Arguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART",
                UseShellExecute = true,
                Verb = "runas",
            }
        );

    private void StartReplacing(string program, string archive)
    {
        var next = fileSystem.Path.ChangeExtension(program, null) + "_new.exe";
        using (var stream = fileSystem.File.OpenRead(archive))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
        using (var source = (zip.GetEntry(ProgramName) ?? throw new InvalidDataException($"{ProgramName} is missing.")).Open())
        using (var target = fileSystem.File.Create(next))
            source.CopyTo(target);
        fileSystem.File.Delete(archive);

        processes.Start(AfterExit.Run(application.Id, ReplaceScript(program, next)));
    }

    // The old program comes back when the new one cannot take its place.
    private static string ReplaceScript(string program, string next)
    {
        var (current, replacement, old) = (
            ShellQuoting.QuotePowerShellArgument(program),
            ShellQuoting.QuotePowerShellArgument(next),
            ShellQuoting.QuotePowerShellArgument(program + ".old")
        );
        return $$"""
            Remove-Item -LiteralPath {{old}} -Force -ErrorAction SilentlyContinue
            for ($i = 0; $i -lt 20; $i++) {
                try { Move-Item -LiteralPath {{current}} -Destination {{old}} -Force -ErrorAction Stop; break } catch { Start-Sleep -Milliseconds 500 }
            }
            try { Move-Item -LiteralPath {{replacement}} -Destination {{current}} -ErrorAction Stop }
            catch { Move-Item -LiteralPath {{old}} -Destination {{current}} -ErrorAction SilentlyContinue }
            Remove-Item -LiteralPath {{old}} -Force -ErrorAction SilentlyContinue
            Start-Process -FilePath {{current}}
            """;
    }
}
