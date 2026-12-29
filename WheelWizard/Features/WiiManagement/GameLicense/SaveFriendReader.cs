using System.IO.Abstractions;
using System.Text;
using Microsoft.Extensions.Logging;
using WheelWizard.Shared.Binary;

namespace WheelWizard.WiiManagement.GameLicense;

/// <summary>A friend added inside the game, with the name of their Mii once the game has seen it.</summary>
public sealed record SaveFriend(uint ProfileId, string Name, WfcServer Server = WfcServer.WiiLink);

/// <summary>The friends in the saves of the mods that play online.</summary>
public interface ISaveFriendReader
{
    /// <summary>The friends of every license, in every mod and region. Never changes the save.</summary>
    /// <summary>Those found on WiiLink.</summary>
    IReadOnlySet<uint> ReadProfileIds();

    /// <summary>The friends of every server, each once per server.</summary>
    IReadOnlyList<SaveFriend> ReadFriends();
}

public sealed class SaveFriendReader(IFileSystem fileSystem, IGameSaves saves, ILogger<SaveFriendReader> logger) : ISaveFriendReader
{
    private const int FriendCount = 30;
    private const int FriendsOffset = 0x56D0;
    private const int FriendSize = 0x1C0;

    // The Mii of a friend starts at 0x1A, its name two bytes further.
    private const int MiiNameOffset = 0x1C;
    private const int MiiNameLength = 20;

    public IReadOnlySet<uint> ReadProfileIds() =>
        ReadFriends().Where(friend => friend.Server == WfcServer.WiiLink).Select(friend => friend.ProfileId).ToHashSet();

    public IReadOnlyList<SaveFriend> ReadFriends() =>
        Enum.GetValues<WfcServer>().SelectMany(server => Read(saves.GetSaveFilePaths(server), server)).ToArray();

    private IEnumerable<SaveFriend> Read(IReadOnlyList<string> paths, WfcServer server)
    {
        var friends = new Dictionary<uint, string>();
        foreach (var path in paths)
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
        return friends.Select(friend => new SaveFriend(friend.Key, friend.Value.Length > 0 ? friend.Value : "Mii", server));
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

    private static void AddFriends(byte[] save, Dictionary<uint, string> friends)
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
                {
                    // Until the game has downloaded a friend's Mii, another license may already know the name.
                    var name = Encoding.BigEndianUnicode.GetString(save, entry + MiiNameOffset, MiiNameLength).Split('\0')[0].Trim();
                    if (!friends.TryGetValue(id, out var known) || known.Length == 0)
                        friends[id] = name;
                }
            }
        }
    }

    // The entry is in use, and has a friend code.
    private static bool IsFriendAdded(byte[] save, int entry) =>
        (BigEndianBinary.BufferToUint16(save, entry + 0x10) & 1) != 0
        && (BigEndianBinary.BufferToUint32(save, entry) | BigEndianBinary.BufferToUint32(save, entry + 4)) != 0;
}
