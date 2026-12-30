using System.IO.Abstractions;
using System.Text.Json;
using WheelWizard.ApplicationData;
using WheelWizard.ModPacks;
using WheelWizard.Settings;

namespace WheelWizard.Emulators;

/// <summary>
/// The settings of the WiiCompiled programs, one choice for all mods. Each program keeps them in its own Config.toml,
/// the same ones its F10 menu changes. Values are TOML literals, such as true, 2.0 or "vulkan".
/// </summary>
public interface IWiiCompiledOptions
{
    /// <summary>What was chosen in the launcher, else what a program has, else null.</summary>
    string? Get(string section, string key);

    /// <summary>Remembers the choices and writes them into every program that is there.</summary>
    OperationResult Set(IReadOnlyCollection<(string Section, string Key, string Value)> values);

    /// <summary>
    /// Gives a program the choices it has nothing for yet, such as one that was just built. What was changed with F10
    /// stays.
    /// </summary>
    void Apply(string modId, string gameFile);

    /// <summary>Sets a switch to false in one program, whatever it was. Does nothing before its first start.</summary>
    void TurnOff(string modId, string gameFile, string section, string key);
}

public sealed class WiiCompiledOptions(
    IApplicationDataLocation data,
    IFileSystem files,
    IWiiCompiledBuilder builder,
    ISettingsManager settings
) : IWiiCompiledOptions
{
    private string ChoicesFile => files.Path.Combine(data.DirectoryPath, "wiicompiled-settings.json");

    public string? Get(string section, string key)
    {
        if (Choices().TryGetValue($"{section}.{key}", out var chosen))
            return chosen;
        try
        {
            return Configs()
                .Select(config => IniText.Get(IniText.Read(files, config), section, key))
                .FirstOrDefault(value => value != null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public OperationResult Set(IReadOnlyCollection<(string Section, string Key, string Value)> values) =>
        TryCatch(() =>
        {
            var choices = Choices();
            foreach (var (section, key, value) in values)
                choices[$"{section}.{key}"] = value;
            files.Directory.CreateDirectory(data.DirectoryPath);
            SettingsFile.Write(files, ChoicesFile, JsonSerializer.Serialize(choices));
            foreach (var config in Configs())
            {
                var lines = IniText.Read(files, config);
                foreach (var (section, key, value) in values)
                    IniText.Set(lines, section, key, value);
                IniText.Write(files, config, lines);
            }
        });

    public void Apply(string modId, string gameFile)
    {
        var config = ConfigOf(modId, gameFile);
        var choices = Choices();
        // A program writes its first config itself, with the paths it needs.
        if (choices.Count == 0 || !files.File.Exists(config))
            return;
        var lines = IniText.Read(files, config);
        var missing = choices
            .Select(choice => (Name: choice.Key.Split('.', 2), choice.Value))
            .Where(choice => choice.Name.Length == 2 && IniText.Get(lines, choice.Name[0], choice.Name[1]) == null)
            .ToArray();
        if (missing.Length == 0)
            return;
        foreach (var (name, value) in missing)
            IniText.Set(lines, name[0], name[1], value);
        IniText.Write(files, config, lines);
    }

    public void TurnOff(string modId, string gameFile, string section, string key)
    {
        var config = ConfigOf(modId, gameFile);
        if (!files.File.Exists(config))
            return;
        var lines = IniText.Read(files, config);
        if (IniText.Get(lines, section, key) == "false")
            return;
        IniText.Set(lines, section, key, "false");
        IniText.Write(files, config, lines);
    }

    private Dictionary<string, string> Choices()
    {
        try
        {
            return files.File.Exists(ChoicesFile)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(files.File.ReadAllText(ChoicesFile)) ?? []
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private IEnumerable<string> Configs()
    {
        var chosen = settings.WIICOMPILED_GAME.Get();
        var programs = builder
            .GetBuiltMods()
            .Select(id => (Id: id, Game: builder.FindGame(id)))
            // FKW's program can also be one made outside the launcher.
            .Append((Id: "fkw", Game: files.File.Exists(chosen) ? chosen : null));
        return programs
            .Where(program => program.Game != null)
            .Select(program => ConfigOf(program.Id, program.Game!))
            .Where(files.File.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private string ConfigOf(string modId, string gameFile)
    {
        var folder = files.Path.GetDirectoryName(gameFile)!;
        // The official setup keeps the settings one level above the program.
        if (WiiCompiledGame.For(modId).IsOfficial)
            folder = files.Path.GetDirectoryName(folder)!;
        return files.Path.Combine(folder, "UserData", "Config.toml");
    }
}
