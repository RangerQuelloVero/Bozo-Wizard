using System.Buffers.Binary;
using System.IO.Abstractions;
using System.Security.Cryptography;
using System.Text;

namespace WheelWizard.Onboarding;

/// <summary>
/// The memory of a Wii as the single file BootMii makes of it (nand.bin): a raw, encrypted dump with the keys of that
/// console at the end, or in a keys.bin next to it. Only the Miis and the Mario Kart Wii saves are ever taken out.
/// </summary>
public static class WiiNandBackup
{
    private const int PageSize = 0x800;
    private const int StoredPageSize = PageSize + 0x40; // Every page is followed by its error correction data.
    private const int PagesPerCluster = 8;
    private const int ClusterSize = PageSize * PagesPerCluster;
    private const int StoredClusterSize = StoredPageSize * PagesPerCluster;
    private const int ClusterCount = 0x8000;
    private const long DumpSize = (long)StoredClusterSize * ClusterCount;

    private const int KeysSize = 0x400;
    private const int NandKeyOffset = 0x158;

    // The file system is described in one of 16 superblocks at the end; the newest one counts.
    private const int FirstSuperblock = 0x7F00;
    private const int ClustersPerSuperblock = 16;
    private const int ClusterMapOffset = 0xC;
    private const int EntriesOffset = ClusterMapOffset + ClusterCount * 2;
    private const int EntrySize = 0x20;
    private const int EntryCount = 0x17FF;
    private const int LastCluster = 0xFFFB;

    private const string MiiFolder = "shared2/menu/FaceLib";
    private const string GameSavesFolder = "title/00010004";
    private const string GameTitlePrefix = "524d43"; // RMC, the letter of the region follows.

    private sealed record Entry(string Name, bool IsFile, int FirstChild, int Next, int Size);

    /// <summary>Writes the Miis and saves to the folder, laid out as a NAND folder.</summary>
    /// <exception cref="InvalidDataException">The file is not a complete backup, or its contents cannot be read.</exception>
    /// <exception cref="WiiNandKeysMissingException">The keys are not in the file nor next to it.</exception>
    public static void Extract(IFileSystem fileSystem, string backupPath, string destinationFolder)
    {
        using var dump = fileSystem.File.OpenRead(backupPath);
        if (dump.Length != DumpSize && dump.Length != DumpSize + KeysSize)
            throw new InvalidDataException("The size is not that of a NAND backup");

        var superblock = ReadNewestSuperblock(dump);
        using var aes = Aes.Create();
        aes.Key = ReadNandKey(fileSystem, dump, backupPath);

        // Both always exist on a console, and a NAND folder is recognised by them.
        fileSystem.Directory.CreateDirectory(fileSystem.Path.Combine(destinationFolder, "title"));
        fileSystem.Directory.CreateDirectory(fileSystem.Path.Combine(destinationFolder, "shared2"));

        CopyFiles(MiiFolder);
        foreach (var title in Children(superblock, Find(superblock, GameSavesFolder)))
            if (!title.IsFile && title.Name.StartsWith(GameTitlePrefix, StringComparison.Ordinal) && IsPlainName(title.Name))
                CopyFiles($"{GameSavesFolder}/{title.Name}/data");

        void CopyFiles(string folder)
        {
            var target = fileSystem.Path.Combine([destinationFolder, .. folder.Split('/')]);
            foreach (var file in Children(superblock, Find(superblock, folder)))
            {
                if (!file.IsFile || !IsPlainName(file.Name))
                    continue;
                var contents = ReadFile(dump, superblock, aes, file);
                CheckContents(file.Name, contents);
                fileSystem.Directory.CreateDirectory(target);
                fileSystem.File.WriteAllBytes(fileSystem.Path.Combine(target, file.Name), contents);
            }
        }
    }

    private static byte[] ReadNewestSuperblock(Stream dump)
    {
        var newest = -1;
        uint newestVersion = 0;
        for (var cluster = FirstSuperblock; cluster < ClusterCount; cluster += ClustersPerSuperblock)
        {
            var start = ReadCluster(dump, cluster);
            if (!start.AsSpan(0, 4).SequenceEqual("SFFS"u8))
                continue;
            var version = BinaryPrimitives.ReadUInt32BigEndian(start.AsSpan(4));
            if (newest >= 0 && version <= newestVersion)
                continue;
            newest = cluster;
            newestVersion = version;
        }

        if (newest < 0)
            throw new InvalidDataException("The backup has no file system");

        var superblock = new byte[ClustersPerSuperblock * ClusterSize];
        for (var i = 0; i < ClustersPerSuperblock; i++)
            ReadCluster(dump, newest + i).CopyTo(superblock, i * ClusterSize);
        return superblock;
    }

