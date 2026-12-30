using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using WheelWizard.ModPacks.Domain;

namespace WheelWizard.ModPacks.Views;

/// <summary>
/// What a mod brings to the launcher, which has no colour of its own: a short name, one colour and a drawing. A mod
/// the launcher does not know still gets the first two, so nobody has to prepare anything.
/// </summary>
public sealed partial record ModPackLook(string ShortName, Color Color, string? DrawingKey = null, string? BannerFile = null)
{
    private const int MaxLetters = 4;

    /// <summary>Dark enough for white text on all of them.</summary>
    private static readonly string[] Colors = ["#0B6E45", "#6B3FA0", "#0B5E86", "#9A420A", "#8A1C6B", "#4A5A0E", "#00616C", "#7A3B1E"];

    private static readonly Dictionary<string, ModPackLook> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        [ModPackItem.OriginalId] = new("MKW", Color.Parse("#14663A"), "ModPackDrawing_original"),
        ["retrorewind6"] = new("RR", Color.Parse("#B35A00"), "ModPackDrawing_retrorewind6", "RetroRewindBanner.jpg"),
        ["fkw"] = new("FKW", Color.Parse("#B80F2E"), "ModPackDrawing_fkw"),
        ["hns-plus"] = new("HNS+", Color.Parse("#6A1FB0"), "ModPackDrawing_hns_plus"),
        ["unhingedgp"] = new("UGP", Color.Parse("#00616C"), "ModPackDrawing_unhingedgp"),
        ["hns"] = new("HNS", Color.Parse("#1F3FC4"), "ModPackDrawing_hns"),
    };

    public IBrush Brush { get; } = new SolidColorBrush(Color).ToImmutable();
    public IImage? Drawing => DrawingKey == null ? null : Application.Current?.FindResource(DrawingKey) as IImage;

    /// <summary>A picture of the mod's own, across the top of its page instead of the short name and drawing.</summary>
    public IImage? Banner => BannerFile == null ? null : LoadBanner(BannerFile);

    /// <summary>The colour at the bottom of that picture.</summary>
    public IBrush BannerBrush { get; } = new SolidColorBrush(Avalonia.Media.Color.Parse("#1668D8")).ToImmutable();

    private static readonly Dictionary<string, IImage> Banners = [];

    private static IImage LoadBanner(string file)
    {
        if (Banners.TryGetValue(file, out var banner))
            return banner;
        using var stream = AssetLoader.Open(new Uri($"avares://WheelWizard/Resources/Images/{file}"));
        return Banners[file] = new Bitmap(stream);
    }

    public static ModPackLook For(ModPack pack) => Known.GetValueOrDefault(pack.Id) ?? For(pack.Id, pack.Title);

    public static ModPackLook For(string id, string title) => Known.GetValueOrDefault(id) ?? new(Shorten(title), PickColor(id));

    /// <summary>"CTGP Revolution" is CTGP, "Mario Kart Midnight" is MKM and "Deluxe" is DEL.</summary>
    public static string Shorten(string title)
    {
        var words = Words().Matches(title).Select(match => match.Value).ToArray();
        if (words.Length == 0)
            return "MOD";
        var acronym = words.FirstOrDefault(word => word.Length is >= 2 and <= MaxLetters && word.All(char.IsUpper));
        if (acronym != null)
            return acronym;
        return words.Length == 1
            ? words[0][..Math.Min(3, words[0].Length)].ToUpperInvariant()
            : string.Concat(words.Take(MaxLetters).Select(word => char.ToUpperInvariant(word[0])));
    }

    /// <summary>The same mod has the same colour on every computer, which string hash codes would not give.</summary>
    private static Color PickColor(string id) =>
        Color.Parse(Colors[id.ToLowerInvariant().Aggregate(17u, (hash, letter) => unchecked(hash * 31 + letter)) % Colors.Length]);

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Words();
}
