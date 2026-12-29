using System.Xml.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Models.Enums;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Views;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class ModPackSavesTests
{
    private const MarioKartWiiEnums.Regions Europe = MarioKartWiiEnums.Regions.Europe;

    private readonly MockFileSystem _files = new();
    private readonly IModPackLibrary _library = Substitute.For<IModPackLibrary>();
    private readonly WhWzSetting<string> _selected = new("SelectedModPack", "");
    private readonly ModPackSaves _saves;
    private readonly ModPack _fkw = Pack("fkw");
    private readonly ModPack _hns = Pack("hns");
    private readonly ModPack _hnsPlus = Pack("hns-plus");
    private readonly ModPack _other = Pack("other");

    public ModPackSavesTests()
    {
        var paths = Substitute.For<IModPackPaths>();
        paths.SavesFolderPath.Returns("/saves");
        var settings = Substitute.For<ISettingsManager>();
        settings.SELECTED_MOD_PACK.Returns(_selected);
        var dolphin = Substitute.For<IDolphinPaths>();
        dolphin.WiiFolderPath.Returns("/nand");
        _library.GetPacks().Returns([_fkw, _hns, _hnsPlus, _other]);
        _saves = new(_files, paths, _library, settings, dolphin, NullLogger<ModPackSaves>.Instance);
        Write(GameSave, "game");
    }

    private string GameSave => _files.Path.GetSaveFilePath("/nand", Europe);

    private static ModPack Pack(string id) =>
        new(
            id,
            "/packs/" + id,
            "/packs/x.xml",
            new()
            {
                Title = id.ToUpperInvariant(),
                Options = [],
                TopLevelPaths = null,
            }
        );

    private void Write(string path, string text)
    {
        _files.Directory.CreateDirectory(_files.Path.GetDirectoryName(path)!);
        _files.File.WriteAllText(path, text);
    }

    private string ActiveSave(ModPack pack)
    {
        _selected.Set(pack.Id);
        return _saves.GetActiveSaveFilePath(Europe);
    }

    [Fact]
    public void Mods_StartFromTheGamesSave_AndThenGoTheirOwnWay()
    {
        _saves.Prepare(_fkw);
        var fkw = ActiveSave(_fkw);
        Assert.Equal("game", _files.File.ReadAllText(fkw));
        _files.File.WriteAllText(fkw, "played fkw");

        _saves.Prepare(_fkw);
        _saves.Prepare(_other);

        Assert.Equal("played fkw", _files.File.ReadAllText(fkw));
        Assert.Equal("game", _files.File.ReadAllText(ActiveSave(_other)));
        Assert.Equal("game", _files.File.ReadAllText(GameSave));
    }

    [Fact]
    public void ModWithItsOwnServer_StartsWithTheLicensesToo()
    {
        _saves.Prepare(_hnsPlus);
        Assert.Equal("game", _files.File.ReadAllText(ActiveSave(_hnsPlus)));
    }

    [Fact]
    public void SaveWithoutLicenses_GetsThemOnceTheGameHasSome()
    {
        _files.File.WriteAllText(GameSave, "RKSD0006");
        _saves.Prepare(_fkw);
        var save = ActiveSave(_fkw);
        _files.File.WriteAllText(GameSave, "RKSD0006RKPD mine");

        _saves.Prepare(_fkw);

        Assert.Equal("RKSD0006RKPD mine", _files.File.ReadAllText(save));
        Assert.Equal("RKSD0006", _files.File.ReadAllText(save + ".bak"));

        // Once it has licenses it goes its own way.
        _files.File.WriteAllText(GameSave, "RKSD0006RKPD other");
        _saves.Prepare(_fkw);
        Assert.Equal("RKSD0006RKPD mine", _files.File.ReadAllText(save));
    }

    [Fact]
    public void DeletedSave_IsNotCopiedAgain()
    {
        _saves.Prepare(_fkw);
        var save = ActiveSave(_fkw);
        _files.File.Delete(save);
        _saves.Prepare(_fkw);
        Assert.False(_files.File.Exists(save));
    }

    [Fact]
    public void ActiveSave_FollowsTheModInFront()
    {
        // Nothing was picked yet, so the native mod is in front.
        Assert.Equal("HNS-PLUS", _saves.ActiveModTitle);
        _selected.Set("fkw");
        Assert.Equal("FKW", _saves.ActiveModTitle);

        // It is in front, but not installed.
        _library.GetPacks().Returns([_fkw]);
        _selected.Set("hns-plus");
        Assert.Null(_saves.ActiveModTitle);
        Assert.Equal(GameSave, _saves.GetActiveSaveFilePath(Europe));
    }

    [Fact]
    public void WiiLinkSaves_LeaveOutModsThatPlayElsewhere()
    {
        var saves = _saves.GetSaveFilePaths(WfcServer.WiiLink);
        Assert.Equal(8, saves.Count);
        Assert.Equal(2, saves.Count(_files.File.Exists));
        Assert.DoesNotContain(saves, path => path.Contains("hns-plus") || path.Contains("other"));
    }

    [Fact]
    public void TheOriginalGame_HasItsOwnSave()
    {
        _selected.Set(ModPackItem.OriginalId);

        Assert.Null(_saves.ActiveModTitle);
    }

    [Fact]
    public void OwnServerSaves_AreThoseOfHnsPlus()
    {
        var saves = _saves.GetSaveFilePaths(WfcServer.Bozo);
        Assert.NotEmpty(saves);
        Assert.All(saves, path => Assert.Contains("hns-plus", path));
    }

    [Fact]
    public void Patch_PointsDolphinToTheSameFolder()
    {
        var patch = _saves.Prepare(_fkw);
        var root = XDocument.Parse(_files.File.ReadAllText(patch.XmlFilePath)).Root!;
        var save = root.Element("patch")!.Element("savegame")!;
        // Dolphin fills these in, and must not copy the game's save for a mod that starts empty.
        var folder = save.Attribute("external")!.Value.Replace("{$__gameid}", "RMC").Replace("{$__region}", "P");
        Assert.Equal("false", save.Attribute("clone")!.Value);
        Assert.Equal(_files.Path.GetFullPath(ActiveSave(_fkw)), _files.Path.GetFullPath(patch.RootFolderPath + folder + "/rksys.dat"));

        var option = Assert.Single(root.Descendants("option"));
        Assert.Equal(ModPackSavePatch.Option, option.Attribute("name")!.Value);
        Assert.Equal(ModPackSavePatch.Section, option.Parent!.Attribute("name")!.Value);
        Assert.Equal(root.Element("patch")!.Attribute("id")!.Value, option.Descendants("patch").Single().Attribute("id")!.Value);
    }
}
