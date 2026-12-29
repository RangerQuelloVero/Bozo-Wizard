using System.Buffers.Binary;
using Testably.Abstractions.Testing;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Shared;
using WheelWizard.Shared.Processes;
using WheelWizard.WiiManagement.FriendCodes;
using WheelWizard.WiiManagement.GameLicense;
using WheelWizard.WiiManagement.MiiManagement;
using WheelWizard.WiiManagement.MiiManagement.Domain.Mii;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class SaveFriendWriterTests
{
    private const int License = 8;
    private const int Friend = License + 0x56D0;
    private const int Token = License + 0x8B50;

    private readonly MockFileSystem _files = new();
    private readonly IProcessLauncher _processes = Substitute.For<IProcessLauncher>();
    private readonly SaveFriendWriter _writer;

    public SaveFriendWriterTests()
    {
        var saves = Substitute.For<IGameSaves>();
        saves.GetSaveFilePaths(WfcServer.RetroWfc).Returns([]);
        saves.GetSaveFilePaths(WfcServer.WiiLink).Returns(["/wii/rksys.dat"]);
        saves.GetSaveFilePaths(WfcServer.Bozo).Returns(["/own/rksys.dat"]);
        var miis = Substitute.For<IMiiDbService>();
        miis.GetByAvatarId(Arg.Any<uint>()).Returns(CreateValidMii());
        var paths = Substitute.For<IDolphinPaths>();
        paths.ExecutablePath.Returns("/dolphin/Dolphin.exe");
        _processes.GetProcessIds(Arg.Any<string>()).Returns([]);
        _writer = new(_files, saves, miis, paths, _processes);

        var save = new byte[0x2BC000];
        "RKSD0006"u8.CopyTo(save);
        "RKPD"u8.CopyTo(save.AsSpan(License));
        BinaryPrimitives.WriteUInt32BigEndian(save.AsSpan(License + 0x5C), 100);
        foreach (var path in new[] { "/wii/rksys.dat", "/own/rksys.dat" })
        {
            _files.Directory.CreateDirectory(_files.Path.GetDirectoryName(path)!);
            _files.File.WriteAllBytes(path, save);
        }
    }

    private static string Code(uint id) => FriendCode.ProfileIdToFriendCode(id).ToString("D12");

    private uint Read(string path, int offset) => BinaryPrimitives.ReadUInt32BigEndian(_files.File.ReadAllBytes(path).AsSpan(offset));

    [Fact]
    public void Add_WritesTheFriendOnce_OnlyOnTheChosenServer()
    {
        Assert.Equal(1, _writer.Add(Code(7), server: WfcServer.WiiLink).Value);
        Assert.Equal(1, _writer.Add(Code(7), server: WfcServer.WiiLink).Value);

        Assert.Equal(7u, Read("/wii/rksys.dat", Friend + 4));
        Assert.Equal(0u, Read("/wii/rksys.dat", Friend + 0x1C0 + 4));
        Assert.Equal(7u, Read("/wii/rksys.dat", Token + 4));
        Assert.Equal(0u, Read("/own/rksys.dat", Friend + 4));
        Assert.True(_files.File.Exists("/wii/rksys.dat.bak"));
    }

    [Fact]
    public void Remove_TakesTheFriendOut()
    {
        Assert.True(_writer.Add(Code(7), server: WfcServer.Bozo).IsSuccess);
        Assert.True(_writer.Remove([7]).IsSuccess);

        Assert.Equal(0u, Read("/own/rksys.dat", Friend + 4));
        Assert.Equal(0u, Read("/own/rksys.dat", Token + 4));
    }

    [Fact]
    public void Add_LeavesTheSaveAlone_WhileDolphinRuns_AndForOnesOwnCode()
    {
        Assert.True(_writer.Add(Code(100), server: WfcServer.WiiLink).IsFailure);
        _processes.GetProcessIds("Dolphin").Returns([1]);
        Assert.True(_writer.Add(Code(7), server: WfcServer.WiiLink).IsFailure);
        Assert.Equal(0u, Read("/wii/rksys.dat", Friend + 4));
    }

    private static OperationResult<Mii> CreateValidMii(uint id = 1, string name = "TestMii")
    {
        var miiname = MiiName.Create(name);
        var miiId = id;
        var height = MiiScale.Create(60);
        var weight = MiiScale.Create(50);
        var miiFacial = MiiFacialFeatures.Create(MiiFaceShape.Bread, MiiSkinColor.Brown, MiiFacialFeature.Beard, false, false);
        var miiHair = MiiHair.Create(1, MiiHairColor.Black, false);
        var miiEyebrows = MiiEyebrow.Create(3, 3, MiiHairColor.Black, 3, 3, 3);
        var miiEyes = MiiEye.Create(3, 3, 3, MiiEyeColor.Black, 3, 3);
        var miiNose = MiiNose.Create(MiiNoseType.Default, 3, 3);
        var miiLips = MiiLip.Create(3, MiiLipColor.Pink, 3, 3);
        var miiGlasses = MiiGlasses.Create(MiiGlassesType.None, MiiGlassesColor.Blue, 3, 3);
        var miiFacialHair = MiiFacialHair.Create(MiiMustacheType.None, MiiBeardType.None, MiiHairColor.Black, 3, 3);
        var miiMole = MiiMole.Create(true, 3, 3, 3);
        var creatorName = MiiName.Create("Creator");
        var miiFavoriteColor = MiiFavoriteColor.Red;
        var EveryResult = new List<OperationResult>
        {
            miiname,
            height,
            weight,
            miiFacial,
            miiHair,
            miiEyebrows,
            miiEyes,
            miiNose,
            miiLips,
            miiGlasses,
            miiFacialHair,
            miiMole,
            creatorName,
        };
        if (EveryResult.Any(r => r.IsFailure))
            return EveryResult.First(r => r.IsFailure).Error!;

        return Ok(
            new Mii
            {
                Name = miiname.Value,
                MiiId = miiId,
                Height = height.Value,
                Weight = weight.Value,
                MiiFacialFeatures = miiFacial.Value,
                MiiHair = miiHair.Value,
                MiiEyebrows = miiEyebrows.Value,
                MiiEyes = miiEyes.Value,
                MiiNose = miiNose.Value,
                MiiLips = miiLips.Value,
                MiiGlasses = miiGlasses.Value,
                MiiFacialHair = miiFacialHair.Value,
                MiiMole = miiMole.Value,
                CreatorName = creatorName.Value,
                MiiFavoriteColor = miiFavoriteColor,
            }
        );
    }
}
