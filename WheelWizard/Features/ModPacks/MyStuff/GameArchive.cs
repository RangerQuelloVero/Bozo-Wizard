using System.Buffers.Binary;
using System.Text;
using SkiaSharp;

namespace WheelWizard.ModPacks.MyStuff;

/// <summary>
/// The formats of the game that the parts of a skin go into: Yaz0 compression, U8 archives and TPL pictures.
/// </summary>
public static class GameArchive
{
    private const int HeaderSize = 16;
    private const int Window = 0x1000;
    private const int LongestRun = 0x111;
    private const int ShortestRun = 3;
    private const uint U8Magic = 0x55AA382D;
    private const uint TplMagic = 0x0020AF30;
    private const uint Rgb5A3 = 5;

    public static byte[] Decompress(byte[] data)
    {
        if (data.Length < HeaderSize || !data.AsSpan(0, 4).SequenceEqual("Yaz0"u8))
            return data;

        var output = new byte[Read(data, 4)];
        int from = HeaderSize,
            to = 0,
            code = 0,
            bits = 0;
        while (to < output.Length)
        {
            if (bits == 0)
            {
                code = data[from++];
                bits = 8;
            }
            if ((code & 0x80) != 0)
                output[to++] = data[from++];
            else
            {
                int first = data[from++],
                    second = data[from++];
                var distance = (((first & 0xF) << 8) | second) + 1;
                var length = first >> 4;
                length = length == 0 ? data[from++] + 0x12 : length + 2;
                for (var i = 0; i < length && to < output.Length; i++, to++)
                    output[to] = output[to - distance];
            }
            code <<= 1;
            bits--;
        }
        return output;
    }

    public static byte[] Compress(byte[] data)
    {
        var output = new List<byte>(data.Length / 2 + HeaderSize);
        output.AddRange("Yaz0"u8.ToArray());
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(size, (uint)data.Length);
        output.AddRange(size.ToArray());
        output.AddRange(new byte[8]);

        // The last place every three bytes were seen at, and for every place the one before it.
        var last = new int[1 << 15];
        var previous = new int[data.Length];
        Array.Fill(last, -1);

        void Remember(int at)
        {
            if (at + ShortestRun > data.Length)
                return;
            var hash = Hash(data, at);
            previous[at] = last[hash];
            last[hash] = at;
        }

        var position = 0;
        while (position < data.Length)
        {
            var codeAt = output.Count;
            output.Add(0);
            for (var bit = 0; bit < 8 && position < data.Length; bit++)
            {
                var (length, distance) = FindRun(data, position, last, previous);
                if (length < ShortestRun)
                {
                    output[codeAt] |= (byte)(0x80 >> bit);
                    output.Add(data[position]);
                    Remember(position++);
                    continue;
                }

                var back = distance - 1;
                if (length >= 0x12)
                {
                    output.Add((byte)(back >> 8));
                    output.Add((byte)back);
                    output.Add((byte)(length - 0x12));
                }
                else
                {
                    output.Add((byte)(((length - 2) << 4) | (back >> 8)));
                    output.Add((byte)back);
                }
                for (var i = 0; i < length; i++)
                    Remember(position++);
            }
        }
        return output.ToArray();
    }

    private static int Hash(byte[] data, int at) => ((data[at] << 10) ^ (data[at + 1] << 5) ^ data[at + 2]) & 0x7FFF;

    private static (int Length, int Distance) FindRun(byte[] data, int position, int[] last, int[] previous)
    {
        if (position + ShortestRun > data.Length)
            return (0, 0);
        int best = 0,
            distance = 0,
            tries = 64;
        var longest = Math.Min(LongestRun, data.Length - position);
        for (var at = last[Hash(data, position)]; at >= 0 && position - at <= Window && tries > 0; at = previous[at], tries--)
        {
            var length = 0;
            while (length < longest && data[at + length] == data[position + length])
                length++;
            if (length <= best)
                continue;
            best = length;
            distance = position - at;
            if (length == longest)
                break;
        }
        return (best, distance);
    }

