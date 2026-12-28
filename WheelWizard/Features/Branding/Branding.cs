namespace WheelWizard.Branding;

/// <summary>
/// Represents the branding information for the application.
/// </summary>
public class Branding
{
    /// <summary>
    /// The display name of the application.
    /// </summary>
    public required string DisplayName { get; init; }

    /// <summary>
    /// The technical identifier for the application.
    /// </summary>
    public required string Identifier { get; init; }

    /// <summary>
    /// The version of the application.
    /// </summary>
    public required string Version { get; init; }

    /// <summary>
    /// The repository of the project this launcher is based on.
    /// </summary>
    public required Uri RepositoryUrl { get; init; }
}
