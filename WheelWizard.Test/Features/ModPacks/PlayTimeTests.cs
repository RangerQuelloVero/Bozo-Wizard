using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.ModPacks;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class PlayTimeTests
{
    private sealed class Clock : System.TimeProvider
    {
        public long Seconds { get; set; }
        public override long TimestampFrequency => 1;

        public override long GetTimestamp() => Seconds;
    }

    private readonly Clock _clock = new();
    private readonly IModPackLaunchService _launch = Substitute.For<IModPackLaunchService>();
    private readonly PlayTime _playTime;

    public PlayTimeTests()
    {
        var data = Substitute.For<IApplicationDataLocation>();
        data.DirectoryPath.Returns("/data");
        var library = Substitute.For<IModPackLibrary>();
        library.GetPacks().Returns([]);
        _playTime = new(
            new MockFileSystem(),
            data,
            _launch,
            Substitute.For<IWiiCompiledService>(),
            library,
            _clock,
            NullLogger<PlayTime>.Instance
        );
    }

    private void Play(string? id, int seconds)
    {
        _launch.GetRunningPackId().Returns(id);
        for (var passed = 0; passed <= seconds; passed += 5)
        {
            _playTime.Tick();
            _clock.Seconds += 5;
        }
    }

    [Fact]
    public void CountsEverySession_AndKeepsTheLastOneApart()
    {
        Play("first", 600);
        Play(null, 100);
        Play("second", 300);
        Play(null, 100);
        Play("first", 60);

        var summary = _playTime.GetSummary();

        Assert.Equal(TimeSpan.FromSeconds(660), summary.Favorite!.Time);
        Assert.Equal("first", summary.Favorite.Title);
        Assert.Equal(TimeSpan.FromSeconds(60), summary.Last!.Time);
    }

    [Fact]
    public void ASleepingComputer_IsNotPlaying()
    {
        Play("first", 60);
        _clock.Seconds += 3600;
        _playTime.Tick();

        Assert.Equal(TimeSpan.FromSeconds(60), _playTime.GetSummary().Favorite!.Time);
    }

    [Fact]
    public void NothingPlayedYet_HasNothingToShow()
    {
        Play(null, 60);

        Assert.Equal(new PlayTimeSummary(null, null), _playTime.GetSummary());
    }
}
