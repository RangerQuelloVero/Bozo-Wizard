using System.IO.Abstractions;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Shared.Binary;
using WheelWizard.Shared.IO;
using WheelWizard.Shared.Processes;
using WheelWizard.WiiManagement.FriendCodes;
using WheelWizard.WiiManagement.MiiManagement;

namespace WheelWizard.WiiManagement.GameLicense;

/// <summary>Changes the friend list inside the saves, the way the game does when a friend code is typed.</summary>
public interface ISaveFriendWriter
{
    /// <summary>Adds the friend to every license that has been online, in the mods of that server. Gives how many have them now.</summary>
    OperationResult<int> Add(string friendCode, bool ownServer);

    /// <summary>Takes the friend code out of every save.</summary>
    OperationResult Remove(IReadOnlyList<uint> profileIds);
}

public sealed class SaveFriendWriter(
    IFileSystem fileSystem,
    IGameSaves saves,
    IMiiDbService miis,
    IDolphinPaths dolphinPaths,
    IProcessLauncher processes
) : ISaveFriendWriter
{
    private const int FriendCount = 30;
    private const int FriendsOffset = 0x56D0;
    private const int FriendSize = 0x1C0;

    // The key or profile the online service works with, one for each friend slot.
    private const int TokensOffset = 0x8B50;
    private const int TokenSize = 0x0C;
    private const uint TokenTypeMask = 0x1800;
    private const uint TokenTypeFriendKey = 0x1000;

    // Bit 0: the slot is in use. Bit 1: the game still has to download the friend's Mii.
    private const ushort Added = 0x0001;
    private const ushort InfoPending = 0x0002;

    private const uint StartRating = 50;

    public OperationResult<int> Add(string friendCode, bool ownServer)
    {
        var digits = new string(friendCode.Where(char.IsAsciiDigit).ToArray());
        var profileId = FriendCode.FriendCodeToProfileId(digits);
        if (profileId == 0 || !ulong.TryParse(digits, out var code))
            return Fail(t("friends.code_invalid"));
        if (IsDolphinRunning())
            return Fail(t("friends.game_open"));

        var having = 0;
        var full = false;
        var paths = ownServer ? saves.GetOwnServerSaveFilePaths() : saves.GetWiiLinkSaveFilePaths();
        var result = Edit(
            paths,
            (save, license) =>
            {
                var own = BigEndianBinary.BufferToUint32(save, license + 0x5C);
                // A license that was never online has nobody to tell, and one's own code is nobody's friend.
                if (own == 0 || own == profileId)
                    return false;
                if (Slots(save, license).Any(slot => IsAdded(save, slot.Entry) && ProfileId(save, slot.Entry) == profileId))
                {
                    having++;
                    return false;
                }

                // The game shows this Mii until it has the friend's own, so the license's one stands in.
                var mii = miis.GetByAvatarId(BigEndianBinary.BufferToUint32(save, license + 0x28));
                if (mii.IsFailure)
                    return false;
                var block = MiiSerializer.Serialize(mii.Value);
                if (block.IsFailure)
                    return false;

                var free = Slots(save, license).FirstOrDefault(slot => IsFree(save, slot.Entry, slot.Token));
                if (free == default)
                {
                    full = true;
                    return false;
                }

                Write(save, free, code, profileId, block.Value);
                having++;
                return true;
            }
        );

        if (result.IsFailure)
            return result.Error;
        if (having > 0)
            return having;
        return Fail(t(full ? "friends.game_full" : "friends.no_license"));
    }

    public OperationResult Remove(IReadOnlyList<uint> profileIds)
    {
        if (IsDolphinRunning())
            return Fail(t("friends.game_open"));

        return Edit(
            [.. saves.GetWiiLinkSaveFilePaths(), .. saves.GetOwnServerSaveFilePaths()],
            (save, license) =>
            {
                var changed = false;
                foreach (var (entry, token, _) in Slots(save, license))
                {
                    if (!IsAdded(save, entry) || !profileIds.Contains(ProfileId(save, entry)))
                        continue;
                    save.AsSpan(entry, FriendSize).Clear();
                    save.AsSpan(token, TokenSize).Clear();
                    changed = true;
                }
                return changed;
            }
        );
    }

    private OperationResult Edit(IReadOnlyList<string> paths, Func<byte[], int, bool> change)
    {
        foreach (var path in paths)
        {
            var read = TryCatch(() => fileSystem.File.Exists(path) ? fileSystem.File.ReadAllBytes(path) : [], "Failed to load rksys.dat.");
            if (read.IsFailure)
                return read.Error;

            var save = read.Value;
            if (save.Length != GameLicenseSingletonService.RksysSize || !save.AsSpan().StartsWith("RKSD0006"u8))
                continue;

            var changed = false;
            for (var i = 0; i < GameLicenseSingletonService.MaxPlayerNum; i++)
            {
                var license = GameLicenseSingletonService.RksysMagic.Length + i * GameLicenseSingletonService.RkpdSize;
                if (save.AsSpan(license).StartsWith("RKPD"u8))
                    changed |= change(save, license);
            }
            if (!changed)
                continue;

            // The file as it was stays next to it, with .bak at the end.
            GameLicenseSingletonService.FixRksysCrc(save);
            var written = fileSystem.WriteAllBytesAtomic(path, save, "Failed to save rksys.dat.");
            if (written.IsFailure)
                return written;
        }

        return Ok();
    }

    private static IEnumerable<(int Entry, int Token, int Index)> Slots(byte[] save, int license) =>
        Enumerable.Range(0, FriendCount).Select(i => (license + FriendsOffset + i * FriendSize, license + TokensOffset + i * TokenSize, i));

    private static uint ProfileId(byte[] save, int entry) => BigEndianBinary.BufferToUint32(save, entry + 4);

    private static bool IsAdded(byte[] save, int entry) =>
        (BigEndianBinary.BufferToUint16(save, entry + 0x10) & Added) != 0
        && (BigEndianBinary.BufferToUint32(save, entry) | ProfileId(save, entry)) != 0;

    private static bool IsFree(byte[] save, int entry, int token) =>
        BigEndianBinary.BufferToUint32(save, entry) == 0
        && ProfileId(save, entry) == 0
        && (BigEndianBinary.BufferToUint16(save, entry + 0x10) & Added) == 0
        && !save.AsSpan(entry + 0x1A, MiiSerializer.MiiBlockSize).ContainsAnyExcept((byte)0)
        && (BigEndianBinary.BufferToUint32(save, token) & TokenTypeMask) == 0;

    private static void Write(byte[] save, (int Entry, int Token, int Index) slot, ulong code, uint profileId, byte[] mii)
    {
        save.AsSpan(slot.Entry, FriendSize).Clear();
        save.AsSpan(slot.Token, TokenSize).Clear();

        var checksum = (uint)(code >> 32);
        BigEndianBinary.WriteUInt32BigEndian(save, slot.Entry, checksum);
        BigEndianBinary.WriteUInt32BigEndian(save, slot.Entry + 4, profileId);
        BigEndianBinary.WriteUInt16BigEndian(save, slot.Entry + 0x10, Added | InfoPending);
        BigEndianBinary.WriteUInt16BigEndian(save, slot.Entry + 0x16, (ushort)StartRating);
        BigEndianBinary.WriteUInt16BigEndian(save, slot.Entry + 0x18, (ushort)StartRating);
        mii.CopyTo(save.AsSpan(slot.Entry + 0x1A));
        BigEndianBinary.WriteUInt16BigEndian(save, slot.Entry + 0x64, Crc.ComputeCrc16Ccitt(mii, 0, mii.Length));
        save[slot.Entry + 0x66] = (byte)slot.Index;

        BigEndianBinary.WriteUInt32BigEndian(save, slot.Token, TokenTypeFriendKey);
        BigEndianBinary.WriteUInt32BigEndian(save, slot.Token + 4, profileId);
        BigEndianBinary.WriteUInt32BigEndian(save, slot.Token + 8, checksum);
    }

    // A running game would write its own copy over the change.
    private bool IsDolphinRunning() =>
        new[] { "Dolphin", "dolphin-emu", fileSystem.Path.GetFileNameWithoutExtension(dolphinPaths.ExecutablePath) }
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Any(name => processes.GetProcessIds(name!).Count > 0);
}
