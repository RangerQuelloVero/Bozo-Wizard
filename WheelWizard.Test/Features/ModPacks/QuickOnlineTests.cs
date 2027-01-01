using System.Buffers.Binary;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.Dolphin.Paths;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Domain;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class QuickOnlineTests
{
    private readonly MockFileSystem _files = new();
    private readonly ISettingsManager _settings = Substitute.For<ISettingsManager>();
    private readonly QuickOnline _quick;
    private readonly ModPack _hns = Pack("hns-plus");
    private readonly ModPack _retro = Pack("retrorewind6");

    private const string HnsFolder = "/saves/hns-plus/RMCP";
    private const string RetroFile = "/nand/shared2/Pulsar/RetroRewind6/RRGameSettings.pul";

    public QuickOnlineTests()
    {
        var paths = Substitute.For<IModPackPaths>();
        paths.SavesFolderPath.Returns("/saves");
        var saves = Substitute.For<IModPackSaves>();
        saves.Prepare(Arg.Any<ModPack>()).Returns(call => new ModPackSavePatch("/saves/" + call.Arg<ModPack>().Id, "save.xml"));
        var dolphin = Substitute.For<IDolphinPaths>();
        dolphin.WiiFolderPath.Returns("/nand");
        var focused = new WhWzSetting<int>("FocusedUser", 1);
        _settings.FOCUSED_USER.Returns(focused);
        _settings.Get<int>(focused).Returns(1);
        _quick = new(_files, paths, saves, Substitute.For<IWiiCompiledService>(), dolphin, _settings, NullLogger<QuickOnline>.Instance);

        // Licenses in the first two slots.
        foreach (var id in new[] { "hns-plus", "retrorewind6" })
        {
            var save = new byte[0x2BC000];
            "RKPD"u8.CopyTo(save.AsSpan(8));
            "RKPD"u8.CopyTo(save.AsSpan(8 + 0x8CC0));
            _files.Directory.CreateDirectory($"/saves/{id}/RMCP");
            _files.File.WriteAllBytes($"/saves/{id}/RMCP/rksys.dat", save);
        }
    }

    private static ModPack Pack(string id) =>
        new(
            id,
            "/packs/" + id,
            "/packs/x.xml",
            new()
            {
                Title = id,
                Options = [],
                TopLevelPaths = null,
            }
        );

    [Fact]
    public void HnsPlus_GetsTheDefaultLicenseAndGoesOnline_AsARecordTheGameAccepts()
    {
        _quick.SetOn("hns-plus", true);

        _quick.Prepare(_hns, false);

        var record = _files.File.ReadAllBytes(HnsFolder + "/hnsplus1.dat");
        Assert.Equal(64, record.Length);
        Assert.Equal(0x484E5301u, BinaryPrimitives.ReadUInt32BigEndian(record));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(record.AsSpan(4)));
        Assert.Equal(2, record[8 + 33]);
        Assert.Equal(1, record[8 + 34]);
    }

    [Fact]
    public void HnsPlus_TurnedOff_PutsBackWhatThereWas()
    {
        _quick.SetOn("hns-plus", true);
        _quick.Prepare(_hns, false);

        _quick.SetOn("hns-plus", false);
        _quick.Prepare(_hns, false);

        // The second record is the newer one.
        var record = _files.File.ReadAllBytes(HnsFolder + "/hnsplus0.dat");
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(record.AsSpan(4)));
        Assert.Equal(0, record[8 + 33]);
        Assert.Equal(0, record[8 + 34]);
    }

    [Fact]
    public void NotTurnedOn_WritesNothing()
    {
        _quick.Prepare(_hns, false);

        Assert.False(_files.File.Exists(HnsFolder + "/hnsplus0.dat"));
        Assert.False(_files.File.Exists(HnsFolder + "/hnsplus1.dat"));
    }

    [Fact]
    public void RetroRewind_ChangesOnlyItsBootSetting()
    {
        var data = new byte[200];
        "PULP"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), 7);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), 32);
        "SETT"u8.CopyTo(data.AsSpan(32));
        _files.Directory.CreateDirectory("/nand/shared2/Pulsar/RetroRewind6");
        _files.File.WriteAllBytes(RetroFile, data);
        _quick.SetOn("retrorewind6", true);

        _quick.Prepare(_retro, false);

        var written = _files.File.ReadAllBytes(RetroFile);
        Assert.Equal(2, written[32 + 12 + 12]);
        written[32 + 12 + 12] = 0;
        Assert.Equal(data, written);
    }

    [Fact]
    public void RetroRewind_NeverStarted_HasNoFileMadeForIt()
    {
        _quick.SetOn("retrorewind6", true);

        _quick.Prepare(_retro, false);

        Assert.False(_files.File.Exists(RetroFile));
    }

    [Fact]
    public void UnhingedGp_TickedBefore_GetsItsBootSettingBack()
    {
        const string file = "/nand/shared2/Pulsar/UnhingedGP/Settings.pul";
        var data = new byte[200];
        "PULP"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), 4);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), 32);
        "PAGE"u8.CopyTo(data.AsSpan(32));
        var written = (byte[])data.Clone();
        written[32 + 26] = 2;
        _files.Directory.CreateDirectory("/nand/shared2/Pulsar/UnhingedGP");
        _files.File.WriteAllBytes(file, written);
        // What an earlier launcher noted when the box was ticked, under the path it wrote to.
        var target = _files.Path.Combine("/nand", "shared2", "Pulsar", "UnhingedGP", "Settings.pul");
        var changed = new Dictionary<string, object>
        {
            [target] = new { Before = new { License = 0, Online = 0 }, Written = new { License = 2, Online = 1 } },
        };
        _files.Directory.CreateDirectory("/saves");
        _files.File.WriteAllText(
            "/saves/quick-online.json",
            JsonSerializer.Serialize(new { On = new[] { "unhingedgp" }, Changed = changed })
        );

        _quick.Prepare(Pack("unhingedgp"), false);

        Assert.False(_quick.IsSupported("unhingedgp"));
        Assert.Equal(data, _files.File.ReadAllBytes(file));
    }
}
