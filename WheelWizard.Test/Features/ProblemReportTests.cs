using System.IO.Compression;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.Diagnostics;
using WheelWizard.Dolphin.Paths;
using WheelWizard.ModPacks;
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

        var report = new ProblemReport(files, location, library, Substitute.For<INativeModService>(), dolphin).Create("/desktop");

        Assert.True(report.IsSuccess);
        using var zip = new ZipArchive(files.File.OpenRead(report.Value), ZipArchiveMode.Read);
        Assert.Equal(
            ["dolphin/UnhingedGP/Crash.pul", "info.txt", "logs/log20260101.txt", "wiicompiled/build.log"],
            zip.Entries.Select(entry => entry.FullName).Order()
        );
        using var log = new StreamReader(zip.GetEntry("logs/log20260101.txt")!.Open());
        Assert.Equal(@"C:\Users\user\x friend xxxx-xxxx-xxxx", log.ReadToEnd());
    }
}
