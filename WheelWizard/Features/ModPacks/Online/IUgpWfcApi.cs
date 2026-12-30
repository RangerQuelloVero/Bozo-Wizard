using System.Text.Json.Serialization;
using Refit;

namespace WheelWizard.ModPacks.Online;

/// <summary>One of the players asked about, online or not. <c>Hosting</c> means a friend room of their own, also alone in it.
/// <c>Group</c> is the id of the room they are in, and <c>Status</c> a number of the game's own.</summary>
public sealed record OwnServerPresence(
    uint Pid,
    bool Online,
    bool Hosting,
    string? Name = null,
    [property: JsonPropertyName("openhost")] bool IsOpenHost = false,
    string? Status = null,
    string? Group = null
);

/// <summary>UGP Connection, the server of Unhinged GP: made from WiiLink WFC's, answering the same way and saying who is online.</summary>
public interface IUgpWfcApi : IWiiLinkApi
{
    [Get("/api/friends")]
    Task<List<OwnServerPresence>> GetPresenceAsync([Query] string pid);

    // Plain HTTP, like the game. Only the numbers of the launcher's friends are sent to it, and the player's own for Discord.
    const string Address = "http://api.540c3e21.nip.io";
}
