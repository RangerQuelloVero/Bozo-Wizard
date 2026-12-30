using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using WheelWizard.ModPacks.Native;

namespace WheelWizard.ModPacks;

/// <summary>What the WiiCompiled version of a mod is called and how it is made.</summary>
/// <param name="Key">Names its folders. The id of the mod, unless that has characters the compiler may not cope with.</param>
/// <param name="Program">Where the program ends up in the folder of MKW100. No two mods share a file name.</param>
/// <param name="HasOwnRecipe">Whether MKW100 knows this mod. All others are made the same general way.</param>
/// <param name="Author">Set when the mod's author makes the program, with their own package instead of MKW100.</param>
public sealed partial record WiiCompiledGame(string Key, string Program, bool HasOwnRecipe, NativeMod? Author = null)
{
    /// <summary>
    /// Built by the setup of WiiCompiled itself, which knows Retro Rewind and plays it online. It also starts the game.
    /// </summary>
    public bool IsOfficial { get; init; }

    /// <summary>
    /// Where the program keeps its NAND and settings, in the folder of MKW100. The official setup puts that one level
    /// above the program it installs.
    /// </summary>
    public string UserData => IsOfficial ? "UserData" : $"{Program[..Program.LastIndexOf('/')]}/UserData";

    public string? LaunchArgument => IsOfficial ? "--launch-retro" : null;

    /// <summary>Whether what MKW100 would do with the mod's options has no part in it.</summary>
    public bool IsMadeByOthers => Author != null || IsOfficial;

    /// <summary>
    /// A "My Stuff" folder the program reads instead of one it can be told about, next to the program.
    /// </summary>
    public string? OwnMyStuffFolder => Author != null ? "hns/My Stuff" : null;

    /// <summary>The script that makes MKW100 ready for the mod.</summary>
    public string Script => HasOwnRecipe ? "prepare_fkw.py" : "prepare_mod.py";

    /// <summary>Also takes a <see cref="Key"/>.</summary>
    public static WiiCompiledGame For(string modId)
    {
        var id = modId.ToLowerInvariant();
        if (id == "fkw")
            return new(id, "play-fkw/FormulaKartWii.exe", true);
        if (NativeMod.Find(id) is { UpdateServer: not null } official)
            return new(official.Id, "Install/WiiCompiled-Setup.exe", false) { IsOfficial = true };
        // What a borrowed package makes is renamed, as two mods' programs are told apart by their names.
        if (NativeMod.Find(id) is { BuildPackageOf: not null } borrower)
            return new(borrower.Id, $"HNS-Plus/build-win/{borrower.Title.Replace(" ", "")}.exe", false, borrower);
        if (NativeMod.Find(id) is { BuildFeedUrl: not null } native)
            return new(native.Id, "HNS-Plus/build-win/HNS-Plus.exe", false, native);
        var key = Unsafe().Replace(id, "-");
        if (key != id)
            // Two names may differ in nothing but those characters.
            key += "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..6];
        return new(key, $"play-mod/WiiCompiled-{key}.exe", false);
    }

    [GeneratedRegex("[^a-z0-9_-]+")]
    private static partial Regex Unsafe();
}
