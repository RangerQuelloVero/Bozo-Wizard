using System.ComponentModel;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Online;
using WheelWizard.Views.Components;
using WheelWizard.WiiManagement.GameLicense;
using WheelWizard.WiiManagement.MiiManagement;
using WheelWizard.WiiManagement.MiiManagement.Domain.Mii;

namespace WheelWizard.ModPacks.Views;

public sealed record GamePlayerItem(string Text, string FriendCode, bool IsFriend, Mii? Mii = null, bool IsOpenHost = false)
{
    public bool HasMii => Mii != null;

    /// <summary>The server sends the Mii as the game keeps it, sometimes with a checksum behind it.</summary>
    public static Mii? ReadMii(string? data)
    {
        if (string.IsNullOrWhiteSpace(data))
            return null;
        var bytes = new byte[data.Length];
        if (!Convert.TryFromBase64String(data, bytes, out var length) || length < MiiSerializer.MiiBlockSize)
            return null;
        var mii = MiiSerializer.Deserialize(bytes[..MiiSerializer.MiiBlockSize]);
        return mii.IsSuccess ? mii.Value : null;
    }
}

public sealed class GameItem : INotifyPropertyChanged
{
    private const string Separator = "  ·  ";
    private bool _isExpanded;
    private bool _canStart;

    public GameItem(FoundGame game, bool isExpanded, bool canStart, bool canChooseRoom)
    {
        var room = game.Room;
        Id = room.Id;
        Pack = game.Pack;
        Look = game.Pack == null ? null : ModPackLook.For(game.Pack);
        // A closed room is worth waiting for: it opens again when its race starts.
        // HNS Plus and Unhinged GP go into the room of a friend only, and not once its race has started.
        var canEnter =
            room.Server is not (WfcServer.Bozo or WfcServer.Ugp)
            || (room.IsOpen && room.Players.Any(player => player.ProfileId == room.HostId && player.IsFriend));
        if (canChooseRoom && canEnter && room.PlayerCount < OnlineRoom.MaxPlayers)
            HostId = room.HostId;
        PlayerCount = t("mod_packs.games.seats", new { players = room.PlayerCount, max = OnlineRoom.MaxPlayers });
        IsPrivate = !room.IsPublic;
        State =
            IsPrivate ? t("mod_packs.games.private")
            : room.PlayerCount >= OnlineRoom.MaxPlayers ? t("mod_packs.games.full")
            : room.IsOpen ? t("mod_packs.online.open")
            : t("mod_packs.online.closed");
        StateVariant = room.CanJoin && !IsPrivate ? StatusVariant.Success : StatusVariant.Gray;
        Details = string.Join(Separator, Describe(game));
        Friends = room.HasFriend
            ? t("mod_packs.games.with", new { names = string.Join(", ", room.Players.Where(p => p.IsFriend).Select(p => p.Name)) })
            : "";
        Players = room
            .Players.Select(player => new GamePlayerItem(
                player.Rating is { } rating ? $"{player.Name}  {rating} VR" : player.Name,
                player.FriendCode,
                player.IsFriend,
                GamePlayerItem.ReadMii(player.MiiData),
                player.IsOpenHost
            ))
            .ToArray();
        _isExpanded = isExpanded;
        _canStart = canStart;
    }

    public string Id { get; }
    public ModPack? Pack { get; }
    public ModPackLook? Look { get; }
    public bool HasPack => Pack != null;
    public bool IsPrivate { get; }

    /// <summary>Starting the mod is what the play button is for, so a room only has one that goes into it.</summary>
    public bool CanEnter => Pack != null && HostId != null;

    /// <summary>Whose room the button enters, or null when it only starts the mod.</summary>
    public uint? HostId { get; }
    public string PlayerCount { get; }
    public string State { get; }
    public StatusVariant StateVariant { get; }
    public string Details { get; }
    public bool HasDetails => Details.Length > 0;
    public string Friends { get; }
    public bool HasFriends => Friends.Length > 0;
    public IReadOnlyList<GamePlayerItem> Players { get; }

    public string StartText =>
        Look == null ? ""
        : HostId != null ? t("mod_packs.games.join")
        : t("mod_packs.games.start", new { name = Look.ShortName });
    public string PlayersText => _isExpanded ? t("mod_packs.games.hide_players") : t("mod_packs.games.show_players");

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));
            PropertyChanged?.Invoke(this, new(nameof(PlayersText)));
        }
    }

    public bool CanStart
    {
        get => _canStart;
        set
        {
            if (_canStart == value)
                return;
            _canStart = value;
            PropertyChanged?.Invoke(this, new(nameof(CanStart)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private static IEnumerable<string> Describe(FoundGame game)
    {
        if (game.Room.Race is { } race)
        {
            yield return t("mod_packs.games.race", new { number = race.Number });
            var hasOriginalTracks = game.Pack != null && ModPackOnlineInfo.For(game.Pack)?.HasOriginalTracks == true;
            if (hasOriginalTracks && OriginalTracks.GetName(race.Course) is { } track)
                yield return track;
            // What the players agreed on: 1 is 100cc, 2 is 150cc and 3 is mirror mode.
            if (race.EngineClass is 1 or 2)
                yield return race.EngineClass == 1 ? "100cc" : "150cc";
            else if (race.EngineClass == 3)
                yield return t("mod_packs.games.mirror");
        }
        if (game.Room.AverageRating is { } rating)
            yield return t("mod_packs.games.average", new { rating });
    }
}
