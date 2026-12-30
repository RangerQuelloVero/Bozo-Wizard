using System.IO.Abstractions;
using System.Text.Json;
using WheelWizard.DiscImages;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;
using WheelWizard.Settings;
using WheelWizard.Shared.IO;

namespace WheelWizard.ModPacks.MyStuff;

public interface IMyStuffAssembler
{
    /// <summary>Takes out what was built, and puts back what it had replaced.</summary>
    OperationResult Clear(ModPack pack);

    /// <summary>Puts the loose parts of what is on into copies of the game files that hold them.</summary>
    OperationResult Build(ModPack pack, IReadOnlyList<MyStuffEntry> installed);

    /// <summary>The pictures of the characters, as PNG by short name; empty without a game to read them from.</summary>
    IReadOnlyDictionary<string, byte[]> GetCharacterIcons();
}

/// <summary>
/// The model a character has in the menus, its icons and its voice aren't files of their own: they sit inside
/// archives of the game. A download ships them loose, so the archives are built again here, from the mod's or the
/// game's own ones.
/// </summary>
public sealed class MyStuffAssembler(IFileSystem files, IModPackPaths paths, ISettingsManager settings, IDiscImageService discImages)
    : IMyStuffAssembler
{
    private sealed record Built(string Folder, string Name);

    private Dictionary<string, byte[]>? _icons;

    private const string DriverArchive = "Scene/Model/Driver.szs";
    private const string Sounds = "sound/revo_kart.brsar";

    // Award.szs is left out: the game has two files of that name, and the folder can't tell them apart.
    private static readonly string[] IconArchives =
    [
        "Scene/UI/Channel.szs",
        "Scene/UI/Event.szs",
        "Scene/UI/Globe.szs",
        "Scene/UI/MenuMulti.szs",
        "Scene/UI/MenuSingle.szs",
        "Scene/UI/Race.szs",
    ];

    public IReadOnlyDictionary<string, byte[]> GetCharacterIcons()
    {
        if (_icons != null)
            return _icons;
        var read = discImages.ReadFile(settings.Get<string>(settings.GAME_LOCATION), "Scene/UI/MenuSingle.szs");
        if (read.IsFailure)
            return new Dictionary<string, byte[]>();
        try
        {
            var textures = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            // Only looking: nothing is replaced.
            GameArchive.Replace(
                GameArchive.Decompress(read.Value),
                (name, content) =>
                {
                    textures.TryAdd(name, content);
                    return null;
                }
            );
            var icons = new Dictionary<string, byte[]>();
            foreach (var (code, texture) in CharacterParts.Portraits())
                if (textures.TryGetValue(texture, out var tpl) && GameArchive.ToPng(tpl) is { } png)
                    icons[code] = png;
            return _icons = icons;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
        {
            return new Dictionary<string, byte[]>();
        }
    }

    public OperationResult Clear(ModPack pack) =>
        TryCatch(() =>
        {
            foreach (var built in ReadRecord(pack))
            {
                if (!PathSafety.TryGetPathWithinDirectory(pack.RootFolderPath, built.Folder, out var folder))
                    continue;
                var path = files.Path.Combine(folder, built.Name);
                files.File.Delete(path);
                var backup = Backup(pack, built);
                if (files.File.Exists(backup))
                    files.File.Move(backup, path, true);
            }
            files.File.Delete(Record(pack));
        });

    public OperationResult Build(ModPack pack, IReadOnlyList<MyStuffEntry> installed)
    {
        try
        {
            var made = new List<Built>();
            foreach (var group in installed.GroupBy(entry => entry.Folder))
            {
                if (!PathSafety.TryGetPathWithinDirectory(pack.RootFolderPath, group.Key, out var folder))
                    continue;
                var parts = group
                    .SelectMany(entry => entry.Files)
                    .Select(name => files.Path.Combine(folder, name))
                    .Where(files.File.Exists)
                    .ToArray();
                var models = Parts(parts, ".brres");
                var textures = Parts(parts, ".tpl");
                var pictures = Parts(parts, ".png");
                var voices = parts
                    .Where(path => files.Path.GetExtension(path).ToLowerInvariant() is ".brwsd" or ".brbnk")
                    .DistinctBy(path => files.Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(path => files.Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);

                if (voices.Count > 0 && Make(pack, group.Key, folder, Sounds, Voices(voices), made) is { IsFailure: true } sound)
                    return sound;

                if (
                    models.Count > 0
                    && Make(pack, group.Key, folder, DriverArchive, Packed(Models(models)), made) is { IsFailure: true } driver
                )
                    return driver;
                if (textures.Count == 0 && pictures.Count == 0)
                    continue;
                foreach (var archive in IconArchives)
                    if (Make(pack, group.Key, folder, archive, Packed(Icons(textures, pictures)), made) is { IsFailure: true } failed)
                        return failed;
            }
            return Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return new OperationError { Message = t("mod_packs.my_stuff.error.install", new { error = ex.Message }), Exception = ex };
        }
    }

    /// <summary>The parts of one kind, by the name without the extension.</summary>
    private Dictionary<string, string> Parts(IEnumerable<string> parts, string extension) =>
        parts
            .Where(path => files.Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(path => files.Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(path => files.Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase);

    private Func<string, byte[], byte[]?> Models(Dictionary<string, string> models) =>
        (name, _) =>
        {
            if (!name.EndsWith(".brres", StringComparison.OrdinalIgnoreCase))
                return null;
            var stem = files.Path.GetFileNameWithoutExtension(name);
            // Daisy, Peach and Rosalina are "_menu" in the game, which a download doesn't always say.
            if (!models.TryGetValue(stem, out var path) && stem.EndsWith("_menu", StringComparison.OrdinalIgnoreCase))
                models.TryGetValue(stem[..^"_menu".Length], out path);
            return path == null ? null : files.File.ReadAllBytes(path);
        };

    private Func<string, byte[], byte[]?> Icons(Dictionary<string, string> textures, Dictionary<string, string> pictures) =>
        (name, content) =>
        {
            if (!name.EndsWith(".tpl", StringComparison.OrdinalIgnoreCase))
                return null;
            var stem = files.Path.GetFileNameWithoutExtension(name);
            if (textures.TryGetValue(stem, out var texture))
                return files.File.ReadAllBytes(texture);
            return pictures.TryGetValue(stem, out var picture) ? GameArchive.Repaint(content, files.File.ReadAllBytes(picture)) : null;
        };

    /// <summary>A change of files inside one of the compressed archives.</summary>
    private static Func<byte[], byte[]?> Packed(Func<string, byte[], byte[]?> change) =>
        original => GameArchive.Replace(GameArchive.Decompress(original), change) is { } changed ? GameArchive.Compress(changed) : null;

    private Func<byte[], byte[]?> Voices(Dictionary<string, string> voices) =>
        original => SoundArchive.Replace(original, name => voices.TryGetValue(name, out var path) ? files.File.ReadAllBytes(path) : null);

    private OperationResult Make(
        ModPack pack,
        string relativeFolder,
        string folder,
        string discPath,
        Func<byte[], byte[]?> change,
        List<Built> made
    )
    {
        var built = new Built(relativeFolder, files.Path.GetFileName(discPath));
        var target = files.Path.Combine(folder, built.Name);

        // A whole archive in the folder comes first, then the one of the mod, then the one of the game.
        byte[] original;
        if ((files.File.Exists(target) ? target : FindInPack(pack, discPath)) is { } source)
            original = files.File.ReadAllBytes(source);
        else
        {
            var read = discImages.ReadFile(settings.Get<string>(settings.GAME_LOCATION), discPath);
            if (read.IsFailure)
                return read;
            original = read.Value;
        }

        if (change(original) is not { } changed)
            return Ok();

        if (files.File.Exists(target))
        {
            var backup = Backup(pack, built);
            files.Directory.CreateDirectory(files.Path.GetDirectoryName(backup)!);
            files.File.Move(target, backup, true);
        }
        // Written down first, so a half written file is taken out again.
        made.Add(built);
        files.Directory.CreateDirectory(paths.RootFolderPath);
        files.File.WriteAllText(Record(pack), JsonSerializer.Serialize(made));
        files.File.WriteAllBytes(target, changed);
        return Ok();
    }

    /// <summary>The mod's own version of an archive of the game, if it replaces it.</summary>
    private string? FindInPack(ModPack pack, string discPath)
    {
        var name = files.Path.GetFileName(discPath);
        var parent = files.Path.GetFileName(files.Path.GetDirectoryName(discPath))!;
        return files
            .Directory.EnumerateFiles(pack.RootFolderPath, name, SearchOption.AllDirectories)
            .Where(path =>
            {
                var folders = files.Path.GetRelativePath(pack.RootFolderPath, path).Split('/', '\\')[..^1];
                if (folders.Any(folder => folder.Replace(" ", "").Equals("MyStuff", StringComparison.OrdinalIgnoreCase)))
                    return false;
                if (folders.Contains("Language", StringComparer.OrdinalIgnoreCase))
                    return false;
                return parent != "UI" || folders.LastOrDefault()?.Equals("UI", StringComparison.OrdinalIgnoreCase) == true;
            })
            .OrderBy(path => path.Length)
            .FirstOrDefault();
    }

    private IReadOnlyList<Built> ReadRecord(ModPack pack)
    {
        var record = Record(pack);
        if (!files.File.Exists(record))
            return [];
        try
        {
            var made = JsonSerializer.Deserialize<List<Built>>(files.File.ReadAllText(record)) ?? [];
            return made.Select(built => built with { Folder = HnsPulsar.Moved(pack, built.Folder) }).ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private string Record(ModPack pack) => paths.GetMyStuffFilePath(pack.Id) + ".built";

    private string Backup(ModPack pack, Built built) =>
        files.Path.Combine(paths.GetMyStuffBackupPath(pack.Id), ".built", built.Folder, built.Name);
}
