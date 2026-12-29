using System.IO.Abstractions;
using Microsoft.Extensions.Logging;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Models.Enums;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;
using WheelWizard.ModPacks.Online;
using WheelWizard.ModPacks.Views;
using WheelWizard.Settings;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks;

public interface IModPackSaves : IGameSaves
{
    /// <summary>
    /// Makes the pack's own save ready to play with. The first time it starts as a copy of the save of Mario Kart Wii
    /// itself, which is never changed; one that still has no license gets that save again once it has some. Throws when
    /// copying fails, as the game would otherwise start an empty save.
    /// </summary>
    /// <returns>What makes Dolphin use that save.</returns>
    ModPackSavePatch Prepare(ModPack pack);

    /// <summary>The save of Mario Kart Wii itself and that of every mod, for one region.</summary>
    IReadOnlyList<string> GetAllSaveFilePaths(MarioKartWiiEnums.Regions region);
}

/// <summary>A Riivolution file and the folder its paths start in.</summary>
public sealed record ModPackSavePatch(string RootFolderPath, string XmlFilePath)
{
    public const string Section = "Launcher";
    public const string Option = "Separate save";

    // Dolphin fills in the game ID, so every region has its own folder.
    public const string Xml = $$"""
        <wiidisc version="1">
          <id game="RMC"/>
          <options><section name="{{Section}}"><option name="{{Option}}"><choice name="On"><patch id="save"/></choice></option></section></options>
          <patch id="save"><savegame external="/{$__gameid}{$__region}" clone="false"/></patch>
        </wiidisc>
        """;
}

public sealed class ModPackSaves(
    IFileSystem fileSystem,
    IModPackPaths paths,
    IModPackLibrary library,
    ISettingsManager settings,
    IDolphinPaths dolphinPaths,
    ILogger<ModPackSaves> logger
) : IModPackSaves
{
    private static readonly MarioKartWiiEnums.Regions[] Regions = Enum.GetValues<MarioKartWiiEnums.Regions>()
        .Where(region => region != MarioKartWiiEnums.Regions.None)
        .ToArray();

    // The friends are read in the background.
    private readonly Lock _copying = new();

    public string? ActiveModTitle => FindActive()?.Title;

    public string GetActiveSaveFilePath(MarioKartWiiEnums.Regions region) =>
        FindActive() is { } pack ? GetSaveFilePath(pack, region) : GetGameSaveFilePath(region);

    public IReadOnlyList<string> GetSaveFilePaths(WfcServer server) =>
        library
            .GetPacks()
            .Where(pack => ModPackOnlineInfo.For(pack)?.Server == server)
            .SelectMany(pack => Regions.Select(region => GetSaveFilePath(pack, region)))
            .ToArray();

    public IReadOnlyList<string> GetAllSaveFilePaths(MarioKartWiiEnums.Regions region) =>
        [GetGameSaveFilePath(region), .. library.GetPacks().Select(pack => GetSaveFilePath(pack, region))];

    public ModPackSavePatch Prepare(ModPack pack)
    {
        foreach (var region in Regions)
            CopyGameSave(pack, region);
        fileSystem.Directory.CreateDirectory(paths.SavesFolderPath);
        var xml = fileSystem.Path.Combine(paths.SavesFolderPath, "save.xml");
        fileSystem.File.WriteAllText(xml, ModPackSavePatch.Xml);
        return new(fileSystem.Path.GetFullPath(GetFolderPath(pack)), fileSystem.Path.GetFullPath(xml));
    }

    /// <summary>The mod the first page shows.</summary>
    private ModPack? FindActive()
    {
        var packs = library.GetPacks();
        var selected = settings.SELECTED_MOD_PACK.Get();
        // The game without a mod has the game's own save.
        if (selected == ModPackItem.OriginalId)
            return null;
        return packs.FirstOrDefault(pack => pack.Id == selected)
            ?? (NativeMod.Find(selected) == null ? packs.FirstOrDefault(pack => pack.Id == NativeMod.All[0].Id) : null);
    }

    private string GetSaveFilePath(ModPack pack, MarioKartWiiEnums.Regions region)
    {
        try
        {
            CopyGameSave(pack, region);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Could not copy the {Region} save for {Pack}", region, pack.Id);
        }
        return fileSystem.Path.Combine(GetRegionFolderPath(pack, region), "rksys.dat");
    }

    private void CopyGameSave(ModPack pack, MarioKartWiiEnums.Regions region)
    {
        lock (_copying)
        {
            var source = GetGameSaveFilePath(region);
            var target = GetRegionFolderPath(pack, region);
            if (!fileSystem.File.Exists(source))
                return;
            // An emptied folder stays empty, so a player can start over.
            if (fileSystem.Directory.Exists(target))
            {
                TakeLicenses(source, fileSystem.Path.Combine(target, "rksys.dat"));
                return;
            }

            var staged = target + ".new";
            if (fileSystem.Directory.Exists(staged))
                fileSystem.Directory.Delete(staged, true);
            fileSystem.Directory.CreateDirectory(staged);
            foreach (var file in fileSystem.Directory.GetFiles(fileSystem.Path.GetDirectoryName(source)!))
                fileSystem.File.Copy(file, fileSystem.Path.Combine(staged, fileSystem.Path.GetFileName(file)));
            fileSystem.Directory.Move(staged, target);
        }
    }

    /// <summary>
    /// A mod that was opened before the player brought their licenses, from their Wii for one, has a save without any.
    /// </summary>
    private void TakeLicenses(string source, string target)
    {
        // Once its licenses are shared, a save without any had them deleted.
        if (!fileSystem.File.Exists(target) || fileSystem.File.Exists(target + LicenseSync.SharedMark))
            return;
        if (HasLicense(target) || !HasLicense(source))
            return;
        fileSystem.File.Copy(target, target + ".bak", true);
        fileSystem.File.Copy(source, target, true);
    }

    // The four licenses of a save are one after the other, and each one in use starts with its name.
    private bool HasLicense(string save)
    {
        using var stream = fileSystem.File.OpenRead(save);
        var magic = new byte[4];
        for (var license = 0; license < 4; license++)
        {
            var start = 8 + license * 0x8CC0;
            if (stream.Length < start + magic.Length)
                return false;
            stream.Position = start;
            stream.ReadExactly(magic);
            if (magic.AsSpan().SequenceEqual("RKPD"u8))
                return true;
        }
        return false;
    }

    private string GetGameSaveFilePath(MarioKartWiiEnums.Regions region) =>
        fileSystem.Path.GetSaveFilePath(dolphinPaths.WiiFolderPath, region);

    private string GetFolderPath(ModPack pack) => fileSystem.Path.Combine(paths.SavesFolderPath, pack.Id);

    private string GetRegionFolderPath(ModPack pack, MarioKartWiiEnums.Regions region) =>
        fileSystem.Path.Combine(GetFolderPath(pack), GameRegion.GetGameId(region));
}
