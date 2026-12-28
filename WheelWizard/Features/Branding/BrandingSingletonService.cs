using System.Reflection;

namespace WheelWizard.Branding;

/// <summary>
/// A service that provides branding information for the application.
/// </summary>
public interface IBrandingSingletonService
{
    /// <summary>
    /// The branding information for the application.
    /// </summary>
    Branding Branding { get; }
}

public class BrandingSingletonService : IBrandingSingletonService
{
    public Branding Branding { get; } =
        new()
        {
            DisplayName = "Bozo Wizard",
            Identifier = "BozoWizard",
            Version = string.Join('.', Assembly.GetExecutingAssembly().GetName().Version?.ToString().Split('.')[..3] ?? ["0.0.0"]),

            // The project this launcher is based on; its community and donation links are not ours to offer.
            RepositoryUrl = new($"https://github.com/{LauncherRepository.Owner}/{LauncherRepository.Name}"),
        };
}
