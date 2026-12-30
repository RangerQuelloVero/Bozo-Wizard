using Avalonia.Controls.ApplicationLifetimes;
using Microsoft.Extensions.Logging.Abstractions;
using WheelWizard.ApplicationLifecycle;
using WheelWizard.AutoUpdating;
using WheelWizard.Onboarding;
using WheelWizard.Views.Shell;
using WheelWizard.Views.Shell.Startup;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.Test.Views.Shell.Startup;

public class DesktopStartupTests
{
    [Fact]
    public async Task ShowsTheWindowBeforeLookingForUpdates()
    {
        var fixture = new Fixture();
        var sequence = new List<string>();
        fixture
            .Windows.ShowAsync(fixture.Desktop, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                sequence.Add("window");
                return Task.CompletedTask;
            });
        fixture
            .Updates.CheckForUpdatesAsync()
            .Returns(_ =>
            {
                sequence.Add("updates");
                return Task.CompletedTask;
            });

        await fixture.Coordinator.StartAsync(fixture.Desktop, CancellationToken.None);

        Assert.Equal(["window", "updates"], sequence);
    }

    [Fact]
    public async Task ShutdownWhileTheWindowOpens_DoesNotLookForUpdates()
    {
        var fixture = new Fixture();
        using var shutdown = new CancellationTokenSource();
        fixture
            .Windows.ShowAsync(fixture.Desktop, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                shutdown.Cancel();
                return Task.CompletedTask;
            });

        await fixture.Coordinator.StartAsync(fixture.Desktop, shutdown.Token);

        await fixture.Updates.DidNotReceive().CheckForUpdatesAsync();
    }

    [Fact]
    public async Task HandedOverLaunches_AreListenedForOnceTheWindowIsShown()
    {
        var fixture = new Fixture();
        var sequence = new List<string>();
        fixture
            .Windows.ShowAsync(fixture.Desktop, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                sequence.Add("window");
                return Task.CompletedTask;
            });
        fixture
            .Activations.When(activations => activations.Listen(Arg.Any<Action<IReadOnlyList<string>>>()))
            .Do(_ => sequence.Add("listen"));

        await fixture.Coordinator.StartAsync(fixture.Desktop, CancellationToken.None);

        Assert.Equal(["window", "listen"], sequence);
    }

    private sealed class Fixture
    {
        public IClassicDesktopStyleApplicationLifetime Desktop { get; } = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
        public IMainWindowService Windows { get; } = Substitute.For<IMainWindowService>();
        public IAutoUpdaterSingletonService Updates { get; } = Substitute.For<IAutoUpdaterSingletonService>();
        public IInstanceActivations Activations { get; } = Substitute.For<IInstanceActivations>();
        public DesktopStartup Coordinator { get; }

        public Fixture() =>
            Coordinator = new DesktopStartup(
                Substitute.For<IBundleExtractionCleanupService>(),
                Windows,
                Substitute.For<IGameLicenseSingletonService>(),
                Updates,
                Substitute.For<IStartupMaintenance>(),
                Substitute.For<IOnboardingService>(),
                Substitute.For<IManagedDolphinUpdatePrompt>(),
                Activations,
                Substitute.For<WheelWizard.Discord.IDiscordPresence>(),
                NullLogger<DesktopStartup>.Instance
            );
    }
}
