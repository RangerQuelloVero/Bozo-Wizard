namespace WheelWizard.GitHub.Domain;

public class GithubAsset
{
    public required string BrowserDownloadUrl { get; set; }

    public required string Name { get; set; }

    public long Size { get; set; }

    /// <summary>Such as "sha256:…". Missing on old uploads.</summary>
    public string? Digest { get; set; }
}
