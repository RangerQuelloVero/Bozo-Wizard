using System.Text.Json.Serialization;
using Refit;

namespace WheelWizard.GameBanana;

/// <summary>The parts of GameBanana's public API the launcher reads. See https://gamebanana.com/apiv12 </summary>
public interface IGameBananaApi
{
    /// <summary>Mario Kart Wii on GameBanana.</summary>
    const int Game = 5896;

    [Get("/Mod/Index")]
    Task<GameBananaPage> GetLatestAsync(
        [AliasAs("_aFilters[Generic_Game]")] int game,
        [AliasAs("_nPage")] int page,
        [AliasAs("_nPerpage")] int perPage
    );

    [Get("/Util/Search/Results")]
    Task<GameBananaPage> SearchAsync(
        [AliasAs("_sSearchString")] string text,
        [AliasAs("_idGameRow")] int game,
        [AliasAs("_nPage")] int page,
        [AliasAs("_sModelName")] string model = "Mod"
    );

    [Get("/Mod/{id}/ProfilePage")]
    Task<GameBananaMod> GetModAsync(int id);
}

public sealed class GameBananaPage
{
    [JsonPropertyName("_aMetadata")]
    public GameBananaPageInfo? Info { get; init; }

    [JsonPropertyName("_aRecords")]
    public List<GameBananaMod> Mods { get; init; } = [];
}

public sealed class GameBananaPageInfo
{
    /// <summary>Whether there is nothing after this page.</summary>
    [JsonPropertyName("_bIsComplete")]
    public bool IsComplete { get; init; }
}

/// <summary>A mod, as listed or with its files.</summary>
public sealed class GameBananaMod
{
    [JsonPropertyName("_idRow")]
    public int Id { get; init; }

    [JsonPropertyName("_sName")]
    public string Name { get; init; } = "";

    [JsonPropertyName("_sProfileUrl")]
    public string ProfileUrl { get; init; } = "";

    [JsonPropertyName("_bHasFiles")]
    public bool? HasFiles { get; init; }

    /// <summary>Set for mods GameBanana does not show to everyone.</summary>
    [JsonPropertyName("_bHasContentRatings")]
    public bool HasContentRatings { get; init; }

    [JsonPropertyName("_aSubmitter")]
    public GameBananaMember? Author { get; init; }

    [JsonPropertyName("_aPreviewMedia")]
    public GameBananaMedia? Media { get; init; }

    [JsonPropertyName("_aRootCategory")]
    public GameBananaNamed? Category { get; init; }

    [JsonPropertyName("_aFiles")]
    public List<GameBananaFile>? Files { get; init; }

    [JsonIgnore]
    public string? ThumbnailUrl =>
        Media?.Images.FirstOrDefault() is { BaseUrl: { } folder } image && (image.Small ?? image.Original) is { } name
            ? $"{folder}/{name}"
            : null;
}

public sealed class GameBananaNamed
{
    [JsonPropertyName("_sName")]
    public string Name { get; init; } = "";
}

public sealed class GameBananaMember
{
    [JsonPropertyName("_sName")]
    public string Name { get; init; } = "";
}

public sealed class GameBananaMedia
{
    [JsonPropertyName("_aImages")]
    public List<GameBananaImage> Images { get; init; } = [];
}

public sealed class GameBananaImage
{
    [JsonPropertyName("_sBaseUrl")]
    public string? BaseUrl { get; init; }

    [JsonPropertyName("_sFile")]
    public string? Original { get; init; }

    [JsonPropertyName("_sFile220")]
    public string? Small { get; init; }
}

public sealed class GameBananaFile
{
    [JsonPropertyName("_idRow")]
    public int Id { get; init; }

    [JsonPropertyName("_sFile")]
    public string Name { get; init; } = "";

    [JsonPropertyName("_nFilesize")]
    public long Size { get; init; }

    [JsonPropertyName("_sDownloadUrl")]
    public string DownloadUrl { get; init; } = "";

    [JsonPropertyName("_sMd5Checksum")]
    public string? Md5 { get; init; }

    [JsonPropertyName("_sDescription")]
    public string? Description { get; init; }

    [JsonPropertyName("_tsDateAdded")]
    public long Added { get; init; }
}
