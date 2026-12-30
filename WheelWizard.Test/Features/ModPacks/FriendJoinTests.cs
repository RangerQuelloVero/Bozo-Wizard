using System.Buffers.Binary;
using Testably.Abstractions.Testing;
using WheelWizard.Dolphin.Paths;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Domain;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class FriendJoinTests
{
    private const string Folder = "/saves/hns-plus/RMCP";
    private const string Request = Folder + "/hnsjoin.dat";
    private const uint Host = 1000000033;

    private readonly MockFileSystem _files = new();
    private readonly ISaveFriendWriter _friends = Substitute.For<ISaveFriendWriter>();
    private readonly FriendJoin _join;
    private readonly ModPack _hns = new(
        "hns-plus",
        "/packs/hns-plus",
        "/packs/x.xml",
        new()
        {
            Title = "HNS Plus",
            Options = [],
            TopLevelPaths = null,
        }
    );

    public FriendJoinTests()
    {
        var saves = Substitute.For<IModPackSaves>();
        saves.Prepare(Arg.Any<ModPack>()).Returns(new ModPackSavePatch("/saves/hns-plus", "save.xml"));
        var settings = Substitute.For<ISettingsManager>();
        var focused = new WhWzSetting<int>("FocusedUser", 1);
        settings.FOCUSED_USER.Returns(focused);
        settings.Get<int>(focused).Returns(1);
        _friends.Add(Arg.Any<string>(), Arg.Any<WfcServer>()).Returns(1);
        var dolphin = Substitute.For<IDolphinPaths>();
        dolphin.WiiFolderPath.Returns("/wii");
        _join = new(_files, saves, _friends, settings, dolphin);

        WriteGameCode("...hnsjoin.dat...");
        // The second license, the chosen one, has been online.
        var save = new byte[0x2BC000];
        "RKPD"u8.CopyTo(save.AsSpan(8 + 0x8CC0));
        BinaryPrimitives.WriteUInt32BigEndian(save.AsSpan(8 + 0x8CC0 + 0x5C), 1000000034);
        _files.Directory.CreateDirectory(Folder);
        _files.File.WriteAllBytes(Folder + "/rksys.dat", save);
    }

    private void WriteGameCode(string content)
    {
        _files.Directory.CreateDirectory("/packs/hns-plus/hns/hns");
        _files.File.WriteAllText("/packs/hns-plus/hns/hns/HideNSeekP.bin", content);
    }

    [Fact]
    public void Prepare_WritesTheRequestTheGameReads_AndPutsTheHostOnTheRoster()
    {
        var result = _join.Prepare(_hns, Host);

        Assert.True(result.IsSuccess);
        _friends.Received().Add("439086664225", WfcServer.Bozo);
        var request = _files.File.ReadAllBytes(Request);
        // As the game took it in the tests with it.
        Assert.Equal("484E4A3100000002000000663B9ACA21", Convert.ToHexString(request, 0, 16));
        var hash = request.Take(16).Aggregate(2166136261u, (sum, value) => unchecked((sum ^ value) * 16777619u));
        Assert.Equal(hash, BinaryPrimitives.ReadUInt32BigEndian(request.AsSpan(16)));
        Assert.Equal(64, request.Length);
    }

    [Fact]
    public void Prepare_ForUnhingedGp_WritesTheRequestInTheNand()
    {
        var pack = _hns with { Id = "unhingedgp", RootFolderPath = "/packs/unhingedgp" };
        _files.Directory.CreateDirectory("/packs/unhingedgp/UnhingedGP/Binaries");
        _files.File.WriteAllText("/packs/unhingedgp/UnhingedGP/Binaries/Code.pul", "...join.bin...");

        var result = _join.Prepare(pack, Host);

        Assert.True(result.IsSuccess);
        _friends.Received().Add("439086664225", WfcServer.Ugp);
        var request = _files.File.ReadAllBytes("/wii/shared2/Pulsar/UnhingedGP/join.bin");
        Assert.Equal("55474A3100000002000000663B9ACA21", Convert.ToHexString(request, 0, 16));
    }

    [Fact]
    public void Prepare_WithoutAHost_TakesAwayAnEarlierRequest()
    {
        _join.Prepare(_hns, Host);

        _join.Prepare(_hns, null);

        Assert.False(_files.File.Exists(Request));
    }

    [Fact]
    public void Prepare_WithALicenseThatWasNeverOnline_SaysSoAndAsksNothingOfTheGame()
    {
        _files.File.WriteAllBytes(Folder + "/rksys.dat", new byte[0x2BC000]);

        var result = _join.Prepare(_hns, Host);

        Assert.True(result.IsFailure);
        Assert.False(_files.File.Exists(Request));
    }

    [Fact]
    public void AnOlderHnsPlus_IsNotAsked()
    {
        WriteGameCode("an older game");

        Assert.False(_join.IsSupported(_hns));
        Assert.True(_join.Prepare(_hns, Host).IsSuccess);
        Assert.False(_files.File.Exists(Request));
        _friends.DidNotReceive().Add(Arg.Any<string>(), Arg.Any<WfcServer>());
    }
}
