using System.IO.Abstractions;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Models.Enums;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks;

/// <summary>
/// A WiiCompiled program has a NAND of its own. This gives it the Miis Dolphin has, and keeps the mod's save the same on
/// both sides, so a player finds their licenses whichever of the two they pick.
/// </summary>
public interface IWiiCompiledSaveSync
{
    void Sync(string modId, string gameFile);
}

public sealed class WiiCompiledSaveSync(IFileSystem fileSystem, IDolphinPaths dolphinPaths, IModPackSaves saves, IModPackLibrary library)
    : IWiiCompiledSaveSync
{
    // WiiCompiled only runs the European game.
    private const MarioKartWiiEnums.Regions Region = MarioKartWiiEnums.Regions.Europe;

    public void Sync(string modId, string gameFile)
    {
        var userData = fileSystem.Path.Combine(fileSystem.Path.GetDirectoryName(gameFile)!, "UserData");
        if (FindNand(userData) is not { } nand)
            return;

        var miis = fileSystem.Path.GetMiiDbFilePath(dolphinPaths.WiiFolderPath);
        if (fileSystem.File.Exists(miis))
            Copy(miis, fileSystem.Path.GetMiiDbFilePath(nand));

        if (library.GetPacks().FirstOrDefault(pack => pack.Id == modId) is { } pack)
            SyncSave(
                fileSystem.Path.Combine(saves.Prepare(pack).RootFolderPath, GameRegion.GetGameId(Region), "rksys.dat"),
                fileSystem.Path.GetSaveFilePath(nand, Region),
                fileSystem.Path.Combine(userData, "bozo-save.sha256")
            );
    }

    private string? FindNand(string userData)
    {
        var config = fileSystem.Path.Combine(userData, "Config.toml");
        if (!fileSystem.File.Exists(config))
            return null;
        var match = Regex.Match(fileSystem.File.ReadAllText(config), "(?m)^nand_root *= *\"(.*)\"");
        return match.Success && fileSystem.Directory.Exists(match.Groups[1].Value) ? match.Groups[1].Value : null;
    }

    /// <summary>
    /// The marker remembers what both sides had last time, which tells the one that was played since. The mod's save wins
    /// when that cannot be told, the first time above all: the other one is then the empty save MKW100 starts with.
    /// </summary>
    private void SyncSave(string modSave, string programSave, string marker)
    {
        var mod = Hash(modSave);
        var program = Hash(programSave);
        var last = fileSystem.File.Exists(marker) ? fileSystem.File.ReadAllText(marker) : null;

        var programWasPlayed = program != null && last != null && program != last;
        if (
            programWasPlayed
            && (
                mod == null
                || mod == last
                || fileSystem.File.GetLastWriteTimeUtc(programSave) > fileSystem.File.GetLastWriteTimeUtc(modSave)
            )
        )
        {
            Copy(programSave, modSave);
            mod = program;
        }
        else if (mod != null)
            Copy(modSave, programSave);

        if ((mod ?? program) is { } shared)
            fileSystem.File.WriteAllText(marker, shared);
    }

    private string? Hash(string path)
    {
        if (!fileSystem.File.Exists(path))
            return null;
        return Convert.ToHexString(SHA256.HashData(fileSystem.File.ReadAllBytes(path)));
    }

    /// <summary>What was there stays beside it, one copy back.</summary>
    private void Copy(string source, string target)
    {
        if (Hash(source) == Hash(target))
            return;
        fileSystem.Directory.CreateDirectory(fileSystem.Path.GetDirectoryName(target)!);
        if (fileSystem.File.Exists(target))
            fileSystem.File.Copy(target, target + ".bak", true);
        fileSystem.File.Copy(source, target, true);
    }
}
