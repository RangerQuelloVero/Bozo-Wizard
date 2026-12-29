using System.Text.Json.Serialization;
using Refit;

namespace WheelWizard.ModPacks.Online;

/// <summary>Who is playing on Retro WFC, the server of Retro Rewind.</summary>
public interface IRetroWfcApi
{
    const string Address = "https://rwfc.net";

    [Get("/api/roomstatus")]
    Task<RetroWfcStatus> GetStatusAsync();
}

public sealed record RetroWfcStatus(List<RetroWfcRoom>? Rooms);

/// <summary>A room. <c>Host</c> is the <c>SlotId</c> of one of its players.</summary>
public sealed record RetroWfcRoom(
    string Id,
    string? Rk,
    string? Host,
    bool IsPublic,
    bool IsJoinable,
    bool IsSuspended,
    List<RetroWfcPlayer>? Players
);

public sealed record RetroWfcPlayer(
    [property: JsonPropertyName("pid")] string? ProfileId,
    string? Name,
    string? FriendCode,
    int? Vr,
    string? SlotId,
    RetroWfcMii? Mii,
    bool IsOpenHost = false
);

public sealed record RetroWfcMii(string? Data, string? Name);
