using System.Diagnostics;
using System.IO.Abstractions;
using WheelWizard.Discord;
using WheelWizard.Emulators;
using WheelWizard.ModPacks.MyStuff;
using WheelWizard.ModPacks.Native;
using WheelWizard.Settings;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Processes;

namespace WheelWizard.ModPacks;

/// <summary>
/// Plays a mod as a program for this PC instead of in Dolphin. Such a program is made for one mod, and every mod can have
/// one. It is a game of its own: offline and with its own options, but with the Miis and the mod's save of Dolphin.
/// </summary>
public interface IWiiCompiledService
{
    /// <summary>Whether this PC can play with WiiCompiled at all. Which mod it is makes no difference.</summary>
    bool IsAvailable { get; }

    /// <summary>Whether the player wants WiiCompiled, on a PC that can do it.</summary>
    bool IsChosen { get; }
    void Choose(bool wiiCompiled);

    /// <summary>The name of the program, such as "FormulaKartWii.exe".</summary>
    string GetFileName(string modId);

    /// <summary>Whether the program can also come from MKW100 itself, instead of being made here.</summary>
    bool IsMadeElsewhere(string modId);

    /// <summary>The program, or null when it is not known where it is.</summary>
    string? FindGame(string modId);
    OperationResult SetGame(string modId, string filePath);
    OperationResult Launch(string modId);
    bool IsRunning(string modId);

    /// <summary>Brings the save of the mod up to date with what was played in the program, and the other way round.</summary>
    void SyncSave(string modId);

    /// <summary>The NAND the program of the mod plays with, or null while there is none.</summary>
    string? FindNand(string modId);
}

public sealed class WiiCompiledService(
    ISettingsManager settings,
    IFileSystem fileSystem,
    IRuntimeEnvironment environment,
    IProcessLauncher processes,
    IWiiCompiledBuilder builder,
    IWiiCompiledSaveSync saveSync,
    IModPackLibrary library,
    IMyStuffService myStuff,
    IWiiCompiledOptions options
) : IWiiCompiledService
{
    public bool IsAvailable => environment.IsWindows;

    public bool IsChosen => IsAvailable && settings.PLAY_WITH_WIICOMPILED.Get();

    public void Choose(bool wiiCompiled) => settings.PLAY_WITH_WIICOMPILED.Set(wiiCompiled);

    public string GetFileName(string modId) => fileSystem.Path.GetFileName(WiiCompiledGame.For(modId).Program);

    public bool IsMadeElsewhere(string modId) => WiiCompiledGame.For(modId).HasOwnRecipe;

    public string? FindGame(string modId)
    {
        var chosen = settings.WIICOMPILED_GAME.Get();
        if (IsGameOf(modId, chosen))
            return chosen;
        if (builder.FindGame(modId) is { } built)
            return built;
        if (!IsMadeElsewhere(modId))
            return null;
        // An MKW100 folder inside or next to the launcher's needs no choosing.
        return new[] { "mkw100", "../mkw100" }
            .Select(folder =>
                fileSystem.Path.GetFullPath(fileSystem.Path.Combine(AppContext.BaseDirectory, folder, WiiCompiledGame.For(modId).Program))
            )
            .FirstOrDefault(fileSystem.File.Exists);
    }

    public OperationResult SetGame(string modId, string filePath)
    {
        if (!IsGameOf(modId, filePath))
            return Fail(t("mod_packs.wiicompiled.wrong_file", new { file = GetFileName(modId) }));
        settings.WIICOMPILED_GAME.Set(filePath);
        return Ok();
    }

    // A program made for another mod would start that one.
    private bool IsGameOf(string modId, string filePath) =>
        fileSystem.Path.GetFileName(filePath).Equals(GetFileName(modId), StringComparison.OrdinalIgnoreCase)
        && fileSystem.File.Exists(filePath);

    public OperationResult Launch(string modId)
    {
        if (FindGame(modId) is not { } game)
            return Fail(t("mod_packs.wiicompiled.missing", new { file = GetFileName(modId) }));
        // Two at once would write the same save.
        if (IsRunning(modId))
            return Ok();
        return TryCatch(() =>
        {
            saveSync.Sync(modId, game);
            options.Apply(modId, game);
            // Retro Rewind shows its own presence, with invites to its rooms.
            if (DiscordApp.IsInCharge && !WiiCompiledGame.For(modId).IsOfficial)
                options.TurnOff(modId, game, "discord", "enabled");
            var start = new System.Diagnostics.ProcessStartInfo
            {
                FileName = game,
                // It reads its files from there.
                WorkingDirectory = fileSystem.Path.GetDirectoryName(game),
                UseShellExecute = false,
            };
            if (WiiCompiledGame.For(modId).LaunchArgument is { } argument)
                start.ArgumentList.Add(argument);
            ShareMyStuff(modId, game, start);
            processes.Start(start);
        });
    }

    private void ShareMyStuff(string modId, string game, System.Diagnostics.ProcessStartInfo start)
    {
        if (library.GetPacks().FirstOrDefault(pack => pack.Id == modId) is not { } pack || !myStuff.IsSupported(pack))
            return;
        if (myStuff.Refresh(pack) is { IsFailure: true } stuff)
            throw new InvalidOperationException(stuff.Error.Message);
        var shared = myStuff.GetActiveFolder(pack);
        if (WiiCompiledGame.For(modId).OwnMyStuffFolder is { } own)
        {
            var program = fileSystem.Path.GetDirectoryName(game)!;
            // HNS Plus on Pulsar has its folder elsewhere, and reads it by itself.
            var isPulsar = fileSystem.File.Exists(fileSystem.Path.Combine(program, HnsPulsar.ProgramXml));
            WiiCompiledMyStuff.Mirror(fileSystem, shared, fileSystem.Path.Combine(program, isPulsar ? HnsPulsar.MyStuffFolder : own));
            if (shared != null && !isPulsar)
                WiiCompiledMyStuff.ReadOwnFolder(fileSystem, fileSystem.Path.Combine(program, "hns", "hns.xml"));
        }
        // Off leaves the program with the folder it has by itself.
        else if (shared != null)
            start.Environment[WiiCompiledMyStuff.Variable] = shared;
    }

    public void SyncSave(string modId)
    {
        // While it runs, its save is still being written.
        if (FindGame(modId) is { } game && !IsRunning(modId))
            saveSync.Sync(modId, game);
    }

    public string? FindNand(string modId) => FindGame(modId) is { } game ? saveSync.FindNandOf(modId, game) : null;

    public bool IsRunning(string modId) =>
        IsAvailable && processes.GetProcessIds(fileSystem.Path.GetFileNameWithoutExtension(GetFileName(modId))).Count > 0;
}
