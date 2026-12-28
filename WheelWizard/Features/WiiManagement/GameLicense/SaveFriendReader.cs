using System.IO.Abstractions;
using Microsoft.Extensions.Logging;
using WheelWizard.Shared.Binary;

namespace WheelWizard.WiiManagement.GameLicense;

/// <summary>The friends in the saves of the mods that play on WiiLink.</summary>
public interface ISaveFriendReader
{
    /// <summary>The friends of every license, in every mod and region. Never changes the save.</summary>
    IReadOnlySet<uint> ReadProfileIds();
}

public sealed class SaveFriendReader(IFileSystem fileSystem, IGameSaves saves, ILogger<SaveFriendReader> logger) : ISaveFriendReader
{
    private const int FriendCount = 30;
    private const int FriendsOffset = 0x56D0;
    private const int FriendSize = 0x1C0;

    public IReadOnlySet<uint> ReadProfileIds()
    {
        var friends = new HashSet<uint>();
        foreach (var path in saves.GetWiiLinkSaveFilePaths())
        {
            try
            {
                if (fileSystem.File.Exists(path))
                    AddFriends(ReadShared(path), friends);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                logger.LogWarning(exception, "Could not read the friends in {Path}", path);
            }
        }
        return friends;
    }

    // The game may be running, and must stay able to save.
    private byte[] ReadShared(string path)
    {
        using var stream = fileSystem.FileStream.New(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length != GameLicenseSingletonService.RksysSize)
            return [];
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }

    private static void AddFriends(byte[] save, HashSet<uint> friends)
    {
        if (!save.AsSpan().StartsWith("RKSD0006"u8))
            return;
        for (var license = 0; license < GameLicenseSingletonService.MaxPlayerNum; license++)
        {
            var offset = GameLicenseSingletonService.RksysMagic.Length + license * GameLicenseSingletonService.RkpdSize;
            if (!save.AsSpan(offset).StartsWith("RKPD"u8))
                continue;
            for (var i = 0; i < FriendCount; i++)
            {
                var entry = offset + FriendsOffset + i * FriendSize;
                if (IsFriendAdded(save, entry) && BigEndianBinary.BufferToUint32(save, entry + 4) is > 0 and var id)
                    friends.Add(id);
            }
        }
    }

    // The entry is in use, and has a friend code.
    private static bool IsFriendAdded(byte[] save, int entry) =>
        (BigEndianBinary.BufferToUint16(save, entry + 0x10) & 1) != 0
        && (BigEndianBinary.BufferToUint32(save, entry) | BigEndianBinary.BufferToUint32(save, entry + 4)) != 0;
}
