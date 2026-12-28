using Testably.Abstractions.Testing;
using WheelWizard.Dolphin.Paths;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Domain;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class WiiCompiledSaveSyncTests
{
    private const string Game = "/games/play-fkw/FormulaKartWii.exe";
    private const string Nand = "/games/play-fkw/UserData/NAND";
    private const string ProgramSave = Nand + "/title/00010004/524d4350/data/rksys.dat";
    private const string ProgramMiis = Nand + "/shared2/menu/FaceLib/RFL_DB.dat";
    private const string ModSave = "/saves/fkw/RMCP/rksys.dat";
    private const string DolphinMiis = "/wii/shared2/menu/FaceLib/RFL_DB.dat";
    private readonly MockFileSystem _files = new();
    private readonly WiiCompiledSaveSync _sync;

    public WiiCompiledSaveSyncTests()
    {
        var dolphin = Substitute.For<IDolphinPaths>();
        dolphin.WiiFolderPath.Returns("/wii");
        var pack = new ModPack("fkw", "/mods/fkw", "/mods/fkw/fkw.xml", null!);
        var saves = Substitute.For<IModPackSaves>();
        saves.Prepare(pack).Returns(new ModPackSavePatch("/saves/fkw", "/saves/save.xml"));
        var library = Substitute.For<IModPackLibrary>();
        library.GetPacks().Returns([pack]);
        _sync = new(_files, dolphin, saves, library);

        Write("/games/play-fkw/UserData/Config.toml", $"[paths]\nnand_root = \"{Nand}\"\n");
        Write(ProgramSave, "empty");
        Write(ModSave, "licenses");
        Write(DolphinMiis, "miis");
    }

    private void Write(string path, string text)
    {
        _files.Directory.CreateDirectory(_files.Path.GetDirectoryName(path)!);
        _files.File.WriteAllText(path, text);
    }

    private string Read(string path) => _files.File.ReadAllText(path);

    [Fact]
    public void FirstTime_TheProgramGetsMiisAndTheModsSave()
    {
        _sync.Sync("fkw", Game);

        Assert.Equal("miis", Read(ProgramMiis));
        Assert.Equal("licenses", Read(ProgramSave));
        Assert.Equal("empty", Read(ProgramSave + ".bak"));
    }

    [Fact]
    public void WhatWasPlayedInTheProgram_ComesBack()
    {
        _sync.Sync("fkw", Game);
        Write(ProgramSave, "more progress");

        _sync.Sync("fkw", Game);

        Assert.Equal("more progress", Read(ModSave));
        Assert.Equal("licenses", Read(ModSave + ".bak"));
    }

    [Fact]
    public void WhatWasPlayedInDolphin_ReachesTheProgram()
    {
        _sync.Sync("fkw", Game);
        Write(ModSave, "new cup");

        _sync.Sync("fkw", Game);

        Assert.Equal("new cup", Read(ProgramSave));
        Assert.Equal("new cup", Read(ModSave));
    }
}