    /// <summary>
    /// Changes files of an uncompressed U8 archive. <paramref name="change"/> gets the name and the content of each
    /// file and gives the new content, or <see langword="null"/> to leave it.
    /// </summary>
    /// <returns>The new archive, or <see langword="null"/> when nothing changed.</returns>
    public static byte[]? Replace(byte[] archive, Func<string, byte[], byte[]?> change)
    {
        if (archive.Length < 32 || Read(archive, 0) != U8Magic)
            throw new InvalidDataException("Not a U8 archive.");

        var root = (int)Read(archive, 4);
        var dataStart = (int)Read(archive, 12);
        var total = (int)Read(archive, root + 8);
        var names = root + total * 12;

        var files = new List<(int Node, byte[] Content)>();
        var changed = false;
        for (var i = 1; i < total; i++)
        {
            var node = root + i * 12;
            if (archive[node] != 0)
                continue;
            var nameAt = names + (int)(Read(archive, node) & 0xFFFFFF);
            var name = Encoding.ASCII.GetString(archive, nameAt, Array.IndexOf(archive, (byte)0, nameAt) - nameAt);
            var content = archive.AsSpan((int)Read(archive, node + 4), (int)Read(archive, node + 8)).ToArray();
            var replacement = change(name, content);
            changed |= replacement != null;
            files.Add((node, replacement ?? content));
        }
        if (!changed)
            return null;

        // Names and folders stay as they are; only the contents are laid out again.
        var size = dataStart;
        foreach (var file in files)
            size = Align(size) + file.Content.Length;
        var output = new byte[Align(size)];
        archive.AsSpan(0, dataStart).CopyTo(output);

        var position = dataStart;
        foreach (var (node, content) in files)
        {
            position = Align(position);
            content.CopyTo(output, position);
            Write(output, node + 4, (uint)position);
            Write(output, node + 8, (uint)content.Length);
            position += content.Length;
        }
        return output;
    }

    /// <summary>
    /// The same TPL picture with another image, scaled to its size. Only the format the icons use is written.
    /// </summary>
    public static byte[]? Repaint(byte[] tpl, byte[] picture)
    {
        if (tpl.Length < 0x20 || Read(tpl, 0) != TplMagic)
            return null;
        var header = (int)Read(tpl, (int)Read(tpl, 8));
        int height = BinaryPrimitives.ReadUInt16BigEndian(tpl.AsSpan(header)),
            width = BinaryPrimitives.ReadUInt16BigEndian(tpl.AsSpan(header + 2));
        if (Read(tpl, header + 4) != Rgb5A3)
            return null;

        using var source = SKBitmap.Decode(picture);
        using var scaled = source?.Resize(
            new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul),
            new SKSamplingOptions(SKCubicResampler.Mitchell)
        );
        if (scaled == null)
            return null;

        var output = (byte[])tpl.Clone();
        var position = (int)Read(tpl, header + 8);
        // Stored in blocks of 4 by 4 pixels.
        for (var top = 0; top < height; top += 4)
        for (var left = 0; left < width; left += 4)
        for (var y = top; y < top + 4; y++)
        for (var x = left; x < left + 4; x++, position += 2)
        {
            var color = x < width && y < height ? scaled.GetPixel(x, y) : SKColors.Transparent;
            var value =
                color.Alpha >= 0xE0
                    ? 0x8000 | ((color.Red >> 3) << 10) | ((color.Green >> 3) << 5) | (color.Blue >> 3)
                    : ((color.Alpha >> 5) << 12) | ((color.Red >> 4) << 8) | ((color.Green >> 4) << 4) | (color.Blue >> 4);
            BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(position), (ushort)value);
        }
        return output;
    }

    /// <summary>A TPL picture as PNG, for the format the icons use.</summary>
    public static byte[]? ToPng(byte[] tpl)
    {
        if (tpl.Length < 0x20 || Read(tpl, 0) != TplMagic)
            return null;
        var header = (int)Read(tpl, (int)Read(tpl, 8));
        int height = BinaryPrimitives.ReadUInt16BigEndian(tpl.AsSpan(header)),
            width = BinaryPrimitives.ReadUInt16BigEndian(tpl.AsSpan(header + 2));
        if (Read(tpl, header + 4) != Rgb5A3)
            return null;

        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        var position = (int)Read(tpl, header + 8);
        for (var top = 0; top < height; top += 4)
        for (var left = 0; left < width; left += 4)
        for (var y = top; y < top + 4; y++)
        for (var x = left; x < left + 4; x++, position += 2)
        {
            if (x >= width || y >= height)
                continue;
            int value = BinaryPrimitives.ReadUInt16BigEndian(tpl.AsSpan(position));
            var color =
                (value & 0x8000) != 0
                    ? new SKColor(Five(value >> 10), Five(value >> 5), Five(value))
                    : new SKColor(
                        (byte)(((value >> 8) & 0xF) * 17),
                        (byte)(((value >> 4) & 0xF) * 17),
                        (byte)((value & 0xF) * 17),
                        (byte)(((value >> 12) & 0x7) * 255 / 7)
                    );
            bitmap.SetPixel(x, y, color);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data?.ToArray();
    }

    private static byte Five(int value) => (byte)((value & 0x1F) * 255 / 31);

    private static int Align(int value) => (value + 31) & ~31;

    private static uint Read(byte[] data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));

    private static void Write(byte[] data, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at), value);
}
