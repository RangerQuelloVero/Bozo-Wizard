using System.Buffers.Binary;
using System.Globalization;
using System.IO.Abstractions;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.Discord;

/// <summary>Who the player of this PC is online, and the secret of an invite to their room.</summary>
internal static class DiscordRoom
{
    private const string SecretPrefix = "ugp:";

    // Where a license keeps its own number online, 0 while it never was there.
    private const int ProfileOffset = 0x5C;

    /// <summary>The numbers of the licenses in these saves.</summary>
    public static HashSet<uint> OwnProfiles(IFileSystem files, IEnumerable<string> saves)
    {
        HashSet<uint> ids = [];
        foreach (var save in saves)
        {
            if (!files.File.Exists(save))
                continue;
            var data = files.File.ReadAllBytes(save);
            if (data.Length != GameLicenseSingletonService.RksysSize)
                continue;
            for (var slot = 0; slot < GameLicenseSingletonService.MaxPlayerNum; slot++)
            {
                var start = GameLicenseSingletonService.RksysMagic.Length + slot * GameLicenseSingletonService.RkpdSize;
                if (!data.AsSpan(start, 4).SequenceEqual("RKPD"u8))
                    continue;
                if (BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(start + ProfileOffset)) is var id and not 0)
                    ids.Add(id);
            }
        }
        return ids;
    }

    public static string Secret(uint hostId) => SecretPrefix + hostId.ToString(CultureInfo.InvariantCulture);

    /// <summary>Whose room an invite leads to. It comes from outside, so anything but a number is refused.</summary>
    public static uint? HostOf(string secret) =>
        secret.StartsWith(SecretPrefix, StringComparison.Ordinal)
        && uint.TryParse(secret.AsSpan(SecretPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
        && id != 0
            ? id
            : null;
}
