using System.Buffers.Binary;
using System.IO.Abstractions;
using WheelWizard.ModPacks.Domain;

namespace WheelWizard.ModPacks.Online;

/// <summary>
/// Tells a mod which room to enter, in a file it reads when the game starts. A mod that can do this ships the file with
/// no room in it. The game looks for that room's host first and for anyone else once the time is up.
/// The format, big-endian: "FKWJ", the host's profile id (0 for no room), the seconds to keep looking, 20 empty bytes.
/// </summary>
public static class RoomChoice
{
    /// <summary>A room only lets people in once its race starts, so this covers the time its players take to pick a track.</summary>
    public const int SecondsToLook = 180;

    private const int FileLength = 32;
    private const uint Magic = 0x464B574A;

    public static bool IsSupported(IFileSystem fileSystem, ModPack pack)
    {
        if (GetFilePath(fileSystem, pack) is not { } path || !fileSystem.File.Exists(path))
            return false;
        using var stream = fileSystem.File.OpenRead(path);
        Span<byte> magic = stackalloc byte[4];
        return stream.Length == FileLength
            && stream.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false) == magic.Length
            && BinaryPrimitives.ReadUInt32BigEndian(magic) == Magic;
    }

    /// <param name="hostId">The profile id of the room's host, or null to let the game pick a room.</param>
    public static void Write(IFileSystem fileSystem, ModPack pack, uint? hostId)
    {
        var content = new byte[FileLength];
        BinaryPrimitives.WriteUInt32BigEndian(content, Magic);
        if (hostId is { } id)
        {
            BinaryPrimitives.WriteUInt32BigEndian(content.AsSpan(4), id);
            BinaryPrimitives.WriteUInt32BigEndian(content.AsSpan(8), SecondsToLook);
        }
        fileSystem.File.WriteAllBytes(GetFilePath(fileSystem, pack)!, content);
    }

    private static string? GetFilePath(IFileSystem fileSystem, ModPack pack) =>
        ModPackOnlineInfo.For(pack)?.RoomFilePath is { } path ? fileSystem.Path.Combine(pack.RootFolderPath, path) : null;
}
