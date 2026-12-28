namespace WheelWizard.ModPacks.Online;

/// <summary>The tracks of Mario Kart Wii by the number the game uses online.</summary>
public static class OriginalTracks
{
    private static readonly string[] Names =
    [
        "Mario Circuit",
        "Moo Moo Meadows",
        "Mushroom Gorge",
        "Grumble Volcano",
        "Toad's Factory",
        "Coconut Mall",
        "DK Summit",
        "Wario's Gold Mine",
        "Luigi Circuit",
        "Daisy Circuit",
        "Moonview Highway",
        "Maple Treeway",
        "Bowser's Castle",
        "Rainbow Road",
        "Dry Dry Ruins",
        "Koopa Cape",
        "GCN Peach Beach",
        "GCN Mario Circuit",
        "GCN Waluigi Stadium",
        "GCN DK Mountain",
        "DS Yoshi Falls",
        "DS Desert Hills",
        "DS Peach Gardens",
        "DS Delfino Square",
        "SNES Mario Circuit 3",
        "SNES Ghost Valley 2",
        "N64 Mario Raceway",
        "N64 Sherbet Land",
        "N64 Bowser's Castle",
        "N64 DK's Jungle Parkway",
        "GBA Bowser Castle 3",
        "GBA Shy Guy Beach",
    ];

    public static string? GetName(int course) => course >= 0 && course < Names.Length ? Names[course] : null;
}
