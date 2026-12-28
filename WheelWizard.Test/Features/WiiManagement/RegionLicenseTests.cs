using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Models.Enums;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared.Binary;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Processes;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.GameLicense;
using WheelWizard.WiiManagement.MiiManagement;
using WheelWizard.WiiManagement.MiiManagement.Domain.Mii;

namespace WheelWizard.Test.Features.WiiManagement;

public class RegionLicenseTests
{
    [Fact]
    public void RegionSummaries_KeepSparseSlotIndexes_AndDoNotChangeActiveData()
    {
        var (service, fs, settings) = Create();
        AddSave(fs, MarioKartWiiEnums.Regions.Europe, 0, 3);
        AddSave(fs, MarioKartWiiEnums.Regions.Japan, 2);
        var users = service.LicenseCollection.Users;
        var profiles = service.GetRegionLicenses();
        Assert.Equal(3, profiles.Count);
        Assert.Equal(new[] { 0, 3 }, profiles.Where(p => p.Region == MarioKartWiiEnums.Regions.Europe).Select(p => p.Slot));
        Assert.Equal("Slot 3", profiles.Single(p => p.Region == MarioKartWiiEnums.Regions.Japan).Name);
        Assert.Same(users, service.LicenseCollection.Users);
        Assert.Empty(users);
        Assert.DoesNotContain(settings.ReceivedCalls(), call => call.GetMethodInfo().Name == "Set");
    }

    [Fact]
    public void RegionSummaries_IncludeAtMostFourProfilesPerRegion()
    {
        var (service, fs, _) = Create();
        foreach (var region in Enum.GetValues<MarioKartWiiEnums.Regions>().Where(r => r != MarioKartWiiEnums.Regions.None))
            AddSave(fs, region, 0, 1, 2, 3);
        Assert.Equal(16, service.GetRegionLicenses().Count);
    }

    [Fact]
    public void RegionSummaries_IgnoreTruncatedAndEmptySaves()
    {
        var (service, fs, _) = Create();
        AddSave(fs, MarioKartWiiEnums.Regions.Europe);
        var truncated = SavePath(fs, MarioKartWiiEnums.Regions.Japan);
        fs.Directory.CreateDirectory(fs.Path.GetDirectoryName(truncated)!);
        fs.File.WriteAllText(truncated, "RKSD0006");
        Assert.Empty(service.GetRegionLicenses());
    }

    [Fact]
    public void LoadLicense_ReadsTheGamesNormalSave()
    {
        var (service, fs, _) = Create();
        AddSave(fs, MarioKartWiiEnums.Regions.Europe, 1);
        var path = SavePath(fs, MarioKartWiiEnums.Regions.Europe);
        var data = fs.File.ReadAllBytes(path);
        BigEndianBinary.WriteUInt16BigEndian(data, Slot(1) + 0xB0, 7350);
        BigEndianBinary.WriteUInt16BigEndian(data, Slot(1) + 0xB2, 6200);
        fs.File.WriteAllBytes(path, data);

        Assert.True(service.LoadLicense().IsSuccess);

        Assert.Equal(4, service.LicenseCollection.Users.Count);
        Assert.Equal("0000-0000-0000", service.GetUserData(0).FriendCode);
        Assert.NotEqual("0000-0000-0000", service.GetUserData(1).FriendCode);
        Assert.Equal((7350u, 6200u), (service.GetUserData(1).Vr, service.GetUserData(1).Br));
    }

    [Fact]
    public void ChangeMii_KeepsWhatTheGameSavedMeanwhile_AndOnlyChangesThatLicense()
    {
        var mii = NewMii();
        var (service, fs, _) = Create(mii);
        AddSave(fs, MarioKartWiiEnums.Regions.Europe, 0, 1);
        Assert.True(service.LoadLicense().IsSuccess);

        // A race was finished after the launcher read the save.
        var path = SavePath(fs, MarioKartWiiEnums.Regions.Europe);
        var played = fs.File.ReadAllBytes(path);
        BigEndianBinary.WriteUInt16BigEndian(played, Slot(1) + 0xB0, 9999);
        fs.File.WriteAllBytes(path, played);

        Assert.True(service.ChangeMii(1, mii).IsSuccess);

        var expected = (byte[])played.Clone();
        BigEndianBinary.WriteUInt32BigEndian(expected, Slot(1) + 0x28, mii.MiiId);
        var system = mii.SystemId0 << 24 | mii.SystemId1 << 16 | mii.SystemId2 << 8 | mii.SystemId3;
        BigEndianBinary.WriteUInt32BigEndian(expected, Slot(1) + 0x2C, (uint)system);
        Array.Clear(expected, Slot(1) + 0x14, 20);
        Encoding.BigEndianUnicode.GetBytes(mii.Name.ToString()).CopyTo(expected, Slot(1) + 0x14);
        GameLicenseSingletonService.FixRksysCrc(expected);
        Assert.Equal(expected, fs.File.ReadAllBytes(path));
    }

