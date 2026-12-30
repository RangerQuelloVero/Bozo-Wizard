using System.IO.Abstractions;
using System.Text.Json;

namespace WheelWizard.ModPacks.Views;

public sealed record ModPackLink(string Title, string Url);

/// <summary>Who made a mod, what it is, and where to read more about it.</summary>
public sealed record ModPackAbout(string? Authors, string? Description, IReadOnlyList<ModPackLink> Links)
{
    /// <summary>A file a mod can have in its folder to say this about itself.</summary>
    public const string FileName = "mod-info.json";

    /// <summary>Whether <see cref="Authors"/> is the whole credit, not only the names.</summary>
    public bool IsFullCredit { get; init; }

    private const int MaxLinks = 6;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <returns>Null when nothing is known about the mod.</returns>
    public static ModPackAbout? For(IFileSystem fileSystem, ModPackItem item) =>
        item.Id switch
        {
            ModPackItem.OriginalId => new(
                "by Nintendo",
                t("mod_packs.about.original"),
                [new("Wiki", "https://wiki.tockdom.com/wiki/Mario_Kart_Wii")]
            )
            {
                IsFullCredit = true,
            },
            "fkw" => new(
                "CLF78, Ismy",
                t("mod_packs.about.fkw"),
                [
                    new("Wiki", "https://wiki.tockdom.com/wiki/Formula_Kart_Wii"),
                    new("Discord", "https://discord.gg/s4XQgGhyYd"),
                    new("GitHub", "https://github.com/CLF78/FKW"),
                ]
            ),
            "hns-plus" => new(
                t("mod_packs.about.hns_plus_credit"),
                t("mod_packs.about.hns_plus"),
                [
                    new("GitHub", "https://github.com/NITROBOZO/HNS-Plus"),
                    new("HNS Plus Launcher", "https://github.com/NITROBOZO/HNS-Plus-Launcher"),
                    new("HideNSeek", "https://github.com/CLF78/HideNSeek"),
                ]
            )
            {
                IsFullCredit = true,
            },
            "retrorewind6" => new(
                "ZPL, Retro Rewind Team",
                t("mod_packs.about.retro_rewind"),
                [
                    new("rwfc.net", "https://rwfc.net"),
                    new("Discord", "https://discord.gg/RetroRewind"),
                    new("Wiki", "https://wiki.tockdom.com/wiki/Retro_Rewind"),
                    new("GitHub", "https://github.com/Retro-Rewind-Team/Pulsar"),
                ]
            ),
            "unhingedgp" => new(
                "RangerQuelloVero",
                t("mod_packs.about.unhinged_gp"),
                [new("GitHub", "https://github.com/RangerQuelloVero/unhinged-gp"), new("Pulsar", "https://github.com/MelgMKW/Pulsar")]
            ),
            _ => item.Pack is { } pack ? Read(fileSystem, fileSystem.Path.Combine(pack.RootFolderPath, FileName)) : null,
        };

    // The file comes with the mod, so only web pages are opened from it.
    private static ModPackAbout? Read(IFileSystem fileSystem, string path)
    {
        try
        {
            if (!fileSystem.File.Exists(path))
                return null;
            var file = JsonSerializer.Deserialize<InfoFile>(fileSystem.File.ReadAllText(path), Json);
            var links = (file?.Links ?? [])
                .Where(link => Uri.TryCreate(link?.Url, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps)
                .Take(MaxLinks)
                // The address itself, so a link cannot call itself something it is not.
                .Select(link => new ModPackLink(new Uri(link.Url).Host, new Uri(link.Url).AbsoluteUri))
                .ToArray();
            var authors = string.IsNullOrWhiteSpace(file?.Author) ? null : file.Author.Trim();
            var description = string.IsNullOrWhiteSpace(file?.Description) ? null : file.Description.Trim();
            return authors == null && description == null && links.Length == 0 ? null : new(authors, description, links);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private sealed record InfoFile(string? Author, string? Description, IReadOnlyList<ModPackLink>? Links);
}
