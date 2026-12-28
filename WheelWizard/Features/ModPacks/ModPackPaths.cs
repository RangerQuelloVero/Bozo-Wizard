using System.IO.Abstractions;
using WheelWizard.ApplicationData;

namespace WheelWizard.ModPacks;

public interface IModPackPaths
{
    string RootFolderPath { get; }
    string StagingFolderPath { get; }
    string LaunchJsonFilePath { get; }

    /// <summary>Apart from the packs, so a save survives an update and even deleting the pack.</summary>
    string SavesFolderPath { get; }
    string GetPackFolderPath(string id);

    /// <summary>Kept next to the pack instead of inside it, so the choices survive an update.</summary>
    string GetChoicesFilePath(string id);
}

public sealed class ModPackPaths(IApplicationDataLocation applicationData, IFileSystem fileSystem) : IModPackPaths
{
    public string RootFolderPath => fileSystem.Path.Combine(applicationData.DirectoryPath, "ModPacks");
    public string StagingFolderPath => fileSystem.Path.Combine(applicationData.DirectoryPath, "ModPacksTemp");
    public string LaunchJsonFilePath => fileSystem.Path.Combine(applicationData.DirectoryPath, "ModPack.json");
    public string SavesFolderPath => fileSystem.Path.Combine(applicationData.DirectoryPath, "ModPackSaves");

    public string GetPackFolderPath(string id) => fileSystem.Path.Combine(RootFolderPath, id);

    public string GetChoicesFilePath(string id) => fileSystem.Path.Combine(RootFolderPath, $"{id}.json");
}
