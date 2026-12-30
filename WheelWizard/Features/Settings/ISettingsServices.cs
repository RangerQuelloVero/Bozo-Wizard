using WheelWizard.Models.Enums;
using WheelWizard.Settings.Types;

namespace WheelWizard.Settings;

public interface IWhWzSettingManager
{
    void RegisterSetting(IWhWzSetting setting);
    void SaveSettings(string configPath, IWhWzSetting invokingSetting);
    void LoadSettings(string configPath);

    /// <summary>The settings file exists but could not be read, so what the user had in it is unknown (and it is left untouched).</summary>
    bool HadLoadError { get; }
}

public interface IDolphinSettingManager
{
    void RegisterSetting(IDolphinSetting setting);
    void SaveSettings(string configDirectory, IDolphinSetting invokingSetting);
    void ReloadSettings(string configDirectory);
    void LoadSettings(string configDirectory);
}

public interface ISettingsProperties
{
    Setting<string> USER_FOLDER_PATH { get; }
    Setting<string> DOLPHIN_LOCATION { get; }
    Setting<string> GAME_LOCATION { get; }
    Setting<bool> DOLPHIN_MANAGED { get; }
    Setting<bool> ONBOARDING_COMPLETED { get; }
    Setting<bool> ONBOARDING_STARTED { get; }
    Setting<bool> FORCE_WIIMOTE { get; }
    Setting<bool> LAUNCH_WITH_DOLPHIN { get; }
    Setting<int> FOCUSED_USER { get; }
    Setting<bool> ENABLE_ANIMATIONS { get; }
    Setting<bool> DARK_THEME { get; }

    /// <summary>Whether Discord shows what is being played.</summary>
    Setting<bool> DISCORD_PRESENCE { get; }

    Setting<bool> LOADING_MIIS { get; }

    /// <summary>Santa hats, snow and lights in December.</summary>
    Setting<bool> CHRISTMAS_DECORATIONS { get; }

    /// <summary>Whether the Mii editor shows the Santa hat too (only matters with <see cref="CHRISTMAS_DECORATIONS"/> on).</summary>
    Setting<bool> MII_EDITOR_HAT { get; }

    /// <summary>The mod the launcher opens with.</summary>
    Setting<string> SELECTED_MOD_PACK { get; }
    Setting<bool> PLAY_WITH_WIICOMPILED { get; }
    Setting<string> WIICOMPILED_GAME { get; }
    Setting<double> SAVED_WINDOW_SCALE { get; }
    Setting<MarioKartWiiEnums.Regions> GAME_REGION { get; }
    Setting<string> WW_LANGUAGE { get; }
    Setting<string> NAND_ROOT_PATH { get; }
    Setting<string> LOAD_PATH { get; }
    Setting<bool> VSYNC { get; }
    Setting<int> INTERNAL_RESOLUTION { get; }
    Setting<bool> SHOW_FPS { get; }
    Setting<string> GFX_BACKEND { get; }
    Setting<string> MACADDRESS { get; }
    Setting<double> WINDOW_SCALE { get; }
    Setting<bool> RECOMMENDED_SETTINGS { get; }
}

public interface ISettingsManager : ISettingsProperties
{
    OperationResult<SettingsValidationReport> ValidateCorePathSettings();

    T Get<T>(Setting<T> setting);
    bool Set<T>(Setting<T> setting, T value, bool skipSave = false);
    bool PathsSetupCorrectly();

    /// <summary>The settings file exists but could not be read; every setting is at its default and says nothing about the user.</summary>
    bool SettingsFileUnreadable { get; }

    void LoadSettings();
}

public interface ISettingsStartupInitializer
{
    void Initialize();
}

public interface ISettingsLocalizationService
{
    void Initialize();
    void ApplyCurrentLanguage();
}
