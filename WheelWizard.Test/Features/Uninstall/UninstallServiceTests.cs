using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.ApplicationLifecycle.Logging;
using WheelWizard.AutoUpdating;
using WheelWizard.DolphinInstaller;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Native;
using WheelWizard.ProgramInstallation;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Processes;
using WheelWizard.Uninstall;

namespace WheelWizard.Test.Features.Uninstall;

public class UninstallServiceTests
{
    private const string Program = @"C:\Bozo\BozoWizard.exe";
    private const string Data = @"C:\Bozo\BozoWizard";
    private const string Unpacked = @"C:\Temp\.net\BozoWizard\abc";

    private readonly MockFileSystem _files = new(options => options.SimulatingOperatingSystem(SimulationMode.Windows));
    private readonly IApplicationProcess _application = Substitute.For<IApplicationProcess>();
    private readonly IProcessLauncher _processes = Substitute.For<IProcessLauncher>();
    private readonly IProgramInstallation _installation = Substitute.For<IProgramInstallation>();
    private readonly IWiiCompiledBuilder _builder = Substitute.For<IWiiCompiledBuilder>();
    private readonly IModPackLaunchService _launch = Substitute.For<IModPackLaunchService>();
    private readonly INativeModService _native = Substitute.For<INativeModService>();
    private readonly IDolphinOnDemand _dolphin = Substitute.For<IDolphinOnDemand>();
    private readonly List<ProcessStartInfo> _started = [];
    private readonly UninstallService _service;

    public UninstallServiceTests()
    {
        foreach (
            var file in new[]
            {
                Program,
                @"C:\Bozo\portable-ww.txt",
                @"C:\Bozo\my notes.txt",
                Data + @"\ModPacks\hns\mod.bin",
                Data + @"\ModPacksTemp\x",
                Data + @"\ModPack.json",
                Data + @"\ModPackSaves\hns\save",
                Data + @"\Dolphin\version.json",
                Data + @"\Dolphin\App\Dolphin.exe",
                Data + @"\Dolphin\User\Config\Dolphin.ini",
                Data + @"\Dolphin\User\Wii\title\save",
                Data + @"\config.json",
                Data + @"\logs\log.txt",
                @"C:\Games\Dolphin\Dolphin.exe",
            }
        )
        {
            _files.Directory.CreateDirectory(_files.Path.GetDirectoryName(file)!);
            _files.File.WriteAllText(file, "1234");
        }
        _launch.GetRunningPackId().Returns((string?)null);
        _native.Running.Returns(_ => null);
        _builder.Running.Returns((WiiCompiledBuild?)null);
        _builder.RemoveAll(Arg.Any<bool>()).Returns(Ok());
        _dolphin.Running.Returns(_ => null);
        _processes.When(value => value.Start(Arg.Any<ProcessStartInfo>())).Do(call => _started.Add(call.Arg<ProcessStartInfo>()));
        _application.ExecutablePath.Returns(Program);
        _installation.Kind.Returns(ProgramKind.Portable);
        _installation.UninstallerPath.Returns((string?)null);
        var data = Substitute.For<IApplicationDataLocation>();
        data.DirectoryPath.Returns(Data);
        var environment = Substitute.For<IRuntimeEnvironment>();
        environment.IsWindows.Returns(true);
        var extraction = Substitute.For<IBundleExtractionCleanupService>();
        extraction.ResolveExtractionDirectory(default, default).ReturnsForAnyArgs(Unpacked);
        var paths = Substitute.For<IModPackPaths>();
        paths.RootFolderPath.Returns(Data + @"\ModPacks");
        paths.StagingFolderPath.Returns(Data + @"\ModPacksTemp");
        paths.LaunchJsonFilePath.Returns(Data + @"\ModPack.json");
        paths.SavesFolderPath.Returns(Data + @"\ModPackSaves");
        _service = new(
            data,
            _files,
            environment,
            _application,
            _processes,
            _installation,
            extraction,
            Substitute.For<IApplicationLogFiles>(),
            paths,
            _launch,
            _native,
            _builder,
            Substitute.For<IWiiCompiledService>(),
            _dolphin,
            NullLogger<UninstallService>.Instance
        );
    }

    private string[] Left() =>
        _files.Directory.GetFiles(@"C:\Bozo", "*", SearchOption.AllDirectories).Select(file => file[8..]).Order().ToArray();

    private static string Script(ProcessStartInfo info) => Encoding.Unicode.GetString(Convert.FromBase64String(info.ArgumentList[^1]));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mods_LeavesSettingsAndKeepsRunning(bool keepSaves)
    {
        Assert.True(_service.Run(UninstallLevel.Mods, keepSaves).IsSuccess);

        Assert.False(_files.Directory.Exists(Data + @"\ModPacks"));
        Assert.False(_files.File.Exists(Data + @"\ModPack.json"));
        Assert.True(_files.File.Exists(Data + @"\config.json"));
        Assert.True(_files.File.Exists(Data + @"\Dolphin\App\Dolphin.exe"));
        Assert.Equal(keepSaves, _files.Directory.Exists(Data + @"\ModPackSaves"));
        _builder.Received(1).RemoveAll(keepSaves);
        Assert.Empty(_started);
        _application.DidNotReceive().Exit(Arg.Any<int>());
    }