    [Fact]
    public void ChangeMii_WhileDolphinRuns_LeavesTheSaveAlone()
    {
        var mii = NewMii();
        var (service, fs, _) = Create(mii, dolphinRunning: true);
        AddSave(fs, MarioKartWiiEnums.Regions.Europe, 0);
        var path = SavePath(fs, MarioKartWiiEnums.Regions.Europe);
        var before = fs.File.ReadAllBytes(path);
        Assert.True(service.LoadLicense().IsSuccess);

        Assert.True(service.ChangeMii(0, mii).IsFailure);

        Assert.Equal(before, fs.File.ReadAllBytes(path));
    }

    [Fact]
    public void ChangeMii_OnALicenseThatIsNotThereAnymore_LeavesTheSaveAlone()
    {
        var mii = NewMii();
        var (service, fs, _) = Create(mii);
        AddSave(fs, MarioKartWiiEnums.Regions.Europe, 0);
        Assert.True(service.LoadLicense().IsSuccess);
        AddSave(fs, MarioKartWiiEnums.Regions.Europe, 2);
        var path = SavePath(fs, MarioKartWiiEnums.Regions.Europe);
        var before = fs.File.ReadAllBytes(path);

        Assert.True(service.ChangeMii(0, mii).IsFailure);

        Assert.Equal(before, fs.File.ReadAllBytes(path));
    }

    private static void AddSave(MockFileSystem fs, MarioKartWiiEnums.Regions region, params int[] slots)
    {
        var data = new byte[0x2BC000];
        Encoding.ASCII.GetBytes("RKSD0006").CopyTo(data, 0);
        foreach (var slot in slots)
        {
            var offset = 8 + slot * 0x8CC0;
            Encoding.ASCII.GetBytes("RKPD").CopyTo(data, offset);
            Encoding.BigEndianUnicode.GetBytes($"Slot {slot + 1}").CopyTo(data, offset + 0x14);
            BigEndianBinary.WriteUInt32BigEndian(data, offset + 0x5C, (uint)(slot + 1));
        }
        var path = SavePath(fs, region);
        fs.Directory.CreateDirectory(fs.Path.GetDirectoryName(path)!);
        fs.File.WriteAllBytes(path, data);
    }

    private static int Slot(int index) => 8 + index * 0x8CC0;

    private static string SavePath(MockFileSystem fs, MarioKartWiiEnums.Regions region) => fs.Path.GetSaveFilePath("/nand", region);

    private static Mii NewMii() => MiiFactory.CreateRandomMii(new RealRandomSystem().Random.New(5));

    private static (GameLicenseSingletonService, MockFileSystem, ISettingsManager) Create(Mii? mii = null, bool dolphinRunning = false)
    {
        var fs = new MockFileSystem();
        var settings = Substitute.For<ISettingsManager>();
        settings.GAME_REGION.Returns(new WhWzSetting<MarioKartWiiEnums.Regions>("RR_Region", MarioKartWiiEnums.Regions.Europe));
        settings.Get(Arg.Any<Setting<MarioKartWiiEnums.Regions>>()).Returns(call => call.Arg<Setting<MarioKartWiiEnums.Regions>>().Get());
        settings.PathsSetupCorrectly().Returns(true);
        var miis = Substitute.For<IMiiDbService>();
        miis.GetByAvatarId(Arg.Any<uint>()).Returns(Fail("Missing Mii"));
        if (mii is not null)
            miis.GetByAvatarId(mii.MiiId).Returns(Ok(mii));
        var dolphinPaths = Substitute.For<IDolphinPaths>();
        dolphinPaths.WiiFolderPath.Returns("/nand");
        dolphinPaths.ExecutablePath.Returns("/Dolphin/Dolphin.exe");
        var saveRegions = Substitute.For<ISaveRegionService>();
        saveRegions.ResolveActiveRegion().Returns(MarioKartWiiEnums.Regions.Europe);
        var saves = Substitute.For<IGameSaves>();
        saves
            .GetActiveSaveFilePath(Arg.Any<MarioKartWiiEnums.Regions>())
            .Returns(call => SavePath(fs, call.Arg<MarioKartWiiEnums.Regions>()));
        var processes = Substitute.For<IProcessLauncher>();
        processes.GetProcessIds(Arg.Any<string>()).Returns([]);
        if (dolphinRunning)
            processes.GetProcessIds("Dolphin").Returns([42]);
        var environment = Substitute.For<IRuntimeEnvironment>();
        environment.IsWindows.Returns(true);
        var service = new GameLicenseSingletonService(
            miis,
            fs,
            settings,
            saveRegions,
            saves,
            dolphinPaths,
            processes,
            environment,
            Substitute.For<IUnixProcessService>(),
            NullLogger<GameLicenseSingletonService>.Instance
        );
        return (service, fs, settings);
    }
}
