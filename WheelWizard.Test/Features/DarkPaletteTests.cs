using Avalonia.Media;
using WheelWizard.Views;

namespace WheelWizard.Test.Features;

public sealed class DarkPaletteTests
{
    [Fact]
    public void The_palette_only_has_colors_when_the_dark_theme_is_on()
    {
        Assert.Empty(new DarkPalette());

        DarkPalette.IsOn = true;
        try
        {
            var palette = new DarkPalette();
            Assert.Equal(Color.Parse("#17181C"), palette["Neutral950"]);
            Assert.Equal(Color.Parse("#17181C"), Assert.IsType<SolidColorBrush>(palette["BackgroundColor"]).Color);
        }
        finally
        {
            DarkPalette.IsOn = false;
        }
    }
}
