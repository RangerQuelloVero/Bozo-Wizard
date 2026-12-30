using System.Text.Json.Serialization;
using Refit;

namespace WheelWizard.ModPacks.Online;

/// <summary>The public status of WiiLink WFC. Its server is open source: github.com/WiiLink24/wfc-server.</summary>
public interface IWiiLinkApi
{
    public const string MarioKartWii = "mariokartwii";

    [Get("/api/stats")]
    Task<Dictionary<string, WiiLinkGameStats>> GetStatsAsync([Query] string game);

    [Get("/api/groups")]
    Task<List<WiiLinkGroup>> GetGroupsAsync([Query] string game);
}

public sealed record WiiLinkGameStats(int Online, int Active, int Groups);

/// <summary>A room. <c>Rk</c> is what its players searched for, such as "vs_20045", and is missing in private rooms.
/// <c>Host</c> is a key of <c>Players</c>.</summary>
public sealed record WiiLinkGroup(
    string Id,
    string? Type,
    bool Suspend,
    string? Rk,
    Dictionary<string, WiiLinkPlayer>? Players,
    WiiLinkRace? Race = null,
    string? Host = null
);

/// <summary>The last race its players picked. A course or class that is not known yet is negative.</summary>
public sealed record WiiLinkRace(int Num, int Course, int Cc);

public sealed record WiiLinkPlayer(
    [property: JsonPropertyName("pid")] string? ProfileId,
    [property: JsonPropertyName("fc")] string? FriendCode,
    [property: JsonPropertyName("ev")] string? VersusRating,
    string? Name,
    string? Count,
    List<WiiLinkMii>? Mii,
    // Only UGP Connection says it.
    [property: JsonPropertyName("openhost")]
        bool IsOpenHost = false
);

public sealed record WiiLinkMii(string? Name, string? Data = null);
