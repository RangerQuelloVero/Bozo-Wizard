using System.IO.Abstractions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Models.Enums;
using WheelWizard.Shared.Binary;
using WheelWizard.Shared.IO;
using WheelWizard.Shared.Processes;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks;

/// <summary>Who a license belongs to: what every mod shares. Progress, ratings and friends stay with each save.</summary>
public sealed record SharedLicense(uint MiiId, uint ClientId, string Name);

public interface ILicenseSync
{
    /// <summary>
    /// Carries a license that was made, renamed, given another Mii or deleted in one save over to all the others.
    /// Does nothing while a game runs, which would write its own copy over it.
    /// </summary>
    OperationResult Sync();

    /// <summary>Deletes the license of that slot everywhere, with its progress.</summary>
    OperationResult Delete(int slot);
}

public sealed class LicenseSync(
    IFileSystem fileSystem,
    IModPackSaves saves,
    IModPackPaths paths,
    IModPackLibrary library,
    ISaveRegionService regions,
    IWiiCompiledService wiiCompiled,
    IDolphinPaths dolphinPaths,
    IProcessLauncher processes,
    ILogger<LicenseSync> logger
) : ILicenseSync
{
    private const int Slots = GameLicenseSingletonService.MaxPlayerNum;
    private const int BlockSize = GameLicenseSingletonService.RkpdSize;
    private const int KeptBackups = 40;

    /// <summary>Added to the name of a mod's save whose licenses are shared.</summary>
    public const string SharedMark = ".shared";

    // What the game keeps in a slot nobody uses: the ratings everyone starts with and a few settings.
    private static readonly (int Offset, byte Value)[] EmptySlot =
    [
        (0x80, 0x50),
        (0x81, 0x08),
        (0x82, 0x10),
        (0x84, 0x50),
        (0x85, 0x08),
        (0x86, 0x10),
        (0xB0, 0x13),
        (0xB1, 0x88),
        (0xB2, 0x13),
        (0xB3, 0x88),
        (0xEA, 0x80),
    ];

    private readonly Lock _lock = new();

    /// <summary>What every save had after the last time, which tells the one that changed since.</summary>
    private sealed class State
    {
        public SharedLicense?[] Shared { get; set; } = new SharedLicense?[Slots];
        public Dictionary<string, SharedLicense?[]> Saves { get; set; } = [];
    }

    private sealed class Save(string path, byte[] data)
    {
        public string Path { get; } = path;
        public byte[] Data { get; } = data;
        public bool Changed { get; set; }
    }

    public OperationResult Sync() => Run(null);

    public OperationResult Delete(int slot) => slot is >= 0 and < Slots ? Run(slot) : Fail(t("message_error.license.invalid"));

    private OperationResult Run(int? delete)
    {
        lock (_lock)
        {
            try
            {
                if (GameIsRunning())
                    return Fail(t("message_error.save_in_use.extra"));
                var region = regions.ResolveActiveRegion();
                if (region == MarioKartWiiEnums.Regions.None)
                    return Ok();

                // What was played without Dolphin comes first, so none of it is written over.
                SyncPrograms();
                Share(region, delete);
                SyncPrograms();
                return Ok();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                logger.LogWarning(exception, "Could not share the licenses");
                return Fail(t("mii_page.licenses.sync_failed"));
            }
        }
    }

    private void SyncPrograms()
    {
        foreach (var pack in library.GetPacks())
            wiiCompiled.SyncSave(pack.Id);
    }

    private bool GameIsRunning() =>
        processes.GetProcessIds(fileSystem.Path.GetFileNameWithoutExtension(dolphinPaths.ExecutablePath)).Count > 0
        || library.GetPacks().Any(pack => wiiCompiled.IsRunning(pack.Id));

    private void Share(MarioKartWiiEnums.Regions region, int? delete)
    {
        var stateFile = fileSystem.Path.Combine(paths.SavesFolderPath, $"licenses-{GameRegion.GetGameId(region)}.json");
        var state = fileSystem.File.Exists(stateFile)
            ? JsonSerializer.Deserialize<State>(fileSystem.File.ReadAllText(stateFile)) ?? new()
            : new();
        var all = saves.GetAllSaveFilePaths(region).Select(Read).OfType<Save>().ToList();
        if (all.Count == 0)
            return;

        var current = all.ToDictionary(save => save.Path, save => Enumerable.Range(0, Slots).Select(i => Identity(save.Data, i)).ToArray());
        // A save that lost all of several licenses at once was started over, not emptied one by one.
        var startedOver = all.Where(save =>
                state.Saves.TryGetValue(save.Path, out var before)
                && before.Count(license => license != null) > 1
                && current[save.Path].All(license => license == null)
            )
            .Select(save => save.Path)
            .ToHashSet();

        for (var slot = 0; slot < Slots; slot++)
        {
            var winner = all.Where(save =>
                    !startedOver.Contains(save.Path)
                    && state.Saves.TryGetValue(save.Path, out var before)
                    && before[slot] != current[save.Path][slot]
                )
                .OrderByDescending(save => fileSystem.File.GetLastWriteTimeUtc(save.Path))
                .FirstOrDefault();

            var shared =
                delete == slot ? null
                : winner != null ? current[winner.Path][slot]
                : state.Shared[slot] ?? all.Select(save => current[save.Path][slot]).FirstOrDefault(license => license != null);
            state.Shared[slot] = shared;

            var source = all.FirstOrDefault(save => shared != null && current[save.Path][slot] == shared);
            foreach (var save in all)
                Apply(save, slot, current[save.Path][slot], shared, source);
        }

        foreach (var save in all)
        {
            if (save.Changed)
                Write(save);
            state.Saves[save.Path] = Enumerable.Range(0, Slots).Select(i => Identity(save.Data, i)).ToArray();
            // Not beside the game's own save, which is in the NAND.
            var isMods = fileSystem.Path.GetFullPath(save.Path).StartsWith(fileSystem.Path.GetFullPath(paths.SavesFolderPath));
            if (isMods && state.Saves[save.Path].Any(license => license != null))
                fileSystem.File.WriteAllText(save.Path + SharedMark, "");
        }
        fileSystem.Directory.CreateDirectory(paths.SavesFolderPath);
        fileSystem.File.WriteAllText(stateFile, JsonSerializer.Serialize(state));
    }

    private static int Start(int slot) => GameLicenseSingletonService.RksysMagic.Length + slot * BlockSize;

    private static SharedLicense? Identity(byte[] data, int slot)
    {
        var start = Start(slot);
        if (!data.AsSpan(start, 4).SequenceEqual("RKPD"u8))
            return null;
        return new(
            BigEndianBinary.BufferToUint32(data, start + 0x28),
            BigEndianBinary.BufferToUint32(data, start + 0x2C),
            BigEndianBinary.GetUtf16String(data, start + 0x14, 10)
        );
    }

    private static void Apply(Save save, int slot, SharedLicense? has, SharedLicense? shared, Save? source)
    {
        if (has == shared)
            return;
        var block = save.Data.AsSpan(Start(slot), BlockSize);
        if (shared == null)
        {
            block.Clear();
            foreach (var (offset, value) in EmptySlot)
                block[offset] = value;
        }
        else
        {
            // A license this save does not have yet starts as the one it comes from.
            if (has == null)
            {
                if (source == null)
                    return;
                source.Data.AsSpan(Start(slot), BlockSize).CopyTo(block);
            }
            var name = block.Slice(0x14, 20);
            name.Clear();
            var bytes = Encoding.BigEndianUnicode.GetBytes(shared.Name);
            bytes.AsSpan(0, Math.Min(bytes.Length, name.Length)).CopyTo(name);
            BigEndianBinary.WriteUInt32BigEndian(save.Data, Start(slot) + 0x28, shared.MiiId);
            BigEndianBinary.WriteUInt32BigEndian(save.Data, Start(slot) + 0x2C, shared.ClientId);
        }
        save.Changed = true;
    }

    private Save? Read(string path)
    {
        if (!fileSystem.File.Exists(path))
            return null;
        var data = fileSystem.File.ReadAllBytes(path);
        var magic = GameLicenseSingletonService.RksysMagic;
        return data.Length == GameLicenseSingletonService.RksysSize && Encoding.ASCII.GetString(data, 0, magic.Length) == magic
            ? new(path, data)
            : null;
    }

    /// <summary>The save as it was is kept first, as a deleted license takes its progress with it.</summary>
    private void Write(Save save)
    {
        var backups = fileSystem.Path.Combine(paths.SavesFolderPath, "license-backups");
        fileSystem.Directory.CreateDirectory(backups);
        var which = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(save.Path)))[..8];
        fileSystem.File.Copy(save.Path, fileSystem.Path.Combine(backups, $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{which}.dat"), true);
        foreach (var old in fileSystem.Directory.GetFiles(backups, "*.dat").OrderDescending().Skip(KeptBackups))
            fileSystem.File.Delete(old);

        GameLicenseSingletonService.FixRksysCrc(save.Data);
        var written = fileSystem.WriteAllBytesAtomic(save.Path, save.Data, "Failed to save rksys.dat.");
        if (written.IsFailure)
            throw new IOException(written.Error.Message);
    }
}
