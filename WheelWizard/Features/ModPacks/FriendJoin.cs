using System.Buffers.Binary;
using System.IO.Abstractions;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Models.Enums;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Online;
using WheelWizard.Settings;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.FriendCodes;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks;

/// <summary>
/// An HNS Plus or Unhinged GP that can do this opens a license, goes online and enters a friend's room on its own. It
/// reads who once, from hnsjoin.dat next to its save or join.bin next to its settings. The friend has to be hosting,
/// with Open Host on or having added the player back.
/// </summary>
public interface IFriendJoin
{
    /// <summary>Whether the installed version of the pack can do this.</summary>
    bool IsSupported(ModPack pack);

    /// <summary>Writes the request before the game starts, or takes away an earlier one when there is no host.</summary>
    OperationResult Prepare(ModPack pack, uint? hostProfileId);
}

public sealed class FriendJoin(
    IFileSystem fileSystem,
    IModPackSaves saves,
    ISaveFriendWriter friends,
    ISettingsManager settings,
    IDolphinPaths dolphinPaths
) : IFriendJoin
{
    private const string HnsPlus = "hns-plus";
    private const string UnhingedGp = "unhingedgp";

    // A magic, the license, the host's friend code and an FNV-1a of those, in 64 bytes.
    private const uint HnsMagic = 0x484E4A31; // "HNJ1"
    private const uint UnhingedMagic = 0x55474A31; // "UGJ1"
    private const int Length = 64;

    // Where a license keeps its own number online, 0 while it never was there.
    private const int ProfileOffset = 0x5C;

    private const MarioKartWiiEnums.Regions Region = MarioKartWiiEnums.Regions.Europe;

    public bool IsSupported(ModPack pack)
    {
        if (pack.Id != HnsPlus && pack.Id != UnhingedGp)
            return false;
        try
        {
            // The game's code names the file it looks for.
            var (code, name) =
                pack.Id == HnsPlus
                    ? (fileSystem.Path.Combine(pack.RootFolderPath, "hns", "hns", "HideNSeekP.bin"), "hnsjoin.dat")
                    : (fileSystem.Path.Combine(pack.RootFolderPath, "UnhingedGP", "Binaries", "Code.pul"), "join.bin");
            return fileSystem.File.Exists(code)
                && fileSystem.File.ReadAllBytes(code).AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(name)) >= 0;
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
        // Where the game looks for it: HNS Plus next to its save, Unhinged GP in Dolphin's NAND, next to its settings.
        var file =
            pack.Id == HnsPlus
                ? fileSystem.Path.Combine(folder, "hnsjoin.dat")
                : fileSystem.Path.Combine(dolphinPaths.WiiFolderPath, "shared2", "Pulsar", "UnhingedGP", "join.bin");
        // A request the game never got to would otherwise send the player there next time.
        if (fileSystem.File.Exists(file))
            fileSystem.File.Delete(file);
        if (hostProfileId is not { } host)
            return Ok();

        var code = FriendCode.ProfileIdToFriendCode(host);
        // The game only enters the room of someone on its roster.
        var added = friends.Add(code.ToString("D12"), ModPackOnlineInfo.For(pack)!.Server);
        if (added.IsFailure)
            return added.Error;

        var save = fileSystem.Path.Combine(folder, "rksys.dat");
        var license = QuickOnline.DefaultLicense(fileSystem, save, settings.Get<int>(settings.FOCUSED_USER));
        if (license == 0 || !WasOnline(save, license))
            return Fail(t("friends.no_license"));

        var request = new byte[Length];
        BinaryPrimitives.WriteUInt32BigEndian(request, pack.Id == HnsPlus ? HnsMagic : UnhingedMagic);
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(4), license);
        BinaryPrimitives.WriteUInt64BigEndian(request.AsSpan(8), code);
        var hash = 2166136261u;
        foreach (var value in request.AsSpan(0, 16))
            hash = unchecked((hash ^ value) * 16777619u);
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(16), hash);
        fileSystem.Directory.CreateDirectory(fileSystem.Path.GetDirectoryName(file)!);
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
