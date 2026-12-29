using Avalonia;
using WheelWizard.Views.Shell;

namespace WheelWizard.Test.Features;

public sealed class ScreenFitTests
{
    private static readonly Size Window = new(820, 876);

    [Theory]
    [InlineData(1920, 1032)]
    [InlineData(2560, 1392)]
    public void ABigScreen_LeavesTheWindowAtItsOwnSize(double width, double height) =>
        Assert.Equal(1, ViewUtils.GetScreenFit(new(width, height), Window));

    [Fact]
    public void ASmallScreen_ShrinksTheWindowToFitWithRoomToSpare()
    {
        var fit = ViewUtils.GetScreenFit(new(1280, 672), Window);

        Assert.Equal(672 * 0.85, Window.Height * fit, 3);
    }
}