    private static byte[] ReadNandKey(IFileSystem fileSystem, Stream dump, string backupPath)
    {
        var keys = new byte[KeysSize];
        if (dump.Length == DumpSize + KeysSize)
        {
            dump.Position = DumpSize;
            dump.ReadExactly(keys);
        }
        else
        {
            // Old versions of BootMii only wrote them to a file of their own.
            var folder = fileSystem.Path.GetDirectoryName(fileSystem.Path.GetFullPath(backupPath)) ?? string.Empty;
            var keysPath = fileSystem.Path.Combine(folder, "keys.bin");
            if (!fileSystem.File.Exists(keysPath))
                throw new WiiNandKeysMissingException();
            using var file = fileSystem.File.OpenRead(keysPath);
            if (file.Length < KeysSize)
                throw new WiiNandKeysMissingException();
            file.ReadExactly(keys);
        }

        var key = keys[NandKeyOffset..(NandKeyOffset + 16)];
        return key.All(value => value == 0) ? throw new WiiNandKeysMissingException() : key;
    }

    private static byte[] ReadCluster(Stream dump, int cluster)
    {
        var stored = new byte[StoredClusterSize];
        dump.Position = (long)cluster * StoredClusterSize;
        dump.ReadExactly(stored);
        var data = new byte[ClusterSize];
        for (var page = 0; page < PagesPerCluster; page++)
            stored.AsSpan(page * StoredPageSize, PageSize).CopyTo(data.AsSpan(page * PageSize));
        return data;
    }

    private static byte[] ReadFile(Stream dump, byte[] superblock, Aes aes, Entry file)
    {
        if (file.Size < 0 || file.Size > (long)ClusterCount * ClusterSize)
            throw new InvalidDataException($"{file.Name} has an impossible size");

        using var contents = new MemoryStream();
        var cluster = file.FirstChild;
        while (contents.Length < file.Size)
        {
            if (cluster >= FirstSuperblock)
                throw new InvalidDataException($"{file.Name} is incomplete");
            // Every cluster is encrypted on its own.
            var data = aes.DecryptCbc(ReadCluster(dump, cluster), new byte[16], PaddingMode.None);
            contents.Write(data, 0, (int)Math.Min(ClusterSize, file.Size - contents.Length));
            var next = BinaryPrimitives.ReadUInt16BigEndian(superblock.AsSpan(ClusterMapOffset + cluster * 2));
            if (next == LastCluster && contents.Length < file.Size)
                throw new InvalidDataException($"{file.Name} is incomplete");
            cluster = next;
        }
        return contents.ToArray();
    }

    /// <summary>With the wrong keys everything can be read, but all of it is noise.</summary>
    private static void CheckContents(string name, byte[] contents)
    {
        var expected = name switch
        {
            "rksys.dat" => "RKSD",
            "RFL_DB.dat" => "RNOD",
            _ => null,
        };
        if (expected is not null && !contents.AsSpan().StartsWith(Encoding.ASCII.GetBytes(expected)))
            throw new InvalidDataException($"{name} could not be decrypted");
    }

    private static Entry ReadEntry(byte[] superblock, int index)
    {
        var data = superblock.AsSpan(EntriesOffset + index * EntrySize, EntrySize);
        return new(
            Encoding.Latin1.GetString(data[..12]).TrimEnd('\0'),
            (data[12] & 3) == 1,
            BinaryPrimitives.ReadUInt16BigEndian(data[14..]),
            BinaryPrimitives.ReadUInt16BigEndian(data[16..]),
            BinaryPrimitives.ReadInt32BigEndian(data[18..])
        );
    }

    private static Entry? Find(byte[] superblock, string folder)
    {
        Entry? current = ReadEntry(superblock, 0);
        foreach (var name in folder.Split('/'))
            current = Children(superblock, current).FirstOrDefault(entry => !entry.IsFile && entry.Name == name);
        return current;
    }

    private static List<Entry> Children(byte[] superblock, Entry? folder)
    {
        List<Entry> children = [];
        // Bounded by the number of entries, so a damaged list that loops still ends.
        for (var index = folder?.FirstChild ?? EntryCount; index < EntryCount && children.Count < EntryCount; )
        {
            var child = ReadEntry(superblock, index);
            children.Add(child);
            index = child.Next;
        }
        return children;
    }

    /// <summary>The names become files here, so nothing that could mean another folder gets through.</summary>
    private static bool IsPlainName(string name) =>
        name.Length > 0 && !name.StartsWith('.') && name.All(letter => char.IsAsciiLetterOrDigit(letter) || letter is '.' or '_' or '-');
}

public sealed class WiiNandKeysMissingException() : Exception("The backup has no keys");
