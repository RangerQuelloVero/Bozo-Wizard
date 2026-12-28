using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.DiscImages;
using WheelWizard.Dolphin.Discovery;
using WheelWizard.Dolphin.Paths;
using WheelWizard.DolphinInstaller;
using WheelWizard.Onboarding;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Processes;
using WheelWizard.WiiManagement.GameLicense;
using WheelWizard.WiiManagement.MiiManagement;

namespace WheelWizard.Test.Features.Onboarding;

public class OnboardingServiceTests
{
    [Fact]
    public void IsRequired_OnlyWhenNothingWorks_AndNeverAfterCompletion()
    {
        var fixture = new Fixture();
        Assert.True(fixture.Service.IsRequired);

        fixture.Completed.Set(true, skipSave: true);
        Assert.False(fixture.Service.IsRequired);
    }

    [Fact]
    public void AWorkingDolphinSetup_IsMarkedAsOnboarded()
    {
        var fixture = new Fixture();
        fixture.Settings.PathsSetupCorrectly().Returns(true);

        Assert.False(fixture.Service.IsRequired);
        fixture.Service.MarkCompletedIfAlreadySetUp();

        Assert.True(fixture.Completed.Get());
    }

    [Fact]
    public void AnEarlierSetupThatIsBrokenToday_GetsRepairedInsteadOfOnboarded()
    {
        // The Dolphin user folder is on a drive that is not plugged in on the first start of this version.
        var fixture = new Fixture();
        fixture.UserFolder.Set("/unplugged/Dolphin Emulator", skipSave: true);
        fixture.Location.Set("/unplugged/Dolphin.exe", skipSave: true);

        Assert.False(fixture.Service.IsRequired);
        fixture.Service.MarkCompletedIfAlreadySetUp();

        Assert.True(fixture.Completed.Get());
    }

    [Fact]
    public void PathsSavedByAnUnfinishedOnboarding_DoNotCountAsAnEarlierSetup()
    {
        // The app was closed after picking a Dolphin and a game, before the onboarding finished.
        var fixture = new Fixture();
        fixture.Service.MarkStarted();
        fixture.Location.Set("/own/Dolphin.exe", skipSave: true);
        fixture.UserFolder.Set("/own/User", skipSave: true);
        fixture.Settings.PathsSetupCorrectly().Returns(true);

        fixture.Service.MarkCompletedIfAlreadySetUp();

        Assert.False(fixture.Completed.Get());
        Assert.True(fixture.Service.IsRequired);
    }

    [Fact]
    public void StartingTheOnboarding_AfterItWasCompleted_ChangesNothing()
    {
        var fixture = new Fixture();
        fixture.Completed.Set(true, skipSave: true);

        fixture.Service.MarkStarted();

        Assert.False(fixture.Started.Get());
        Assert.False(fixture.Service.IsRequired);
    }

    [Fact]
    public void TheFlatpaksDefaultDolphinLocation_DoesNotCountAsSetUp()
    {
        var fixture = new Fixture(defaultLocation: "/app/extensions/backends/dolphin-emu/bin/dolphin-emu-wrapper");

        Assert.True(fixture.Service.IsRequired);
        fixture.Service.MarkCompletedIfAlreadySetUp();

        Assert.False(fixture.Completed.Get());
    }

    [Fact]
    public void RestoringDolphinSettings_UndoesAPickedDolphin_EvenToPathsTheValidatorsReject()
    {
        // Picking a Dolphin and then backing out to the choice must leave nothing behind, but an empty
        // location is not a valid one to set while the Dolphin frontend is active.
        var fixture = new Fixture();
        var snapshot = fixture.Service.CaptureDolphinSettings();
        fixture.Location.Set("/managed/Dolphin.exe", skipSave: true);
        fixture.UserFolder.Set("/managed/User", skipSave: true);
        fixture.Managed.Set(true, skipSave: true);

        fixture.Service.RestoreDolphinSettings(snapshot);

        Assert.Equal("", fixture.Location.Get());
        Assert.Equal("", fixture.UserFolder.Get());
        Assert.False(fixture.Managed.Get());
    }

