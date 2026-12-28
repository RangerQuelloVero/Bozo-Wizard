using System.IO.Abstractions;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Models.Enums;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared.Binary;
using WheelWizard.Shared.IO;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Processes;
using WheelWizard.WiiManagement.FriendCodes;
using WheelWizard.WiiManagement.GameLicense.Domain;
using WheelWizard.WiiManagement.MiiManagement;
using WheelWizard.WiiManagement.MiiManagement.Domain.Mii;

namespace WheelWizard.WiiManagement.GameLicense;

// big big thanks to https://kazuki-4ys.github.io/web_apps/FaceThief/ for the JS implementation
// Also Refer to this documentation https://wiki.tockdom.com/wiki/Rksys.dat
public sealed record RegionLicense(MarioKartWiiEnums.Regions Region, int Slot, string Name, string FriendCode);

public interface IGameLicenseSingletonService
{
    /// <summary>
    /// Gets the currently loaded <see cref="Domain.LicenseCollection"/>.
    /// </summary>
    LicenseCollection LicenseCollection { get; }

    /// <summary>
    /// Loads the game data from the rksys.dat file.
    /// </summary>
    OperationResult LoadLicense();

    IReadOnlyList<RegionLicense> GetRegionLicenses();

    /// <summary>
    /// Retrieves the user data for a specific index.
    /// </summary>
    /// <param name="index">Index of user (1-3)</param>
    LicenseProfile GetUserData(int index);

    /// <summary>
    /// Gets the currently selected user.
    /// </summary>
    LicenseProfile ActiveUser { get; }

    /// <summary>
    /// Checks if any user is valid (i.e., has a non-empty friend code).
    /// </summary>
    bool HasAnyValidUsers { get; }

    /// <summary>
    /// Changes the name of a Mii for a specific user index.
    /// </summary>
    OperationResult ChangeMiiName(int userIndex, string newName);

    /// <summary>
    /// Changes the Mii for a specific user index.
    /// </summary>
    OperationResult ChangeMii(int userIndex, Mii? newMii);
}

public class GameLicenseSingletonService : IGameLicenseSingletonService
{
    private readonly IMiiDbService _miiService;
    private readonly IFileSystem _fileSystem;
    private readonly ISettingsManager _settingsManager;
    private readonly ISaveRegionService _saveRegions;
    private readonly IGameSaves _saves;
    private readonly IDolphinPaths _dolphinPaths;
    private readonly IProcessLauncher _processes;
    private readonly IRuntimeEnvironment _environment;
    private readonly IUnixProcessService _unixProcesses;
    private readonly ILogger<GameLicenseSingletonService> _logger;
    private LicenseCollection Licenses { get; }
    private byte[]? _rksysData;

    public GameLicenseSingletonService(
        IMiiDbService miiService,
        IFileSystem fileSystem,
        ISettingsManager settingsManager,
        ISaveRegionService saveRegions,
        IGameSaves saves,
        IDolphinPaths dolphinPaths,
        IProcessLauncher processes,
        IRuntimeEnvironment environment,
        IUnixProcessService unixProcesses,
        ILogger<GameLicenseSingletonService> logger
    )
    {
        _miiService = miiService;
        _fileSystem = fileSystem;
        _settingsManager = settingsManager;
        _saveRegions = saveRegions;
        _saves = saves;
        _dolphinPaths = dolphinPaths;
        _processes = processes;
        _environment = environment;
        _unixProcesses = unixProcesses;
        _logger = logger;
        Licenses = new();
    }

    internal const int RksysSize = 0x2BC000;
    internal const string RksysMagic = "RKSD0006";
    internal const int MaxPlayerNum = 4;
    internal const int RkpdSize = 0x8CC0;
    private const string RkpdMagic = "RKPD";
    private const int MiiSize = 0x4A;

    /// <summary>
    /// Returns the "focused" or currently active license/user as determined by the Settings, or the first license when
    /// the save in use has none in that slot: the setting is the same for every mod.
    /// </summary>
    public LicenseProfile ActiveUser
    {
        get
        {
            var focused = Licenses.Users[_settingsManager.Get<int>(_settingsManager.FOCUSED_USER)];
            return IsEmptySlot(focused) ? Licenses.Users.FirstOrDefault(user => !IsEmptySlot(user)) ?? focused : focused;
        }
    }

