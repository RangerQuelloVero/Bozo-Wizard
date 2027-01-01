using System.Buffers.Binary;
using System.IO.Abstractions;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Models.Enums;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;
using WheelWizard.Settings;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks;

/// <summary>
/// HNS Plus, Retro Rewind and Unhinged GP can start with a license already chosen and go online on their own. That is a setting of
/// theirs, which this writes before the game starts, and puts back once the player no longer wants it.
/// </summary>
public interface IQuickOnline
{
    bool IsSupported(string modId);
    bool IsOn(string modId);
    void SetOn(string modId, bool on);

    /// <summary>Whether others in a room are sent the custom models chosen: a setting of HNS Plus on Pulsar.</summary>
    bool HasSkinSharing(ModPack pack);
    bool IsSkinSharing(ModPack pack);
    void SetSkinSharing(ModPack pack, bool on);

    /// <summary>Writes what the game has to read. A failure only means the game starts as it usually does.</summary>
    void Prepare(ModPack pack, bool wiiCompiled);
}

public sealed class QuickOnline(
    IFileSystem fileSystem,
    IModPackPaths paths,
    IModPackSaves saves,
    IWiiCompiledService wiiCompiled,
    IDolphinPaths dolphinPaths,
    ISettingsManager settings,
    INativeModService nativeMods,
    ILogger<QuickOnline> logger
) : IQuickOnline
{
    private const string HnsPlus = "hns-plus";
    private const string RetroRewind = "retrorewind6";
    private const string UnhingedGp = "unhingedgp";

    // All only play online with the European game.
    private const MarioKartWiiEnums.Regions Region = MarioKartWiiEnums.Regions.Europe;

    /// <summary>The license the game starts with, from 1, or 0 to ask; and whether it then goes online.</summary>
    private sealed record Choice(byte License, byte Online);

    private sealed record Change(Choice Before, Choice Written);

    private sealed class State
    {
        public HashSet<string> On { get; set; } = [];
        public Dictionary<string, Change> Changed { get; set; } = [];

        /// <summary>What was chosen here for skin sharing, if anything was.</summary>
        public bool? SkinSharing { get; set; }

        /// <summary>The records it was written to. What is changed in the game after that stays.</summary>
        public HashSet<string> Shared { get; set; } = [];
    }

    private string StateFile => fileSystem.Path.Combine(paths.SavesFolderPath, "quick-online.json");

    // Before this release, Unhinged GP crashed as the menu loaded if the console no longer had the license's Mii.
    private static readonly Version UnhingedGpFixed = new(0, 3, 2);

    public bool IsSupported(string modId) => modId is HnsPlus or RetroRewind or UnhingedGp;

    public bool IsOn(string modId) => IsSupported(modId) && Read().On.Contains(modId);

    public void SetOn(string modId, bool on)
    {
        var state = Read();
        if (on ? state.On.Add(modId) : state.On.Remove(modId))
            Write(state);
    }

    public bool HasSkinSharing(ModPack pack) =>
        pack.Id == HnsPlus
        && fileSystem.Path.GetFileNameWithoutExtension(pack.XmlFilePath).Equals("HNSPulsar", StringComparison.OrdinalIgnoreCase);

    public bool IsSkinSharing(ModPack pack)
    {
        try
        {
            var state = Read();
            var prefix = HnsRecordPrefix(pack, false);
            var record = prefix == null ? null : NewestHnsRecord(prefix);
            // Until the game has noted its own defaults it shares whatever the record says.
            bool? inGame = record == null ? null : record[HnsSharingNoted] != 1 || record[HnsSharing] == 1;
            return prefix != null && state.Shared.Contains(prefix) ? inGame ?? true : state.SkinSharing ?? inGame ?? true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(exception, "Could not read skin sharing of {Pack}", pack.Id);
            return true;
        }
    }

    public void SetSkinSharing(ModPack pack, bool on)
    {
        try
        {
            var state = Read();
            state.SkinSharing = on;
            state.Shared.Clear();
            foreach (var wiiCompiledToo in new[] { false, true })
                if (HnsRecordPrefix(pack, wiiCompiledToo) is { } prefix)
                    ShareSkins(state, prefix);
            Write(state);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(exception, "Could not set skin sharing of {Pack}", pack.Id);
        }
    }

    /// <summary>The path of the two records without their number, or null while there is no such game.</summary>
    private string? HnsRecordPrefix(ModPack pack, bool isWiiCompiled)
    {
        if (!isWiiCompiled)
            return fileSystem.Path.Combine(saves.Prepare(pack).RootFolderPath, GameRegion.GetGameId(Region), "hnsplus");
        return wiiCompiled.FindNand(pack.Id) is { } nand
            ? fileSystem.Path.Combine(fileSystem.Path.GetDirectoryName(fileSystem.Path.GetSaveFilePath(nand, Region))!, "hnsplus")
            : null;
    }

    private void ShareSkins(State state, string prefix)
    {
        if (state.SkinSharing is not { } on || state.Shared.Contains(prefix))
            return;
        var record = NewestHnsRecord(prefix) ?? NewHnsRecord();
        if (record[HnsSharingNoted] != 1)
            record[HnsSharingNoted] = record[HnsSharingNoted - 1] = record[HnsSharingNoted - 2] = 1;
        record[HnsSharing] = (byte)(on ? 1 : 0);
        SaveHnsRecord(prefix, record);
        state.Shared.Add(prefix);
    }

    private bool HasFix(ModPack pack) =>
        Version.TryParse(nativeMods.GetInstalledVersion(pack), out var version) && version >= UnhingedGpFixed;

    public void Prepare(ModPack pack, bool isWiiCompiled)
    {
        if (!IsSupported(pack.Id))
            return;
        try
        {
            var state = Read();
            // An older Unhinged GP gets back what it had before.
            var on = IsOn(pack.Id) && (pack.Id != UnhingedGp || HasFix(pack));

            // Where the game keeps its saves, and with them, for HNS Plus, its settings.
            string saveFolder,
                nand;
            if (isWiiCompiled)
            {
                if (wiiCompiled.FindNand(pack.Id) is not { } own)
                    return;
                nand = own;
                saveFolder = fileSystem.Path.GetDirectoryName(fileSystem.Path.GetSaveFilePath(nand, Region))!;
            }
            else
            {
                nand = dolphinPaths.WiiFolderPath;
                saveFolder = fileSystem.Path.Combine(saves.Prepare(pack).RootFolderPath, GameRegion.GetGameId(Region));
            }

            if (HasSkinSharing(pack) && state.SkinSharing != null)
            {
                ShareSkins(state, fileSystem.Path.Combine(saveFolder, "hnsplus"));
                Write(state);
            }

            var license = (byte)0;
            if (on)
            {
                license = DefaultLicense(
                    fileSystem,
                    fileSystem.Path.Combine(saveFolder, "rksys.dat"),
                    settings.Get<int>(settings.FOCUSED_USER)
                );
                if (license == 0)
                    return;
            }

            if (pack.Id == HnsPlus)
                Apply(state, fileSystem.Path.Combine(saveFolder, "hnsplus"), on, new(license, 1), ReadHns, WriteHns);
            else
            {
                // The game makes this file on its first start.
                var file =
                    pack.Id == RetroRewind
                        ? fileSystem.Path.Combine(nand, "shared2", "Pulsar", "RetroRewind6", "RRGameSettings.pul")
                        : fileSystem.Path.Combine(nand, "shared2", "Pulsar", "UnhingedGP", "Settings.pul");
                Func<byte[], int> boot = pack.Id == RetroRewind ? RetroRewindBootOffset : UnhingedBootOffset;
                Apply(state, file, on, new(license, 1), path => ReadPulsar(path, boot), (path, choice) => WritePulsar(path, choice, boot));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(exception, "Could not set up going online for {Pack}", pack.Id);
        }
    }

    private void Apply(State state, string target, bool on, Choice wanted, Func<string, Choice?> read, Func<string, Choice, bool> write)
    {
        var now = read(target);
        if (on)
        {
            if (now == null || now == wanted || !write(target, wanted))
                return;
            // What the player had stays the thing to go back to, also when another license is chosen meanwhile.
            var before = state.Changed.TryGetValue(target, out var earlier) && earlier.Written == now ? earlier.Before : now;
            state.Changed[target] = new(before, wanted);
        }
        else
        {
            if (!state.Changed.Remove(target, out var change))
                return;
            // Not when it was changed in the game since.
            if (now == change.Written)
                write(target, change.Before);
        }
        Write(state);
    }

    /// <summary>The license to start with, from 1: the chosen one, else the first there is, else 0.</summary>
    internal static byte DefaultLicense(IFileSystem fileSystem, string save, int chosen)
    {
        if (!fileSystem.File.Exists(save))
            return 0;
        var data = fileSystem.File.ReadAllBytes(save);
        if (data.Length != GameLicenseSingletonService.RksysSize)
            return 0;
        bool Used(int slot) =>
            data.AsSpan(GameLicenseSingletonService.RksysMagic.Length + slot * GameLicenseSingletonService.RkpdSize, 4)
                .SequenceEqual("RKPD"u8);
        if (chosen is >= 0 and < GameLicenseSingletonService.MaxPlayerNum && Used(chosen))
            return (byte)(chosen + 1);
        for (var slot = 0; slot < GameLicenseSingletonService.MaxPlayerNum; slot++)
            if (Used(slot))
                return (byte)(slot + 1);
        return 0;
    }

    private State Read() =>
        fileSystem.File.Exists(StateFile) ? JsonSerializer.Deserialize<State>(fileSystem.File.ReadAllText(StateFile)) ?? new() : new();

    private void Write(State state)
    {
        fileSystem.Directory.CreateDirectory(paths.SavesFolderPath);
        fileSystem.File.WriteAllText(StateFile, JsonSerializer.Serialize(state));
    }

    #region HNS Plus: two records, hnsplus0.dat and hnsplus1.dat, the newer of which counts

    private const int HnsLength = 64;
    private const uint HnsMagic = 0x484E5301;
    private const int HnsValues = 8;
    private const int HnsLicense = HnsValues + 33;
    private const int HnsOnline = HnsValues + 34;
    private const int HnsSharing = HnsValues + 38;

    // Set once the game, or this, has put its defaults in: sharing on and its own files used.
    private const int HnsSharingNoted = HnsValues + 41;

    private byte[]? NewestHnsRecord(string prefix)
    {
        byte[]? newest = null;
        for (var slot = 0; slot < 2; slot++)
        {
            var file = $"{prefix}{slot}.dat";
            if (!fileSystem.File.Exists(file))
                continue;
            var record = fileSystem.File.ReadAllBytes(file);
            if (
                record.Length != HnsLength
                || BinaryPrimitives.ReadUInt32BigEndian(record) != HnsMagic
                || (BinaryPrimitives.ReadUInt32BigEndian(record.AsSpan(4)) & 1) != slot
                || BinaryPrimitives.ReadUInt32BigEndian(record.AsSpan(60)) != Checksum(record)
            )
                continue;
            if (newest == null || Generation(record) - Generation(newest) > 0)
                newest = record;
        }
        return newest;

        static int Generation(byte[] record) => BinaryPrimitives.ReadInt32BigEndian(record.AsSpan(4));
    }

    private static uint Checksum(byte[] record)
    {
        var hash = 2166136261u;
        for (var i = 0; i < 60; i++)
            hash = unchecked((hash ^ record[i]) * 16777619u);
        return hash;
    }

    private Choice? ReadHns(string prefix) =>
        NewestHnsRecord(prefix) is { } record ? new(record[HnsLicense], record[HnsOnline]) : new Choice(0, 0);

    private bool WriteHns(string prefix, Choice choice)
    {
        var record = NewestHnsRecord(prefix);
        record ??= NewHnsRecord();
        record[HnsLicense] = choice.License;
        record[HnsOnline] = choice.Online;
        SaveHnsRecord(prefix, record);
        return true;
    }

    private static byte[] NewHnsRecord()
    {
        var record = new byte[HnsLength];
        BinaryPrimitives.WriteUInt32BigEndian(record, HnsMagic);
        // What the game itself starts with: skins are shared and its own files used, and that is noted as done.
        record[HnsSharing] = record[HnsSharing + 1] = record[HnsSharing + 2] = record[HnsSharingNoted] = 1;
        return record;
    }

    private void SaveHnsRecord(string prefix, byte[] record)
    {
        var generation = BinaryPrimitives.ReadUInt32BigEndian(record.AsSpan(4)) + 1;
        BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(4), generation);
        BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(60), Checksum(record));
        fileSystem.Directory.CreateDirectory(fileSystem.Path.GetDirectoryName(prefix)!);
        fileSystem.File.WriteAllBytes($"{prefix}{generation & 1}.dat", record);
    }

    #endregion

    #region Retro Rewind and Unhinged GP: one byte of the Pulsar settings file, 0 or the license to boot online with

    private const int RetroRewindVersion = 7;
    private const int RetroRewindBootSetting = 12;

    // Unhinged GP keeps Pulsar's own layout: after the two page counts, the seventh setting of the first (menu) page.
    private const int UnhingedVersion = 4;
    private const int UnhingedBootSetting = 8 + 6;

    /// <summary>Where the first section of a settings file of that version starts, or -1.</summary>
    private static int FirstSection(byte[] data, int version)
    {
        if (
            data.Length < 32
            || !data.AsSpan(0, 4).SequenceEqual("PULP"u8)
            || BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(4)) != version
        )
            return -1;
        var section = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16));
        return section >= 32 && section <= data.Length - 12 ? section : -1;
    }

    private static int RetroRewindBootOffset(byte[] data)
    {
        var section = FirstSection(data, RetroRewindVersion);
        // The section starts with its name, version and length.
        var offset = section + 12 + RetroRewindBootSetting;
        return section >= 0 && offset < data.Length && data.AsSpan(section, 4).SequenceEqual("SETT"u8) ? offset : -1;
    }

    private static int UnhingedBootOffset(byte[] data)
    {
        var section = FirstSection(data, UnhingedVersion);
        var offset = section + 12 + UnhingedBootSetting;
        return section >= 0 && offset < data.Length && data.AsSpan(section, 4).SequenceEqual("PAGE"u8) ? offset : -1;
    }

    private Choice? ReadPulsar(string file, Func<byte[], int> boot)
    {
        if (!fileSystem.File.Exists(file))
            return null;
        var data = fileSystem.File.ReadAllBytes(file);
        return boot(data) is var offset and >= 0 ? new(data[offset], (byte)(data[offset] == 0 ? 0 : 1)) : null;
    }

    private bool WritePulsar(string file, Choice choice, Func<byte[], int> boot)
    {
        var data = fileSystem.File.ReadAllBytes(file);
        var offset = boot(data);
        if (offset < 0)
            return false;
        data[offset] = choice.License;
        fileSystem.File.WriteAllBytes(file, data);
        return true;
    }

    #endregion
}