    [Fact]
    public void RestoringDolphinSettings_PutsBackValuesThatWereSetBefore()
    {
        var fixture = new Fixture();
        fixture.Location.Set("/own/Dolphin.exe", skipSave: true);
        var snapshot = fixture.Service.CaptureDolphinSettings();
        fixture.Location.Set("/managed/Dolphin.exe", skipSave: true);

        fixture.Service.RestoreDolphinSettings(snapshot);

        Assert.Equal("/own/Dolphin.exe", fixture.Location.Get());
    }

    [Fact]
    public void RestoringDolphinSettings_KeepsAPathOnAnUnpluggedDrive()
    {
        // Settings' "let Bozo Wizard manage Dolphin" rolls back through this; a folder on a drive that is not
        // connected right now must come back as remembered, not be erased.
        var fixture = new Fixture();
        fixture.UserFolder.SetRetainUnavailable();
        fixture.UserFolder.KeepUnavailable("/usb/Dolphin");
        var snapshot = fixture.Service.CaptureDolphinSettings();
        fixture.UserFolder.Set("/managed/User", skipSave: true);
        Assert.False(fixture.UserFolder.HasUnavailableValue);

        fixture.Service.RestoreDolphinSettings(snapshot);

        Assert.Equal("", fixture.UserFolder.Get());
        Assert.Equal("/usb/Dolphin", fixture.UserFolder.UnavailableValue);
    }

    [Theory]
    [InlineData("/nand")]
    [InlineData("/nand/shared2/..")]
    [InlineData("/dolphin")]
    public void ANand_IsFoundInItsOwnFolder_AndInADolphinUserFolder(string picked)
    {
        var fixture = new Fixture();
        foreach (var root in new[] { "/nand", "/dolphin/Wii" })
        {
            fixture.Fs.Directory.CreateDirectory($"{root}/title/00010004/524d4350/data");
            fixture.Fs.Directory.CreateDirectory($"{root}/shared2/menu/FaceLib");
            fixture.Fs.File.WriteAllText($"{root}/title/00010004/524d4350/data/rksys.dat", "save");
        }

        var nand = fixture.Service.FindNand(picked);

        Assert.NotNull(nand);
        Assert.True(nand.HasGameSave);
        Assert.False(nand.HasMiis);
    }

    [Fact]
    public void AnyOtherFolder_IsNotANand()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/pictures/title");

