using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Testably.Abstractions;
using WheelWizard.Onboarding;

namespace WheelWizard.Test.Features.Onboarding;

/// <summary>Against the real file system: a backup is half a gigabyte, though a mostly empty one takes little room.</summary>
public sealed class WiiNandBackupTests : IDisposable
{
    private const int StoredCluster = 0x4200;
    private const long DumpSize = 0x8000L * StoredCluster;
    private static readonly byte[] Key = Enumerable.Range(1, 16).Select(value => (byte)value).ToArray();

    private readonly RealFileSystem _fileSystem = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("bozo-nand-").FullName;
    private string Backup => Path.Combine(_folder, "nand.bin");
    private string Destination => Path.Combine(_folder, "out");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void MiisAndSaves_AreTakenOut_AndNothingElse()
    {
        var save = Contents("RKSD", 40000);
        var miis = Contents("RNOD", 5000);
        Write(save, miis, keysInside: true);

        WiiNandBackup.Extract(_fileSystem, Backup, Destination);

        Assert.Equal(save, File.ReadAllBytes(Path.Combine(Destination, "title", "00010004", "524d4350", "data", "rksys.dat")));
        Assert.Equal(miis, File.ReadAllBytes(Path.Combine(Destination, "shared2", "menu", "FaceLib", "RFL_DB.dat")));
        Assert.Equal(2, Directory.GetFiles(_folder, "*", SearchOption.AllDirectories).Length - 1);
    }

    [Fact]
    public void KeysNextToTheBackup_AreUsed_AndAskedForWhenMissing()
    {
        Write(Contents("RKSD", 100), Contents("RNOD", 100), keysInside: false);
        Assert.Throws<WiiNandKeysMissingException>(() => WiiNandBackup.Extract(_fileSystem, Backup, Destination));

        File.WriteAllBytes(Path.Combine(_folder, "keys.bin"), Keys(Key));
        WiiNandBackup.Extract(_fileSystem, Backup, Destination);
        Assert.True(File.Exists(Path.Combine(Destination, "shared2", "menu", "FaceLib", "RFL_DB.dat")));

        File.WriteAllBytes(
            Path.Combine(_folder, "keys.bin"),
            Keys(
                new byte[16]
                    .Select(_ => (byte)7)
                    .ToArray()
            )
        );
        Assert.Throws<InvalidDataException>(() => WiiNandBackup.Extract(_fileSystem, Backup, Destination));
    }

    [Fact]
    public void OtherFiles_AreRefused()
    {
        File.WriteAllBytes(Backup, new byte[5000]);
        Assert.Throws<InvalidDataException>(() => WiiNandBackup.Extract(_fileSystem, Backup, Destination));

        using (var empty = CreateSparse())
            empty.SetLength(DumpSize);
        Assert.Throws<InvalidDataException>(() => WiiNandBackup.Extract(_fileSystem, Backup, Destination));
    }

    private static byte[] Contents(string magic, int size)
    {
        var contents = Enumerable.Range(0, size).Select(value => (byte)(value * 31 / 7)).ToArray();
        Encoding.ASCII.GetBytes(magic).CopyTo(contents, 0);
        return contents;
    }

    private static byte[] Keys(byte[] key)
    {
        var keys = new byte[0x400];
        key.CopyTo(keys, 0x158);
        return keys;
    }

    private FileStream CreateSparse()
    {
        File.WriteAllBytes(Backup, []);
        if (OperatingSystem.IsWindows())
        {
            // Without this, writing at the end of the file fills everything before it with zeros on the disk.
            using var process = System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo("fsutil", ["sparse", "setflag", Backup])
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                }
            );
            process?.WaitForExit();
        }
        return File.OpenWrite(Backup);
    }

    private void Write(byte[] save, byte[] miis, bool keysInside)
    {
        var superblock = new byte[16 * 0x4000];
        "SFFS"u8.CopyTo(superblock);
        superblock[7] = 2;
        // Index, name, file or folder, first child or cluster, next one in the same folder, size.
        Entry(0, "/", false, 1, 0xFFFF);
        Entry(1, "shared2", false, 2, 5);
        Entry(2, "menu", false, 3, 0xFFFF);
        Entry(3, "FaceLib", false, 4, 0xFFFF);
        Entry(4, "RFL_DB.dat", true, 100, 0xFFFF, miis.Length);
        Entry(5, "title", false, 6, 0xFFFF);
        Entry(6, "00010004", false, 7, 0xFFFF);
        Entry(7, "524d4350", false, 8, 11);
        Entry(8, "content", false, 9, 10);
        Entry(9, "title.tmd", true, 100, 0xFFFF, 10);
        Entry(10, "data", false, 13, 0xFFFF);
        Entry(11, "524d4e45", false, 12, 0xFFFF);
        Entry(12, "data", false, 9, 0xFFFF);
        Entry(13, "rksys.dat", true, 300, 14, save.Length);
        Entry(14, "..", true, 100, 0xFFFF, 10);

        using var stream = CreateSparse();
        stream.SetLength(DumpSize);
        Clusters(miis, 100);
        Clusters(save, 300);
        // An older superblock that knows of no files.
        var old = new byte[0x4000];
        "SFFS"u8.CopyTo(old);
        old[7] = 1;
        Stored(0x7F00, old);
        for (var i = 0; i < 16; i++)
            Stored(0x7F10 + i, superblock.AsSpan(i * 0x4000, 0x4000));
        if (keysInside)
        {
            stream.Position = DumpSize;
            stream.Write(Keys(Key));
        }

        void Entry(int index, string name, bool isFile, int child, int next, int size = 0)
        {
            var entry = superblock.AsSpan(0x1000C + index * 0x20, 0x20);
            Encoding.ASCII.GetBytes(name).CopyTo(entry);
            entry[12] = (byte)(isFile ? 0xF5 : 0xF6);
            BinaryPrimitives.WriteUInt16BigEndian(entry[14..], (ushort)child);
            BinaryPrimitives.WriteUInt16BigEndian(entry[16..], (ushort)next);
            BinaryPrimitives.WriteInt32BigEndian(entry[18..], size);
        }

        // Every other cluster, so the order has to come from the map.
        void Clusters(byte[] contents, int first)
        {
            using var aes = Aes.Create();
            aes.Key = Key;
            var count = (contents.Length + 0x3FFF) / 0x4000;
            for (var i = 0; i < count; i++)
            {
                var data = new byte[0x4000];
                var start = i * 0x4000;
                contents.AsSpan(start, Math.Min(0x4000, contents.Length - start)).CopyTo(data);
                Stored(first + i * 2, aes.EncryptCbc(data, new byte[16], PaddingMode.None));
                var next = i == count - 1 ? 0xFFFB : first + i * 2 + 2;
                BinaryPrimitives.WriteUInt16BigEndian(superblock.AsSpan(0xC + (first + i * 2) * 2), (ushort)next);
            }
        }

        void Stored(int cluster, ReadOnlySpan<byte> data)
        {
            for (var page = 0; page < 8; page++)
            {
                stream.Position = (long)cluster * StoredCluster + page * 0x840;
                stream.Write(data.Slice(page * 0x800, 0x800));
            }
        }
    }
}
