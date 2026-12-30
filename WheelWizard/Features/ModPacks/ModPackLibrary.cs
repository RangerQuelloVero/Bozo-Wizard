using System.IO.Abstractions;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SharpCompress.Archives;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;
using WheelWizard.Shared.IO;

namespace WheelWizard.ModPacks;

public interface IModPackLibrary
{
    IReadOnlyList<ModPack> GetPacks();

    /// <summary>
    /// Installs a pack from an archive or a folder laid out for an SD card. A pack that is already installed gets
    /// updated: its choices, saves and "My Stuff" files are kept.
    /// </summary>
    Task<OperationResult<ModPack>> ImportAsync(string sourcePath);

    OperationResult Remove(ModPack pack);

    /// <summary>The 1-based choice of every option, where 0 is disabled.</summary>
    IReadOnlyDictionary<RiivolutionOption, int> GetChoices(ModPack pack);

    OperationResult SetChoice(ModPack pack, RiivolutionOption option, int choice);
    OperationResult ResetChoices(ModPack pack);
}

public sealed class ModPackLibrary(IFileSystem fileSystem, IModPackPaths paths, ILogger<ModPackLibrary> logger) : IModPackLibrary
{
    private const string RiivolutionFolder = "riivolution";
    private static readonly string[] ArchiveExtensions = [".zip", ".7z", ".rar"];
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public IReadOnlyList<ModPack> GetPacks()
    {
        if (!fileSystem.Directory.Exists(paths.RootFolderPath))
            return [];

        var packs = new List<ModPack>();
        foreach (var folder in fileSystem.Directory.GetDirectories(paths.RootFolderPath))
        {
            var pack = ReadPack(folder);
            if (pack.IsSuccess)
                packs.Add(pack.Value);
            else
                logger.LogWarning("Skipping mod pack in {Folder}: {Message}", folder, pack.Error.Message);
        }
        return packs.OrderBy(pack => pack.Title, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public Task<OperationResult<ModPack>> ImportAsync(string sourcePath) => Task.Run(() => Import(sourcePath));

    private OperationResult<ModPack> Import(string sourcePath)
    {
        var staging = fileSystem.Path.Combine(paths.StagingFolderPath, fileSystem.Path.GetRandomFileName());
        try
        {
            var source = sourcePath;
            if (!fileSystem.Directory.Exists(sourcePath))
            {
                source = fileSystem.Path.Combine(staging, "archive");
                var extracted = Extract(sourcePath, source);
                if (extracted.IsFailure)
                    return extracted.Error;
            }

            var found = FindPack(source);
            if (found.IsFailure)
                return found.Error;

            var staged = fileSystem.Path.Combine(staging, "pack");
            var copied = CopyPack(found.Value, staged);
            if (copied.IsFailure)
                return copied.Error;

            var target = paths.GetPackFolderPath(found.Value.Id);
            Publish(staged, target, fileSystem.Path.Combine(staging, "previous"));
            return ReadPack(target);
        }
        catch (Exception ex)
        {
            return new OperationError { Message = t("mod_packs.install_error.failed", new { error = ex.Message }), Exception = ex };
        }
        finally
        {
            var cleanup = TryCatch(() => DeleteFolder(staging));
            if (cleanup.IsFailure)
                logger.LogWarning(cleanup.Error.Exception, "Could not clean up {Folder}", staging);
        }
    }

    private OperationResult Extract(string archivePath, string destination)
    {
        if (!ArchiveExtensions.Contains(fileSystem.Path.GetExtension(archivePath), StringComparer.OrdinalIgnoreCase))
            return Fail(t("mod_packs.install_error.file_type"));

        using var stream = fileSystem.File.OpenRead(archivePath);
        using var archive = ArchiveFactory.OpenArchive(stream);
        foreach (var entry in archive.Entries)
        {
            // Some programs, such as the tar of Windows, also list the folder that was packed.
            if (entry is { IsDirectory: true, Key: "./" or "." })
                continue;
            if (!PathSafety.TryGetPathWithinDirectory(destination, entry.Key ?? "", out var path))
                return Fail(t("mod_packs.install_error.unsafe_archive"));
            if (entry.IsDirectory)
            {
                fileSystem.Directory.CreateDirectory(path);
                continue;
            }
            fileSystem.Directory.CreateDirectory(fileSystem.Path.GetDirectoryName(path)!);
            using var input = entry.OpenEntryStream();
            using var output = fileSystem.File.Create(path);
            input.CopyTo(output);
        }
        return Ok();
    }

    /// <summary>Looks for the riivolution folder in the source, or one folder deeper as some archives wrap everything.</summary>
    private OperationResult<ModPack> FindPack(string source)
    {
        OperationError? error = null;
        foreach (var folder in fileSystem.Directory.GetDirectories(source).Prepend(source))
        {
            var pack = ReadPack(folder);
            if (pack.IsSuccess)
                return pack;
            // A pack that is there but unusable explains more than "nothing found".
            if (FindFolder(folder, RiivolutionFolder) != null)
                error ??= pack.Error;
        }
        return error ?? Fail(t("mod_packs.install_error.none_found"));
    }

    private OperationResult<ModPack> ReadPack(string root)
    {
        var folder = FindFolder(root, RiivolutionFolder);
        if (folder == null)
            return Fail(t("mod_packs.install_error.no_folder"));

        OperationError? error = null;
        foreach (var file in fileSystem.Directory.GetFiles(folder, "*.xml").Order(StringComparer.OrdinalIgnoreCase))
        {
            using var stream = fileSystem.File.OpenRead(file);
            var document = RiivolutionDocument.Parse(stream);
            if (document.IsSuccess)
            {
                var id = NativeMod.IdOf(fileSystem.Path.GetFileNameWithoutExtension(file).ToLowerInvariant());
                return Ok(new ModPack(id, root, file, document.Value));
            }
            // Some packs ship empty XML files next to the real one.
            if (fileSystem.FileInfo.New(file).Length > 0)
                error ??= document.Error;
        }
        return error ?? Fail(t("mod_packs.install_error.empty_folder"));
    }

    // Archives disagree on the casing, and not every file system ignores it.
    private string? FindFolder(string parent, string name) =>
        fileSystem
            .Directory.GetDirectories(parent)
            .FirstOrDefault(folder => fileSystem.Path.GetFileName(folder).Equals(name, StringComparison.OrdinalIgnoreCase));

    private OperationResult CopyPack(ModPack source, string destination)
    {
        // Someone may pick a whole SD card, so only take what this pack refers to.
        var entries = fileSystem.Directory.GetFileSystemEntries(source.RootFolderPath);
        var wanted = source.Document.TopLevelPaths;
        var copied = 0;
        foreach (var entry in entries)
        {
            var name = fileSystem.Path.GetFileName(entry);
            if (name.Equals(RiivolutionFolder, StringComparison.OrdinalIgnoreCase) || wanted?.Contains(name) == false)
                continue;
            Copy(entry, fileSystem.Path.Combine(destination, name));
            copied++;
        }
        if (copied == 0 && wanted?.Count > 0)
            return Fail(t("mod_packs.install_error.files_missing", new { files = string.Join(", ", wanted) }));

        var xmlFolder = fileSystem.Path.Combine(destination, RiivolutionFolder);
        Copy(source.XmlFilePath, fileSystem.Path.Combine(xmlFolder, fileSystem.Path.GetFileName(source.XmlFilePath)));
        return Ok();
    }

    private void Publish(string staged, string target, string previous)
    {
        fileSystem.Directory.CreateDirectory(paths.RootFolderPath);
        if (!fileSystem.Directory.Exists(target))
        {
            fileSystem.Directory.Move(staged, target);
            return;
        }

        CopyUserFiles(target, staged);
        fileSystem.Directory.Move(target, previous);
        try
        {
            fileSystem.Directory.Move(staged, target);
        }
        catch
        {
            fileSystem.Directory.Move(previous, target);
            throw;
        }
    }

    /// <summary>Carries over what belongs to the player: "My Stuff" files the update does not bring itself, and saves.</summary>
    private void CopyUserFiles(string installed, string staged)
    {
        var isPulsar = fileSystem.Directory.Exists(fileSystem.Path.Combine(staged, HnsPulsar.Folder));
        foreach (var file in fileSystem.Directory.GetFiles(installed, "*", SearchOption.AllDirectories))
        {
            var relative = fileSystem.Path.GetRelativePath(installed, file);
            var folders = relative.Replace('\\', '/').Split('/')[..^1];
            var isSave = folders is [RiivolutionFolder, "save", ..];
            var isPatch = isPulsar && string.Join('/', folders).Contains("hns/Patches", StringComparison.OrdinalIgnoreCase);
            if (!isSave && !isPatch && !folders.Any(name => name.Replace(" ", "").Equals("MyStuff", StringComparison.OrdinalIgnoreCase)))
                continue;
            var kept = isPulsar ? HnsPulsar.Moved(relative.Replace('\\', '/')) : relative;
            var destination = fileSystem.Path.Combine(staged, kept);
            if (isSave || !fileSystem.File.Exists(destination))
                Copy(file, destination);
        }
    }

    private void Copy(string source, string destination)
    {
        if (!fileSystem.Directory.Exists(source))
        {
            fileSystem.Directory.CreateDirectory(fileSystem.Path.GetDirectoryName(destination)!);
            fileSystem.File.Copy(source, destination, true);
            return;
        }
        fileSystem.Directory.CreateDirectory(destination);
        foreach (var entry in fileSystem.Directory.GetFileSystemEntries(source))
            Copy(entry, fileSystem.Path.Combine(destination, fileSystem.Path.GetFileName(entry)));
    }

    public OperationResult Remove(ModPack pack) =>
        TryCatch(() =>
        {
            DeleteFolder(paths.GetPackFolderPath(pack.Id));
            fileSystem.File.Delete(paths.GetChoicesFilePath(pack.Id));
            // Gone with the pack, so its record must not stay behind.
            if (paths.GetMyStuffFilePath(pack.Id) is { Length: > 0 } record && fileSystem.File.Exists(record))
                fileSystem.File.Delete(record);
            if (paths.GetMyStuffBackupPath(pack.Id) is { Length: > 0 } backup)
                DeleteFolder(backup);
        });

    private void DeleteFolder(string folder)
    {
        if (fileSystem.Directory.Exists(folder))
            fileSystem.Directory.Delete(folder, recursive: true);
    }

    public IReadOnlyDictionary<RiivolutionOption, int> GetChoices(ModPack pack)
    {
        var saved = ReadSavedChoices(pack);
        return pack.Document.Options.ToDictionary(
            option => option,
            option =>
            {
                if (!saved.TryGetValue(option.Key, out var name))
                    return option.DefaultChoice;
                if (name.Length == 0)
                    return 0;
                var index = option.Choices.ToList().IndexOf(name);
                return index < 0 ? option.DefaultChoice : index + 1;
            }
        );
    }

    public OperationResult SetChoice(ModPack pack, RiivolutionOption option, int choice)
    {
        if (choice < 0 || choice > option.Choices.Count)
            return Fail($"\"{option.Name}\" has no choice {choice}.");
        var saved = ReadSavedChoices(pack);
        // By name, so an update that adds or moves choices does not silently pick another one.
        saved[option.Key] = choice == 0 ? "" : option.Choices[choice - 1];
        return TryCatch(
            () => fileSystem.File.WriteAllText(paths.GetChoicesFilePath(pack.Id), JsonSerializer.Serialize(saved, JsonOptions))
        );
    }

    public OperationResult ResetChoices(ModPack pack) => TryCatch(() => fileSystem.File.Delete(paths.GetChoicesFilePath(pack.Id)));

    private Dictionary<string, string> ReadSavedChoices(ModPack pack)
    {
        var file = paths.GetChoicesFilePath(pack.Id);
        if (!fileSystem.File.Exists(file))
            return [];
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(fileSystem.File.ReadAllText(file)) ?? [];
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Ignoring unreadable mod pack choices in {File}", file);
            return [];
        }
    }
}
