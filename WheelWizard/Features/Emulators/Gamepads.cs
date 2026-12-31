using SDL;
using static SDL.SDL3;

namespace WheelWizard.Emulators;

/// <summary>The kinds of controller that need a mapping of their own.</summary>
public enum GamepadLayout
{
    /// <summary>Each GameCube button takes the button at the same place.</summary>
    Positional,

    /// <summary>Nintendo controllers, where the letters printed on the buttons count.</summary>
    Nintendo,
}

/// <summary>A connected controller, with the name Dolphin gives it, such as "SDL/0/PS5 Controller".</summary>
public sealed record DetectedGamepad(string Name, string DolphinDevice, GamepadLayout Layout);

public interface IGamepadDetector
{
    /// <summary>The controllers that are connected now. Takes a moment, so not for the UI thread.</summary>
    OperationResult<IReadOnlyList<DetectedGamepad>> Detect();
}

/// <summary>Looks for controllers with SDL, as Dolphin does, so that their names are the same.</summary>
public sealed class SdlGamepadDetector : IGamepadDetector
{
    private static readonly Lock Gate = new();

    // The same as Dolphin sets before it looks for controllers; some of these change the names.
    private static readonly (string Name, string Value)[] Hints =
    [
        ("SDL_JOYSTICK_ENHANCED_REPORTS", "1"),
        ("SDL_JOYSTICK_WGI", "0"),
        ("SDL_JOYSTICK_HIDAPI_PS5_PLAYER_LED", "0"),
        ("SDL_JOYSTICK_DIRECTINPUT", "1"),
        ("SDL_JOYSTICK_HIDAPI_COMBINE_JOY_CONS", "1"),
        ("SDL_JOYSTICK_HIDAPI_VERTICAL_JOY_CONS", "0"),
    ];

    public OperationResult<IReadOnlyList<DetectedGamepad>> Detect()
    {
        lock (Gate)
        {
            try
            {
                return Ok<IReadOnlyList<DetectedGamepad>>(Read());
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
            {
                return Fail($"Could not look for controllers: {ex.Message}");
            }
        }
    }

    private static unsafe List<DetectedGamepad> Read()
    {
        foreach (var (name, value) in Hints)
            SDL_SetHint(name, value);
        if (!SDL_Init(SDL_InitFlags.SDL_INIT_GAMEPAD))
            throw new InvalidOperationException(SDL_GetError());
        try
        {
            // Some controllers show up a moment after the start.
            for (var attempt = 0; attempt < 5; attempt++)
            {
                SDL_UpdateJoysticks();
                Thread.Sleep(100);
            }

            var found = new List<DetectedGamepad>();
            // Dolphin numbers the controllers that have the same name.
            var seen = new Dictionary<string, int>();
            using var joysticks = SDL_GetJoysticks();
            if (joysticks is null)
                return found;
            for (var i = 0; i < joysticks.Count; i++)
            {
                var id = joysticks[i];
                var gamepad = SDL_IsGamepad(id) ? SDL_OpenGamepad(id) : null;
                var name = gamepad != null ? SDL_GetGamepadName(gamepad) : SDL_GetJoystickNameForID(id);
                name ??= "Unknown";
                var number = seen.GetValueOrDefault(name);
                seen[name] = number + 1;
                // Without SDL's gamepad mapping the buttons have no known place.
                if (gamepad == null)
                    continue;
                found.Add(Describe(name, number, SDL_GetJoystickPathForID(id), SDL_GetGamepadType(gamepad)));
                SDL_CloseGamepad(gamepad);
            }
            return found;
        }
        finally
        {
            SDL_Quit();
        }
    }

    private static DetectedGamepad Describe(string name, int number, string? path, SDL_GamepadType type)
    {
        // Xbox controllers and those that act like one keep Dolphin's own XInput, which works in every Dolphin.
        const string xinput = "XInput#";
        if (path?.StartsWith(xinput, StringComparison.Ordinal) == true && int.TryParse(path[xinput.Length..], out var slot))
            return new(name, $"XInput/{slot}/Gamepad", GamepadLayout.Positional);
        var nintendo =
            type is SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_PRO or SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_PAIR;
        return new(name, $"SDL/{number}/{name}", nintendo ? GamepadLayout.Nintendo : GamepadLayout.Positional);
    }
}
