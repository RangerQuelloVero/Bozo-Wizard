using System.Buffers.Binary;
using System.Linq.Expressions;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Refit;
using Testably.Abstractions;
using WheelWizard.Dolphin.Paths;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Friends;
using WheelWizard.ModPacks.Online;
using WheelWizard.ModPacks.Views;
using WheelWizard.Shared;
using WheelWizard.Shared.Polling;
using WheelWizard.Shared.Services;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class OnlineStatusTests : IDisposable
{
    // The shape comes from qr2/group_info.go in WiiLink24/wfc-server.
    private const string Groups = """
        [{"id":"AAAAAA","game":"mariokartwii","created":"2026-12-27T14:32:26.78Z","type":"anybody","suspend":false,"host":"0","rk":"vs_20045",
          "players":{"10":{"count":"1","pid":"30","name":"c","conn_map":"22","conn_fail":"0","suspend":"0"},
                     "0":{"count":"2","pid":"10","name":"a","conn_map":"22","conn_fail":"0","suspend":"0","fc":"0000-0000-0010","ev":"5000","eb":"5000","mii":[{"data":"x","name":"Mii A"}]},
                     "2":{"count":"","pid":"20","name":"b","conn_map":"22","conn_fail":"0","suspend":"0"}},
          "race":{"num":1,"course":8,"cc":1}},
         {"id":"BBBBBB","game":"mariokartwii","created":"2026-12-27T14:32:26Z","type":"anybody","suspend":true,"rk":"vs",
          "players":{"0":{"count":"1","pid":"40","name":"d","conn_map":"","conn_fail":"0","suspend":"1"}}},
         {"id":"CCCCCC","game":"mariokartwii","created":"2026-12-27T14:32:26Z","type":"private","suspend":true,
          "players":{"0":{"count":"1","pid":"50","name":"e","conn_map":"","conn_fail":"0","suspend":"1"}}}]
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    private static OnlineStatusService Create(string? groups, string? stats, params uint[] friendIds) =>
        Create(groups, stats, null, friendIds);

    private static OnlineStatusService Create(string? groups, string? stats, string? ownGroups, uint[] friendIds)
    {
        var friends = Substitute.For<IFriendList>();
        friends.GetFriends().Returns([new Friend("friend", friendIds, true)]);
        return new(
            new HttpApiCaller<IWiiLinkApi>(groups, stats),
            new HttpApiCaller<IBozoWfcApi>(ownGroups, ownGroups == null ? null : "{}"),
            new HttpApiCaller<IUgpWfcApi>(null, null),
            new HttpApiCaller<IRetroWfcApi>(null, null),
            friends,
            Substitute.For<IPollingScheduler>(),
            TimeProvider.System,
            NullLogger<OnlineStatusService>.Instance
        );
    }

    private static async Task<OnlineStatusService> StartAsync(OnlineStatusService service)
    {
        var updated = new TaskCompletionSource();
        var listener = Substitute.For<IPollingListener>();
        listener.When(l => l.OnUpdate(service)).Do(_ => updated.TrySetResult());
        service.Subscribe(listener);
        service.Start();
        await updated.Task.WaitAsync(TimeSpan.FromSeconds(10));
        return service;
    }

    [Fact]
    public async Task HnsPlus_CountsTheFriendRoomsOfItsOwnServer_AndOnlyThose()
    {
        const string own =
            """[{"id":"HHHHHH","game":"mariokartwii","created":"2026-12-28T20:00:00Z","type":"private","suspend":true,"host":"0","players":{"0":{"count":"1","pid":"60","name":"f"}}}]""";
        using var service = await StartAsync(Create(Groups, "{}", own, [60]));
        var status = service.Status!;

        var room = Assert.Single(status.RoomsOf(new((string?)null, Server: WfcServer.Bozo)));
        Assert.Equal("HHHHHH", room.Id);
        Assert.True(room.HasFriend);
        Assert.DoesNotContain(status.RoomsOf(new("20045")), other => other.Server != WfcServer.WiiLink);
    }

    [Fact]
    public async Task Rooms_AreSplitByModAndFriends()
    {
        using var service = await StartAsync(
            Create(Groups, """{"global":{"online":9},"mariokartwii":{"online":7,"active":5,"groups":3}}""", 10, 50)
        );
        var status = service.Status!;
        var fkw = new ModPackOnlineInfo("20045");

        var room = Assert.Single(status.RoomsOf(fkw));
        Assert.True(room.IsOpen);
        Assert.Equal(4, room.PlayerCount);
        Assert.Equal(["Mii A", "b", "c"], room.Players.Select(player => player.Name));
        Assert.Equal(5000, room.Players[0].Rating);
        Assert.Null(room.Players[1].Rating);
        Assert.Equal(2, status.OnlineFriends);
        Assert.Equal(new(1, 8, 1), room.Race);
        Assert.Equal(10u, room.HostId);
        Assert.Null(status.Rooms[1].HostId);
        Assert.Equal("Luigi Circuit", OriginalTracks.GetName(room.Race!.Course));
        Assert.Equal(7, status.OnlinePlayers);

        Assert.Empty(status.RoomsOf(new((string?)null)));
        Assert.Empty(status.RoomsOf(new("0045")));
    }

    [Fact]
    public void Finder_PutsFriendsAndFreeSeatsFirstAndKeepsUnknownRoomsApart()
    {
        static OnlineRoom Room(string id, int players, bool open, bool friend = false, string? region = "vs_20045", bool isPublic = true) =>
            new(
                id,
                isPublic,
                open,
                region,
                Enumerable.Range(0, players).Select(i => new OnlinePlayer("p", "", 5000 + i, friend && i == 0, 1)).ToArray()
            );
        var status = new OnlineStatus(
            null,
            [
                Room("busy", 9, false),
                Room("small", 2, true),
                Room("full", 12, true),
                Room("friend", 3, false, friend: true),
                Room("large", 8, true),
                Room("vanilla", 5, true, region: "vs"),
                Room("private", 2, true, friend: true, region: null, isPublic: false),
            ]
        );
        var packs = new[] { "fkw", "hns", "unknown" }.Select(id => new ModPack(id, "", "", null!)).ToArray();

        Assert.Equal(
            ["friend", "large", "small", "full", "busy"],
            GameFinder.Find(status, packs, null, false).Select(game => game.Room.Id)
        );
        Assert.Equal(["large", "small"], GameFinder.Find(status, packs, packs[0], true).Select(game => game.Room.Id));
        Assert.Empty(GameFinder.Find(status, packs, packs[1], false));
        Assert.Equal("private", Assert.Single(GameFinder.FindOtherFriends(status, packs)).Room.Id);
        Assert.Equal(5000, status.Rooms[1].AverageRating);
        Assert.Null(OriginalTracks.GetName(0x43));
        Assert.Null(OriginalTracks.GetName(-1));
    }

    [Theory]
    [InlineData(true, 3, true, 7u)]
    [InlineData(false, 3, true, 7u)] // Opens again when its race starts.
    [InlineData(true, 12, true, null)]
    [InlineData(true, 3, false, null)]
    public void Game_CanOnlyBeEnteredWithAFreeSeatAndAModThatChoosesRooms(bool isOpen, int players, bool canChooseRoom, uint? expected)
    {
        var room = new OnlineRoom("a", true, isOpen, "vs_20045", [new("p", "", null, false, players)], HostId: 7);
        Assert.Equal(expected, new GameItem(new(new("fkw", "", "", null!), room), false, true, canChooseRoom).HostId);
    }

    [Theory]
    [InlineData(true, true, 7u)]
    [InlineData(false, true, null)] // Not the host's friend.
    [InlineData(true, false, null)] // Its race has started.
    public void HnsPlusRoom_CanOnlyBeEnteredWhenAFriendHostsAndWaits(bool isFriend, bool isOpen, uint? expected)
    {
        var host = new OnlinePlayer("p", "", null, isFriend, 1, ProfileId: 7);
        var room = new OnlineRoom("a", false, isOpen, "", [host], HostId: 7, Server: WheelWizard.WiiManagement.GameLicense.WfcServer.Bozo);
        Assert.Equal(expected, new GameItem(new(new("hns-plus", "", "", null!), room), false, true, true).HostId);
    }

    [Fact]
    public async Task EmptyServer_IsNotAFailure()
    {
        using var service = await StartAsync(Create("[]", """{"global":{"online":0,"active":0,"groups":0}}"""));

        Assert.Empty(service.Status!.Rooms);
        Assert.Equal(0, service.Status.OnlinePlayers);
    }

    [Fact]
    public async Task UnreachableServer_IsNotShownAsNobody()
    {
        using var service = Create(null, null);
        Assert.False(service.IsLoaded);
        await StartAsync(service);

        Assert.True(service.IsLoaded);
        Assert.Null(service.Status);
    }

    [Fact]
    public void Friends_AreReadFromEveryLicenseWhileTheGameHasTheSaveOpen()
    {
        const int licenseSize = 0x8CC0;
        var save = new byte[0x2BC000];
        "RKSD0006"u8.CopyTo(save);
        foreach (var license in new[] { 0, 3 })
        {
            var offset = 8 + license * licenseSize;
            "RKPD"u8.CopyTo(save.AsSpan(offset));
            WriteFriend(save, offset, 0, 100 + (uint)license, added: true);
            WriteFriend(save, offset, 29, 200 + (uint)license, added: true);
            WriteFriend(save, offset, 5, 300 + (uint)license, added: false);
        }
        var folder = Path.Combine(_root, "title", "00010004", "524d4350", "data");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "rksys.dat");
        File.WriteAllBytes(path, save);
        var saves = Substitute.For<IGameSaves>();
        saves.GetSaveFilePaths(WfcServer.Bozo).Returns([]);
        saves.GetSaveFilePaths(WfcServer.RetroWfc).Returns([]);
        saves.GetSaveFilePaths(WfcServer.WiiLink).Returns([path, Path.Combine(_root, "missing.dat")]);
        using var game = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        var friends = new SaveFriendReader(new RealFileSystem(), saves, NullLogger<SaveFriendReader>.Instance).ReadProfileIds();

        Assert.Equal([100u, 103u, 200u, 203u], friends.Order());
    }

    private static void WriteFriend(byte[] save, int license, int index, uint profileId, bool added)
    {
        var entry = save.AsSpan(license + 0x56D0 + index * 0x1C0);
        BinaryPrimitives.WriteUInt32BigEndian(entry, 1);
        BinaryPrimitives.WriteUInt32BigEndian(entry[4..], profileId);
        BinaryPrimitives.WriteUInt16BigEndian(entry[0x10..], (ushort)(added ? 1 : 0));
    }

    /// <summary>Runs the real API definition, so its addresses and JSON are covered as well.</summary>
    private sealed class HttpApiCaller<TApi>(string? groups, string? stats) : HttpMessageHandler, IApiCaller<TApi>
        where TApi : class
    {
        public async Task<OperationResult<TResult>> CallApiAsync<TResult>(Expression<Func<TApi, Task<TResult>>> apiCall)
        {
            using var client = new HttpClient(this, false) { BaseAddress = new("https://api.example") };
            var settings = new RefitSettings(new SystemTextJsonContentSerializer(new(JsonSerializerDefaults.Web)));
            try
            {
                return await apiCall.Compile()(RestService.For<TApi>(client, settings));
            }
            catch (Exception exception)
            {
                return exception;
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.RequestUri!.PathAndQuery switch
            {
                "/api/groups?game=mariokartwii" => groups,
                "/api/stats?game=mariokartwii" => stats,
                _ => null,
            };
            var response = new HttpResponseMessage(body == null ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
            response.Content = new StringContent(body ?? "", Encoding.UTF8, "application/json");
            return Task.FromResult(response);
        }
    }
}
