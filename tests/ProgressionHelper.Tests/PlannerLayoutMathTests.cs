using ProgressionHelper.UI;
using Xunit;

namespace ProgressionHelper.Tests;

public sealed class PlannerLayoutMathTests
{
    [Theory]
    [InlineData(1920, 1080, 1580, 960)]
    [InlineData(1600, 900, 1260, 780)]
    [InlineData(1280, 720, 940, 600)]
    [InlineData(2560, 1440, 2220, 1320)]
    public void DefaultBookPosition_StaysAnchoredBottomRightAcrossResolutions(
        int screenW, int screenH, int expectedX, int expectedY)
    {
        var (x, y) = PlannerLayoutMath.ResolveBookPosition(
            PlannerLayoutMath.DefaultBookOffsetX,
            PlannerLayoutMath.DefaultBookOffsetY,
            screenW,
            screenH);

        Assert.Equal(expectedX, x);
        Assert.Equal(expectedY, y);
    }

    [Fact]
    public void EncodeAndResolveBookPosition_PreservesNearestEdgeAcrossResize()
    {
        // Bottom-right drag stays pinned to bottom-right when shrinking 1920x1080 -> 1280x720.
        var (brOffX, brOffY) = PlannerLayoutMath.EncodeBookOffset(1580, 960, 1920, 1080);
        Assert.True(brOffX < 0 && brOffY < 0);
        Assert.Equal((1580, 960), PlannerLayoutMath.ResolveBookPosition(brOffX, brOffY, 1920, 1080));
        Assert.Equal((940, 600), PlannerLayoutMath.ResolveBookPosition(brOffX, brOffY, 1280, 720));

        // Top-left drag stays pinned to top-left when resizing 1920x1080 -> 2560x1440.
        var (tlOffX, tlOffY) = PlannerLayoutMath.EncodeBookOffset(48, 280, 1920, 1080);
        Assert.True(tlOffX >= 0 && tlOffY >= 0);
        Assert.Equal((48, 280), PlannerLayoutMath.ResolveBookPosition(tlOffX, tlOffY, 1920, 1080));
        Assert.Equal((48, 280), PlannerLayoutMath.ResolveBookPosition(tlOffX, tlOffY, 2560, 1440));

        // Top-right drag stays pinned to top-right when resizing.
        var (trOffX, trOffY) = PlannerLayoutMath.EncodeBookOffset(1720, 120, 1920, 1080);
        Assert.True(trOffX < 0 && trOffY >= 0);
        Assert.Equal((1080, 120), PlannerLayoutMath.ResolveBookPosition(trOffX, trOffY, 1280, 720));

        // Bottom-left drag stays pinned to bottom-left when resizing.
        var (blOffX, blOffY) = PlannerLayoutMath.EncodeBookOffset(120, 920, 1920, 1080);
        Assert.True(blOffX >= 0 && blOffY < 0);
        Assert.Equal((120, 560), PlannerLayoutMath.ResolveBookPosition(blOffX, blOffY, 1280, 720));
    }

    [Fact]
    public void ResolveBookPosition_ClampsInsideSmallScreens()
    {
        var (x, y) = PlannerLayoutMath.ResolveBookPosition(-5000, -5000, 800, 600);
        Assert.Equal(PlannerLayoutMath.BookScreenMargin, x);
        Assert.Equal(PlannerLayoutMath.BookScreenMargin, y);

        var (x2, y2) = PlannerLayoutMath.ResolveBookPosition(5000, 5000, 800, 600);
        Assert.Equal(800 - PlannerLayoutMath.BookFrameWidth - PlannerLayoutMath.BookScreenMargin, x2);
        Assert.Equal(600 - PlannerLayoutMath.BookFrameHeight - PlannerLayoutMath.BookScreenMargin, y2);
    }

    [Fact]
    public void ComputeToastY_AvoidsOverlappingMainWindowControls()
    {
        // Standard 84% window at 1080p: window spans [86, 993], toast goes cleanly below at 1001.
        int yNormal = PlannerLayoutMath.ComputeToastY(windowTop: 86, windowBottom: 993, screenHeight: 1080);
        Assert.True(yNormal >= 993 + 8);
        Assert.True(yNormal + 30 <= 1080 - 6);

        // Window dragged flush to bottom: no room below, so toast moves cleanly above header.
        int yDraggedBottom = PlannerLayoutMath.ComputeToastY(windowTop: 160, windowBottom: 1068, screenHeight: 1080);
        Assert.True(yDraggedBottom + 30 <= 160 - 8);
        Assert.True(yDraggedBottom >= 6);

        // Extreme 95% full-height window where neither side fits: falls back inside bottom screen margin.
        int yFull = PlannerLayoutMath.ComputeToastY(windowTop: 12, windowBottom: 1068, screenHeight: 1080);
        Assert.Equal(1080 - 30 - 6, yFull);
    }
}
