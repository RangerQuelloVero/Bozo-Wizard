using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions;
using WheelWizard.Dolphin.Paths;
using WheelWizard.DolphinInstaller;
using WheelWizard.Launching;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Views;
using WheelWizard.Settings;
using WheelWizard.Shared;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Processes;
using WheelWizard.WiiManagement.Controllers;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class ModPackTests : IDisposable
{
    private const string Xml = """
        <wiidisc version="1"><id game="RMC"/><options>
        <section name="Mod"><option name="My Stuff"><choice name="A"><patch id="stuff"/></choice><choice name="B"><patch id="stuff"/></choice></option>
        <option name="Cool Mod"><choice name="Enabled"><patch id="main"/></choice></option>
        <option name="Extra" default="2"><choice name="X"/><choice name="Y"/></option></section></options>
        <patch id="main"><memory valuefile="/mod/Loader.bin" offset="0x80004000"/></patch>
        <patch id="stuff"><folder external="/other/My Stuff" disc="/"/></patch></wiidisc>
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly IModPackPaths _paths = Substitute.For<IModPackPaths>();
    private readonly ModPackLibrary _library;

    public ModPackTests()
    {
        Directory.CreateDirectory(_root);
        var packs = Path.Combine(_root, "packs");
        _paths.RootFolderPath.Returns(packs);
        _paths.StagingFolderPath.Returns(Path.Combine(_root, "staging"));
        _paths.LaunchJsonFilePath.Returns(Path.Combine(_root, "launch.json"));
        _paths.GetPackFolderPath(Arg.Any<string>()).Returns(call => Path.Combine(packs, call.Arg<string>()));
        _paths.GetChoicesFilePath(Arg.Any<string>()).Returns(call => Path.Combine(packs, call.Arg<string>() + ".json"));
        _library = new(new RealFileSystem(), _paths, NullLogger<ModPackLibrary>.Instance);
    }

    public void Dispose() => Directory.Delete(_root, true);

    private static OperationResult<RiivolutionDocument> Parse(string xml) =>
        RiivolutionDocument.Parse(new MemoryStream(Encoding.UTF8.GetBytes(xml)));

    private string Source(string loader, string xml = Xml)
    {
        var source = Path.Combine(_root, Path.GetRandomFileName());
        Directory.CreateDirectory(Path.Combine(source, "riivolution"));
        Directory.CreateDirectory(Path.Combine(source, "mod", "My Stuff"));
        Directory.CreateDirectory(Path.Combine(source, "holiday photos"));
        File.WriteAllText(Path.Combine(source, "riivolution", "Cool.xml"), xml);
        File.WriteAllText(Path.Combine(source, "riivolution", "a-empty.xml"), "");
        File.WriteAllText(Path.Combine(source, "mod", "Loader.bin"), loader);
        File.WriteAllText(Path.Combine(source, "holiday photos", "me.jpg"), "private");
        return source;
    }

    [Theory]
    [InlineData("CTGP Revolution", "CTGP")]
    [InlineData("Mario Kart Midnight", "MKM")]
    [InlineData("Deluxe", "DEL")]
    [InlineData("!!", "MOD")]
    public void Look_IsDerivedFromTheTitle(string title, string expected) => Assert.Equal(expected, ModPackLook.Shorten(title));

    [Fact]
    public void SectionNames_LoseTheNameTheyShare()
    {
        Assert.Equal(["Core", "Audio"], ModPackSection.ShortenNames(["FKW - Core", "FKW - Audio"]));
        Assert.Equal(["FKW - Core", "Audio"], ModPackSection.ShortenNames(["FKW - Core", "Audio"]));
        Assert.Equal([""], ModPackSection.ShortenNames(["Hide and Seek"]));
    }

    [Fact]
    public void Parse_TurnsOnTheOptionThatLoadsCode_AndKeepsTheXmlDefaults()
    {
        var document = Parse(Xml).Value;
        Assert.Equal("Cool Mod", document.Title);
        Assert.Equal([0, 1, 2], document.Options.Select(option => option.DefaultChoice));
        Assert.Equal(["mod", "other"], document.TopLevelPaths!.Order());
    }

    [Theory]
    [InlineData("<wiidisc><id game='RSB'/><options><section name='a'><option name='b'/></section></options></wiidisc>")]
    [InlineData("<wiidisc><id game='RMC'/></wiidisc>")]
    [InlineData("<html/>")]
    [InlineData("")]
    public void Parse_RejectsWhatIsNotAMarioKartWiiPack(string xml) => Assert.True(Parse(xml).IsFailure);

    [Fact]
    public async Task Import_TakesOnlyThePacksOwnFiles()
    {
        var pack = (await _library.ImportAsync(Source("1"))).Value;
        Assert.Equal("cool", pack.Id);
        Assert.True(File.Exists(Path.Combine(pack.RootFolderPath, "mod", "Loader.bin")));
        Assert.False(Directory.Exists(Path.Combine(pack.RootFolderPath, "holiday photos")));
        Assert.Single(_library.GetPacks());
        Assert.Empty(Directory.GetDirectories(_paths.StagingFolderPath));
    }

    [Fact]
    public async Task Import_AcceptsAnArchiveThatWrapsThePackInAFolder()
    {
        var wrapper = Path.Combine(_root, "wrapper");
        Directory.CreateDirectory(wrapper);
        Directory.Move(Source("1"), Path.Combine(wrapper, "v1"));
        var zip = Path.Combine(_root, "mod.zip");
        ZipFile.CreateFromDirectory(wrapper, zip);
        Assert.True((await _library.ImportAsync(zip)).IsSuccess);
    }

    [Fact]
    public async Task Import_AcceptsAnArchiveThatListsItsOwnFolder()
    {
        var zip = Path.Combine(_root, "tar.zip");
        var source = Source("1");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            archive.CreateEntry("./");
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
                archive.CreateEntryFromFile(file, "./" + Path.GetRelativePath(source, file).Replace('\\', '/'));
        }
        Assert.True((await _library.ImportAsync(zip)).IsSuccess);
    }

    [Fact]
    public async Task Import_RejectsAnArchiveThatWritesOutside()
    {
        var zip = Path.Combine(_root, "evil.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("../../evil.txt").Open()))
            writer.Write("evil");
        Assert.True((await _library.ImportAsync(zip)).IsFailure);
        Assert.Empty(Directory.GetFiles(_root, "evil.txt", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Update_ReplacesTheMod_ButKeepsMyStuffSavesAndChoices()
    {
        var pack = (await _library.ImportAsync(Source("1"))).Value;
        var song = Path.Combine(pack.RootFolderPath, "mod", "My Stuff", "song.brstm");
        var save = Path.Combine(pack.RootFolderPath, "riivolution", "save", "rksys.dat");
        File.WriteAllText(song, "song");
        Directory.CreateDirectory(Path.GetDirectoryName(save)!);
        File.WriteAllText(save, "save");
        _library.SetChoice(pack, pack.Document.Options[2], 1);

        // The update adds a choice in front, so the same name now has another number.
        var updated = (
            await _library.ImportAsync(Source("2", Xml.Replace("<choice name=\"X\"/>", "<choice name=\"New\"/><choice name=\"X\"/>")))
        ).Value;

        Assert.Equal("2", File.ReadAllText(Path.Combine(updated.RootFolderPath, "mod", "Loader.bin")));
        Assert.True(File.Exists(song));
        Assert.True(File.Exists(save));
        Assert.Equal(2, _library.GetChoices(updated)[updated.Document.Options[2]]);
    }

    [Fact]
    public async Task FailedUpdate_LeavesTheInstalledPackAlone()
    {
        var pack = (await _library.ImportAsync(Source("1"))).Value;
        Assert.True((await _library.ImportAsync(Source("2", "<wiidisc>"))).IsFailure);
        Assert.Equal("1", File.ReadAllText(Path.Combine(pack.RootFolderPath, "mod", "Loader.bin")));
    }

    [Fact]
    public async Task Launch_TellsTheGameWhichRoomToEnter()
    {
        var pack = (await _library.ImportAsync(Source("1"))).Value with { Id = "fkw" };
        var service = CreateLaunchService(out _);
        var file = Path.Combine(pack.RootFolderPath, "fkw", "fkw", "join.bin");

        // An older version of the mod has no such file, and must not get one.
        Assert.False(service.CanChooseRoom(pack));
        Assert.True((await service.LaunchAsync(pack, 1000000001)).IsSuccess);
        Assert.False(File.Exists(file));

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, [.. "FKWJ"u8, .. new byte[28]]);
        Assert.True(service.CanChooseRoom(pack));
        Assert.True((await service.LaunchAsync(pack, 1000000001)).IsSuccess);
        Assert.Equal("464B574A3B9ACA01000000B4" + new string('0', 40), Convert.ToHexString(File.ReadAllBytes(file)));

        // The next normal start must not go back to that room.
        Assert.True((await service.LaunchAsync(pack)).IsSuccess);
        Assert.Equal("464B574A" + new string('0', 56), Convert.ToHexString(File.ReadAllBytes(file)));

        File.WriteAllText(file, "something else");
        Assert.False(service.CanChooseRoom(pack));
    }

    [Fact]
    public async Task Launch_WritesEveryChoiceForDolphin()
    {
        var pack = (await _library.ImportAsync(Source("1"))).Value;
        _library.SetChoice(pack, pack.Document.Options[0], 2);
        var service = CreateLaunchService(out var processes);

        Assert.Null(service.GetRunningPackId());
        Assert.True((await service.LaunchAsync(pack)).IsSuccess);
        Assert.Equal(pack.Id, service.GetRunningPackId());
        processes.GetProcessIds(Arg.Any<string>()).Returns([]);
        Assert.Null(service.GetRunningPackId());

        using var json = JsonDocument.Parse(File.ReadAllText(_paths.LaunchJsonFilePath));
        var patches = json.RootElement.GetProperty("riivolution").GetProperty("patches");
        // Dolphin uses the first save it finds.
        Assert.Equal("save.xml", patches[0].GetProperty("xml").GetString());
        var patch = patches[1];
        Assert.Equal(pack.RootFolderPath, patch.GetProperty("root").GetString());
        Assert.Equal([2, 1, 2], patch.GetProperty("options").EnumerateArray().Select(option => option.GetProperty("choice").GetInt32()));
    }

    [Fact]
    public async Task Launch_GetsDolphinFirst_ForWhoDoesNotHaveIt()
    {
        var pack = (await _library.ImportAsync(Source("1"))).Value;
        var dolphin = Substitute.For<IDolphinOnDemand>();
        dolphin.IsMissing.Returns(true);
        var service = CreateLaunchService(out _, dolphin);

        dolphin.InstallAsync().Returns(Task.FromException<OperationResult>(new OperationCanceledException()));
        Assert.True((await service.LaunchAsync(pack)).IsSuccess);
        Assert.Null(service.GetRunningPackId());

        dolphin.InstallAsync().Returns((OperationResult)Fail("offline"));
        Assert.Equal("offline", (await service.LaunchAsync(pack)).Error!.Message);

        dolphin.InstallAsync().Returns(OperationResult.Ok());
        Assert.True((await service.LaunchAsync(pack)).IsSuccess);
        Assert.Equal(pack.Id, service.GetRunningPackId());
    }

    private ModPackLaunchService CreateLaunchService(out IProcessLauncher processes, IDolphinOnDemand? dolphinOnDemand = null)
    {
        var settings = Substitute.For<ISettingsManager>();
        settings.PathsSetupCorrectly().Returns(true);
        settings.Get<string>(settings.GAME_LOCATION).Returns("game.iso");
        var environment = Substitute.For<IRuntimeEnvironment>();
        environment.IsWindows.Returns(true);
        var dolphin = Substitute.For<IDolphinLaunchService>();
        dolphin.PreflightDolphinVersionAsync().Returns(OperationResult.Ok());
        dolphin.KillDolphin().Returns(OperationResult.Ok());
        dolphin.LaunchDolphin(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<OperationResult>()).Returns(OperationResult.Ok());
        processes = Substitute.For<IProcessLauncher>();
        processes.GetProcessIds(Arg.Any<string>()).Returns([1]);
        var saves = Substitute.For<IModPackSaves>();
        saves.Prepare(Arg.Any<ModPack>()).Returns(new ModPackSavePatch("saves", "save.xml"));
        return new(
            settings,
            new RealFileSystem(),
            environment,
            _library,
            _paths,
            saves,
            Substitute.For<IDolphinPaths>(),
            dolphin,
            dolphinOnDemand ?? Substitute.For<IDolphinOnDemand>(),
            Substitute.For<IWiiRemoteConfigurationService>(),
            processes,
            Substitute.For<IWiiCompiledService>(),
            Substitute.For<ILicenseSync>(),
            Substitute.For<IQuickOnline>(),
            Substitute.For<IFriendJoin>(),
            Substitute.For<WheelWizard.ModPacks.MyStuff.IMyStuffService>()
        );
    }
}
