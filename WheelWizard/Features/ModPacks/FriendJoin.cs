using System.Buffers.Binary;
using System.IO.Abstractions;
using WheelWizard.Models.Enums;
using WheelWizard.ModPacks.Domain;
using WheelWizard.Settings;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.FriendCodes;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks;

/// <summary>
/// An HNS Plus that can do this opens a license, goes online and enters a friend's room on its own. It reads who from
/// hnsjoin.dat next to its save, once. The friend has to be hosting, with Open Host on or having added the player back.
/// </summary>
public interface IFriendJoin
{
    /// <summary>Whether the installed version of the pack can do this.</summary>
    bool IsSupported(ModPack pack);

    /// <summary>Writes the request before the game starts, or takes away an earlier one when there is no host.</summary>
    OperationResult Prepare(ModPack pack, uint? hostProfileId);
}

public sealed class FriendJoin(IFileSystem fileSystem, IModPackSaves saves, ISaveFriendWriter friends, ISettingsManager settings)
    : IFriendJoin
{
    private const string HnsPlus = "hns-plus";
    private const string FileName = "hnsjoin.dat";

    // "HNJ1": license, the host's friend code and an FNV-1a of both, in 64 bytes.
    private const uint Magic = 0x484E4A31;
    private const int Length = 64;

    // Where a license keeps its own number online, 0 while it never was there.
    private const int ProfileOffset = 0x5C;

    private const MarioKartWiiEnums.Regions Region = MarioKartWiiEnums.Regions.Europe;

    public bool IsSupported(ModPack pack)
    {
        if (pack.Id != HnsPlus)
            return false;
        try
        {
            // The game's code names the file it looks for.
            var code = fileSystem.Path.Combine(pack.RootFolderPath, "hns", "hns", "HideNSeekP.bin");
            return fileSystem.File.Exists(code) && fileSystem.File.ReadAllBytes(code).AsSpan().IndexOf("hnsjoin.dat"u8) >= 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public OperationResult Prepare(ModPack pack, uint? hostProfileId)
    {
        if (!IsSupported(pack))
            return Ok();

        var folder = fileSystem.Path.Combine(saves.Prepare(pack).RootFolderPath, GameRegion.GetGameId(Region));
        var file = fileSystem.Path.Combine(folder, FileName);
        // A request the game never got to would otherwise send the player there next time.
        if (fileSystem.File.Exists(file))
            fileSystem.File.Delete(file);
        if (hostProfileId is not { } host)
            return Ok();

        var code = FriendCode.ProfileIdToFriendCode(host);
        // The game only enters the room of someone on its roster.
        var added = friends.Add(code.ToString("D12"), WfcServer.Bozo);
        if (added.IsFailure)
            return added.Error;

        var save = fileSystem.Path.Combine(folder, "rksys.dat");
        var license = QuickOnline.DefaultLicense(fileSystem, save, settings.Get<int>(settings.FOCUSED_USER));
        if (license == 0 || !WasOnline(save, license))
            return Fail(t("friends.no_license"));

        var request = new byte[Length];
        BinaryPrimitives.WriteUInt32BigEndian(request, Magic);
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(4), license);
        BinaryPrimitives.WriteUInt64BigEndian(request.AsSpan(8), code);
        var hash = 2166136261u;
        foreach (var value in request.AsSpan(0, 16))
            hash = unchecked((hash ^ value) * 16777619u);
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(16), hash);
        fileSystem.File.WriteAllBytes(file, request);
        return Ok();
    }

    private bool WasOnline(string save, byte license) =>
        BinaryPrimitives.ReadUInt32BigEndian(
            fileSystem
                .File.ReadAllBytes(save)
                .AsSpan(
                    GameLicenseSingletonService.RksysMagic.Length + (license - 1) * GameLicenseSingletonService.RkpdSize + ProfileOffset
                )
        ) != 0;
}
