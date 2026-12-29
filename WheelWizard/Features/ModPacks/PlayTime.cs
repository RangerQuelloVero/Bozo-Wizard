using System.IO.Abstractions;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WheelWizard.ApplicationData;
using WheelWizard.ModPacks.Native;
using WheelWizard.ModPacks.Views;

namespace WheelWizard.ModPacks;

public sealed record PlayedMod(string Title, TimeSpan Time);

/// <param name="Favorite">The mod played the longest, with all its time.</param>
/// <param name="Last">The mod played last, with how long that one session was.</param>
public sealed record PlayTimeSummary(PlayedMod? Favorite, PlayedMod? Last);

/// <summary>
/// How long each mod has been played, on this computer and from this launcher. It can only be counted while the launcher
/// is open.
/// </summary>
public interface IPlayTime
{
    /// <summary>To be called every few seconds: adds the time since the last call to whatever is running.</summary>
    void Tick();

    PlayTimeSummary GetSummary();
}

public sealed class PlayTime(
    IFileSystem fileSystem,
    IApplicationDataLocation applicationData,
    IModPackLaunchService launch,
    IWiiCompiledService wiiCompiled,
    IModPackLibrary library,
    TimeProvider time,
    ILogger<PlayTime> logger
) : IPlayTime
{
    /// <summary>A longer gap is a computer that slept, not a game that was played.</summary>
    private static readonly TimeSpan LongestStep = TimeSpan.FromSeconds(30);

    private sealed class Stored
    {
        public Dictionary<string, double> Seconds { get; set; } = [];
        public string? LastId { get; set; }
        public double LastSeconds { get; set; }
    }

    private string? _runningId;
    private long _lastTick;

    private string FilePath => fileSystem.Path.Combine(applicationData.DirectoryPath, "playtime.json");

    public void Tick()
    {
        var running = launch.GetRunningPackId() ?? library.GetPacks().FirstOrDefault(pack => wiiCompiled.IsRunning(pack.Id))?.Id;
        var now = time.GetTimestamp();
        var step = time.GetElapsedTime(_lastTick, now);
        var continues = running != null && running == _runningId;
        var started = running != null && running != _runningId;
        _runningId = running;
        _lastTick = now;
        if (!continues && !started)
            return;

        var stored = Read();
        if (started)
        {
            stored.LastId = running;
            stored.LastSeconds = 0;
        }
        else if (step <= LongestStep)
        {
            stored.Seconds[running!] = stored.Seconds.GetValueOrDefault(running!) + step.TotalSeconds;
            stored.LastSeconds += step.TotalSeconds;
        }
        Write(stored);
    }

    public PlayTimeSummary GetSummary()
    {
        var stored = Read();
        var favorite = stored.Seconds.OrderByDescending(mod => mod.Value).FirstOrDefault();
        return new(
            favorite.Key == null ? null : new(Title(favorite.Key), TimeSpan.FromSeconds(favorite.Value)),
            stored.LastId == null ? null : new(Title(stored.LastId), TimeSpan.FromSeconds(stored.LastSeconds))
        );
    }

    private string Title(string id) =>
        id == ModPackItem.OriginalId
            ? t("mod_packs.original.title")
            : library.GetPacks().FirstOrDefault(pack => pack.Id == id)?.Title ?? NativeMod.Find(id)?.Title ?? id;

    private Stored Read()
    {
        try
        {
            return fileSystem.File.Exists(FilePath)
                ? JsonSerializer.Deserialize<Stored>(fileSystem.File.ReadAllText(FilePath)) ?? new()
                : new();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(exception, "Could not read {Path}", FilePath);
            return new();
        }
    }

    private void Write(Stored stored)
    {
        try
        {
            fileSystem.Directory.CreateDirectory(applicationData.DirectoryPath);
            fileSystem.File.WriteAllText(FilePath, JsonSerializer.Serialize(stored));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Could not write {Path}", FilePath);
        }
    }
}
