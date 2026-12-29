using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Models.Enums;
using WheelWizard.ModPacks;
using WheelWizard.Shared.Binary;
using WheelWizard.Shared.Processes;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class LicenseSyncTests
{
    private const MarioKartWiiEnums.Regions Europe = MarioKartWiiEnums.Regions.Europe;
    private const string Game = "/nand/rksys.dat";
    private const string Fkw = "/saves/fkw/RMCP/rksys.dat";
    private const string Hns = "/saves/hns/RMCP/rksys.dat";
    private const int Progress = 0xB4;

    private readonly MockFileSystem _files = new();
    private readonly IProcessLauncher _processes = Substitute.For<IProcessLauncher>();
    private readonly LicenseSync _sync;

    public LicenseSyncTests()
    {
        var saves = Substitute.For<IModPackSaves>();
        saves.GetAllSaveFilePaths(Europe).Returns([Game, Fkw, Hns]);
        var paths = Substitute.For<IModPackPaths>();
        paths.SavesFolderPath.Returns("/saves");
        var library = Substitute.For<IModPackLibrary>();
        library.GetPacks().Returns([]);
        var regions = Substitute.For<ISaveRegionService>();
        regions.ResolveActiveRegion().Returns(Europe);
        var dolphin = Substitute.For<IDolphinPaths>();
        dolphin.ExecutablePath.Returns("/dolphin/Dolphin.exe");
        _processes.GetProcessIds(Arg.Any<string>()).Returns([]);
        _sync = new(
            _files,
            saves,
            paths,
            library,
            regions,
            Substitute.For<IWiiCompiledService>(),
            dolphin,
            _processes,
            NullLogger<LicenseSync>.Instance
        );
    }

    private static int Start(int slot) => 8 + slot * 0x8CC0;

    private void Create(string path, params (int Slot, string Name, uint Mii, uint Races)[] licenses)
    {
        var data = new byte[0x2BC000];
        Encoding.ASCII.GetBytes("RKSD0006").CopyTo(data, 0);
        foreach (var license in licenses)
            Put(data, license.Slot, license.Name, license.Mii, license.Races);
        _files.Directory.CreateDirectory(_files.Path.GetDirectoryName(path)!);
        _files.File.WriteAllBytes(path, data);
    }

    private static void Put(byte[] data, int slot, string name, uint mii, uint races)
    {
        var start = Start(slot);
        "RKPD"u8.CopyTo(data.AsSpan(start));
        data.AsSpan(start + 0x14, 20).Clear();
        Encoding.BigEndianUnicode.GetBytes(name).CopyTo(data, start + 0x14);
        BigEndianBinary.WriteUInt32BigEndian(data, start + 0x28, mii);
        BigEndianBinary.WriteUInt32BigEndian(data, start + Progress, races);
    }

    private void Change(string path, Action<byte[]> change)
    {
        var data = _files.File.ReadAllBytes(path);
        change(data);
        _files.File.WriteAllBytes(path, data);
    }

    private (string? Name, uint Mii, uint Races) Read(string path, int slot)
    {
        var data = _files.File.ReadAllBytes(path);
        var start = Start(slot);
        return (
            data.AsSpan(start, 4).SequenceEqual("RKPD"u8) ? BigEndianBinary.GetUtf16String(data, start + 0x14, 10) : null,
            BigEndianBinary.BufferToUint32(data, start + 0x28),
            BigEndianBinary.BufferToUint32(data, start + Progress)
        );
    }

    private void CreateAll(params (int Slot, string Name, uint Mii, uint Races)[] licenses)
    {
        foreach (var path in new[] { Game, Fkw, Hns })
            Create(path, licenses);
        Assert.True(_sync.Sync().IsSuccess);
    }

    [Fact]
    public void Rename_ReachesTheOthers_WhichKeepTheirOwnProgress()
    {
        Create(Game, (0, "Mario", 1, 10));
        Create(Fkw, (0, "Mario", 1, 20));
        Create(Hns, (0, "Mario", 1, 30));
        _sync.Sync();

        Change(Fkw, data => Put(data, 0, "Luigi", 2, 21));
        _sync.Sync();

        Assert.Equal(("Luigi", 2u, 10u), Read(Game, 0));
        Assert.Equal(("Luigi", 2u, 21u), Read(Fkw, 0));
        Assert.Equal(("Luigi", 2u, 30u), Read(Hns, 0));
    }

    [Fact]
    public void NewLicense_AppearsEverywhere()
    {
        CreateAll((0, "Mario", 1, 10));

        Change(Hns, data => Put(data, 2, "Luigi", 2, 0));
        _sync.Sync();

        Assert.Equal("Luigi", Read(Game, 2).Name);
        Assert.Equal("Luigi", Read(Fkw, 2).Name);
    }

    [Fact]
    public void LicenseDeletedInAGame_GoesEverywhere_WithACopyKept()
    {
        CreateAll((0, "Mario", 1, 10), (1, "Luigi", 2, 5));

        Change(Fkw, data => data.AsSpan(Start(1), 0x8CC0).Clear());
        _sync.Sync();

        Assert.Null(Read(Game, 1).Name);
        Assert.Null(Read(Hns, 1).Name);
        Assert.Equal("Mario", Read(Hns, 0).Name);
        Assert.NotEmpty(_files.Directory.GetFiles("/saves/license-backups"));
    }

    [Fact]
    public void Delete_EmptiesTheSlotEverywhere_AndItStaysEmpty()
    {
        CreateAll((0, "Mario", 1, 10));

        Assert.True(_sync.Delete(0).IsSuccess);
        _sync.Sync();

        Assert.All(new[] { Game, Fkw, Hns }, path => Assert.Null(Read(path, 0).Name));
    }

    [Fact]
    public void SaveThatWasStartedOver_GetsTheLicensesBack_AndDeletesNothing()
    {
        CreateAll((0, "Mario", 1, 10), (1, "Luigi", 2, 5));

        Create(Fkw);
        _sync.Sync();

        Assert.Equal("Mario", Read(Fkw, 0).Name);
        Assert.Equal("Luigi", Read(Fkw, 1).Name);
        Assert.Equal("Mario", Read(Game, 0).Name);
    }

    [Fact]
    public void NothingIsWritten_WhileDolphinRuns()
    {
        CreateAll((0, "Mario", 1, 10));
        _processes.GetProcessIds("Dolphin").Returns([42]);

        Change(Fkw, data => Put(data, 0, "Luigi", 2, 10));

        Assert.True(_sync.Sync().IsFailure);
        Assert.Equal("Mario", Read(Game, 0).Name);
    }
}