    private static bool IsEmptySlot(LicenseProfile user) => user.Mii?.Name.ToString() == SettingValues.NoLicense;

    public LicenseCollection LicenseCollection => Licenses;

    public LicenseProfile GetUserData(int index) => Licenses.Users[index];

    public bool HasAnyValidUsers => Licenses.Users.Any(user => user.FriendCode != "0000-0000-0000");

    // Read menu summaries without changing the active region or loaded save data.
    public IReadOnlyList<RegionLicense> GetRegionLicenses()
    {
        var result = new List<RegionLicense>();
        foreach (var region in Enum.GetValues<MarioKartWiiEnums.Regions>().Where(r => r != MarioKartWiiEnums.Regions.None))
        {
            try
            {
                var path = _saves.GetActiveSaveFilePath(region);
                if (!_fileSystem.File.Exists(path))
                    continue;
                var data = ReadShared(path);
                if (data.Length != RksysSize || Encoding.ASCII.GetString(data, 0, RksysMagic.Length) != RksysMagic)
                    continue;
                for (var slot = 0; slot < MaxPlayerNum; slot++)
                {
                    var offset = RksysMagic.Length + slot * RkpdSize;
                    if (Encoding.ASCII.GetString(data, offset, RkpdMagic.Length) != RkpdMagic)
                        continue;
                    var friendCode = FriendCode.GetFriendCode(data, offset + 0x5C);
                    if (string.IsNullOrEmpty(friendCode) || friendCode == "0000-0000-0000")
                        continue;
                    var mii = _miiService.GetByAvatarId(BigEndianBinary.BufferToUint32(data, offset + 0x28));
                    var name = mii.IsSuccess ? mii.Value.Name.ToString() : BigEndianBinary.GetUtf16String(data, offset + 0x14, 10);
                    result.Add(new(region, slot, name, friendCode));
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return result;
    }

    public OperationResult LoadLicense()
    {
        var loadSaveDataResult = ReadRksys();
        _rksysData = loadSaveDataResult.IsSuccess ? loadSaveDataResult.Value : null;
        if (_rksysData != null)
            return ParseUsers();

        // If the file was invalid or not found, create 4 dummy licenses
        Licenses.Users.Clear();
        for (var i = 0; i < MaxPlayerNum; i++)
            Licenses.Users.Add(CreateDummyLicense());
        return Ok();
    }

    private static LicenseProfile CreateDummyLicense()
    {
        var dummyLicense = new LicenseProfile
        {
            FriendCode = "0000-0000-0000",
            Mii = new() { Name = new MiiName(SettingValues.NoLicense) },
            Vr = 5000,
            Br = 5000,
            TotalRaceCount = 0,
            TotalWinCount = 0,
            RegionId = 10, // 10 => “unknown”
            Statistics = new(),
        };
        return dummyLicense;
    }

    private OperationResult ParseUsers()
    {
        Licenses.Users.Clear();
        if (_rksysData == null)
            return new ArgumentNullException(nameof(_rksysData));

        for (var i = 0; i < MaxPlayerNum; i++)
        {
            var rkpdOffset = RksysMagic.Length + i * RkpdSize;
            var rkpdCheck = Encoding.ASCII.GetString(_rksysData, rkpdOffset, RkpdMagic.Length) == RkpdMagic;
            if (!rkpdCheck)
            {
                Licenses.Users.Add(CreateDummyLicense());
                continue;
            }

            var user = ParseLicenseUser(rkpdOffset);
            if (user.IsFailure)
            {
                Licenses.Users.Add(CreateDummyLicense());
                continue;
            }
            Licenses.Users.Add(user.Value);
        }

        // Keep this here so we always have 4 users if the code above were to be changed
        while (Licenses.Users.Count < 4)
        {
            Licenses.Users.Add(CreateDummyLicense());
        }
        return Ok();
    }

    private OperationResult<LicenseProfile> ParseLicenseUser(int rkpdOffset)
    {
        if (_rksysData == null)
            return new ArgumentNullException(nameof(_rksysData));

        var friendCode = FriendCode.GetFriendCode(_rksysData, rkpdOffset + 0x5C);
        var miiDataResult = ParseMiiData(rkpdOffset);
        var miiToUse = miiDataResult.IsFailure ? new() : miiDataResult.Value;

        var statistics = StatisticsSerializer.ParseStatistics(_rksysData, rkpdOffset);

        var user = new LicenseProfile
        {
            Mii = miiToUse,
            FriendCode = friendCode,
            Vr = BigEndianBinary.BufferToUint16(_rksysData, rkpdOffset + 0xB0),
            Br = BigEndianBinary.BufferToUint16(_rksysData, rkpdOffset + 0xB2),
            TotalRaceCount = BigEndianBinary.BufferToUint32(_rksysData, rkpdOffset + 0xB4),
            TotalWinCount = BigEndianBinary.BufferToUint32(_rksysData, rkpdOffset + 0xDC),
            // Region is often found near offset 0x23308 + 0x3802 in RKGD. This code is a partial guess.
            // In practice, region might be read differently depending on your rksys layout.
            RegionId = BigEndianBinary.BufferToUint16(_rksysData, 0x23308 + 0x3802) / 4096,
            Statistics = statistics,
        };

        return user;
    }

    private OperationResult<Mii> ParseMiiData(int rkpdOffset)
    {
        //https://wiki.tockdom.com/wiki/Rksys.dat#DWC_User_Data
        if (_rksysData == null)
            return new ArgumentNullException(nameof(_rksysData));

        // licenseName is NOT always the same as mii name, could be useful
        var licenseName = BigEndianBinary.GetUtf16String(_rksysData, rkpdOffset + 0x14, 10);
        // id of mii
        var avatarId = BigEndianBinary.BufferToUint32(_rksysData, rkpdOffset + 0x28);
        // id of the actual system
        var clientId = BigEndianBinary.BufferToUint32(_rksysData, rkpdOffset + 0x2C);

        var rawMiiResult = _miiService.GetByAvatarId(avatarId);
        if (rawMiiResult.IsFailure)
            return new FormatException("Failed to parse mii data: " + rawMiiResult.Error.Message);

        return rawMiiResult.Value;
    }

    public OperationResult ChangeMii(int userIndex, Mii? newMii)
    {
        if (newMii is null)
            return Fail("Mii cannot be null.");
        if (userIndex is < 0 or >= MaxPlayerNum)
            return Fail(t("message_error.license.invalid"));

        var serialised = MiiSerializer.Serialize(newMii);
        if (serialised.IsFailure)
            return serialised.Error;

        var existing = _miiService.GetByAvatarId(newMii.MiiId);
        if (existing.IsFailure)
            return existing.Error;

        var fresh = ReloadForChange(userIndex);
        if (fresh.IsFailure)
            return fresh.Error;
        if (_rksysData is null)
            return Fail("Invalid or unloaded rksys.dat data.");

        var rkpdOffset = 0x08 + userIndex * RkpdSize;
        BigEndianBinary.WriteUInt32BigEndian(_rksysData, rkpdOffset + 0x28, newMii.MiiId); // Avatar ID

        var systemid = newMii.SystemId0 << 24 | newMii.SystemId1 << 16 | newMii.SystemId2 << 8 | newMii.SystemId3;

        BigEndianBinary.WriteUInt32BigEndian(_rksysData, rkpdOffset + 0x2C, (uint)systemid);

        var nameWrite = WriteLicenseNameToSaveData(userIndex, newMii.Name.ToString());
        if (nameWrite.IsFailure)
            return nameWrite.Error;

        var saveResult = SaveRksysToFile();
        if (saveResult.IsFailure)
            return saveResult.Error;

        Licenses.Users[userIndex].Mii = newMii;
        return Ok();
    }

    /// <summary>
    /// Reads the save again right before it is changed, since the game may have written to it after it was loaded, and
    /// refuses while Dolphin runs, which would write its own copy over the change.
    /// </summary>
    private OperationResult ReloadForChange(int userIndex)
    {
        if (IsDolphinRunning())
            return Fail(t("message_error.save_in_use.extra"));

        var friendCode = Licenses.Users.Count > userIndex ? Licenses.Users[userIndex].FriendCode : null;
        var loaded = LoadLicense();
        if (loaded.IsFailure)
            return loaded;
        if (_rksysData is null || Licenses.Users[userIndex].FriendCode != friendCode)
            return Fail(t("message_error.license.changed"));
        var offset = RksysMagic.Length + userIndex * RkpdSize;
        return Encoding.ASCII.GetString(_rksysData, offset, RkpdMagic.Length) == RkpdMagic ? Ok() : Fail(t("message_error.license.empty"));
    }

    private bool IsDolphinRunning()
    {
        try
        {
            var executable = _dolphinPaths.ExecutablePath;
            if (!_environment.IsWindows && ShellQuoting.TryUnquoteUnixArgument(executable, out var unquotedExecutable))
                executable = unquotedExecutable;
            var configuredName = _fileSystem.Path.GetFileNameWithoutExtension(executable);
            string[] processNames = _environment.IsLinux ? ["dolphin-emu", configuredName] : ["Dolphin", "dolphin-emu", configuredName];
            return processNames
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Any(name =>
                    _processes
                        .GetProcessIds(name)
                        .Any(processId =>
                            !_environment.IsLinux
                            || name.Equals("dolphin-emu", StringComparison.OrdinalIgnoreCase)
                            || IsConfiguredExecutable(processId, executable)
                        )
                );
        }
        catch (Exception e)
        {
            // Rather refuse the change than risk the game overwriting it.
            _logger.LogDebug(e, "Could not check whether Dolphin is running");
            return true;
        }
    }

    private bool IsConfiguredExecutable(int processId, string executable)
    {
        var runningExecutable = _processes.GetExecutablePath(processId);
        if (string.IsNullOrWhiteSpace(runningExecutable))
            throw new InvalidOperationException("The process executable is unavailable.");

        var resolution = _unixProcesses.Run(
            "/usr/bin/env",
            new[] { "realpath", "-e", "-z", "--", executable },
            out var resolvedPath,
            out _
        );
        if (resolution.IsFailure || resolution.Value != 0 || string.IsNullOrEmpty(resolvedPath))
            throw new IOException("The configured executable could not be resolved.");

        var configuredExecutable = resolvedPath.TrimEnd('\0');
        return _fileSystem
            .Path.GetFullPath(runningExecutable)
            .Equals(_fileSystem.Path.GetFullPath(configuredExecutable), StringComparison.Ordinal);
    }

    private OperationResult<byte[]> ReadRksys()
    {
        try
        {
            // Dolphin uses the save of the game's region, so follow the game file instead of letting the user pick.
            var currentRegion = _saveRegions.ResolveActiveRegion();
            if (currentRegion == MarioKartWiiEnums.Regions.None)
                return Fail("No valid regions found");

            var previousRegion = _settingsManager.Get<MarioKartWiiEnums.Regions>(_settingsManager.GAME_REGION);
            if (currentRegion != previousRegion)
            {
                _settingsManager.Set(_settingsManager.GAME_REGION, currentRegion);
                // The focused slot belonged to the other region's save.
                if (previousRegion != MarioKartWiiEnums.Regions.None)
                    _settingsManager.Set(_settingsManager.FOCUSED_USER, 0);
            }

            var path = RksysFilePath();
            if (!_fileSystem.File.Exists(path))
                return Fail("rksys.dat not found");
            var data = ReadShared(path);
            if (data.Length != RksysSize || Encoding.ASCII.GetString(data, 0, RksysMagic.Length) != RksysMagic)
                return Fail("rksys.dat is invalid");
            return data;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not read the save");
            return Fail("Failed to load rksys.dat");
        }
    }

    // The game may be running, and must stay able to save.
    private byte[] ReadShared(string path)
    {
        using var stream = _fileSystem.FileStream.New(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }

    /// <summary>
    /// Fixes the MKWii save file by recalculating and inserting the CRC32 at 0x27FFC.
    /// </summary>
    public static void FixRksysCrc(byte[] rksysData)
    {
        if (rksysData == null || rksysData.Length < RksysSize)
            throw new ArgumentException("Invalid rksys.dat data");

        var lengthToCrc = 0x27FFC;
        var newCrc = Crc.ComputeCrc32(rksysData, 0, lengthToCrc);

        // 2) Write CRC at offset 0x27FFC in big-endian.
        BigEndianBinary.WriteUInt32BigEndian(rksysData, 0x27FFC, newCrc);
    }

    public OperationResult ChangeMiiName(int userIndex, string? newName)
    {
        if (string.IsNullOrWhiteSpace(newName))
            return Fail(t("message_error.license.empty_name"));
        if (userIndex is < 0 or >= MaxPlayerNum)
            return Fail(t("message_error.license.invalid"));

        var fresh = ReloadForChange(userIndex);
        if (fresh.IsFailure)
            return fresh.Error;

        var user = Licenses.Users[userIndex];
        var miiIsEmptyOrNoName = IsNoNameOrEmptyMii(user);

        if (miiIsEmptyOrNoName)
            return Fail(t("message_error.license.no_mii"));

        if (user.Mii == null)
            return Fail(t("message_error.license.no_mii"));

        newName = Regex.Replace(newName, @"\s+", " ");

        // Basic checks
        if (newName.Length is > 10 or < 3)
            return Fail(t("helper_note.name_must_between"));

        if (newName.Length > 10)
            newName = newName.Substring(0, 10);
        var nameResult = MiiName.Create(newName);
        if (nameResult.IsFailure)
            return nameResult.Error;

        user.Mii.Name = nameResult.Value;
        var nameWrite = WriteLicenseNameToSaveData(userIndex, newName);
        if (nameWrite.IsFailure)
            return nameWrite.Error;
        var updated = _miiService.UpdateName(user.Mii.MiiId, newName);
        if (updated.IsFailure)
            return updated.Error;
        var rksysSaveResult = SaveRksysToFile();
        if (rksysSaveResult.IsFailure)
            return rksysSaveResult.Error;

        return Ok();
    }

    private bool IsNoNameOrEmptyMii(LicenseProfile user)
    {
        if (user?.Mii == null)
            return true;

        var name = user.Mii.Name;
        if (name.ToString() == "no name")
            return true;
        var raw = MiiSerializer.Serialize(user.Mii).Value;
        if (raw.Length != 74)
            return true; // Not valid
        if (raw.All(b => b == 0))
            return true;

        // Otherwise, it’s presumably valid
        return false;
    }

    private OperationResult WriteLicenseNameToSaveData(int userIndex, string newName)
    {
        if (_rksysData == null || _rksysData.Length < RksysSize)
            return Fail(t("message_error.license.save_invalid"));
        var rkpdOffset = 0x8 + userIndex * RkpdSize;
        var nameOffset = rkpdOffset + 0x14;
        var nameBytes = Encoding.BigEndianUnicode.GetBytes(newName);
        for (var i = 0; i < 20; i++)
            _rksysData[nameOffset + i] = 0;
        Array.Copy(nameBytes, 0, _rksysData, nameOffset, Math.Min(nameBytes.Length, 20));
        return Ok();
    }

    private OperationResult SaveRksysToFile()
    {
        if (_rksysData == null || !_settingsManager.PathsSetupCorrectly())
            return Fail(t("message_error.license.save_not_ready"));

        // Never write a save file with a wrong size, that would corrupt every license on it.
        if (_rksysData.Length != RksysSize)
            return Fail($"Refusing to save rksys.dat: expected {RksysSize} bytes but got {_rksysData.Length}.");

        FixRksysCrc(_rksysData);
        return _fileSystem.WriteAllBytesAtomic(RksysFilePath(), _rksysData, "Failed to save rksys.dat.");
    }

    private string RksysFilePath()
    {
        var region = _settingsManager.Get<MarioKartWiiEnums.Regions>(_settingsManager.GAME_REGION);
        return _saves.GetActiveSaveFilePath(region);
    }
}
