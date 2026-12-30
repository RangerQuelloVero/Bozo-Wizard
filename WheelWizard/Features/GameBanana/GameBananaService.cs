using System.IO.Abstractions;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using WheelWizard.Shared.Services;

namespace WheelWizard.GameBanana;

public interface IGameBananaService
{
    /// <summary>The newest mods, or those found for the text.</summary>
    Task<OperationResult<GameBananaPage>> GetModsAsync(string text, int page);

    Task<OperationResult<GameBananaMod>> GetModAsync(int id);

    /// <summary>The preview picture, or <see langword="null"/> without one.</summary>
    Task<byte[]?> GetImageAsync(string url, CancellationToken token);

    Task<OperationResult> DownloadAsync(GameBananaFile file, string destination, IProgress<int> progress, CancellationToken token);
}

public sealed class GameBananaService(
    IApiCaller<IGameBananaApi> api,
    IHttpClientFactory clients,
    IFileSystem files,
    ILogger<GameBananaService> logger
) : IGameBananaService
{
    public const string ClientName = "GameBanana";

    /// <summary>Far above any mod for this game.</summary>
    private const long LargestDownload = 1_000_000_000;

    public Task<OperationResult<GameBananaPage>> GetModsAsync(string text, int page) =>
        // The search refuses fewer than three letters.
        text.Trim().Length < 3
            ? api.CallApiAsync(gameBanana => gameBanana.GetLatestAsync(IGameBananaApi.Game, page, 15))
            : api.CallApiAsync(gameBanana => gameBanana.SearchAsync(text.Trim(), IGameBananaApi.Game, page));

    public Task<OperationResult<GameBananaMod>> GetModAsync(int id) => api.CallApiAsync(gameBanana => gameBanana.GetModAsync(id));

    public async Task<byte[]?> GetImageAsync(string url, CancellationToken token)
    {
        if (!IsFromGameBanana(url))
            return null;
        try
        {
            using var client = clients.CreateClient(ClientName);
            return await client.GetByteArrayAsync(url, token);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            logger.LogDebug(ex, "No preview from {Url}", url);
            return null;
        }
    }

    public async Task<OperationResult> DownloadAsync(
        GameBananaFile file,
        string destination,
        IProgress<int> progress,
        CancellationToken token
    )
    {
        if (!IsFromGameBanana(file.DownloadUrl) || file.Size > LargestDownload)
            return Fail(t("mod_packs.my_stuff.error.download", new { error = file.DownloadUrl }));
        try
        {
            using var client = clients.CreateClient(ClientName);
            using var response = await client.GetAsync(file.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            var length = response.Content.Headers.ContentLength ?? file.Size;
            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = files.File.Create(destination))
            {
                var buffer = new byte[1 << 16];
                long done = 0;
                while (await input.ReadAsync(buffer, token) is > 0 and var read)
                {
                    done += read;
                    if (done > LargestDownload)
                        return Fail(t("mod_packs.my_stuff.error.download", new { error = file.Name }));
                    md5.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    if (length > 0)
                        progress.Report((int)Math.Min(100, done * 100 / length));
                }
            }
            // Only tells a broken download apart, both come from the same site.
            if (
                file.Md5 is { Length: > 0 } expected
                && !Convert.ToHexString(md5.GetHashAndReset()).Equals(expected, StringComparison.OrdinalIgnoreCase)
            )
                return Fail(t("mod_packs.my_stuff.error.damaged"));
            return Ok();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            return new OperationError { Message = t("mod_packs.my_stuff.error.download", new { error = ex.Message }), Exception = ex };
        }
    }

    private static bool IsFromGameBanana(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var address)
        && address.Scheme == Uri.UriSchemeHttps
        && (address.Host == "gamebanana.com" || address.Host.EndsWith(".gamebanana.com", StringComparison.Ordinal));
}
