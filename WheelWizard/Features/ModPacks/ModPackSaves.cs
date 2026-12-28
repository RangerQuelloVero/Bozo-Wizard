using System.IO.Abstractions;
using Microsoft.Extensions.Logging;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Models.Enums;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;
using WheelWizard.ModPacks.Online;
using WheelWizard.Settings;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks;

public interface IModPackSaves : IGameSaves
{
    /// <summary>
    /// Makes the pack's own save ready to play with. The first time it starts as a copy of the save of Mario Kart Wii
    /// itself, which is never changed. Throws when that copy fails, as the game would otherwise start an empty save.
    /// </summary>
    /// <returns>What makes Dolphin use that save.</returns>
    ModPackSavePatch Prepare(ModPack pack);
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

    public IReadOnlyList<string> GetWiiLinkSaveFilePaths() => GetOnlineSaveFilePaths(ownServer: false);

    public IReadOnlyList<string> GetOwnServerSaveFilePaths() => GetOnlineSaveFilePaths(ownServer: true);

    private string[] GetOnlineSaveFilePaths(bool ownServer) =>
        library
            .GetPacks()
            .Where(pack => ModPackOnlineInfo.For(pack)?.OwnServer == ownServer)
            .SelectMany(pack => Regions.Select(region => GetSaveFilePath(pack, region)))
            .ToArray();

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
        // Another server would refuse the licenses.
        if (NativeMod.Find(pack.Id) is { HasOwnServer: true })
            return;
        lock (_copying)
        {
            var source = GetGameSaveFilePath(region);
            var target = GetRegionFolderPath(pack, region);
            // An emptied folder stays empty, so a player can start over.
            if (fileSystem.Directory.Exists(target) || !fileSystem.File.Exists(source))
                return;

            var staged = target + ".new";
            if (fileSystem.Directory.Exists(staged))
                fileSystem.Directory.Delete(staged, true);
            fileSystem.Directory.CreateDirectory(staged);
            foreach (var file in fileSystem.Directory.GetFiles(fileSystem.Path.GetDirectoryName(source)!))
                fileSystem.File.Copy(file, fileSystem.Path.Combine(staged, fileSystem.Path.GetFileName(file)));
            fileSystem.Directory.Move(staged, target);
        }
    }

    private string GetGameSaveFilePath(MarioKartWiiEnums.Regions region) =>
        fileSystem.Path.GetSaveFilePath(dolphinPaths.WiiFolderPath, region);

    private string GetFolderPath(ModPack pack) => fileSystem.Path.Combine(paths.SavesFolderPath, pack.Id);

    private string GetRegionFolderPath(ModPack pack, MarioKartWiiEnums.Regions region) =>
        fileSystem.Path.Combine(GetFolderPath(pack), GameRegion.GetGameId(region));
}
