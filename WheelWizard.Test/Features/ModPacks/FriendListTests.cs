using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.ModPacks.Friends;
using WheelWizard.WiiManagement.FriendCodes;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class FriendListTests
{
    private readonly MockFileSystem _files = new();
    private readonly ISaveFriendReader _saves = Substitute.For<ISaveFriendReader>();
    private readonly FriendList _list;

    public FriendListTests()
    {
        var data = Substitute.For<IApplicationDataLocation>();
        data.DirectoryPath.Returns("/data");
        _saves.ReadFriends().Returns([]);
        _list = new(_files, data, _saves, NullLogger<FriendList>.Instance);
    }

    private static string Code(uint id) => FriendCode.ProfileIdToFriendCode(id).ToString("D12");

    [Fact]
    public void AFriendFromTheGame_IsOnlyFoundOnTheServerOfThatSave()
    {
        _saves.ReadFriends().Returns([new SaveFriend(7, "Luca", WfcServer.Bozo)]);
        var friend = Assert.Single(_list.GetFriends());

        Assert.True(friend.Is(7, WfcServer.Bozo));
        Assert.False(friend.Is(7, WfcServer.WiiLink));
    }

    [Fact]
    public void AFriendInTheSavesOfMoreMods_IsListedOnce_WithEveryMod()
    {
        _saves
            .ReadFriends()
            .Returns(
                [
                    new SaveFriend(7, "Luca", WfcServer.WiiLink, ["fkw"]),
                    new SaveFriend(7, SaveFriend.UnknownName, WfcServer.Bozo, ["hns-plus"]),
                    new SaveFriend(7, "Luca", WfcServer.RetroWfc, ["retrorewind6"]),
                ]
            );

        var friend = Assert.Single(_list.GetFriends());

        Assert.Equal("Luca", friend.Name);
        Assert.Equal(["fkw", "hns-plus", "retrorewind6"], friend.Mods);
        Assert.True(friend.Is(7, WfcServer.Bozo));
    }

    [Fact]
    public void TheSameCodeUnderTwoNames_StaysTwoFriends()
    {
        _saves.ReadFriends().Returns([new SaveFriend(7, "Luca"), new SaveFriend(7, "Sara", WfcServer.Bozo)]);

        Assert.Equal(["Luca", "Sara"], _list.GetFriends().Select(friend => friend.Name));
    }

    [Fact]
    public void Add_KeepsTheFriend_AndASecondCodeUnderTheSameName()
    {
        Assert.True(_list.Add(" Luca ", Code(7)).IsSuccess);
        Assert.True(_list.Add("luca", Code(8)).IsSuccess);

        var friend = Assert.Single(_list.GetFriends());
        Assert.Equal("Luca", friend.Name);
        Assert.Equal([7u, 8u], friend.ProfileIds);
        Assert.True(friend.IsOwn);
    }

    [Fact]
    public void Add_RefusesAWrongCode_ANameless_AndTheSameTwice()
    {
        var code = Code(7);
        var wrong = (ulong.Parse(code) + (1UL << 32)).ToString("D12");

        Assert.True(_list.Add("Luca", wrong).IsFailure);
        Assert.True(_list.Add("  ", code).IsFailure);
        Assert.True(_list.Add("Luca", code).IsSuccess);
        Assert.True(_list.Add("Marco", code).IsFailure);
        Assert.Single(_list.GetFriends());
    }

    [Fact]
    public void GetFriends_AddsThoseFromTheGame_AndRemoveLeavesThem()
    {
        _saves.ReadFriends().Returns([new SaveFriend(7, "Luchino"), new SaveFriend(9, "Sara")]);
        _list.Add("Luca", Code(7));

        Assert.Equal(["Luca", "Sara"], _list.GetFriends().Select(friend => friend.Name));
        Assert.True(_list.Remove(_list.GetFriends()[0]).IsSuccess);
        Assert.Equal(["Luchino", "Sara"], _list.GetFriends().Select(friend => friend.Name));
        Assert.All(_list.GetFriends(), friend => Assert.False(friend.IsOwn));
    }
}
