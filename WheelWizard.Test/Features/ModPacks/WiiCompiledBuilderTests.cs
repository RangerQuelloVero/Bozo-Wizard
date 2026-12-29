using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.DiscImages;
using WheelWizard.DiscImages.Domain;
using WheelWizard.GitHub;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Domain;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared;
using WheelWizard.Shared.Downloads;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Processes;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class WiiCompiledBuilderTests
{
    private const string Root = "/data/WiiCompiled";
    private const string Source = Root + "/mkw100-fkw";
    private const string Built = Source + "/play-fkw/FormulaKartWii.exe";
    private const string Code = "/mods/fkw/fkw/fkw/FormulaKartWiiP.bin";

    private readonly MockFileSystem _files = new();
    private readonly IDiscImageService _discs = Substitute.For<IDiscImageService>();
    private readonly IDownloadService _downloads = Substitute.For<IDownloadService>();
    private readonly FakeRunner _runner;
    private readonly ApplicationDataOperationGate _gate = new();
    private readonly ISettingsManager _settings = Substitute.For<ISettingsManager>();
    private readonly IModPackLibrary _library = Substitute.For<IModPackLibrary>();
    private readonly WiiCompiledBuilder _builder;
    private readonly ModPack _pack = new("fkw", "/mods/fkw", "/mods/fkw/riivolution/fkw.xml", null!);

    public WiiCompiledBuilderTests()
    {
        _settings.GAME_LOCATION.Returns(new WhWzSetting<string>("GameLocation", "/mkw.wbfs"));
        _settings.WIICOMPILED_GAME.Returns(new WhWzSetting<string>("WiiCompiledGame", ""));
        var environment = Substitute.For<IRuntimeEnvironment>();
        environment.IsWindows.Returns(true);
        var location = Substitute.For<IApplicationDataLocation>();
        location.DirectoryPath.Returns("/data");
        _runner = new(_files);
        _builder = new(
            _settings,
            _files,
            environment,
            location,
            _gate,
            _library,
            _discs,
            _downloads,
            Substitute.For<IGitHubSingletonService>(),
            _runner,
            NullLogger<WiiCompiledBuilder>.Instance
        );
        UseGame("RMCP01");
        Write(Code, "code");
        Write("/mods/fkw/riivolution/fkw.xml", "xml");
        foreach (var tool in WiiCompiledTool.Archives)
            Write($"{Root}/tools/{tool.Id}/ready.txt", tool.Sha256);
        Write($"{Root}/kit/bozo-ready.txt", "");
    }

    [Fact]
    public async Task Build_MakesTheGame_AndNoticesWhenTheModChanges()
    {
        Assert.Null(_builder.FindGame("fkw"));
        Assert.Equal(0, _builder.GetDownloadSize("fkw"));

        Assert.True((await _builder.BuildAsync(_pack)).IsSuccess);

        Assert.Null(_builder.Running);
        Assert.Equal(_files.Path.GetFullPath(Built), _files.Path.GetFullPath(_builder.FindGame("fkw")!));
        Assert.False(_builder.IsOutdated(_pack));
        // The mod can change without breaking the game that was made from it.
        Assert.Equal("code", _files.File.ReadAllText($"{Root}/pack-fkw/fkw/fkw/FormulaKartWiiP.bin"));
        _files.File.WriteAllText(Code, "newer code");
        Assert.True(_builder.IsOutdated(_pack));

        _runner.Programs.Clear();
        Assert.True((await _builder.BuildAsync(_pack)).IsSuccess);
        Assert.False(_builder.IsOutdated(_pack));
        // What was downloaded and compiled before is used again.
        Assert.Contains(_runner.Programs, line => line.Contains("reset"));
        Assert.DoesNotContain(_runner.Programs, line => line.Contains("fetch"));
        await _downloads.DidNotReceiveWithAnyArgs().DownloadAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task Build_MakesAnyMod_WithTheOptionsThatWereChosen()
    {
        var option = new RiivolutionOption("Other", "My Stuff", ["On"], 0);
        var document = new RiivolutionDocument
        {
            Title = "Other",
            Options = [option],
            TopLevelPaths = null,
        };
        var pack = new ModPack("other", "/mods/other", "/mods/other/riivolution/Other.xml", document);
        Write("/mods/other/hns/code.bin", "code");
        Write(pack.XmlFilePath, "xml");
        var choices = new Dictionary<RiivolutionOption, int> { [option] = 0 };
        _library.GetChoices(pack).Returns(choices);
        _runner.Built = $"{Root}/mkw100-other/play-mod/WiiCompiled-other.exe";

        Assert.True((await _builder.BuildAsync(pack)).IsSuccess);

        Assert.NotNull(_builder.FindGame("other"));
        Assert.Null(_builder.FindGame("fkw"));
        Assert.Equal(["other"], _builder.GetBuiltMods());
        Assert.Equal("code", _files.File.ReadAllText($"{Root}/pack-other/mod/hns/code.bin"));
        Assert.Equal(
            """{"xml":"riivolution/Other.xml","options":[{"section":"Other","option":"My Stuff","choice":0}]}""",
            _files.File.ReadAllText($"{Root}/pack-other/choices.json")
        );
        Assert.Contains(
            _runner.Programs,
            line => line.Contains("prepare_mod.py") && line.EndsWith("--name=Other --program WiiCompiled-other.exe")
        );
        Assert.False(_builder.IsOutdated(pack));
        choices[option] = 1;
        Assert.True(_builder.IsOutdated(pack));
    }

    [Fact]
    public async Task Build_AfterMovingTheLauncher_KeepsTheSave_AndPointsItToTheNewPlace()
    {
        Write($"{Source}/bozo-source.txt", "another place");
        Write($"{Source}/play-fkw/UserData/NAND/save", "progress");
        Write($"{Source}/play-fkw/UserData/Config.toml", "[paths]\ndvd_root = \"D:/old\"\nnand_root = \"D:/old\"\nplayers = 24\n");

        Assert.True((await _builder.BuildAsync(_pack)).IsSuccess);

        Assert.Equal("progress", _files.File.ReadAllText($"{Source}/play-fkw/UserData/NAND/save"));
        var config = _files.File.ReadAllText($"{Source}/play-fkw/UserData/Config.toml");
        Assert.Contains("WiiCompiled/kit/GameAssets/DATA\"", config);
        Assert.Contains("play-fkw/UserData/NAND\"", config);
        Assert.Contains("players = 24", config);
        Assert.DoesNotContain("D:/old", config);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemoveAll_KeepsTheSaveForTheNextBuild_OnlyWhenAsked(bool keepSaves)
    {
        Assert.True((await _builder.BuildAsync(_pack)).IsSuccess);
        Write($"{Source}/play-fkw/UserData/save", "mine");

        Assert.True(_builder.RemoveAll(keepSaves).IsSuccess);

        Assert.Null(_builder.FindGame("fkw"));
        if (!keepSaves)
        {
            Assert.False(_files.Directory.Exists(Root));
            return;
        }
        var save = Assert.Single(_files.Directory.GetFiles(Root, "*", SearchOption.AllDirectories));
        Assert.Equal("mine", _files.File.ReadAllText(save));
    }

    [Fact]
    public void RemoveAll_KeepsTheSaveOfTheOfficialBuild()
    {
        // Its data is one level above the program.
        Write($"{Root}/mkw100-retrorewind6/Install/WiiCompiled-Setup.exe", "setup");
        Write($"{Root}/mkw100-retrorewind6/UserData/save", "mine");

        Assert.True(_builder.RemoveAll(keepSaves: true).IsSuccess);

        var save = Assert.Single(_files.Directory.GetFiles(Root, "*", SearchOption.AllDirectories));
        Assert.Equal("mine", _files.File.ReadAllText(save));
    }

    [Fact]
    public async Task Build_ThatFails_TellsWhy_AndLeavesNoGame()
    {
        _runner.CompileOutput = "[mkw100] BUILD/PREFLIGHT FAILED: 07_compile failed with exit 1";
        _runner.CompileExitCode = 1;
        var result = await _builder.BuildAsync(_pack);
        Assert.True(result.IsFailure);
        Assert.Contains("07_compile failed with exit 1", result.Error.Message);
        Assert.Null(_builder.FindGame("fkw"));
        Assert.Contains("07_compile failed", _files.File.ReadAllText($"{Root}/build.log"));
    }

    [Fact]
    public async Task AuthorsBuild_CompilesTheirPackage_AndSharesItsNand()
    {
        var zip = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, true))
        {
            using var writer = new StreamWriter(archive.CreateEntry("HNS-Plus/Install.ps1").Open());
            writer.Write("script");
        }
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(zip.ToArray()));
        const string Url = "https://github.com/NITROBOZO/HNS-Plus/releases/download/hns-210.0/HNS-Plus-Windows.zip";
        _downloads
            .DownloadAsync(default!, default!, default, default, default)
            .ReturnsForAnyArgs(call =>
            {
                var path = call.ArgAt<string>(1);
                if (call.ArgAt<string>(0) == Url)
                {
                    _files.Directory.CreateDirectory(_files.Path.GetDirectoryName(path)!);
                    _files.File.WriteAllBytes(path, zip.ToArray());
                }
                else
                    Write(path, $$$"""{"ModVersion":"210.0","Setup":{"Url":"{{{Url}}}","Sha256":"{{{sha}}}"}}""");
                return Task.FromResult(Ok(path));
            });
        var built = _files.Path.GetFullPath("/BozoWizard-hns-plus/HNS-Plus/build-win");
        _runner.Built = _files.Path.Combine(built, "HNS-Plus.exe");
        Write(_files.Path.Combine(built, "UserData", "Config.toml"), "[paths]\ndvd_root = \"../../Assets/DATA\"\n");
        var pack = new ModPack("hns-plus", "/mods/hns", "/mods/hns/riivolution/HNS.xml", null!);

        var result = await _builder.BuildAsync(pack);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.NotNull(_builder.FindGame("hns-plus"));
        Assert.Contains(_runner.Programs, line => line.Contains("Install.ps1 -Disc"));
        var config = _files.File.ReadAllText(_files.Path.Combine(built, "UserData", "Config.toml"));
        Assert.Contains("nand_root = \"", config);
        Assert.Contains("../../Assets/DATA", config);
        Assert.Equal(["hns-plus"], _builder.GetBuiltMods());
        Assert.True(_builder.RemoveAll(keepSaves: false).IsSuccess);
        Assert.Null(_builder.FindGame("hns-plus"));
    }

    [Theory]
    [InlineData("https://example.com/HNS-Plus-Windows.zip")]
    [InlineData("https://github.com/NITROBOZO/HNS-Plus/releases/download/../../../someone/else.zip")]
    public async Task AuthorsBuild_RunsNothingFromElsewhere(string url)
    {
        _downloads
            .DownloadAsync(default!, default!, default, default, default)
            .ReturnsForAnyArgs(call =>
            {
                var path = call.ArgAt<string>(1);
                Write(path, $$$"""{"ModVersion":"210.0","Setup":{"Url":"{{{url}}}","Sha256":"{{{new string('A', 64)}}}"}}""");
                return Task.FromResult<OperationResult<string>>(path);
            });
        var pack = new ModPack("hns-plus", "/mods/hns", "/mods/hns/riivolution/HNS.xml", null!);

        Assert.True((await _builder.BuildAsync(pack)).IsFailure);

        Assert.Empty(_runner.Programs);
        await _downloads.ReceivedWithAnyArgs(1).DownloadAsync(default!, default!, default, default, default);
    }

    [Theory]
    [InlineData("RMCE01")]
    [InlineData("RMCJ01")]
    public async Task Build_NeedsTheEuropeanGame(string gameId)
    {
        UseGame(gameId);
        Assert.True((await _builder.BuildAsync(_pack)).IsFailure);
        Assert.Empty(_runner.Programs);
    }

    [Fact]
    public async Task Build_WaitsForTheLaunchersFolder_AndCanBeCancelled()
    {
        using (_gate.TryEnter())
            Assert.True((await _builder.BuildAsync(_pack)).IsFailure);

        _runner.OnCompile = _builder.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _builder.BuildAsync(_pack));
        Assert.Null(_builder.Running);
        Assert.Null(_builder.FindGame("fkw"));
        // Free again.
        using var lease = _gate.TryEnter();
        Assert.NotNull(lease);
    }

    [Fact]
    public async Task Tools_RefuseADamagedDownload_AndAreUnpackedOnce()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("cmd/git.exe").Open()))
            writer.Write("git");
        var content = stream.ToArray();
        var tool = new WiiCompiledTool("git", "https://example.com/git.zip", 1, Convert.ToHexString(SHA256.HashData(content)));
        byte[] served = [1, 2, 3];
        _downloads
            .DownloadAsync(default!, default!, default, default, default)
            .ReturnsForAnyArgs(call =>
            {
                _files.Directory.CreateDirectory(_files.Path.GetDirectoryName(call.ArgAt<string>(1))!);
                _files.File.WriteAllBytes(call.ArgAt<string>(1), served);
                return Task.FromResult(Ok(call.ArgAt<string>(1)));
            });
        var store = new WiiCompiledToolStore(_files, _downloads, "/tools-test");

        Assert.True((await store.InstallAsync(tool, _ => { }, CancellationToken.None)).IsFailure);
        Assert.False(store.IsReady(tool));

        served = content;
        Assert.True((await store.InstallAsync(tool, _ => { }, CancellationToken.None)).IsSuccess);
        Assert.True(store.IsReady(tool));
        Assert.Equal("git", _files.File.ReadAllText("/tools-test/tools/git/cmd/git.exe"));
        Assert.True((await store.InstallAsync(tool, _ => { }, CancellationToken.None)).IsSuccess);
        await _downloads.ReceivedWithAnyArgs(2).DownloadAsync(default!, default!, default, default, default);
    }

    [Fact]
    public void Output_IsUnderstood()
    {
        Assert.Equal(
            59,
            WiiCompiledOutput.ReadSetup("{\"type\":\"progress\",\"stage\":\"a\",\"message\":\"b\",\"percent\":59}")?.Percentage
        );
        Assert.Equal("broken", WiiCompiledOutput.ReadSetup("{\"type\":\"result\",\"success\":false,\"error\":\"broken\"}")?.Error);
        Assert.Null(WiiCompiledOutput.ReadSetup("{\"type\":\"result\",\"success\":true}"));
        Assert.Null(WiiCompiledOutput.ReadSetup("{ not json"));
        Assert.Equal(7, WiiCompiledOutput.ReadStep("[mkw100] Starting 07_compile"));
        Assert.Equal(3, WiiCompiledOutput.ReadStep("[mkw100] Starting 03b_translate_mod"));
        Assert.Null(WiiCompiledOutput.ReadStep("[mkw100] Completed 07_compile"));
        Assert.Equal(50, WiiCompiledOutput.ReadNinja("[1/10] a\r\n[5/10] b\r\n"));
        Assert.Null(WiiCompiledOutput.ReadNinja(""));
    }

    private void UseGame(string id) =>
        _discs.ReadInfo("/mkw.wbfs").Returns(Ok(new DiscImageInfo(id, "Mario Kart Wii", 0, DiscImageFormat.Wbfs)));

    private void Write(string path, string text)
    {
        _files.Directory.CreateDirectory(_files.Path.GetDirectoryName(path)!);
        _files.File.WriteAllText(path, text);
    }

    /// <summary>Does what the real programs leave behind.</summary>
    private sealed class FakeRunner(MockFileSystem files) : IProcessRunner
    {
        public List<string> Programs { get; } = [];
        public string Built { get; set; } = WiiCompiledBuilderTests.Built;
        public string CompileOutput { get; set; } = "[mkw100] Starting 01_translator";
        public int CompileExitCode { get; set; }
        public Action? OnCompile { get; set; }

        public Task<int> RunAsync(ProcessStartInfo startInfo, Action<string> onLine, CancellationToken cancellationToken)
        {
            Programs.Add($"{startInfo.FileName} {string.Join(' ', startInfo.ArgumentList)}");
            if (!startInfo.FileName.Contains("powershell"))
                return Task.FromResult(0);
            onLine(CompileOutput);
            OnCompile?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (CompileExitCode == 0)
            {
                files.Directory.CreateDirectory(files.Path.GetDirectoryName(Built)!);
                files.File.WriteAllText(Built, "game");
            }
            return Task.FromResult(CompileExitCode);
        }
    }
}
