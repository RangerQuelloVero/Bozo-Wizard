using System.IO.Abstractions;
using System.Xml.Linq;

namespace WheelWizard.ModPacks;

/// <summary>
/// Gives a program made with WiiCompiled the "My Stuff" that Dolphin plays with, so what is added counts for both
/// and nothing has to be made again.
/// </summary>
public static class WiiCompiledMyStuff
{
    /// <summary>Programs made with MKW100 read any folder named by this.</summary>
    public const string Variable = "MKW100_MY_STUFF";

    /// <summary>What was copied into a folder of the program's own, so it can be taken out again.</summary>
    private const string CopiedFileName = ".bozo-mystuff";

    /// <summary>
    /// Makes a program that reads its own folder read it, if it does not: the ones made for Unhinged GP by
    /// Bozo Wizard 0.5 do not. The program reads this file when it starts, so nothing has to be compiled.
    /// </summary>
    /// <param name="xml">The Riivolution file next to the program.</param>
    public static void ReadOwnFolder(IFileSystem files, string xml)
    {
        const string folder = "/hns/My Stuff";
        if (!files.File.Exists(xml))
            return;
        var document = XDocument.Parse(files.File.ReadAllText(xml));
        var root = document.Root!;
        if (root.Descendants("folder").Any(element => (string?)element.Attribute("external") == folder))
            return;
        if (root.Descendants("option").FirstOrDefault(element => (string?)element.Attribute("name") == "My Stuff") is not { } option)
            return;

        const string patch = "mystuff";
        option.Add(new XElement("choice", new XAttribute("name", "Enabled"), new XElement("patch", new XAttribute("id", patch))));
        // 1-based, and what is on without anyone choosing.
        option.SetAttributeValue("default", option.Elements("choice").Count());
        root.Add(
            new XElement(
                "patch",
                new XAttribute("id", patch),
                new XElement("folder", new XAttribute("external", folder), new XAttribute("recursive", "false")),
                new XElement("folder", new XAttribute("external", folder), new XAttribute("disc", "/"))
            )
        );
        files.File.WriteAllText(xml, document.ToString());
    }

    /// <summary>
    /// Makes a program's own folder hold what the shared one does. Files the player put there by hand are left alone.
    /// </summary>
    /// <param name="source">The shared folder, or <see langword="null"/> while My Stuff is off.</param>
    public static void Mirror(IFileSystem files, string? source, string target)
    {
        var record = files.Path.Combine(target, CopiedFileName);
        var copied = files.File.Exists(record) ? files.File.ReadAllLines(record) : [];
        var shared =
            source != null && files.Directory.Exists(source)
                ? files
                    .Directory.GetFiles(source, "*", SearchOption.AllDirectories)
                    .Select(file => files.Path.GetRelativePath(source, file))
                    .ToArray()
                : [];
        if (copied.Length == 0 && shared.Length == 0)
            return;

        foreach (var gone in copied.Except(shared, StringComparer.OrdinalIgnoreCase))
            files.File.Delete(files.Path.Combine(target, gone));

        files.Directory.CreateDirectory(target);
        var now = new List<string>();
        foreach (var file in shared)
        {
            var from = files.Path.Combine(source!, file);
            var to = files.Path.Combine(target, file);
            if (files.File.Exists(to) && !copied.Contains(file, StringComparer.OrdinalIgnoreCase))
                continue;
            files.Directory.CreateDirectory(files.Path.GetDirectoryName(to)!);
            files.File.Copy(from, to, true);
            now.Add(file);
        }
        files.File.WriteAllLines(record, now);
    }
}
