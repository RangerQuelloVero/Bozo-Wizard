namespace WheelWizard.ModPacks.Domain;

/// <summary>An installed pack. Only one runs at a time, since packs replace the same parts of the game.</summary>
public sealed record ModPack(string Id, string RootFolderPath, string XmlFilePath, RiivolutionDocument Document)
{
    public string Title => Document.Title;
}
