using System.Xml;
using System.Xml.Linq;

namespace WheelWizard.ModPacks.Domain;

/// <summary>One option a pack offers. <see cref="DefaultChoice"/> is 1-based, 0 means disabled (as Riivolution counts).</summary>
public sealed record RiivolutionOption(string Section, string Name, IReadOnlyList<string> Choices, int DefaultChoice)
{
    /// <summary>Identifies the option in saved choices.</summary>
    public string Key => $"{Section}/{Name}";
}

/// <summary>A choice that makes the game read a "My Stuff" folder.</summary>
/// <param name="Choice">1-based, as in the saved choices.</param>
/// <param name="Folder">From the root of the pack.</param>
/// <param name="MusicOnly">Only the music in it is read.</param>
/// <param name="BesideCode">It belongs to the pack itself, not to another one the pack can borrow from.</param>
public sealed record MyStuffFolder(string OptionKey, int Choice, string Folder, bool MusicOnly, bool BesideCode);

/// <summary>The part of a Riivolution XML the launcher needs: what can be chosen, and which folders the pack uses.</summary>
public sealed class RiivolutionDocument
{
    private const string SupportedGame = "RMC";
    private const string RiivolutionFolder = "riivolution";

    public required string Title { get; init; }
    public required IReadOnlyList<RiivolutionOption> Options { get; init; }
    public IReadOnlyList<MyStuffFolder> MyStuff { get; init; } = [];

    /// <summary>
    /// The top-level files and folders the patches refer to, or <see langword="null"/> when a path depends on the
    /// game's region and cannot be known here.
    /// </summary>
    public required IReadOnlySet<string>? TopLevelPaths { get; init; }

    public static OperationResult<RiivolutionDocument> Parse(Stream stream)
    {
        try
        {
            using var reader = XmlReader.Create(stream, new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XDocument.Load(reader).Root;
            if (root?.Name.LocalName != "wiidisc")
                return Fail(t("mod_packs.install_error.not_a_mod"));

            var game = (string?)root.Element("id")?.Attribute("game") ?? "";
            if (game.Length > 0 && !game.StartsWith(SupportedGame, StringComparison.OrdinalIgnoreCase))
                return Fail(t("mod_packs.install_error.other_game", new { game }));

            var options = new List<(XElement Element, string Section, string Name)>();
            foreach (var section in root.Elements("options").Elements("section"))
            foreach (var option in section.Elements("option"))
                options.Add((option, Attribute(section, "name"), Attribute(option, "name")));
            if (options.Count == 0)
                return Fail(t("mod_packs.install_error.no_options"));

            var main = FindMainOption(root, options.Select(option => option.Element).ToList());
            var parsed = options
                .Select(option =>
                {
                    var choices = option.Element.Elements("choice").Select(choice => Attribute(choice, "name")).ToArray();
                    var preset = (int?)option.Element.Attribute("default") ?? 0;
                    if (preset == 0 && option.Element == main)
                        preset = 1;
                    return new RiivolutionOption(
                        option.Section,
                        option.Name,
                        choices,
                        preset >= 0 && preset <= choices.Length ? preset : 0
                    );
                })
                .ToArray();

            var (_, mainSection, mainName) = options.First(option => option.Element == main);
            return Ok(
                new RiivolutionDocument
                {
                    // Several packs call their main option just "Pack"; the section carries the name then.
                    Title = mainName.Equals("Pack", StringComparison.OrdinalIgnoreCase) || mainName.Length == 0 ? mainSection : mainName,
                    Options = parsed,
                    TopLevelPaths = FindTopLevelPaths(root),
                    MyStuff = FindMyStuff(root, options),
                }
            );
        }
        catch (Exception ex) when (ex is XmlException or FormatException)
        {
            return new OperationError { Message = t("mod_packs.install_error.unreadable", new { error = ex.Message }), Exception = ex };
        }
    }

    /// <summary>
    /// The option that turns the mod on. Packs rarely enable it by default, as Riivolution users do that by hand.
    /// It is the one whose patch loads code from a file; without any, the first option.
    /// </summary>
    private static XElement FindMainOption(XElement root, IReadOnlyList<XElement> options)
    {
        var codePatches = root.Elements("patch")
            .Where(patch => patch.Elements("memory").Any(memory => memory.Attribute("valuefile") != null))
            .Select(patch => Attribute(patch, "id"))
            .ToHashSet();
        return options.FirstOrDefault(option =>
                option.Elements("choice").Elements("patch").Any(patch => codePatches.Contains(Attribute(patch, "id")))
            ) ?? options[0];
    }

    private static List<MyStuffFolder> FindMyStuff(XElement root, List<(XElement Element, string Section, string Name)> options)
    {
        var patches = root.Elements("patch").ToLookup(patch => Attribute(patch, "id"));
        var codeFolders = root.Elements("patch")
            .SelectMany(patch => patch.Elements("memory").Select(memory => (patch, file: (string?)memory.Attribute("valuefile"))))
            .Where(code => code.file != null)
            .Select(code => FirstFolder(Join(Join(Attribute(root, "root"), Attribute(code.patch, "root")), code.file!)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var found = new List<MyStuffFolder>();
        foreach (var (element, section, name) in options)
        foreach (var (choice, index) in element.Elements("choice").Select((choice, index) => (choice, index)))
        {
            var folders = choice
                .Elements("patch")
                .SelectMany(reference => patches[Attribute(reference, "id")])
                .SelectMany(patch =>
                    patch
                        .Elements("folder")
                        .Select(folder =>
                            (
                                Path: Join(Join(Attribute(root, "root"), Attribute(patch, "root")), Attribute(folder, "external"))
                                    .Trim('/'),
                                Disc: Attribute(folder, "disc")
                            )
                        )
                )
                .Where(folder => IsMyStuff(folder.Path))
                .ToArray();
            if (folders.Length == 0)
                continue;
            var path = folders[0].Path;
            found.Add(
                new(
                    $"{section}/{name}",
                    index + 1,
                    path,
                    folders.All(folder => folder.Disc.StartsWith("/sound", StringComparison.OrdinalIgnoreCase)),
                    codeFolders.Contains(FirstFolder(path))
                )
            );
        }
        return found;
    }

    private static string FirstFolder(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    private static bool IsMyStuff(string path) =>
        !path.Contains("{$", StringComparison.Ordinal)
        && !path.Split('/').Contains("..")
        && path.Split('/')[^1].Replace(" ", "").Equals("MyStuff", StringComparison.OrdinalIgnoreCase);

    private static HashSet<string>? FindTopLevelPaths(XElement root)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var patch in root.Elements("patch"))
        {
            // Relative paths start in the patch's root, which itself starts in the document's root.
            var patchRoot = Join(Attribute(root, "root"), Attribute(patch, "root"));
            foreach (var attribute in patch.Elements().Attributes().Where(a => a.Name.LocalName is "external" or "valuefile"))
            {
                var first = Join(patchRoot, attribute.Value).Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (first == null || first.Contains("{$", StringComparison.Ordinal))
                    return null;
                if (!first.Equals(RiivolutionFolder, StringComparison.OrdinalIgnoreCase))
                    paths.Add(first);
            }
        }
        return paths;
    }

    private static string Join(string parent, string path)
    {
        path = path.Replace('\\', '/');
        return path.StartsWith('/') ? path : $"{parent.TrimEnd('/')}/{path}";
    }

    private static string Attribute(XElement element, string name) => ((string?)element.Attribute(name) ?? "").Trim();
}
