using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions;
using WheelWizard.DiscImages;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.MyStuff;
using WheelWizard.Settings;
using WheelWizard.Shared;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class MyStuffTests : IDisposable
{
    // Shaped like the XML of Formula Kart Wii: its own folder, and one borrowed from another pack.
    private const string Xml = """
        <wiidisc version="1"><id game="RMC"/><options>
        <section name="Mod"><option name="Pack"><choice name="On"><patch id="main"/></choice></option>
        <option name="My Stuff">
          <choice name="Other"><patch id="other"/></choice>
          <choice name="Own (Music Only)"><patch id="music"/></choice>
          <choice name="Own"><patch id="own"/></choice>
        </option></section></options>
        <patch id="main"><memory valuefile="/fkw/Loader.bin" offset="0x80004000"/></patch>
        <patch id="other"><folder external="/ctgpr/My Stuff" disc="/"/></patch>
        <patch id="music"><folder external="/fkw/My Stuff" recursive="false" disc="/sound"/></patch>
        <patch id="own"><folder external="/fkw/My Stuff" recursive="false"/><folder external="/fkw/My Stuff" disc="/"/></patch></wiidisc>
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly ModPack _pack;
    private readonly ModPackLibrary _library;
    private readonly MyStuffService _myStuff;

    public MyStuffTests()
    {
        var paths = Substitute.For<IModPackPaths>();
        var packs = Path.Combine(_root, "packs");
        paths.RootFolderPath.Returns(packs);
        paths.StagingFolderPath.Returns(Path.Combine(_root, "staging"));
        paths.GetChoicesFilePath(Arg.Any<string>()).Returns(call => Path.Combine(packs, call.Arg<string>() + ".json"));
        paths.GetMyStuffFilePath(Arg.Any<string>()).Returns(call => Path.Combine(packs, call.Arg<string>() + ".mystuff.json"));
        paths.GetMyStuffBackupPath(Arg.Any<string>()).Returns(Path.Combine(_root, "backup"));
        paths.MyStuffLibraryPath.Returns(Path.Combine(_root, "library"));
        Directory.CreateDirectory(Path.Combine(packs, "fkw", "riivolution"));
        File.WriteAllText(Path.Combine(packs, "fkw", "riivolution", "fkw.xml"), Xml);
        var document = RiivolutionDocument.Parse(new MemoryStream(Encoding.UTF8.GetBytes(Xml))).Value;
        _pack = new("fkw", Path.Combine(packs, "fkw"), "", document);
        _library = new(new RealFileSystem(), paths, NullLogger<ModPackLibrary>.Instance);
        _myStuff = new(
            new RealFileSystem(),
            _library,
            paths,
            new MyStuffAssembler(new RealFileSystem(), paths, Substitute.For<ISettingsManager>(), Substitute.For<IDiscImageService>()),
            NullLogger<MyStuffService>.Instance
        );
    }

    public void Dispose() => Directory.Delete(_root, true);

    private MyStuffPlan Archive(params (string Name, string Text)[] content)
    {
        var path = Path.Combine(_root, Path.GetRandomFileName() + ".zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            foreach (var (name, text) in content)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        return _myStuff.Read(path).Value;
    }

    private string InPack(string path) => Path.Combine(_pack.RootFolderPath, path);

    private int Choice => _library.GetChoices(_pack).Single(choice => choice.Key.Name == "My Stuff").Value;

    private void Store(int id, MyStuffPlan plan, string? variant = null) =>
        Assert.True(_myStuff.Store(id, $"mod {id}", "https://gamebanana.com/mods/1", "Karts", plan, variant, null).IsSuccess);

    private OperationResult Add(int id, MyStuffPlan plan, string? variant = null)
    {
        Store(id, plan, variant);
        return _myStuff.Enable(_pack, id);
    }

    [Fact]
    public void FindsTheFoldersOfTheMod()
    {
        Assert.Equal(
            [("ctgpr/My Stuff", false, false), ("fkw/My Stuff", true, true), ("fkw/My Stuff", false, true)],
            _pack.Document.MyStuff.Select(folder => (folder.Folder, folder.MusicOnly, folder.BesideCode))
        );
    }

    [Fact]
    public void Install_TakesOnlyGameFiles_AndTurnsTheOptionOn()
    {
        var added = Add(1, Archive(("../../Race/kart.szs", "new"), ("readme.txt", "hello"), ("Award.szs", "bad")));

        Assert.True(added.IsSuccess);
        Assert.Equal(["kart.szs"], Directory.GetFiles(InPack("fkw/My Stuff")).Select(Path.GetFileName));
        Assert.Equal(3, Choice);
    }

    [Fact]
    public void Install_OfMusic_KeepsTheMusicOnlyChoice_UntilMoreIsNeeded()
    {
        _library.SetChoice(_pack, _pack.Document.Options[1], 2);

        Add(1, Archive(("song.brstm", "music")));
        Assert.Equal(2, Choice);

        Add(2, Archive(("kart.szs", "model")));
        Assert.Equal(3, Choice);
    }

    [Fact]
    public void Remove_BringsBackWhatThePlayerHad()
    {
        Directory.CreateDirectory(InPack("fkw/My Stuff"));
        File.WriteAllText(InPack("fkw/My Stuff/kart.szs"), "mine");

        Add(1, Archive(("kart.szs", "theirs"), ("extra.szs", "more")));
        Add(1, Archive(("kart.szs", "theirs again")));
        Assert.False(File.Exists(InPack("fkw/My Stuff/extra.szs")));
        Assert.Equal("theirs again", File.ReadAllText(InPack("fkw/My Stuff/kart.szs")));

        Assert.True(_myStuff.Remove(_pack, 1).IsSuccess);
        Assert.Equal("mine", File.ReadAllText(InPack("fkw/My Stuff/kart.szs")));
        Assert.Empty(_myStuff.GetInstalled(_pack));
    }

    [Fact]
    public void Install_SaysWhatItReplaces()
    {
        Add(1, Archive(("kart.szs", "one")));
        var second = Archive(("kart.szs", "two"));

        Store(2, second);
        Assert.Equal(["mod 1"], _myStuff.FindReplaced(_pack, 2));
        _myStuff.Enable(_pack, 2);
        Assert.Equal([2], _myStuff.GetInstalled(_pack).Select(entry => entry.Id));
    }

    [Fact]
    public void Versions_AreAsked_AndOnlyTheChosenOneIsAdded()
    {
        var plan = Archive(("blue/kart.szs", "blue"), ("red/kart.szs", "red"), ("song.brstm", "music"));

        Assert.Equal(["blue", "red"], plan.Variants);
        Add(1, plan, "red");
        Assert.Equal("red", File.ReadAllText(InPack("fkw/My Stuff/kart.szs")));
        Assert.True(File.Exists(InPack("fkw/My Stuff/song.brstm")));
    }

    [Fact]
    public void Download_DoesNothingToAMod_UntilItIsTurnedOn()
    {
        Store(1, Archive(("kart.szs", "one")));

        Assert.False(_myStuff.IsOn(_pack, 1));
        Assert.False(File.Exists(InPack("fkw/My Stuff/kart.szs")));
        Assert.True(_myStuff.Enable(_pack, 1).IsSuccess);
        Assert.True(_myStuff.IsOn(_pack, 1));
    }

    [Fact]
    public void DownloadingAgain_UpdatesTheModsThatHaveItOn()
    {
        Add(1, Archive(("kart.szs", "old")));

        Store(1, Archive(("kart.szs", "new")));

        Assert.Equal("new", File.ReadAllText(InPack("fkw/My Stuff/kart.szs")));
    }

    [Fact]
    public void Delete_TakesItOutOfEveryMod()
    {
        Add(1, Archive(("kart.szs", "one")));

        Assert.True(_myStuff.Delete(1).IsSuccess);

        Assert.Empty(_myStuff.GetLibrary());
        Assert.False(File.Exists(InPack("fkw/My Stuff/kart.szs")));
    }

    [Fact]
    public void ActiveFolder_FollowsTheChoice()
    {
        Assert.Null(_myStuff.GetActiveFolder(_pack));
        Add(1, Archive(("kart.szs", "one")));
        Assert.Equal(Path.GetFullPath(InPack("fkw/My Stuff")), Path.GetFullPath(_myStuff.GetActiveFolder(_pack)!));
    }

    [Fact]
    public void ReadOwnFolder_AddsMyStuffToAProgramWithout_Once()
    {
        var path = Path.Combine(_root, "hns.xml");
        File.WriteAllText(
            path,
            """<wiidisc version="1"><options><section name="S"><option name="My Stuff" default="1"><choice name="Disabled" /></option></section></options></wiidisc>"""
        );

        WiiCompiledMyStuff.ReadOwnFolder(new RealFileSystem(), path);
        var once = File.ReadAllText(path);
        WiiCompiledMyStuff.ReadOwnFolder(new RealFileSystem(), path);

        Assert.Equal(once, File.ReadAllText(path));
        var document = RiivolutionDocument.Parse(new MemoryStream(Encoding.UTF8.GetBytes(once))).Value;
        Assert.Equal(("hns/My Stuff", 2), (document.MyStuff.Single().Folder, document.MyStuff.Single().Choice));
        Assert.Contains("default=\"2\"", once);
    }

    [Fact]
    public void Mirror_FollowsTheSharedFolder_AndLeavesThePlayersFiles()
    {
        var shared = Path.Combine(_root, "shared");
        var own = Path.Combine(_root, "own");
        Directory.CreateDirectory(shared);
        Directory.CreateDirectory(own);
        File.WriteAllText(Path.Combine(own, "hand.szs"), "by hand");
        File.WriteAllText(Path.Combine(shared, "kart.szs"), "added");
        File.WriteAllText(Path.Combine(shared, "hand.szs"), "other");

        WiiCompiledMyStuff.Mirror(new RealFileSystem(), shared, own);
        Assert.Equal("added", File.ReadAllText(Path.Combine(own, "kart.szs")));
        Assert.Equal("by hand", File.ReadAllText(Path.Combine(own, "hand.szs")));

        WiiCompiledMyStuff.Mirror(new RealFileSystem(), null, own);
        Assert.False(File.Exists(Path.Combine(own, "kart.szs")));
        Assert.True(File.Exists(Path.Combine(own, "hand.szs")));
    }
}
