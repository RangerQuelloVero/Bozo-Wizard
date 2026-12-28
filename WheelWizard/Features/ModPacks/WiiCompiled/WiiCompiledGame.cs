using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace WheelWizard.ModPacks;

/// <summary>What the WiiCompiled version of a mod is called and how it is made.</summary>
/// <param name="Key">Names its folders. The id of the mod, unless that has characters the compiler may not cope with.</param>
/// <param name="Program">Where the program ends up in the folder of MKW100. No two mods share a file name.</param>
/// <param name="HasOwnRecipe">Whether MKW100 knows this mod. All others are made the same general way.</param>
public sealed partial record WiiCompiledGame(string Key, string Program, bool HasOwnRecipe)
{
    /// <summary>The script that makes MKW100 ready for the mod.</summary>
    public string Script => HasOwnRecipe ? "prepare_fkw.py" : "prepare_mod.py";

    /// <summary>Also takes a <see cref="Key"/>.</summary>
    public static WiiCompiledGame For(string modId)
    {
        var id = modId.ToLowerInvariant();
        if (id == "fkw")
            return new(id, "play-fkw/FormulaKartWii.exe", true);
        var key = Unsafe().Replace(id, "-");
        if (key != id)
            // Two names may differ in nothing but those characters.
            key += "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..6];
        return new(key, $"play-mod/WiiCompiled-{key}.exe", false);
    }

    [GeneratedRegex("[^a-z0-9_-]+")]
    private static partial Regex Unsafe();
}
