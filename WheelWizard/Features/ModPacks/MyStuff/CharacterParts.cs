using System.Text.RegularExpressions;

namespace WheelWizard.ModPacks.MyStuff;

/// <summary>
/// Which character a download changes, and what its loose pictures are called in the game.
/// </summary>
public static partial class CharacterParts
{
    // The vehicles of a character are made for its size, so only one of the same size can take its place.
    private static readonly string[][] Sizes =
    [
        ["bds", "blg", "bmr", "bpc", "ka", "kk", "ko", "nk"],
        ["ca", "dd", "ds", "jr", "lg", "mr", "pc", "ys"],
        ["bk", "dk", "fk", "kp", "kt", "rs", "wl", "wr"],
    ];

    // The game spells Funky Kong one way on the minimap and another everywhere else.
    private static string Portrait(string code) => $"tt_{(code == "fk" ? "funky" : Characters[code].Icon)}_64x64";

    private static string MapIcon(string code) => $"st_{Characters[code].Icon}_32x32";

    /// <summary>The picture each character has in the menus of the game, by short name.</summary>
    public static IEnumerable<(string Code, string Texture)> Portraits() => Characters.Keys.Select(code => (code, Portrait(code) + ".tpl"));

    /// <summary>Who a skin of this character can be put on, itself included.</summary>
    public static IReadOnlyList<CharacterChoice> Alternatives(string code) =>
        Sizes
            .FirstOrDefault(size => size.Contains(code))
            ?.Select(other => new CharacterChoice(other, Characters[other].Title))
            .OrderBy(choice => choice.Title, StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? [];

    /// <summary>The name a file of one character has for another; any other file keeps its own.</summary>
    public static string Retarget(string fileName, string from, string to)
    {
        if (from == to)
            return fileName;
        string Swap(string name, string pattern, string replacement) =>
            Regex.Replace(name, pattern, replacement, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        var name = Swap(fileName, $"^([sml][a-z]{{1,2}}_(?:kart|bike)-){from}((?:_[0-9])?\\.szs)$", $"${{1}}{to}${{2}}");
        name = Swap(name, $"^{from}(-allkart.*)$", $"{to}${{1}}");
        name = Swap(name, $"^{from}(?:_menu)?\\.brres$", $"{to}.brres");
        name = Swap(name, $"^{Portrait(from)}(\\.(?:png|tpl))$", $"{Portrait(to)}${{1}}");
        name = Swap(name, $"^{MapIcon(from)}(\\.(?:png|tpl))$", $"{MapIcon(to)}${{1}}");
        return Swap(name, $"^GRP_VO_{from}_", $"GRP_VO_{to.ToUpperInvariant()}_");
    }

    /// <summary>
    /// By the short name of a character in file names: the one in the names of its icons, and the one people know.
    /// </summary>
    private static readonly Dictionary<string, (string Icon, string Title)> Characters = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bds"] = ("baby_daisy", "Baby Daisy"),
        ["bk"] = ("hone_koopa", "Dry Bowser"),
        ["blg"] = ("baby_luigi", "Baby Luigi"),
        ["bmr"] = ("baby_mario", "Baby Mario"),
        ["bpc"] = ("baby_peach", "Baby Peach"),
        ["ca"] = ("catherine", "Birdo"),
        ["dd"] = ("didy", "Diddy Kong"),
        ["dk"] = ("donky", "Donkey Kong"),
        ["ds"] = ("daisy", "Daisy"),
        ["fk"] = ("fuky", "Funky Kong"),
        ["jr"] = ("koopa_jr", "Bowser Jr."),
        ["ka"] = ("karon", "Dry Bones"),
        ["kk"] = ("kinopico", "Toadette"),
        ["ko"] = ("kinopio", "Toad"),
        ["kp"] = ("koopa", "Bowser"),
        ["kt"] = ("teresa", "King Boo"),
        ["lg"] = ("luigi", "Luigi"),
        ["mr"] = ("mario", "Mario"),
        ["nk"] = ("noko", "Koopa Troopa"),
        ["pc"] = ("peach", "Peach"),
        ["rs"] = ("roseta", "Rosalina"),
        ["wl"] = ("waluigi", "Waluigi"),
        ["wr"] = ("wario", "Wario"),
        ["ys"] = ("yoshi", "Yoshi"),
    };

    [GeneratedRegex("-([a-z]+)(_[0-9])?\\.szs$|^([a-z]+)-allkart|^([a-z]+?)(_menu)?\\.brres$", RegexOptions.IgnoreCase)]
    private static partial Regex CharacterInName();

    [GeneratedRegex("^(tt_.+_64x64|st_.+_32x32)$", RegexOptions.IgnoreCase)]
    private static partial Regex GameIconName();

    // Files like "la_kart-wl-9.szs" or "wl-9.brres".
    [GeneratedRegex("^([sml][a-z]{1,2}_(kart|bike)-)?[a-z]{2,3}-[0-9]+(-allkart|_[0-9])?\\.(szs|brres)$", RegexOptions.IgnoreCase)]
    private static partial Regex AddedCharacterFile();

    /// <summary>
    /// Whether these add a character in a new slot, as Retro Rewind has them. The game itself has no such files, so
    /// My Stuff can't show it.
    /// </summary>
    public static bool IsAddedCharacter(IEnumerable<string> fileNames) => fileNames.Any(name => AddedCharacterFile().IsMatch(name));

    // "la_kart-wl-9.szs", "wl-9-allkart.szs", "wl-9.brres", "wl-9-css.tpl" and "wl-9.tpl".
    [GeneratedRegex(
        "^(?<before>[sml][a-z]{1,2}_(kart|bike)-)?(?<code>[a-z]{2,3})-[0-9]+(?<after>(-allkart|-css|_[0-9])?\\.(szs|brres|tpl))$",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex SlotFile();

    [GeneratedRegex("^GRP_VO_(?<code>[a-z]+)-[0-9]+(?<after>_.+\\.(brwsd|brbnk))$", RegexOptions.IgnoreCase)]
    private static partial Regex SlotVoice();

    // Retro Rewind keeps voices as "name.brwsd.wario".
    [GeneratedRegex("(?<=\\.(brwsd|brbnk))\\.[a-z]+$", RegexOptions.IgnoreCase)]
    private static partial Regex VoiceSuffix();

    public static string WithoutVoiceSuffix(string fileName) => VoiceSuffix().Replace(fileName, "");

    /// <summary>
    /// The name a file of an added character has for the character it was made from, which the game does know.
    /// </summary>
    /// <returns>The new name and that character, or <see langword="null"/> for any other file.</returns>
    public static (string Name, string Character)? Convert(string fileName)
    {
        var voice = SlotVoice().Match(fileName);
        var match = voice.Success ? voice : SlotFile().Match(fileName);
        var code = match.Groups["code"].Value.ToLowerInvariant();
        if (!match.Success || !Characters.TryGetValue(code, out var character))
            return null;

        var after = match.Groups["after"].Value.ToLowerInvariant();
        var name =
            voice.Success ? $"GRP_VO_{code.ToUpperInvariant()}{match.Groups["after"].Value}"
            : match.Groups["before"].Length > 0 ? match.Groups["before"].Value + code + after
            : after == "-css.tpl" ? Portrait(code) + ".tpl"
            : after == ".tpl" ? MapIcon(code) + ".tpl"
            : code + after;
        return (name, character.Title);
    }

    /// <summary>The one character these files are for, or <see langword="null"/> without one or with several.</summary>
    public static string? Find(IEnumerable<string> fileNames)
    {
        var found = fileNames
            .Select(name => CharacterInName().Match(name))
            .Where(match => match.Success)
            .Select(match => new[] { 1, 3, 4 }.Select(i => match.Groups[i].Value).First(value => value.Length > 0).ToLowerInvariant())
            .Where(Characters.ContainsKey)
            .Distinct()
            .ToArray();
        return found.Length == 1 ? found[0] : null;
    }

    /// <summary>
    /// The name to keep a picture under, or <see langword="null"/> for one that isn't an icon (a screenshot, say).
    /// </summary>
    public static string? IconName(string fileName, string? character)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (GameIconName().IsMatch(stem))
            return stem.ToLowerInvariant() + extension;
        if (character == null || extension != ".png")
            return null;

        bool Says(params string[] words) => words.Any(word => stem.Contains(word, StringComparison.OrdinalIgnoreCase));
        if (Says("map", "32x32"))
            return MapIcon(character) + ".png";
        return Says("css", "icon", "select", "64x64") ? Portrait(character) + ".png" : null;
    }
}

/// <summary>A character of the game, by its short name in files and the one people know.</summary>
public sealed record CharacterChoice(string Code, string Title);
