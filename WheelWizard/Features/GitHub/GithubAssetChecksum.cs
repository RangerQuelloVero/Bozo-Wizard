using System.IO.Abstractions;
using System.Security.Cryptography;
using WheelWizard.GitHub.Domain;

namespace WheelWizard.GitHub;

/// <summary>Tells whether a download is what was published. GitHub computes the checksum when a file is uploaded.</summary>
public static class GithubAssetChecksum
{
    private const string Prefix = "sha256:";

    /// <summary>The checksum in hexadecimal, or null when GitHub has none.</summary>
    public static string? GetSha256(this GithubAsset asset) =>
        asset.Digest?.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) == true ? asset.Digest[Prefix.Length..] : null;

    public static bool HasSha256(this IFileSystem files, string file, string expected)
    {
        using var stream = files.File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream)).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }
}