    [Fact]
    public void Settings_KeepsOnlySavesAndOpensAgain()
    {
        Assert.True(_service.Run(UninstallLevel.Settings, keepSaves: true).IsSuccess);

        Assert.Equal(
            [
                @"BozoWizard.exe",
                @"BozoWizard\Dolphin\User\Wii\title\save",
                @"BozoWizard\ModPackSaves\hns\save",
                "my notes.txt",
                "portable-ww.txt",
            ],
            Left()
        );
        Assert.Contains("Start-Process -FilePath 'C:\\Bozo\\BozoWizard.exe'", Script(Assert.Single(_started)));
        _application.Received(1).Exit(0);
    }

    [Fact]
    public void Everything_Portable_DeletesOnlyItsOwnFiles()
    {
        Assert.True(_service.Run(UninstallLevel.Everything, keepSaves: false).IsSuccess);

        Assert.False(_files.Directory.Exists(Data));
        Assert.True(_files.File.Exists(@"C:\Games\Dolphin\Dolphin.exe"));
        var script = Script(Assert.Single(_started));
        Assert.Contains(@"-LiteralPath 'C:\Bozo\BozoWizard.exe'", script);
        Assert.Contains(@"-LiteralPath 'C:\Bozo\portable-ww.txt'", script);
        Assert.Contains(@"-LiteralPath 'C:\Temp\.net\BozoWizard'", script);
        // The folder may hold other things, such as a game.
        Assert.DoesNotContain(@"-LiteralPath 'C:\Bozo'", script);
        Assert.DoesNotContain("HKCU", script);
        _application.Received(1).Exit(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Everything_Installed_StartsWindowsUninstallerFirst(bool keepSaves)
    {
        _installation.Kind.Returns(ProgramKind.Installed);
        _installation.UninstallerPath.Returns(@"C:\Bozo\unins000.exe");

        Assert.True(_service.Run(UninstallLevel.Everything, keepSaves).IsSuccess);

        Assert.Equal(@"C:\Bozo\unins000.exe", _started[0].FileName);
        Assert.Equal("runas", _started[0].Verb);
        Assert.DoesNotContain("BozoWizard.exe", Script(_started[1]));
        // Where the saves are has to be remembered while there are any.
        Assert.Equal(!keepSaves, Script(_started[1]).Contains("HKCU"));
        Assert.Equal(keepSaves, _files.Directory.Exists(Data));
    }

    [Fact]
    public void Everything_DeclinedByThePlayer_DeletesNothing()
    {
        _installation.Kind.Returns(ProgramKind.Installed);
        _installation.UninstallerPath.Returns(@"C:\Bozo\unins000.exe");
        _processes.When(value => value.Start(Arg.Any<ProcessStartInfo>())).Do(_ => throw new Win32Exception(1223));
        var before = Left();

        Assert.True(_service.Run(UninstallLevel.Everything, keepSaves: false).IsFailure);

        Assert.Equal(before, Left());
        _builder.DidNotReceive().RemoveAll(Arg.Any<bool>());
        _application.DidNotReceive().Exit(Arg.Any<int>());
    }

    [Fact]
    public void Everything_WithoutItsOwnInstaller_LeavesTheProgram()
    {
        _installation.Kind.Returns(ProgramKind.Unmanaged);

        Assert.False(_service.CanRemoveProgram);
        Assert.True(_service.Run(UninstallLevel.Everything, keepSaves: false).IsSuccess);

        Assert.Empty(_started);
        Assert.True(_files.File.Exists(Program));
        Assert.False(_files.Directory.Exists(Data));
    }

    [Fact]
    public void RunningGameOrBuild_DeletesNothing()
    {
        var before = Left();
        _launch.GetRunningPackId().Returns("hns");
        Assert.True(_service.Run(UninstallLevel.Everything, keepSaves: false).IsFailure);
        _launch.GetRunningPackId().Returns((string?)null);
        _builder.Running.Returns(new WiiCompiledBuild("fkw", WiiCompiledPhase.Compiling, 3));
        Assert.True(_service.Run(UninstallLevel.Mods, keepSaves: true).IsFailure);

        Assert.Equal(before, Left());
        Assert.Empty(_started);
    }

    [Fact]
    public void GetSize_CountsWhatEachLevelDeletes()
    {
        Assert.Equal(8, _service.GetSize(UninstallLevel.Mods, keepSaves: true));
        Assert.Equal(12, _service.GetSize(UninstallLevel.Mods, keepSaves: false));
        Assert.Equal(8 + 12 + 4, _service.GetSize(UninstallLevel.Settings, keepSaves: true));
        Assert.Equal(12 + 16 + 4, _service.GetSize(UninstallLevel.Everything, keepSaves: false));
    }
}
