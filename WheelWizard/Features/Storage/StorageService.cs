using System.Globalization;
using System.IO.Abstractions;
using WheelWizard.ApplicationData;
using WheelWizard.DolphinInstaller;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.MyStuff;
using WheelWizard.ModPacks.Native;
using WheelWizard.Shared.IO;

namespace WheelWizard.Storage;

/// <summary>How many files something is made of, and their bytes together.</summary>
public readonly record struct StorageUse(int Files, long Bytes)
{
    public static StorageUse operator +(StorageUse left, StorageUse right) => new(left.Files + right.Files, left.Bytes + right.Bytes);
}

public enum StoragePartKind
{
    Mod,
    WiiCompiled,
    Saves,

    /// <summary>What WiiCompiled needs to build, and the compiled games no longer do.</summary>
    Tools,

    Dolphin,

    /// <summary>One download from GameBanana, kept once for all mods.</summary>
    Download,

    /// <summary>What is in the "My Stuff" folder of one mod, also what the player put there by hand.</summary>
    Copies,
}

/// <param name="Item">Which download or mod, for the parts of "My Stuff".</param>
/// <param name="UsedIn">The mods that have a download.</param>
public sealed record StoragePart(
    StoragePartKind Kind,
    StorageUse Use,
    bool CanRemove = true,
    string? Item = null,
    string? Name = null,
    string? Category = null,
    string? UsedIn = null,
    string? Picture = null
);

/// <param name="Id">The mod, or null for what is shared by all.</param>
public sealed record StorageEntry(string? Id, string Title, bool IsInstalled, IReadOnlyList<StoragePart> Parts)
{
    public StorageUse Total => Parts.Aggregate(default(StorageUse), (sum, part) => sum + part.Use);
}

/// <param name="MyStuff">The downloads and their copies in the mods, or null without any.</param>
/// <param name="Mods">Biggest first, without their "My Stuff".</param>
public sealed record StorageReport(StorageEntry? MyStuff, IReadOnlyList<StorageEntry> Mods, IReadOnlyList<StorageEntry> Shared)
{
    public IEnumerable<StorageEntry> All => (MyStuff == null ? [] : new[] { MyStuff }).Concat(Mods).Concat(Shared);

    public StorageUse Total => All.Aggregate(default(StorageUse), (sum, entry) => sum + entry.Total);
}

public interface IStorageService
{
    /// <summary>Counts what the launcher keeps on this PC. Reads thousands of files, so not for the window's thread.</summary>
    StorageReport Measure();

    /// <summary>Deletes the chosen parts of a mod, or of what is shared when <paramref name="id"/> is null.</summary>
    OperationResult Remove(string? id, IReadOnlyCollection<StoragePart> parts);
}

