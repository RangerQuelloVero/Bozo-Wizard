using System.IO.Abstractions;
using WheelWizard.Settings;

namespace WheelWizard.Emulators;

/// <summary>
/// Reads and changes single values of an ini or TOML file made of [sections], and leaves all other lines as they are.
/// </summary>
internal static class IniText
{
    public static List<string> Read(IFileSystem files, string path) =>
        files.File.Exists(path) ? files.File.ReadAllLines(path).ToList() : [];

    public static void Write(IFileSystem files, string path, IEnumerable<string> lines)
    {
        files.Directory.CreateDirectory(files.Path.GetDirectoryName(path)!);
        SettingsFile.WriteLines(files, path, lines);
    }

    public static string? Get(IReadOnlyList<string> lines, string section, string key)
    {
        var index = IndexOf(lines, section, key);
        return index < 0 ? null : lines[index][(lines[index].IndexOf('=') + 1)..].Trim();
    }

    public static void Set(List<string> lines, string section, string key, string value)
    {
        var line = $"{key} = {value}";
        var index = IndexOf(lines, section, key);
        if (index >= 0)
        {
            lines[index] = line;
            return;
        }
        var header = lines.FindIndex(text => text.Trim() == $"[{section}]");
        if (header < 0)
            lines.AddRange([$"[{section}]", line]);
        else
            lines.Insert(header + 1, line);
    }

    /// <summary>Takes out a section with all it holds, and puts these lines in its place.</summary>
    public static void ReplaceSection(List<string> lines, string section, IEnumerable<string> content)
    {
        var start = lines.FindIndex(text => text.Trim() == $"[{section}]");
        if (start >= 0)
        {
            var end = lines.FindIndex(start + 1, IsSection);
            lines.RemoveRange(start, (end < 0 ? lines.Count : end) - start);
        }
        lines.InsertRange(start < 0 ? lines.Count : start, content.Prepend($"[{section}]"));
    }

    private static bool IsSection(string line) => line.TrimStart().StartsWith('[');

    private static int IndexOf(IReadOnlyList<string> lines, string section, string key)
    {
        var inside = false;
        for (var i = 0; i < lines.Count; i++)
        {
            if (IsSection(lines[i]))
                inside = lines[i].Trim() == $"[{section}]";
            else if (inside && lines[i].IndexOf('=') is var equals and >= 0 && lines[i][..equals].Trim() == key)
                return i;
        }
        return -1;
    }
}
