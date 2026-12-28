using System.IO.Abstractions;
using WheelWizard.ApplicationData;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Processes;

namespace WheelWizard.ProgramInstallation;

public enum ProgramKind
{
    /// <summary>Put in Windows by the installer, which also made its uninstaller.</summary>
    Installed,

    /// <summary>One file that keeps its data next to itself.</summary>
    Portable,

    /// <summary>A build from source, or a package of someone else. The launcher leaves its files alone.</summary>
    Unmanaged,
}

/// <summary>How this copy of Bozo Wizard got here, which decides how it is updated and removed.</summary>
public interface IProgramInstallation
{
    ProgramKind Kind { get; }

    /// <summary>The installer's uninstaller, for <see cref="ProgramKind.Installed"/>.</summary>
    string? UninstallerPath { get; }
}

public sealed class ProgramInstallation(IApplicationProcess application, IFileSystem files, IRuntimeEnvironment environment)
    : IProgramInstallation
{
    // Inno Setup's name for it.
    private const string UninstallerName = "unins000.exe";

    // Only builds that were not packed into one file have it.
    private const string LooseLibraryName = "WheelWizard.dll";

    public ProgramKind Kind =>
        !environment.IsWindows || Folder is not { } folder ? ProgramKind.Unmanaged
        : UninstallerPath != null ? ProgramKind.Installed
        : files.File.Exists(files.Path.Combine(folder, ApplicationDataDirectories.PortableMarker))
        && !files.File.Exists(files.Path.Combine(folder, LooseLibraryName))
            ? ProgramKind.Portable
        : ProgramKind.Unmanaged;

    public string? UninstallerPath =>
        environment.IsWindows && Folder is { } folder && files.Path.Combine(folder, UninstallerName) is var path && files.File.Exists(path)
            ? path
            : null;

    private string? Folder => files.Path.GetDirectoryName(application.ExecutablePath);
}