public sealed class StorageService(
    IApplicationDataLocation data,
    IFileSystem files,
    IModPackPaths paths,
    IModPackLibrary library,
    IModPackLaunchService launch,
    INativeModService nativeMods,
    IWiiCompiledBuilder builder,
    IWiiCompiledService wiiCompiled,
    IDolphinOnDemand dolphinOnDemand,
    IManagedDolphinService dolphin,
    IMyStuffService myStuff
) : IStorageService
{
    // The licenses and progress of a player, wherever a save is.
    private const string SaveName = "rksys.dat";

    private string WiiCompiledFolder => InData("WiiCompiled");

    public StorageReport Measure()
    {
        var packs = Packs();
        // Also mods that are gone but left a build or a save behind.
        var ids = packs
            .Keys.Concat(FolderNames(paths.RootFolderPath))
            .Concat(FolderNames(paths.SavesFolderPath))
            .Concat(
                FolderNames(WiiCompiledFolder).Where(name => name.StartsWith("mkw100-", StringComparison.Ordinal)).Select(name => name[7..])
            )
            .Concat(NativeMod.All.Where(mod => AuthorFolder(mod.Id) is { } folder && files.Directory.Exists(folder)).Select(mod => mod.Id))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        var mods = ids.Select(id => Measure(id, packs.GetValueOrDefault(id)))
            .Where(entry => entry.IsInstalled || entry.Total.Files > 0)
            .OrderByDescending(entry => entry.Total.Bytes)
            .ToArray();

        var tools = Sum(ToolFiles().Select(Count));
        StorageEntry[] shared =
        [
            Shared(StoragePartKind.Tools, tools),
            Shared(StoragePartKind.Dolphin, Count(dolphin.RootFolderPath), dolphin.CanRemove),
        ];
        return new(MeasureMyStuff(packs), mods, shared.Where(entry => entry.Total.Files > 0).ToArray());
    }

    private static StorageEntry Shared(StoragePartKind kind, StorageUse use, bool canRemove = true) =>
        new(null, kind.ToString(), true, [new(kind, use, canRemove)]);

    private StorageEntry? MeasureMyStuff(Dictionary<string, ModPack> packs)
    {
        var parts = new List<StoragePart>();
        foreach (var item in myStuff.GetLibrary())
        {
            var folder = files.Path.Combine(paths.MyStuffLibraryPath, item.Id.ToString(CultureInfo.InvariantCulture));
            var users = packs.Values.Where(pack => myStuff.GetInstalled(pack).Any(entry => entry.Id == item.Id)).Select(pack => pack.Title);
            parts.Add(
                new(
                    StoragePartKind.Download,
                    Sum(AllFiles(folder).Select(Count)),
                    Item: item.Id.ToString(CultureInfo.InvariantCulture),
                    Name: item.Name,
                    Category: item.Category,
                    UsedIn: string.Join(", ", users),
                    Picture: myStuff.GetPicturePath(item.Id)
                )
            );
        }
        foreach (var id in FolderNames(paths.RootFolderPath).Union(FolderNames(InData("MyStuffBackups"))))
        {
            var use = Sum(CopiesOf(id).Select(Count));
            if (use.Files > 0)
                parts.Add(new(StoragePartKind.Copies, use, Item: id, Name: packs.GetValueOrDefault(id)?.Title ?? id));
        }
        return parts.Count == 0 ? null : new(null, "MyStuff", true, parts.OrderByDescending(part => part.Use.Bytes).ToArray());
    }

    private IEnumerable<string> CopiesOf(string id)
    {
        var pack = paths.GetPackFolderPath(id);
        return AllFiles(pack).Where(file => IsMyStuff(pack, file)).Concat(AllFiles(paths.GetMyStuffBackupPath(id)));
    }

    private StorageEntry Measure(string id, ModPack? pack)
    {
        var parts = Enum.GetValues<StoragePartKind>()
            .Take((int)StoragePartKind.Saves + 1)
            .Select(kind => new StoragePart(kind, Sum(FilesOf(id, kind).Select(Count))))
            .Where(part => part.Use.Files > 0 || (part.Kind == StoragePartKind.Mod && pack != null))
            .ToArray();
        return new(id, pack?.Title ?? NativeMod.Find(id)?.Title ?? id, pack != null, parts);
    }

    /// <summary>The files and folders a part of a mod is made of. No file is in two parts.</summary>
    private IEnumerable<string> FilesOf(string id, StoragePartKind kind)
    {
        var pack = paths.GetPackFolderPath(id);
        switch (kind)
        {
            case StoragePartKind.Mod:
                return AllFiles(pack).Where(file => !IsMyStuff(pack, file) && !IsPackSave(pack, file));
            case StoragePartKind.WiiCompiled:
                return BuildFolders(id).SelectMany(AllFiles).Where(file => !IsSave(file));
            default:
                return AllFiles(files.Path.Combine(paths.SavesFolderPath, id))
                    .Concat(AllFiles(pack).Where(file => IsPackSave(pack, file)))
                    .Concat(BuildFolders(id).SelectMany(AllFiles).Where(IsSave))
                    // What is left of a program that was removed.
                    .Concat(AllFiles(files.Path.Combine(WiiCompiledFolder, $"userdata-{WiiCompiledGame.For(id).Key}")));
        }
    }

    private IEnumerable<string> BuildFolders(string id)
    {
        var key = WiiCompiledGame.For(id).Key;
        foreach (var name in new[] { $"mkw100-{key}", $"pack-{key}" })
            yield return files.Path.Combine(WiiCompiledFolder, name);
        if (AuthorFolder(id) is { } author)
            yield return author;
    }

    // Only what no compiled game reads: those made here find the game's files in the kit.
    private IEnumerable<string> ToolFiles()
    {
        var needsKit = builder.GetBuiltMods().Any(id => !WiiCompiledGame.For(id).IsMadeByOthers);
        string[] folders = needsKit ? ["tools", "downloads"] : ["tools", "downloads", "kit"];
        return folders.SelectMany(name => AllFiles(files.Path.Combine(WiiCompiledFolder, name)));
    }

    public OperationResult Remove(string? id, IReadOnlyCollection<StoragePart> parts)
    {
        if (IsBusy())
            return Fail(t("uninstall.busy"));
        try
        {
            var kinds = parts.Select(part => part.Kind).ToHashSet();
            if (id != null)
                return RemoveOfMod(id, kinds);

            foreach (var part in parts.Where(part => part.Kind == StoragePartKind.Download))
                // Also takes it out of every mod, and brings back what it had replaced.
                if (myStuff.Delete(int.Parse(part.Item!, CultureInfo.InvariantCulture)) is { IsFailure: true } failed)
                    return failed;
            foreach (var part in parts.Where(part => part.Kind == StoragePartKind.Copies))
                if (RemoveCopies(part.Item!) is { IsFailure: true } failed)
                    return failed;
            if (kinds.Contains(StoragePartKind.Tools))
                RemoveTools();
            // It refuses while it is the Dolphin in use.
            return kinds.Contains(StoragePartKind.Dolphin) ? dolphin.Remove() : Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new OperationError { Message = ex.Message, Exception = ex };
        }
    }

    private OperationResult RemoveCopies(string id)
    {
        if (Packs().TryGetValue(id, out var pack))
            foreach (var entry in myStuff.GetInstalled(pack))
                if (myStuff.Remove(pack, entry.Id) is { IsFailure: true } failed)
                    return failed;
        // What is left was put there by hand.
        Delete(CopiesOf(id).ToList());
        return Ok();
    }

    private void RemoveTools()
    {
        Delete(ToolFiles().ToList());
        // Without them the next build has to get them again.
        foreach (var name in new[] { "tools", "downloads" })
            files.DeleteFolder(files.Path.Combine(WiiCompiledFolder, name));
        if (!builder.GetBuiltMods().Any(mod => !WiiCompiledGame.For(mod).IsMadeByOthers))
            files.DeleteFolder(files.Path.Combine(WiiCompiledFolder, "kit"));
    }

    private OperationResult RemoveOfMod(string id, IReadOnlyCollection<StoragePartKind> kinds)
    {
        // Before the saves, as removing a program puts its save aside, where it is found below.
        if (kinds.Contains(StoragePartKind.WiiCompiled))
        {
            var removed = builder.Remove(id);
            if (removed.IsFailure)
                return removed;
        }

        // The list first, as deleting changes what is in the folders.
        if (kinds.Contains(StoragePartKind.Saves))
            Delete(FilesOf(id, StoragePartKind.Saves).ToList());

        if (!kinds.Contains(StoragePartKind.Mod))
            return Ok();
        if (!Packs().TryGetValue(id, out var pack))
        {
            // What is left of a mod that cannot be read: its saves stay unless chosen.
            Delete(FilesOf(id, StoragePartKind.Mod).Concat(CopiesOf(id)).ToList());
            return Ok();
        }

        // A mod can keep its save inside itself, where installing it again finds it.
        var folder = paths.GetPackFolderPath(id);
        var saves = files.Path.Combine(folder, "riivolution", "save");
        var aside = files.Path.Combine(paths.StagingFolderPath, files.Path.GetRandomFileName());
        var keep = files.Directory.Exists(saves) && AllFiles(saves).Any();
        if (keep)
        {
            files.Directory.CreateDirectory(paths.StagingFolderPath);
            files.Directory.Move(saves, aside);
        }
        var result = library.Remove(pack);
        if (keep)
        {
            files.Directory.CreateDirectory(files.Path.Combine(folder, "riivolution"));
            files.Directory.Move(aside, saves);
        }
        return result;
    }

    private bool IsBusy() =>
        launch.GetRunningPackId() != null
        || nativeMods.Running != null
        || builder.Running != null
        || dolphinOnDemand.Running != null
        || builder.GetBuiltMods().Append("fkw").Any(wiiCompiled.IsRunning);

    private Dictionary<string, ModPack> Packs() => library.GetPacks().ToDictionary(pack => pack.Id, StringComparer.OrdinalIgnoreCase);

    // The same place as WiiCompiledBuilder: the author's script only takes a short path, at the root of the drive.
    private string? AuthorFolder(string id) =>
        WiiCompiledGame.For(id) is { Author: not null } game
            ? files.Path.Combine(files.Path.GetPathRoot(files.Path.GetFullPath(data.DirectoryPath))!, $"BozoWizard-{game.Key}")
            : null;

    private string InData(params string[] names) => files.Path.Combine([data.DirectoryPath, .. names]);

    private IEnumerable<string> FolderNames(string folder) =>
        files.Directory.Exists(folder) ? files.Directory.GetDirectories(folder).Select(path => files.Path.GetFileName(path)) : [];

    private IEnumerable<string> AllFiles(string folder)
    {
        if (!files.Directory.Exists(folder))
            return [];
        var ownFiles = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            // Links would count the same files twice, or delete someone else's.
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
        };
        return files.Directory.EnumerateFiles(folder, "*", ownFiles);
    }

    private string[] Folders(string root, string file) => files.Path.GetRelativePath(root, file).Split('/', '\\')[..^1];

    private bool IsMyStuff(string pack, string file) =>
        Folders(pack, file).Any(name => name.Replace(" ", "").Equals("MyStuff", StringComparison.OrdinalIgnoreCase));

    private bool IsPackSave(string pack, string file) =>
        Folders(pack, file) is [var first, var second, ..]
        && first.Equals("riivolution", StringComparison.OrdinalIgnoreCase)
        && second.Equals("save", StringComparison.OrdinalIgnoreCase);

    private bool IsSave(string file) => files.Path.GetFileName(file).Equals(SaveName, StringComparison.OrdinalIgnoreCase);

    private StorageUse Count(string file)
    {
        var info = files.FileInfo.New(file);
        return info.Exists ? new(1, info.Length) : default;
    }

    private static StorageUse Sum(IEnumerable<StorageUse> uses) => uses.Aggregate(default(StorageUse), (sum, use) => sum + use);

    private void Delete(IEnumerable<string> doomed)
    {
        foreach (var file in doomed)
        {
            if (!files.File.Exists(file))
                continue;
            // git makes some read-only.
            files.File.SetAttributes(file, FileAttributes.Normal);
            files.File.Delete(file);
        }
    }
}
