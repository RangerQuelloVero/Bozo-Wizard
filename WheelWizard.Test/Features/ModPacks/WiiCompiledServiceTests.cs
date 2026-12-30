using System.Diagnostics;
using Testably.Abstractions.Testing;
using WheelWizard.ModPacks;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Processes;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class WiiCompiledServiceTests
{
    private const string Game = "/games/play-fkw/FormulaKartWii.exe";
    private readonly MockFileSystem _files = new();
    private readonly IRuntimeEnvironment _environment = Substitute.For<IRuntimeEnvironment>();
    private readonly IProcessLauncher _processes = Substitute.For<IProcessLauncher>();
    private readonly IWiiCompiledBuilder _builder = Substitute.For<IWiiCompiledBuilder>();
    private readonly IWiiCompiledSaveSync _saveSync = Substitute.For<IWiiCompiledSaveSync>();
    private readonly WiiCompiledService _service;

    public WiiCompiledServiceTests()
    {
        var settings = Substitute.For<ISettingsManager>();
        settings.PLAY_WITH_WIICOMPILED.Returns(new WhWzSetting<bool>("PlayWithWiiCompiled", false));
        settings.WIICOMPILED_GAME.Returns(new WhWzSetting<string>("WiiCompiledGame", ""));
        _environment.IsWindows.Returns(true);
        _processes.GetProcessIds(Arg.Any<string>()).Returns([]);
        _builder.FindGame(Arg.Any<string>()).Returns((string?)null);
        var library = Substitute.For<IModPackLibrary>();
        library.GetPacks().Returns([]);
        _service = new(
            settings,
            _files,
            _environment,
            _processes,
            _builder,
            _saveSync,
            library,
            Substitute.For<WheelWizard.ModPacks.MyStuff.IMyStuffService>(),
            Substitute.For<WheelWizard.Emulators.IWiiCompiledOptions>()
        );
        _files.Directory.CreateDirectory("/games/play-fkw");
        _files.File.WriteAllText(Game, "");
        _files.File.WriteAllText("/games/WiiCompiled.exe", "");
    }

    [Fact]
    public void Choice_OnlyCountsOnWindows()
    {
        Assert.False(_service.IsChosen);
        _service.Choose(true);
        Assert.True(_service.IsChosen);
        _environment.IsWindows.Returns(false);
        Assert.False(_service.IsChosen);
    }

    [Fact]
    public void EveryMod_HasAProgramOfItsOwn()
    {
        Assert.Equal("FormulaKartWii.exe", _service.GetFileName("fkw"));
        Assert.Equal("HNS-Plus.exe", _service.GetFileName("hns-plus"));
        string[] ids = ["my mod", "my.mod", "my-mod", "マリオ"];
        Assert.Equal(ids.Length, ids.Select(_service.GetFileName).Distinct().Count());
        foreach (var id in ids)
        {
            var key = WiiCompiledGame.For(id).Key;
            Assert.Matches("^[a-z0-9_-]+$", key);
            Assert.Equal(key, WiiCompiledGame.For(key).Key);
        }
    }

    [Fact]
    public void SetGame_RefusesAnotherModsProgram()
    {
        Assert.True(_service.SetGame("fkw", "/games/WiiCompiled.exe").IsFailure);
        Assert.Null(_service.FindGame("fkw"));
        Assert.True(_service.SetGame("fkw", Game).IsSuccess);
        Assert.Equal(Game, _service.FindGame("fkw"));
        _files.File.Delete(Game);
        Assert.Null(_service.FindGame("fkw"));
    }

    [Fact]
    public void FindGame_KnowsTheOneMadeHere()
    {
        _builder.FindGame("fkw").Returns("/built/FormulaKartWii.exe");
        Assert.Equal("/built/FormulaKartWii.exe", _service.FindGame("fkw"));
        _service.SetGame("fkw", Game);
        Assert.Equal(Game, _service.FindGame("fkw"));
    }

    [Fact]
    public void FindGame_KnowsTheFolderNextToTheLauncher()
    {
        var game = _files.Path.GetFullPath(_files.Path.Combine(AppContext.BaseDirectory, "../mkw100/play-fkw/FormulaKartWii.exe"));
        _files.Directory.CreateDirectory(_files.Path.GetDirectoryName(game)!);
        _files.File.WriteAllText(game, "");
        Assert.Equal(game, _service.FindGame("fkw"));
    }

    [Fact]
    public void Launch_StartsInTheGamesFolder_AndNeverTwice()
    {
        Assert.True(_service.Launch("fkw").IsFailure);
        _service.SetGame("fkw", Game);

        Assert.True(_service.Launch("fkw").IsSuccess);
        _saveSync.Received(1).Sync("fkw", Game);
        _processes.GetProcessIds("FormulaKartWii").Returns([7]);
        Assert.True(_service.IsRunning("fkw"));
        Assert.True(_service.Launch("fkw").IsSuccess);

        _processes
            .Received(1)
            .Start(
                Arg.Is<ProcessStartInfo>(info =>
                    info.FileName == Game && info.WorkingDirectory == _files.Path.GetDirectoryName(Game) && info.Arguments == ""
                )
            );
    }
}
