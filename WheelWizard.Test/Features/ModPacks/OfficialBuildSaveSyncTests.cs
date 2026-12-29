using Testably.Abstractions.Testing;
using WheelWizard.Dolphin.Paths;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Domain;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class OfficialBuildSaveSyncTests
{
    private const string Folder = "/data/mkw100-retrorewind6";
    private const string Game = Folder + "/Install/WiiCompiled-Setup.exe";
    private const string ProgramSave = Folder + "/UserData/NAND/title/00010004/524d4350/data/rksys.dat";
    private const string ModSave = "/saves/retrorewind6/RMCP/rksys.dat";

    private readonly MockFileSystem _files = new();
    private readonly WiiCompiledSaveSync _sync;

    public OfficialBuildSaveSyncTests()
    {
        var dolphin = Substitute.For<IDolphinPaths>();
        dolphin.WiiFolderPath.Returns("/wii");
        var pack = new ModPack("retrorewind6", "/mods/rr", "/mods/rr/riivolution/RetroRewind6.xml", null!);
        var saves = Substitute.For<IModPackSaves>();
        saves.Prepare(pack).Returns(new ModPackSavePatch("/saves/retrorewind6", "/saves/save.xml"));
        var library = Substitute.For<IModPackLibrary>();
        library.GetPacks().Returns([pack]);
        _sync = new(_files, dolphin, saves, library);
        Write(Folder + "/portable.txt", "");
    }

    [Fact]
    public void LicensesAndMiis_AreThereFromTheFirstStart()
    {
        Write("/wii/shared2/menu/FaceLib/RFL_DB.dat", "miis");
        Write(ModSave, "licenses");

        _sync.Sync("retrorewind6", Game);

        Assert.Equal("licenses", _files.File.ReadAllText(ProgramSave));
        Assert.Equal("miis", _files.File.ReadAllText(Folder + "/UserData/NAND/shared2/menu/FaceLib/RFL_DB.dat"));
    }

    [Fact]
    public void ASaveStartedWithoutDolphin_ReachesIt()
    {
        Write(ProgramSave, "new license");

        _sync.Sync("retrorewind6", Game);

        Assert.Equal("new license", _files.File.ReadAllText(ModSave));
    }

    [Fact]
    public void OnceTheModHasASaveOfItsOwn_ThatIsTheOneShared()
    {
        const string Own = "/mods/rr/riivolution/save/RetroWFC/RMCP/rksys.dat";
        Write(ModSave, "licenses");
        Write(Own, "licenses");
        _sync.Sync("retrorewind6", Game);
        Write(Own, "played without Dolphin");

        _sync.Sync("retrorewind6", Game);

        Assert.Equal("played without Dolphin", _files.File.ReadAllText(ModSave));
    }

    private void Write(string path, string text)
    {
        _files.Directory.CreateDirectory(_files.Path.GetDirectoryName(path)!);
        _files.File.WriteAllText(path, text);
    }
}
