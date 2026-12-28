using System.IO.Abstractions;
using WheelWizard.Shared.IO;
using WheelWizard.Shared.Platform;

namespace WheelWizard.ApplicationData;

public sealed class ApplicationDataDirectories
{
    /// <summary>A file with this name next to the program keeps everything in that folder.</summary>
    public const string PortableMarker = "portable-ww.txt";

    private const string FolderName = "BozoWizard";

    // Portable copies from before the launcher had its own name keep the folder they already have. Installed copies
    // never use it: there it belongs to Wheel Wizard.
    private const string OldPortableFolderName = "CT-MKWII";

    public string DefaultDirectoryPath { get; }
    public string OverrideFilePath { get; }
    public bool IsPortable { get; }

    public ApplicationDataDirectories(IFileSystem fileSystem, IRuntimeEnvironment environment)
    {
        var sandboxed = environment.IsFlatpakSandboxed(fileSystem);
        IsPortable = !sandboxed && fileSystem.File.Exists(PortableMarker);
        var baseDirectory = IsPortable ? string.Empty : environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var folderName = IsPortable && fileSystem.Directory.Exists(OldPortableFolderName) ? OldPortableFolderName : FolderName;
        DefaultDirectoryPath = fileSystem.Path.NormalizePath(fileSystem.Path.Combine(baseDirectory, folderName));
        OverrideFilePath = fileSystem.Path.Combine(baseDirectory, "bozowizard-appdata-location");
    }
}
