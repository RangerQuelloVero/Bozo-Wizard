using System.IO.Compression;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Native;
using WheelWizard.Shared.Downloads;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class RetroRewindUpdatesTests : IDisposable
{
    private const string Server = "https://update.rwfc.net/RetroRewind/";
    private static readonly NativeMod Mod = NativeMod.Find("retrorewind6")!;

    private readonly string _root = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly Dictionary<string, byte[]> _web = [];
    private readonly RetroRewindUpdates _updates;
    private readonly string _pack;

    public RetroRewindUpdatesTests()
    {
        _pack = Path.Combine(_root, "packs", Mod.Id);
        var paths = Substitute.For<IModPackPaths>();
        paths.RootFolderPath.Returns(Path.Combine(_root, "packs"));
        paths.StagingFolderPath.Returns(Path.Combine(_root, "staging"));
        paths.GetPackFolderPath(Mod.Id).Returns(_pack);
        var downloads = Substitute.For<IDownloadService>();
        downloads
            .DownloadAsync(default!, default!, default, default, default)
            .ReturnsForAnyArgs(call =>
            {
                var target = call.ArgAt<string>(1);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, _web[call.ArgAt<string>(0)]);
                return Task.FromResult(Ok(target));
            });
        _updates = new(downloads, paths, new RealFileSystem(), NullLogger.Instance);

        _web[Server + "RetroRewindInstall.txt"] = Text(Server + "zip/full.zip\n");
        _web[Server + "zip/full.zip"] = Zip(
            ("riivolution/RetroRewind6.xml", "xml"),
            ("riivolution/Another.xml", "xml"),
            ("RetroRewind6/version.txt", "6.0.0"),
            ("RetroRewind6/old.szs", "old"),
            ("RetroRewind6/kept.szs", "kept")
        );
        Publish(("6.0.0", Zip(("RetroRewind6/kept.szs", "not again"))), ("6.1.0", Zip(("RetroRewind6/new.szs", "new"))));
        _web[Server + "RetroRewindDelete.txt"] = Text("6.0.0 /RetroRewind6/kept.szs\r\n6.1.0 /RetroRewind6/old.szs\r\n");
    }

    public void Dispose() => Directory.Delete(_root, true);

    private static byte[] Text(string text) => System.Text.Encoding.UTF8.GetBytes(text);

    private static byte[] Zip(params (string Name, string Text)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var (name, text) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(text);
            }
        }
        return stream.ToArray();
    }

    private void Publish(params (string Version, byte[] Zip)[] versions)
    {
        foreach (var (version, zip) in versions)
            _web[$"{Server}zip/{version}.zip"] = zip;
        _web[Server + "RetroRewindVersion.txt"] = Text(
            string.Join('\n', versions.Select(v => $"{v.Version} {Server}zip/{v.Version}.zip /{v.Version}.zip Assets"))
        );
    }

    private string InPack(string path) => Path.Combine(_pack, path);

    [Fact]
    public async Task Install_GetsTheWholeMod_ThenWhatCameAfterIt()
    {
        var r1 = await _updates.InstallAsync(Mod, _ => { }, default);
        Assert.True(r1.IsSuccess, r1.Error?.Message + r1.Error?.Exception);

        Assert.Equal(new Version(6, 1, 0), _updates.ReadVersion(_pack));
        Assert.Equal("new", File.ReadAllText(InPack("RetroRewind6/new.szs")));
        Assert.False(File.Exists(InPack("RetroRewind6/old.szs")));
        // Listed for the version that was already in the download.
        Assert.Equal("kept", File.ReadAllText(InPack("RetroRewind6/kept.szs")));
        Assert.Equal(["RetroRewind6.xml"], Directory.GetFiles(InPack("riivolution")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Update_OnlyGetsTheNewVersion_AndKeepsWhatThePlayerHas()
    {
        var r2 = await _updates.InstallAsync(Mod, _ => { }, default);
        Assert.True(r2.IsSuccess, r2.Error?.Message + r2.Error?.Exception);
        Directory.CreateDirectory(InPack("RetroRewind6/My Stuff"));
        File.WriteAllText(InPack("RetroRewind6/My Stuff/song"), "mine");
        Directory.CreateDirectory(InPack("RetroRewind6/MyStuff"));
        File.WriteAllText(InPack("RetroRewind6/MyStuff/kart"), "added");
        _web.Remove(Server + "zip/full.zip");
        Publish(("6.2.0", Zip(("RetroRewind6/newer.szs", "newer"))));

        var r3 = await _updates.InstallAsync(Mod, _ => { }, default);
        Assert.True(r3.IsSuccess, r3.Error?.Message + r3.Error?.Exception);

        Assert.Equal(new Version(6, 2, 0), _updates.ReadVersion(_pack));
        Assert.Equal("mine", File.ReadAllText(InPack("RetroRewind6/My Stuff/song")));
        Assert.Equal("added", File.ReadAllText(InPack("RetroRewind6/MyStuff/kart")));
    }

    [Fact]
    public async Task Update_NeverDeletesOutsideTheMod()
    {
        var outside = Path.Combine(_root, "packs", "precious");
        Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
        File.WriteAllText(outside, "precious");
        _web[Server + "RetroRewindDelete.txt"] = Text("6.1.0 /../precious\n");

        Assert.True((await _updates.InstallAsync(Mod, _ => { }, default)).IsFailure);

        Assert.True(File.Exists(outside));
        Assert.Equal(new Version(6, 0, 0), _updates.ReadVersion(_pack));
    }

    [Fact]
    public async Task Install_TakesNothingFromElsewhere()
    {
        _web[Server + "RetroRewindInstall.txt"] = Text("https://example.com/full.zip");

        Assert.True((await _updates.InstallAsync(Mod, _ => { }, default)).IsFailure);
        Assert.False(Directory.Exists(_pack));
    }
}