        Assert.Null(fixture.Service.FindNand("/pictures"));
        Assert.Null(fixture.Service.FindNand("/missing"));
    }

    [Fact]
    public void ANand_IsCopiedIntoTheManagedDolphin_ButOnlyPointedAtForTheUsersOwn()
    {
        var fixture = new Fixture();
        fixture.ManagedDolphin.ImportUserData(Arg.Any<string>(), Arg.Any<string?>()).Returns(Ok());
        fixture.UserFolder.Set("/own/User", skipSave: true);

        Assert.True(fixture.Service.UseNand(new("/nand", false, false)).IsSuccess);
        Assert.Equal("/nand", fixture.Nand.Get());
        fixture.ManagedDolphin.DidNotReceiveWithAnyArgs().ImportUserData(default!, default);

        // The setting would hide the copy, so it follows it.
        fixture.Managed.Set(true, skipSave: true);
        fixture.UserFolder.Set("/managed/User", skipSave: true);
        Assert.True(fixture.Service.UseNand(new("/nand", false, false)).IsSuccess);
        fixture.ManagedDolphin.Received(1).ImportUserData("/nand", null);
        Assert.Equal(fixture.Fs.Path.Combine("/managed/User", "Wii"), fixture.Nand.Get());
    }

    [Fact]
    public void AFileThatIsNoNandBackup_ChangesNothing()
    {
        var fixture = new Fixture();
        fixture.ManagedDolphin.RootFolderPath.Returns("/managed");
        fixture.Managed.Set(true, skipSave: true);
        fixture.Fs.Directory.CreateDirectory("/picked");
        fixture.Fs.File.WriteAllText("/picked/nand.bin", "something else");

        Assert.True(fixture.Service.UseNandBackup("/picked/nand.bin").IsFailure);
        Assert.True(fixture.Service.UseNandBackup("/picked/missing.bin").IsFailure);

        fixture.ManagedDolphin.DidNotReceiveWithAnyArgs().ImportUserData(default!, default);
        Assert.False(fixture.Fs.Directory.Exists("/managed/NandBackup"));
        Assert.Equal("something else", fixture.Fs.File.ReadAllText("/picked/nand.bin"));
    }

    private sealed class Fixture
    {
        public MockFileSystem Fs { get; } = new(options => options.SimulatingOperatingSystem(SimulationMode.Linux));
        public ISettingsManager Settings { get; } = Substitute.For<ISettingsManager>();
        public IServiceProvider Services { get; } = Substitute.For<IServiceProvider>();
        public WhWzSetting<bool> Completed { get; } = new("OnboardingCompleted", false);
        public WhWzSetting<bool> Started { get; } = new("OnboardingStarted", false);
        public WhWzSetting<string> Game { get; }
        public WhWzSetting<string> Location { get; }
        public WhWzSetting<string> UserFolder { get; } = new("UserFolderPath", "");
        public WhWzSetting<bool> Managed { get; } = new("DolphinManaged", false);
        public WhWzSetting<string> Nand { get; } = new("NANDRootPath", "");
        public IManagedDolphinService ManagedDolphin { get; } = Substitute.For<IManagedDolphinService>();
        public OnboardingService Service { get; }

        public Fixture(string defaultLocation = "")
        {
            Game = new WhWzSetting<string>("GameLocation", "").SetValidation(value => Fs.File.Exists(value));
            Location = new WhWzSetting<string>("DolphinLocation", defaultLocation).SetValidation(value => value.Length > 0);
            Settings.ONBOARDING_COMPLETED.Returns(Completed);
            Settings.ONBOARDING_STARTED.Returns(Started);
            Settings.GAME_LOCATION.Returns(Game);
            Settings.DOLPHIN_LOCATION.Returns(Location);
            Settings.USER_FOLDER_PATH.Returns(UserFolder);
            Settings.DOLPHIN_MANAGED.Returns(Managed);
            Settings.NAND_ROOT_PATH.Returns(Nand);
            ManagedDolphin.UserFolderPath.Returns("/managed/User");
            Settings.Get(Arg.Any<Setting<string>>()).Returns(call => call.Arg<Setting<string>>().Get());
            Settings.Get(Arg.Any<Setting<bool>>()).Returns(call => call.Arg<Setting<bool>>().Get());
            Settings
                .Set(Arg.Any<Setting<bool>>(), Arg.Any<bool>(), Arg.Any<bool>())
                .Returns(call => call.Arg<Setting<bool>>().Set(call.ArgAt<bool>(1), skipSave: true));
            Settings
                .Set(Arg.Any<Setting<string>>(), Arg.Any<string>(), Arg.Any<bool>())
                .Returns(call => call.Arg<Setting<string>>().Set(call.ArgAt<string>(1), skipSave: true));

            Service = new OnboardingService(
                Settings,
                Fs,
                Substitute.For<IRuntimeEnvironment>(),
                Substitute.For<IDiscImageService>(),
                Substitute.For<IDolphinDiscoveryService>(),
                Substitute.For<IDolphinPathResolver>(),
                Substitute.For<ILinuxDolphinInstaller>(),
                ManagedDolphin,
                Substitute.For<IMiiRepositoryService>(),
                Substitute.For<IGameLicenseSingletonService>(),
                Services,
                NullLogger<OnboardingService>.Instance
            );
        }
    }
}
