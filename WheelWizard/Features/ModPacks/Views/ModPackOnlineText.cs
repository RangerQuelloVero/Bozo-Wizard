using WheelWizard.ModPacks.Online;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks.Views;

public static class ModPackOnlineText
{
    private const string Separator = "  ·  ";

    /// <summary>Such as "12 players · 3 rooms · 2 friends", without claiming that nobody plays when that is unknown.</summary>
    public static string Summarize(OnlineStatus? status, ModPackOnlineInfo mod)
    {
        if (status == null || !status.Knows(mod))
            return t("mod_packs.online.unavailable");

        var parts = new List<string>();
        var rooms = status.RoomsOf(mod);
        if (mod.Region == null && mod.Server == WfcServer.WiiLink)
        {
            if (status.OnlinePlayers is { } online)
                parts.Add(t("mod_packs.online.on_server", count: online));
        }
        else if (rooms.Count == 0)
            parts.Add(t("mod_packs.online.no_rooms"));
        else
        {
            parts.Add(t("mod_packs.online.players", count: rooms.Sum(room => room.PlayerCount)));
            parts.Add(t("mod_packs.online.rooms", count: rooms.Count));
        }
        parts.Add(t("mod_packs.online.friends", count: status.OnlineFriends));
        return string.Join(Separator, parts);
    }
}
