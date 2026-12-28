using Testably.Abstractions.Testing;
using WheelWizard.Dolphin.Paths;
using WheelWizard.WiiManagement.MiiManagement;

namespace WheelWizard.Test.Features;

public sealed class MiiRepositoryServiceTests
{
    private readonly MockFileSystem _fileSystem = new();
    private readonly IDolphinPaths _dolphinPaths = Substitute.For<IDolphinPaths>();
    private readonly MiiRepositoryServiceService _repository;
    private readonly string _nand = Path.GetFullPath("MiiTests/Dolphin/Wii");
    private readonly string _otherNand = Path.GetFullPath("MiiTests/Alternate/Wii");

    public MiiRepositoryServiceTests()
    {
        _fileSystem.Directory.CreateDirectory(_nand);
        _dolphinPaths.WiiFolderPath.Returns(_nand);
        _repository = new MiiRepositoryServiceService(_fileSystem, _dolphinPaths);
    }

    [Fact]
    public void Miis_AreCreatedAndEdited_InDolphinsWiiFolder()
    {
        Assert.False(_repository.Exists());
        Assert.True(_repository.ForceCreateDatabase().IsSuccess);
        Assert.True(_repository.AddMiiToBlocks(Block(1)).IsSuccess);
        Assert.True(_fileSystem.File.Exists(DbPath(_nand)));
        Assert.True(_repository.UpdateBlockByClientId(1, Block(2)).IsSuccess);
        Assert.Null(_repository.GetRawBlockByAvatarId(1));
        Assert.NotNull(_repository.GetRawBlockByAvatarId(2));
    }

    [Fact]
    public void PickingAnotherDolphin_SwitchesDatabases_WithoutTouchingTheFirst()
    {
        Assert.True(_repository.ForceCreateDatabase().IsSuccess);
        Assert.True(_repository.AddMiiToBlocks(Block(4)).IsSuccess);
        var before = _fileSystem.File.ReadAllBytes(DbPath(_nand));

        _dolphinPaths.WiiFolderPath.Returns(_otherNand);
        Assert.False(_repository.Exists());
        Assert.Empty(_repository.LoadAllBlocks());
        Assert.True(_repository.ForceCreateDatabase().IsSuccess);
        Assert.True(_repository.AddMiiToBlocks(Block(5)).IsSuccess);
        Assert.NotNull(_repository.GetRawBlockByAvatarId(5));
        Assert.Null(_repository.GetRawBlockByAvatarId(4));
        Assert.Equal(before, _fileSystem.File.ReadAllBytes(DbPath(_nand)));
    }

    [Fact]
    public void UpdateBlockByClientId_UsesOneResolvedPathForReadAndWrite()
    {
        Assert.True(_repository.ForceCreateDatabase().IsSuccess);
        Assert.True(_repository.AddMiiToBlocks(Block(1)).IsSuccess);
        _dolphinPaths.WiiFolderPath.Returns(_otherNand);
        Assert.True(_repository.ForceCreateDatabase().IsSuccess);
        Assert.True(_repository.AddMiiToBlocks(Block(2)).IsSuccess);

        // Resolving the folder again halfway would mix the two databases up.
        _dolphinPaths.WiiFolderPath.Returns(_nand, _otherNand, _nand);

        Assert.True(_repository.UpdateBlockByClientId(1, Block(3)).IsSuccess);
        Assert.Equal(3, _fileSystem.File.ReadAllBytes(DbPath(_nand))[0x04 + 0x1B]);
        Assert.Equal(2, _fileSystem.File.ReadAllBytes(DbPath(_otherNand))[0x04 + 0x1B]);
    }

    private static byte[] Block(byte id)
    {
        var block = new byte[74];
        block[0x1B] = id;
        return block;
    }

    private static string DbPath(string nand) => Path.Combine(nand, "shared2", "menu", "FaceLib", "RFL_DB.dat");
}
