using System.Globalization;
using System.IO.Abstractions;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SharpCompress.Archives;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;
using WheelWizard.Shared.IO;

namespace WheelWizard.ModPacks.MyStuff;

/// <summary>Something that was downloaded once, for any mod to use.</summary>
/// <param name="Replaces">The character an added one of Retro Rewind was turned into a replacement of.</param>
/// <param name="Version">Which parts were kept when it was downloaded; see <see cref="Current"/>.</param>
public sealed record MyStuffItem(
    int Id,
    string Name,
    string Url,
    string Category,
    IReadOnlyList<string> Files,
    string? Replaces = null,
    int Version = 0
)
{
    /// <summary>Goes up when more of an archive is kept, so older downloads are asked to be made again.</summary>
    public const int Current = 2;
}

/// <summary>Something that was added to the "My Stuff" folder of a mod by the launcher.</summary>
/// <param name="Folder">Where its files are, from the root of the pack.</param>
public sealed record MyStuffEntry(int Id, string Name, string Url, string Folder, IReadOnlyList<string> Files);

/// <summary>Who a skin is on in one mod, and who it could be on.</summary>
public sealed record MyStuffCharacter(string Code, IReadOnlyList<CharacterChoice> Choices);

/// <summary>What an archive would add, before anything is touched.</summary>
/// <param name="Variants">Folders of the archive that hold other versions of the same files; one has to be picked.</param>
public sealed record MyStuffPlan(string ArchivePath, IReadOnlyList<string> Variants, IReadOnlyList<MyStuffPlanFile> Files)
{
    /// <summary>The character the files of an added one take the place of.</summary>
    public string? Replaces { get; init; }

    /// <summary>The files to add with this variant, one per name.</summary>
    public IReadOnlyList<MyStuffPlanFile> For(string? variant) =>
        Files
            .Where(file => !Variants.Contains(file.Folder) || file.Folder == variant)
            .DistinctBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
}

public sealed record MyStuffPlanFile(string Name, string Folder, string Key);

public interface IMyStuffService
{
    /// <summary>Whether the mod reads a "My Stuff" folder at all.</summary>
    bool IsSupported(ModPack pack);

    /// <summary>Everything that was downloaded.</summary>
    IReadOnlyList<MyStuffItem> GetLibrary();

    /// <summary>The picture kept with a download, or <see langword="null"/> without one.</summary>
    string? GetPicturePath(int id);

    OperationResult<MyStuffPlan> Read(string archivePath);

    /// <summary>Keeps a download. Mods that have an earlier version of it on get the new one.</summary>
    OperationResult Store(int id, string name, string url, string category, MyStuffPlan plan, string? variant, byte[]? picture);

    /// <summary>Takes a download out of every mod and throws it away.</summary>
    OperationResult Delete(int id);

    IReadOnlyList<MyStuffEntry> GetInstalled(ModPack pack);

    bool IsOn(ModPack pack, int id);

    /// <summary>
    /// The names of what has to be turned off for this one, because both change the same file.
    /// </summary>
    /// <param name="character">To ask about another character than the one chosen.</param>
    IReadOnlyList<string> FindReplaced(ModPack pack, int id, string? character = null);

    /// <inheritdoc cref="IMyStuffAssembler.GetCharacterIcons"/>
    IReadOnlyDictionary<string, byte[]> GetCharacterIcons();

    /// <summary><see langword="null"/> for a download that isn't the skin of one character.</summary>
    MyStuffCharacter? GetCharacter(ModPack pack, int id);

    /// <summary>Puts a skin on another character in this mod, right away if it is on.</summary>
    OperationResult SetCharacter(ModPack pack, int id, string character);

    /// <summary>Puts the files of a download in place and turns the option of the mod on.</summary>
    OperationResult Enable(ModPack pack, int id);

    OperationResult Remove(ModPack pack, int id);

    /// <summary>Builds the menu models and icons of what is on again, for a launch.</summary>
    OperationResult Refresh(ModPack pack);

    /// <summary>The folder the mod reads with its current options, or <see langword="null"/> while My Stuff is off.</summary>
    string? GetActiveFolder(ModPack pack);
}

