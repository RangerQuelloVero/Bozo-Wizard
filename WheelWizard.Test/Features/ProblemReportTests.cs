using System.IO.Compression;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.Diagnostics;
using WheelWizard.Dolphin.Paths;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;

namespace WheelWizard.Test.Features;

public sealed class ProblemReportTests
{
    [Fact]
    public void Create_TakesTheLogsOnly_WithoutUserNamesAndFriendCodes()
    {
        var files = new MockFileSystem();
        var location = Substitute.For<IApplicationDataLocation>();
        location.DirectoryPath.Returns("/data");
        var library = Substitute.For<IModPackLibrary>();
        library.GetPacks().Returns([]);
        files.Directory.CreateDirectory("/data/logs");
        files.Directory.CreateDirectory("/data/WiiCompiled");
        files.File.WriteAllText("/data/logs/log20260101.txt", @"C:\Users\Someone\x friend 1234-5678-9012");
        files.File.WriteAllText("/data/WiiCompiled/build.log", "built");
        files.File.WriteAllText("/data/WiiCompiled/rksys.dat", "save");
        var dolphin = Substitute.For<IDolphinPaths>();
        dolphin.WiiFolderPath.Returns("/nand");
        files.Directory.CreateDirectory("/nand/shared2/Pulsar/UnhingedGP");
        files.File.WriteAllBytes("/nand/shared2/Pulsar/UnhingedGP/Crash.pul", [1, 2, 3]);
        files.File.WriteAllText("/nand/shared2/Pulsar/UnhingedGP/Settings.pul", "settings");

        library.GetPacks().Returns([new ModPack("unhingedgp", "/packs/ugp", "/packs/ugp/ugp.xml", null!)]);
        var wiiCompiled = Substitute.For<IWiiCompiledService>();
        wiiCompiled.FindGame("unhingedgp").Returns("/ugp/build-win/UnhingedGP.exe");
        foreach (var run in new[] { "run_1", "run_2", "run_3", "run_4" })
        {
            files.Directory.CreateDirectory($"/ugp/build-win/UserData/Logs/{run}");
            files.File.WriteAllText(
                $"/ugp/build-win/UserData/Logs/{run}/console.log",
                "D3D12 driver version 32.0.16.2114 peer 10.1.2.3:5000"
            );
        }

        foreach (var run in new[] { "run_2", "run_3" })
            files.File.WriteAllBytes($"/ugp/build-win/UserData/Logs/{run}/mem1.bin", [9]);
        files.File.WriteAllBytes("/ugp/build-win/UserData/Logs/run_3/mem1.bin.kamek", [9]);
        dolphin.UserFolderPath.Returns("/dolphin");
        files.Directory.CreateDirectory("/dolphin/Logs");
        files.File.WriteAllText("/dolphin/Logs/dolphin.log", "booted");

        var report = new ProblemReport(files, location, library, Substitute.For<INativeModService>(), dolphin, wiiCompiled).Create(
            "/desktop"
        );

        Assert.True(report.IsSuccess);
        using var zip = new ZipArchive(files.File.OpenRead(report.Value), ZipArchiveMode.Read);
        Assert.Equal(
            [
                "dolphin/dolphin.log",
                "dolphin/UnhingedGP/Crash.pul",
                "game/unhingedgp/run_2/console.log",
                "game/unhingedgp/run_3/console.log",
                "game/unhingedgp/run_3/mem1.bin",
                "game/unhingedgp/run_3/mem1.bin.kamek",
                "game/unhingedgp/run_4/console.log",
                "info.txt",
                "logs/log20260101.txt",
                "wiicompiled/build.log",
            ],
            zip.Entries.Select(entry => entry.FullName).Order()
        );
        using var game = new StreamReader(zip.GetEntry("game/unhingedgp/run_4/console.log")!.Open());
        Assert.Equal("D3D12 driver version 32.0.16.2114 peer x.x.x.x:5000", game.ReadToEnd());
        using var log = new StreamReader(zip.GetEntry("logs/log20260101.txt")!.Open());
        Assert.Equal(@"C:\Users\user\x friend xxxx-xxxx-xxxx", log.ReadToEnd());
    }
}
