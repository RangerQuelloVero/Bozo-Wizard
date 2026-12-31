using System.IO.Abstractions;
using WheelWizard.Dolphin.Paths;

namespace WheelWizard.Emulators;

/// <summary>The settings of Dolphin that the launcher changes in Dolphin's own files. Dolphin has to be closed.</summary>
public interface IDolphinTuning
{
    string? Get(string file, string section, string key);
    OperationResult Set(string file, string section, string key, string value);

    /// <summary>Makes a connected controller the GameCube controller of the first player.</summary>
    OperationResult MapController(DetectedGamepad controller);
}

public sealed class DolphinTuning(IDolphinPaths dolphinPaths, IFileSystem files) : IDolphinTuning
{
    private const string PadFile = "GCPadNew.ini";

    // Dolphin reads these letters as places (A is the bottom button), so on an Xbox, PlayStation or Steam controller each
    // GameCube button takes the one at the same place.
    private static readonly string[] PositionalButtons =
    [
        "Buttons/A = `Button A`",
        "Buttons/B = `Button B`",
        "Buttons/X = `Button X`",
        "Buttons/Y = `Button Y`",
    ];

    // On a Nintendo controller A is on the right: east, south, north and west keep the printed letters.
    private static readonly string[] NintendoButtons =
    [
        "Buttons/A = `Button E`",
        "Buttons/B = `Button S`",
        "Buttons/X = `Button N`",
        "Buttons/Y = `Button W`",
    ];

    // The rest is the same for every controller, with Z on the right bumper.
    private static readonly string[] CommonControls =
    [
        "Buttons/Z = `Shoulder R`",
        "Buttons/Start = `Start`",
        "Main Stick/Up = `Left Y+`",
        "Main Stick/Down = `Left Y-`",
        "Main Stick/Left = `Left X-`",
        "Main Stick/Right = `Left X+`",
        "C-Stick/Up = `Right Y+`",
        "C-Stick/Down = `Right Y-`",
        "C-Stick/Left = `Right X-`",
        "C-Stick/Right = `Right X+`",
        "Triggers/L = `Trigger L`",
        "Triggers/R = `Trigger R`",
        "Triggers/L-Analog = `Trigger L`",
        "Triggers/R-Analog = `Trigger R`",
        "D-Pad/Up = `Pad N`",
        "D-Pad/Down = `Pad S`",
        "D-Pad/Left = `Pad W`",
        "D-Pad/Right = `Pad E`",
        "Rumble/Motor = `Motor L` | `Motor R`",
    ];

    private string PathOf(string file) => files.Path.Combine(dolphinPaths.ConfigFolderPath, file);

    public string? Get(string file, string section, string key)
    {
        try
        {
            return IniText.Get(IniText.Read(files, PathOf(file)), section, key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public OperationResult Set(string file, string section, string key, string value) =>
        TryCatch(() =>
        {
            var lines = IniText.Read(files, PathOf(file));
            IniText.Set(lines, section, key, value);
            IniText.Write(files, PathOf(file), lines);
        });

    public OperationResult MapController(DetectedGamepad controller)
    {
        // Port 1 has to hold a controller for the mapping to count.
        var port = Set("Dolphin.ini", "Core", "SIDevice0", "6");
        if (port.IsFailure)
            return port;
        return TryCatch(() =>
        {
            var path = PathOf(PadFile);
            var backup = path + ".before-xbox";
            // Only the first time, so it stays what the player had made.
            if (files.File.Exists(path) && !files.File.Exists(backup))
                files.File.Copy(path, backup);
            var lines = IniText.Read(files, path);
            var buttons = controller.Layout == GamepadLayout.Nintendo ? NintendoButtons : PositionalButtons;
            IniText.ReplaceSection(lines, "GCPad1", [$"Device = {controller.DolphinDevice}", .. buttons, .. CommonControls]);
            IniText.Write(files, path, lines);
        });
    }
}
