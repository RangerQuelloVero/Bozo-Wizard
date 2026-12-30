using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions;
using WheelWizard.GitHub;
using WheelWizard.GitHub.Domain;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;
using WheelWizard.ModPacks.Online;
using WheelWizard.ModPacks.Views;
using WheelWizard.Shared;
using WheelWizard.Shared.Downloads;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class NativeModTests : IDisposable
{
    private const string Xml = """
        <wiidisc version="1"><id game="RMCP"/><options><section name="HNS Plus"><option name="HNS Plus"><choice name="Enabled"><patch id="hns"/></choice></option>
        </section></options><patch id="hns"><memory valuefile="/hns/Loader.bin" offset="0x80004010"/></patch></wiidisc>
        """;

    private static readonly NativeMod Mod = NativeMod.All[0];
    private readonly string _root = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly IGitHubSingletonService _gitHub = Substitute.For<IGitHubSingletonService>();
    private readonly IDownloadService _downloads = Substitute.For<IDownloadService>();
    private readonly ModPackLibrary _library;
    private readonly NativeModService _service;
    private readonly string _zip;

    public NativeModTests()
    {
        Directory.CreateDirectory(_root);
        var packs = Path.Combine(_root, "packs");
        var paths = Substitute.For<IModPackPaths>();
        paths.RootFolderPath.Returns(packs);
        paths.StagingFolderPath.Returns(Path.Combine(_root, "staging"));
        paths.GetPackFolderPath(Arg.Any<string>()).Returns(call => Path.Combine(packs, call.Arg<string>()));
        paths.GetChoicesFilePath(Arg.Any<string>()).Returns(call => Path.Combine(packs, call.Arg<string>() + ".json"));
        var files = new RealFileSystem();
        _library = new(files, paths, NullLogger<ModPackLibrary>.Instance);
        _service = new(_gitHub, _downloads, _library, paths, files, NullLogger<NativeModService>.Instance);

        _zip = Path.Combine(_root, "source.zip");
        using (var archive = ZipFile.Open(_zip, ZipArchiveMode.Create))
        {
            Write(archive, "riivolution/HNS-Plus.xml", Xml);
            Write(archive, "hns/Loader.bin", "code");
        }
        _downloads
            .DownloadAsync(default!, default!, default, default, default)
            .ReturnsForAnyArgs(call =>
            {
                call.Arg<CancellationToken>().ThrowIfCancellationRequested();
                var target = call.ArgAt<string>(1);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(_zip, target);
                return Ok(target);
            });
    }

    public void Dispose() => Directory.Delete(_root, true);

    private static void Write(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(text);
    }

    private string Checksum => "sha256:" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(_zip))).ToLowerInvariant();

    private static GithubRelease Release(string tag, int day, string? digest, string? asset = null, bool prerelease = false) =>
        new()
        {
            TagName = tag,
            Prerelease = prerelease,
            PublishedAt = new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.Zero),
            Assets =
            [
                new()
                {
                    Name = asset ?? Mod.AssetName,
                    BrowserDownloadUrl = $"https://github.com/{tag}",
                    Size = 5,
                    Digest = digest,
                },
            ],
        };

    private void Publish(params GithubRelease[] releases) =>
        _gitHub.GetReleasesAsync(Mod.Owner, Mod.Repository, Arg.Any<int>()).Returns(Ok(releases.ToList()));

    [Fact]
    public async Task Latest_SkipsReleasesWithoutTheMod_AndThoseThatCannotBeChecked()
    {
        Publish(
            Release("hns-1.0", 1, "sha256:aa"),
            Release("hns-1.1", 2, "sha256:bb"),
            Release("hns-1.1.1", 3, "sha256:cc", asset: "Windows.zip"),
            Release("hns-1.2", 4, null),
            Release("hns-1.3", 5, "sha256:dd", prerelease: true)
        );

        var latest = await _service.GetLatestAsync(Mod);

        Assert.Equal("1.1", latest.Value.Version);
        Assert.Equal("bb", latest.Value.Sha256);
    }

    [Fact]
    public async Task Latest_FindsAnAssetNamedAfterItsVersion()
    {
        var mod = NativeMod.Find("unhingedgp")!;
        _gitHub
            .GetReleasesAsync(mod.Owner, mod.Repository, Arg.Any<int>())
            .Returns(Ok(new List<GithubRelease> { Release("ugp-v0.1.0", 1, "sha256:aa", asset: "UnhingedGP-0.1.0.zip") }));

        var latest = await _service.GetLatestAsync(mod);

        Assert.Equal("0.1.0", latest.Value.Version);
        Assert.False(mod.IsAsset("UnhingedGP-0.1.0.zip.sig"));
    }

    [Fact]
    public void Rooms_OfTheSharedServer_AreToldApartByTheirRegion()
    {
        OnlineRoom Room(string id, string region, WfcServer server) => new(id, true, true, region, [], Server: server);
        var status = new OnlineStatus(0, [Room("hide", "vs_54", WfcServer.Bozo), Room("unhinged", "vs_5721", WfcServer.Ugp)]);
        ModPackOnlineInfo Info(string id) => ModPackOnlineInfo.For(new ModPack(id, "", "", null!))!;

        Assert.Equal(["unhinged"], status.RoomsOf(Info("unhingedgp")).Select(room => room.Id));
        Assert.Equal(["hide"], status.RoomsOf(Info("hns-plus")).Select(room => room.Id));
        // A friend room has no region: it is of the mod whose server it is on.
        var friendRoom = new OnlineRoom("friends", false, true, null, [], Server: WfcServer.Ugp);
        var withFriendRoom = new OnlineStatus(0, [friendRoom]);
        Assert.Equal([friendRoom], withFriendRoom.RoomsOf(Info("unhingedgp")));
        Assert.Empty(withFriendRoom.RoomsOf(Info("hns-plus")));
        // Compiled with the package of HNS Plus, in a folder of its own.
        Assert.Equal("hns-plus", WiiCompiledGame.For("unhingedgp").Author!.BuildPackageOf);
        Assert.Equal("unhingedgp", WiiCompiledGame.For("unhingedgp").Key);
        Assert.EndsWith("/UnhingedGP.exe", WiiCompiledGame.For("unhingedgp").Program);
    }

    [Fact]
    public async Task Install_PutsTheModInTheLibrary_AndRemembersItsRelease()
    {
        Publish(Release("hns-1.0", 1, Checksum));

        var installed = await _service.InstallAsync(Mod);

        Assert.True(installed.IsSuccess);
        Assert.Equal(Mod.Id, Assert.Single(_library.GetPacks()).Id);
        Assert.False(_service.IsOutdated(installed.Value, new("hns-1.0", "", 0, "")));
        Assert.True(_service.IsOutdated(installed.Value, new("hns-1.1", "", 0, "")));
        Assert.Equal("1.0", _service.GetInstalledVersion(installed.Value));
        // Asked again only by who wants to know now.
        Publish(Release("hns-1.1", 2, Checksum));
        Assert.Equal("hns-1.0", (await _service.GetLatestAsync(Mod)).Value.Tag);
        Assert.Equal("hns-1.1", (await _service.GetLatestAsync(Mod, refresh: true)).Value.Tag);
        Assert.Null(_service.Running);
        Assert.False(Directory.Exists(Path.Combine(_root, "staging", "download")));
    }

    [Fact]
    public async Task Install_RefusesADownloadThatIsNotWhatTheAuthorPublished()
    {
        Publish(Release("hns-1.0", 1, "sha256:" + new string('0', 64)));

        Assert.True((await _service.InstallAsync(Mod)).IsFailure);

        Assert.Empty(_library.GetPacks());
        Assert.Null(_service.Running);
    }

    [Fact]
    public async Task Cancel_LeavesNothingBehind_AndInstallingAgainWorks()
    {
        var answer = new TaskCompletionSource<OperationResult<List<GithubRelease>>>();
        _gitHub.GetReleasesAsync(Mod.Owner, Mod.Repository, Arg.Any<int>()).Returns(answer.Task);
        var installing = _service.InstallAsync(Mod);
        Assert.Equal(Mod.Id, _service.Running?.ModId);
        Assert.True((await _service.InstallAsync(Mod)).IsFailure);

        _service.Cancel();
        answer.SetResult(new List<GithubRelease> { Release("hns-1.0", 1, Checksum) });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installing);
        Assert.Empty(_library.GetPacks());
        Assert.True((await _service.InstallAsync(Mod)).IsSuccess);
    }

    [Fact]
    public async Task List_ShowsNativeModsFirst_InstalledOrNot()
    {
        var before = ModPackItem.List(_library.GetPacks()).First();
        Assert.Null(before.Pack);
        Assert.Equal("HNS+", before.Look.ShortName);

        Publish(Release("hns-1.0", 1, Checksum));
        var installed = await _service.InstallAsync(Mod);
        var other = new ModPack("another", "", "", installed.Value.Document);

        Assert.Equal(
            ["hns-plus", "retrorewind6", "unhingedgp", "another"],
            ModPackItem.List([other, installed.Value]).Select(item => item.Id)
        );
    }
}
