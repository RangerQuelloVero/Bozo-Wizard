using System.IO.Abstractions;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using WheelWizard.ApplicationData;
using WheelWizard.ApplicationLifecycle.Logging;
using WheelWizard.Dolphin.Paths;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Native;

namespace WheelWizard.Diagnostics;

public interface IProblemReport
{
    /// <summary>Puts the recent logs in a zip in that folder, to send to whoever looks into a problem.</summary>
    OperationResult<string> Create(string folder);
}

/// <summary>
/// Only logs, a short description of the PC and the Crash.pul of the mods go in: never saves, game files or anything else
/// of the NAND. Names of Windows users and friend codes are taken out of the logs.
/// </summary>
public sealed partial class ProblemReport(
    IFileSystem files,
    IApplicationDataLocation applicationData,
    IModPackLibrary library,
    INativeModService native,
    IDolphinPaths dolphinPaths
) : IProblemReport
{
    private const int DaysOfLogs = 5;

    // The end of a log says what went wrong.
    private const int MostPerFile = 2 * 1024 * 1024;

    [GeneratedRegex(@"(?<=(Users|home)[\\/]+)[^\\/\r\n""']+", RegexOptions.IgnoreCase)]
    private static partial Regex UserFolder();

    [GeneratedRegex(@"\b\d{4}-\d{4}-\d{4}\b")]
    private static partial Regex FriendCodes();

    public OperationResult<string> Create(string folder)
    {
        try
        {
            files.Directory.CreateDirectory(folder);
            var target = files.Path.Combine(folder, $"BozoWizard-report-{DateTime.Now:yyyy-MM-dd-HHmmss}.zip");
            using (var stream = files.File.Create(target))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                Add(zip, "info.txt", Info());
                foreach (var log in Logs())
                    Add(zip, log.Name, Tail(log.Path));
                foreach (var crash in Crashes())
                {
                    // Binary: registers and the call stack at the moment of the crash, as the game left them.
                    using var entry = zip.CreateEntry(crash.Name).Open();
                    entry.Write(files.File.ReadAllBytes(crash.Path));
                }
            }
            return target;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new OperationError { Message = exception.Message, Exception = exception };
        }
    }

    private string Info()
    {
        var info = new StringBuilder();
        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        info.AppendLine($"Bozo Wizard {version?.InformationalVersion}");
        info.AppendLine($"Made {DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}");
        info.AppendLine($"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}");
        info.AppendLine($"{Environment.ProcessorCount} threads, {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 30} GB of memory");
        info.AppendLine($"Data folder: {applicationData.DirectoryPath}");
        info.AppendLine("Mods:");
        foreach (var pack in library.GetPacks())
            info.AppendLine($"  {pack.Id}: {native.GetInstalledVersion(pack) ?? "added by hand"}");
        // A Crash.pul stays until the next crash, so its date says whether it is the one being reported.
        foreach (var crash in Crashes())
            info.AppendLine($"{crash.Name}: written {files.File.GetLastWriteTime(crash.Path):yyyy-MM-dd HH:mm:ss}");
        return info.ToString();
    }

    private IEnumerable<(string Name, string Path)> Logs()
    {
        var own = files.Path.Combine(applicationData.DirectoryPath, LogFileFactory.LogsFolderName);
        if (files.Directory.Exists(own))
            foreach (var path in files.Directory.GetFiles(own, "log*.txt").OrderDescending().Take(DaysOfLogs))
                yield return ("logs/" + files.Path.GetFileName(path), path);

        // What compiling with WiiCompiled said. Its folders are huge, so only the first levels are looked at.
        var compiled = files.Path.Combine(applicationData.DirectoryPath, "WiiCompiled");
        if (!files.Directory.Exists(compiled))
            yield break;
        var shallow = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 };
        foreach (var name in new[] { "build.log", "compile.log" })
        foreach (var path in files.Directory.GetFiles(compiled, name, shallow))
            yield return ("wiicompiled/" + files.Path.GetRelativePath(compiled, path).Replace('\\', '/'), path);
    }

    // Each Pulsar mod writes its own, in its folder of Dolphin's NAND.
    private IEnumerable<(string Name, string Path)> Crashes()
    {
        var pulsar = files.Path.Combine(dolphinPaths.WiiFolderPath, "shared2", "Pulsar");
        if (!files.Directory.Exists(pulsar))
            yield break;
        foreach (var mod in files.Directory.GetDirectories(pulsar).Order())
        {
            var path = files.Path.Combine(mod, "Crash.pul");
            if (files.File.Exists(path))
                yield return ($"dolphin/{files.Path.GetFileName(mod)}/Crash.pul", path);
        }
    }

    private string Tail(string path)
    {
        // The log of today is still being written.
        using var stream = files.FileStream.New(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length > MostPerFile)
            stream.Seek(-MostPerFile, SeekOrigin.End);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static void Add(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(FriendCodes().Replace(UserFolder().Replace(text, "user"), "xxxx-xxxx-xxxx"));
    }
}
