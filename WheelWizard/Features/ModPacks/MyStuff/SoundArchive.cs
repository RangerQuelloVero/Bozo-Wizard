using System.Buffers.Binary;
using System.Text;

namespace WheelWizard.ModPacks.MyStuff;

/// <summary>
/// The sounds of the game (a BRSAR file). The voices of a character are groups in it, each a sound list
/// (<c>.brwsd</c>) and sometimes an instrument bank (<c>.brbnk</c>) with their recordings.
/// </summary>
public static class SoundArchive
{
    private const string VoicePrefix = "GRP_VO_";

    private sealed record Item(int At, uint FileId, int Offset, int Size, int WaveOffset, int WaveSize);

    private sealed record Group(string Name, int At, int Offset, int WaveOffset, IReadOnlyList<Item> Items);

    /// <summary>A loose sound file cut into what goes among the headers and what goes among the recordings.</summary>
    private sealed record Sound(byte[] Header, byte[] Wave);

    /// <summary>
    /// Puts other voices in. <paramref name="find"/> gets the name a loose file would have, like
    /// <c>GRP_VO_DK_PC.brwsd</c>, and gives its content, or <see langword="null"/> to keep the original.
    /// </summary>
    /// <remarks>
    /// The changed groups go to the end of the file, so nothing else moves.
    /// </remarks>
    /// <returns>The new archive, or <see langword="null"/> when nothing changed.</returns>
    public static byte[]? Replace(byte[] archive, Func<string, byte[]?> find)
    {
        if (archive.Length < 64 || !archive.AsSpan(0, 4).SequenceEqual("RSAR"u8))
            throw new InvalidDataException("Not a sound archive.");

        int symbols = Read(archive, 16) + 8,
            info = Read(archive, 24) + 8,
            data = Read(archive, 32);
        var strings = symbols + Read(archive, symbols);

        string Name(int index)
        {
            var at = symbols + Read(archive, strings + 4 + index * 4);
            return Encoding.ASCII.GetString(archive, at, Array.IndexOf(archive, (byte)0, at) - at);
        }

        // A list in this format: how many, then for each a type and where it is.
        int[] List(int at) => Enumerable.Range(0, Read(archive, at)).Select(i => info + Read(archive, at + 8 + i * 8)).ToArray();

        var fileRecords = List(info + Read(archive, info + 3 * 8 + 4));
        var groups = List(info + Read(archive, info + 4 * 8 + 4))
            .Select(at =>
            {
                var name = Read(archive, at);
                var items = List(info + Read(archive, at + 36))
                    .Select(item => new Item(
                        item,
                        (uint)Read(archive, item),
                        Read(archive, item + 4),
                        Read(archive, item + 8),
                        Read(archive, item + 12),
                        Read(archive, item + 16)
                    ))
                    .ToArray();
                return new Group(name < 0 ? "" : Name(name), at, Read(archive, at + 16), Read(archive, at + 24), items);
            })
            .ToArray();

        var replaced = new Dictionary<uint, Sound>();
        foreach (var group in groups.Where(group => group.Name.StartsWith(VoicePrefix, StringComparison.Ordinal)))
        foreach (var item in group.Items)
        {
            var magic = Encoding.ASCII.GetString(archive, group.Offset + item.Offset, 4);
            var extension =
                magic == "RWSD" ? ".brwsd"
                : magic == "RBNK" ? ".brbnk"
                : null;
            if (extension != null && find(group.Name + extension) is { } loose && Split(loose, magic) is { } sound)
                replaced[item.FileId] = sound;
        }
        if (replaced.Count == 0)
            return null;

        using var output = new MemoryStream();
        output.Write(archive);
        var changes = new List<(int At, int Value)>();
        foreach (var group in groups.Where(group => group.Items.Any(item => replaced.ContainsKey(item.FileId))))
        {
            int Append(Func<Item, ReadOnlyMemory<byte>> content, int field)
            {
                Pad(output);
                var start = (int)output.Length;
                foreach (var item in group.Items)
                {
                    var offset = (int)output.Length - start;
                    output.Write(content(item).Span);
                    Pad(output);
                    changes.Add((item.At + field, offset));
                    changes.Add((item.At + field + 4, (int)output.Length - start - offset));
                }
                return start;
            }

            var headers = Append(
                item =>
                    replaced.TryGetValue(item.FileId, out var sound)
                        ? sound.Header
                        : archive.AsMemory(group.Offset + item.Offset, item.Size),
                4
            );
            changes.Add((group.At + 16, headers));
            changes.Add((group.At + 20, (int)output.Length - headers));
            var waves = Append(
                item =>
                    replaced.TryGetValue(item.FileId, out var sound)
                        ? sound.Wave
                        : archive.AsMemory(group.WaveOffset + item.WaveOffset, item.WaveSize),
                12
            );
            changes.Add((group.At + 24, waves));
            changes.Add((group.At + 28, (int)output.Length - waves));
        }

        foreach (var (id, sound) in replaced)
        {
            changes.Add((fileRecords[id], Align(sound.Header.Length)));
            changes.Add((fileRecords[id] + 4, Align(sound.Wave.Length)));
        }
        var length = (int)output.Length;
        changes.Add((8, length));
        changes.Add((36, length - data));
        changes.Add((data + 4, length - data));

        var result = output.ToArray();
        foreach (var (at, value) in changes)
            BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(at), value);
        return result;
    }

    /// <summary>A loose file is the header, sometimes a block of names, then the recordings.</summary>
    private static Sound? Split(byte[] loose, string magic)
    {
        if (loose.Length < 16 || Encoding.ASCII.GetString(loose, 0, 4) != magic)
            return null;
        var header = Read(loose, 8);
        if (header <= 0 || header > loose.Length)
            return null;
        var wave = header;
        if (wave + 8 <= loose.Length && loose.AsSpan(wave, 4).SequenceEqual("LABL"u8))
            wave += Read(loose, wave + 4);
        return wave >= header && wave <= loose.Length ? new(loose[..header], loose[wave..]) : null;
    }

    private static int Align(int value) => (value + 31) & ~31;

    private static void Pad(MemoryStream output) => output.SetLength(output.Position = Align((int)output.Length));

    private static int Read(byte[] data, int at) => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(at));
}
