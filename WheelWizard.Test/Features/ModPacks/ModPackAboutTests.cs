using Testably.Abstractions.Testing;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Views;

namespace WheelWizard.Test.Features.ModPacks;

public sealed class ModPackAboutTests
{
    private readonly MockFileSystem _files = new();
    private readonly ModPackItem _item = new("mine", "Mine", new ModPack("mine", "/mods/mine", "/mods/mine/mine.xml", null!), null);

    [Fact]
    public void ModFromOutside_SaysNothing_WithoutItsFile()
    {
        Assert.Null(ModPackAbout.For(_files, _item));
    }

    [Fact]
    public void ModFromOutside_CanSayWhoMadeIt_AndOnlyLinksToWebPages()
    {
        _files.Directory.CreateDirectory("/mods/mine");
        _files.File.WriteAllText(
            "/mods/mine/mod-info.json",
            """{"author":"Me","description":"A mod","links":[{"title":"rwfc.net","url":"https://example.com/x"},{"url":"file:///c:/x.exe"}]}"""
        );

        var about = ModPackAbout.For(_files, _item)!;

        Assert.Equal("Me", about.Authors);
        Assert.Equal("A mod", about.Description);
        Assert.Equal(new ModPackLink("example.com", "https://example.com/x"), Assert.Single(about.Links));
    }
}