public sealed class MyStuffService(
    IFileSystem files,
    IModPackLibrary library,
    IModPackPaths paths,
    IMyStuffAssembler assembler,
    ILogger<MyStuffService> logger
) : IMyStuffService
{
    /// <summary>What the game reads. Pictures and readme files of an archive stay out.</summary>
    private static readonly string[] GameFiles =
    [
        ".szs",
        ".brstm",
        ".brsar",
        ".thp",
        ".brres",
        ".bmg",
        ".brfnt",
        ".tpl",
        ".png",
        ".brwsd",
        ".brbnk",
    ];
    private static readonly string[] MusicFiles = [".brstm", ".brsar"];
    private static readonly string[] ArchiveExtensions = [".zip", ".7z", ".rar"];
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private const long LargestContent = 2_000_000_000;
    private const string ItemFileName = "item.json";
    private const string PictureFileName = "preview";
    private const string FilesFolderName = "files";

    public bool IsSupported(ModPack pack) => pack.Document.MyStuff.Count > 0;

    public IReadOnlyList<MyStuffEntry> GetInstalled(ModPack pack)
    {
        var record = RecordFile(pack);
        if (!files.File.Exists(record))
            return [];
        try
        {
            var entries = JsonSerializer.Deserialize<List<MyStuffEntry>>(files.File.ReadAllText(record)) ?? [];
            return entries.Select(entry => entry with { Folder = HnsPulsar.Moved(pack, entry.Folder) }).ToList();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Unreadable record of added files in {File}", record);
            return [];
        }
    }

    public string? GetActiveFolder(ModPack pack)
    {
        if (!IsSupported(pack))
            return null;
        var chosen = library.GetChoices(pack);
        var on = pack.Document.MyStuff.FirstOrDefault(folder =>
            chosen.Any(choice => choice.Key.Key == folder.OptionKey && choice.Value == folder.Choice)
        );
        return on != null && PathSafety.TryGetPathWithinDirectory(pack.RootFolderPath, on.Folder, out var path) ? path : null;
    }

    public OperationResult<MyStuffPlan> Read(string archivePath)
    {
        if (!ArchiveExtensions.Contains(files.Path.GetExtension(archivePath), StringComparer.OrdinalIgnoreCase))
            return Fail(t("mod_packs.install_error.file_type"));
        try
        {
            using var stream = files.File.OpenRead(archivePath);
            using var archive = ArchiveFactory.OpenArchive(stream);
            var found = new List<MyStuffPlanFile>();
            long size = 0;
            foreach (var entry in archive.Entries.Where(entry => !entry.IsDirectory))
            {
                var key = entry.Key ?? "";
                var parts = key.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                // Only the name is kept, so nothing can land outside the folder.
                if (parts.Length == 0 || !IsGameFile(CharacterParts.WithoutVoiceSuffix(parts[^1])) || parts.Contains("__MACOSX"))
                    continue;
                size += entry.Size;
                found.Add(new(CharacterParts.WithoutVoiceSuffix(parts[^1]), string.Join('/', parts[..^1]), key));
            }
            var replaces = ConvertAddedCharacter(found);
            found = NameIcons(found);
            if (found.Count == 0)
                return Fail(t("mod_packs.my_stuff.error.no_files"));
            if (size > LargestContent)
                return Fail(t("mod_packs.my_stuff.error.too_large"));

            var variants = found
                .GroupBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .SelectMany(group => group.Select(file => file.Folder))
                .Distinct()
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return Ok(new MyStuffPlan(archivePath, variants, found) { Replaces = replaces });
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or InvalidOperationException
                        or SharpCompress.Common.SharpCompressException
            )
        {
            return new OperationError { Message = t("mod_packs.install_error.unreadable", new { error = ex.Message }), Exception = ex };
        }
    }

    /// <summary>Turns an added character into a replacement of the one it was made from.</summary>
    /// <returns>That character, or <see langword="null"/> when there was nothing to turn.</returns>
    private static string? ConvertAddedCharacter(List<MyStuffPlanFile> found)
    {
        string? replaces = null;
        for (var i = 0; i < found.Count; i++)
        {
            if (CharacterParts.Convert(found[i].Name) is not { } converted)
                continue;
            found[i] = found[i] with { Name = converted.Name };
            replaces = converted.Character;
        }
        // These name the new slot in the lists of Retro Rewind.
        if (replaces != null)
            found.RemoveAll(file => file.Name.StartsWith("CharaName.", StringComparison.OrdinalIgnoreCase));
        return replaces;
    }

    /// <summary>Icons get the name the game has for them; other pictures are left out.</summary>
    private static List<MyStuffPlanFile> NameIcons(List<MyStuffPlanFile> found)
    {
        var character = CharacterParts.Find(found.Select(file => file.Name));
        return found
            .Select(file =>
                Path.GetExtension(file.Name).ToLowerInvariant() is ".png" or ".tpl"
                    ? CharacterParts.IconName(file.Name, character) is { } icon
                        ? file with
                        {
                            Name = icon,
                        }
                        : null
                    : file
            )
            .OfType<MyStuffPlanFile>()
            .ToList();
    }

    private static bool IsGameFile(string name) =>
        GameFiles.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        // On its own this one breaks the game at the award ceremony.
        && !name.Equals("Award.szs", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<MyStuffItem> GetLibrary()
    {
        if (!files.Directory.Exists(paths.MyStuffLibraryPath))
            return [];
        return files
            .Directory.GetDirectories(paths.MyStuffLibraryPath)
            .Select(folder => ReadItem(folder))
            .OfType<MyStuffItem>()
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private MyStuffItem? ReadItem(string folder)
    {
        var record = files.Path.Combine(folder, ItemFileName);
        if (!files.File.Exists(record))
            return null;
        try
        {
            return JsonSerializer.Deserialize<MyStuffItem>(files.File.ReadAllText(record));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Unreadable download in {Folder}", folder);
            return null;
        }
    }

    private string ItemFolder(int id) => files.Path.Combine(paths.MyStuffLibraryPath, id.ToString(CultureInfo.InvariantCulture));

    public string? GetPicturePath(int id)
    {
        var path = files.Path.Combine(ItemFolder(id), PictureFileName);
        return files.File.Exists(path) ? path : null;
    }

    public OperationResult Store(int id, string name, string url, string category, MyStuffPlan plan, string? variant, byte[]? picture)
    {
        var adding = plan.For(variant);
        if (adding.Count == 0)
            return Fail(t("mod_packs.my_stuff.error.no_files"));

        var staging = files.Path.Combine(paths.StagingFolderPath, files.Path.GetRandomFileName());
        try
        {
            // All of it is unpacked first, so a broken archive changes nothing.
            Unpack(plan.ArchivePath, adding, files.Path.Combine(staging, FilesFolderName));
            var names = adding.Select(file => file.Name).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            var item = new MyStuffItem(id, name, url, category, names, plan.Replaces, MyStuffItem.Current);
            files.File.WriteAllText(files.Path.Combine(staging, ItemFileName), JsonSerializer.Serialize(item, JsonOptions));
            if (picture != null)
                files.File.WriteAllBytes(files.Path.Combine(staging, PictureFileName), picture);

            var packs = library.GetPacks().Where(pack => GetInstalled(pack).Any(entry => entry.Id == id)).ToArray();
            var wasOn = packs.Where(pack => IsOn(pack, id)).Select(pack => pack.Id).ToHashSet();

            files.Directory.CreateDirectory(paths.MyStuffLibraryPath);
            DeleteFolder(ItemFolder(id));
            files.Directory.Move(staging, ItemFolder(id));

            foreach (var pack in packs)
                if ((wasOn.Contains(pack.Id) ? Enable(pack, id) : Remove(pack, id)) is { IsFailure: true } failed)
                    return failed;
            return Ok();
        }
        catch (Exception ex) when (IsFileProblem(ex))
        {
            return new OperationError { Message = t("mod_packs.my_stuff.error.install", new { error = ex.Message }), Exception = ex };
        }
        finally
        {
            Cleanup(staging);
        }
    }

    public OperationResult Delete(int id)
    {
        foreach (var pack in library.GetPacks().Where(pack => GetInstalled(pack).Any(entry => entry.Id == id)))
            if (Remove(pack, id) is { IsFailure: true } failed)
                return failed;
        return TryCatch(() => DeleteFolder(ItemFolder(id)));
    }

    public bool IsOn(ModPack pack, int id) =>
        GetActiveFolder(pack) is { } active
        && GetInstalled(pack)
            .Any(entry =>
                entry.Id == id
                && PathSafety.TryGetPathWithinDirectory(pack.RootFolderPath, entry.Folder, out var folder)
                && folder == active
            );

    public IReadOnlyList<string> FindReplaced(ModPack pack, int id, string? character = null) =>
        ReadItem(ItemFolder(id)) is { } item
            ? Conflicts(pack, id, Placed(pack, item, character).Select(file => file.Name)).Select(entry => entry.Name).ToArray()
            : [];

    private IEnumerable<MyStuffEntry> Conflicts(ModPack pack, int id, IEnumerable<string> adding) =>
        GetInstalled(pack).Where(entry => entry.Id != id && entry.Files.Intersect(adding, StringComparer.OrdinalIgnoreCase).Any());

    /// <summary>The files of a download, with the name each one gets in this mod.</summary>
    private IReadOnlyList<(string Kept, string Name)> Placed(ModPack pack, MyStuffItem item, string? character = null)
    {
        var from = CharacterParts.Find(item.Files);
        var to = character ?? ReadCharacters(pack).GetValueOrDefault(item.Id);
        var moved = from != null && to != null && CharacterParts.Alternatives(from).Any(choice => choice.Code == to);
        return item.Files.Select(file => (file, moved ? CharacterParts.Retarget(file, from!, to!) : file)).ToArray();
    }

    public IReadOnlyDictionary<string, byte[]> GetCharacterIcons() => assembler.GetCharacterIcons();

    public MyStuffCharacter? GetCharacter(ModPack pack, int id)
    {
        if (ReadItem(ItemFolder(id)) is not { } item || CharacterParts.Find(item.Files) is not { } own)
            return null;
        var choices = CharacterParts.Alternatives(own);
        var chosen = ReadCharacters(pack).GetValueOrDefault(id);
        return new(choices.Any(choice => choice.Code == chosen) ? chosen! : own, choices);
    }

    public OperationResult SetCharacter(ModPack pack, int id, string character)
    {
        var on = IsOn(pack, id);
        var saved = TryCatch(() =>
        {
            var characters = ReadCharacters(pack);
            characters[id] = character;
            files.Directory.CreateDirectory(paths.RootFolderPath);
            files.File.WriteAllText(CharactersFile(pack), JsonSerializer.Serialize(characters, JsonOptions));
        });
        return saved.IsFailure || !on ? saved : Enable(pack, id);
    }

    private Dictionary<int, string> ReadCharacters(ModPack pack)
    {
        var record = CharactersFile(pack);
        if (!files.File.Exists(record))
            return [];
        try
        {
            return JsonSerializer.Deserialize<Dictionary<int, string>>(files.File.ReadAllText(record)) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Unreadable record of characters in {File}", record);
            return [];
        }
    }

    private string CharactersFile(ModPack pack) => paths.GetMyStuffFilePath(pack.Id) + ".characters";

    /// <summary>The choice that is on already, if it takes these files; otherwise the mod's own folder for everything.</summary>
    private MyStuffFolder ChooseTarget(ModPack pack, IReadOnlyList<string> adding)
    {
        var onlyMusic = adding.All(file => MusicFiles.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase));
        var chosen = library.GetChoices(pack);
        var on = pack.Document.MyStuff.FirstOrDefault(folder =>
            chosen.Any(choice => choice.Key.Key == folder.OptionKey && choice.Value == folder.Choice)
        );
        if (on != null && (onlyMusic || !on.MusicOnly))
            return on;
        return pack
            .Document.MyStuff.OrderBy(folder => folder.MusicOnly)
            .ThenByDescending(folder => folder.Folder == on?.Folder)
            .ThenByDescending(folder => folder.BesideCode)
            .First();
    }

    public OperationResult Enable(ModPack pack, int id) => Rebuilding(pack, () => PutInPlace(pack, id));

    public OperationResult Remove(ModPack pack, int id) => Rebuilding(pack, () => TakeOut(pack, id));

    // What was turned on before the parts could be built, or before the mod was updated, gets built here.
    public OperationResult Refresh(ModPack pack) => Rebuilding(pack, () => Ok());

    /// <summary>What was built from the parts goes before anything changes, and is built again after.</summary>
    private OperationResult Rebuilding(ModPack pack, Func<OperationResult> change)
    {
        if (assembler.Clear(pack) is { IsFailure: true } cleared)
            return cleared;
        var result = change();
        var built = assembler.Build(pack, GetInstalled(pack));
        return result.IsFailure ? result : built;
    }

    private OperationResult PutInPlace(ModPack pack, int id)
    {
        if (!IsSupported(pack))
            return Fail(t("mod_packs.my_stuff.error.not_supported"));
        if (ReadItem(ItemFolder(id)) is not { } item)
            return Fail(t("mod_packs.my_stuff.error.no_files"));

        var staging = files.Path.Combine(paths.StagingFolderPath, files.Path.GetRandomFileName());
        try
        {
            var placed = Placed(pack, item);
            var names = placed.Select(file => file.Name).ToArray();
            var target = ChooseTarget(pack, names);
            if (!PathSafety.TryGetPathWithinDirectory(pack.RootFolderPath, target.Folder, out var folder))
                return Fail(t("mod_packs.my_stuff.error.not_supported"));

            // All of it is copied first, so a damaged download changes nothing.
            files.Directory.CreateDirectory(staging);
            var kept = files.Path.Combine(ItemFolder(id), FilesFolderName);
            foreach (var (source, name) in placed)
                files.File.Copy(files.Path.Combine(kept, source), files.Path.Combine(staging, name));

            // An earlier version goes first, and so does whatever changes the same files. Both bring back what they had set aside.
            foreach (var other in Conflicts(pack, id, names).Select(entry => entry.Id).Append(id).ToArray())
                if (TakeOut(pack, other) is { IsFailure: true } removed)
                    return removed;

            files.Directory.CreateDirectory(folder);
            foreach (var file in names)
            {
                var path = files.Path.Combine(folder, file);
                // What the player put there by hand is set aside, not lost.
                if (files.File.Exists(path))
                    Move(path, BackupFile(pack, target.Folder, file));
                Move(files.Path.Combine(staging, file), path);
            }

            Save(pack, GetInstalled(pack).Append(new(id, item.Name, item.Url, target.Folder, names)).ToList());
            var option = pack.Document.Options.First(option => option.Key == target.OptionKey);
            return library.SetChoice(pack, option, target.Choice);
        }
        catch (Exception ex) when (IsFileProblem(ex))
        {
            return new OperationError { Message = t("mod_packs.my_stuff.error.install", new { error = ex.Message }), Exception = ex };
        }
        finally
        {
            Cleanup(staging);
        }
    }

    private static bool IsFileProblem(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidOperationException or SharpCompress.Common.SharpCompressException;

    private void Cleanup(string staging)
    {
        var cleanup = TryCatch(() => DeleteFolder(staging));
        if (cleanup.IsFailure)
            logger.LogWarning(cleanup.Error.Exception, "Could not clean up {Folder}", staging);
    }

    private void Unpack(string archivePath, IReadOnlyList<MyStuffPlanFile> wanted, string destination)
    {
        files.Directory.CreateDirectory(destination);
        var names = wanted.ToDictionary(file => file.Key, file => file.Name);
        using var stream = files.File.OpenRead(archivePath);
        using var archive = ArchiveFactory.OpenArchive(stream);
        foreach (var entry in archive.Entries.Where(entry => !entry.IsDirectory))
        {
            if (!names.TryGetValue(entry.Key ?? "", out var name))
                continue;
            using var input = entry.OpenEntryStream();
            using var output = files.File.Create(files.Path.Combine(destination, name));
            input.CopyTo(output);
        }
    }

    private OperationResult TakeOut(ModPack pack, int id) =>
        TryCatch(() =>
        {
            var installed = GetInstalled(pack).ToList();
            if (installed.FirstOrDefault(entry => entry.Id == id) is not { } removing)
                return;
            if (!PathSafety.TryGetPathWithinDirectory(pack.RootFolderPath, removing.Folder, out var folder))
                return;
            foreach (var file in removing.Files)
            {
                if (!PathSafety.TryGetPathWithinDirectory(folder, file, out var path))
                    continue;
                files.File.Delete(path);
                var backup = BackupFile(pack, removing.Folder, file);
                if (files.File.Exists(backup))
                    Move(backup, path);
            }
            installed.Remove(removing);
            Save(pack, installed);
        });

    private void Move(string source, string destination)
    {
        files.Directory.CreateDirectory(files.Path.GetDirectoryName(destination)!);
        files.File.Move(source, destination, true);
    }

    private void Save(ModPack pack, List<MyStuffEntry> installed)
    {
        // The folder of a mod may not exist yet where the record is.
        files.Directory.CreateDirectory(paths.RootFolderPath);
        files.File.WriteAllText(RecordFile(pack), JsonSerializer.Serialize(installed, JsonOptions));
    }

    private void DeleteFolder(string folder)
    {
        if (files.Directory.Exists(folder))
            files.Directory.Delete(folder, recursive: true);
    }

    private string RecordFile(ModPack pack) => paths.GetMyStuffFilePath(pack.Id);

    private string BackupFile(ModPack pack, string folder, string file) =>
        files.Path.Combine(paths.GetMyStuffBackupPath(pack.Id), folder, file);
}
