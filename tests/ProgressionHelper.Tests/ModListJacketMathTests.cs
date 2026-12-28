using System;
using ProgressionHelper.UI;
using Xunit;

namespace ProgressionHelper.Tests;

public class ModListJacketMathTests
{
    [Theory]
    [InlineData("Progression Helper v0.2.0", "Progression Helper", "v0.2.0")]
    [InlineData("Progression Helper v1.12.3.4", "Progression Helper", "v1.12.3.4")]
    [InlineData("Overperformance v1.2.4", "Overperformance", "v1.2.4")]
    [InlineData("My v2 Mod v0.3.1", "My v2 Mod", "v0.3.1")]
    public void SplitModTitleAndVersion_ExtractsTrailingVersion(string input, string expectedTitle, string expectedVersion)
    {
        var (title, version) = ModListJacketMath.SplitModTitleAndVersion(input);
        Assert.Equal(expectedTitle, title);
        Assert.Equal(expectedVersion, version);
    }

    [Theory]
    [InlineData("Progression Helper", "Progression Helper", "")]
    [InlineData("Mod vNext", "Mod vNext", "")]
    [InlineData("v0.2.0", "v0.2.0", "")]
    [InlineData("", "", "")]
    [InlineData(null, "", "")]
    public void SplitModTitleAndVersion_HandlesMissingOrNonNumericVersion(string input, string expectedTitle, string expectedVersion)
    {
        var (title, version) = ModListJacketMath.SplitModTitleAndVersion(input);
        Assert.Equal(expectedTitle, title);
        Assert.Equal(expectedVersion, version);
    }

    [Fact]
    public void ComputeTitleCharColor_StaysHighContrastAndLoopsSeamlessly()
    {
        const int len = 18;
        for (int step = 0; step < 60; step++)
        {
            float t = step * (ModListJacketMath.TitleWavePeriodSeconds / 60f);
            for (int i = 0; i < len; i++)
            {
                var c = ModListJacketMath.ComputeTitleCharColor(t, i, len, hoverEase: 0f);
                float lum = ModListJacketMath.RelativeLuminance(c);
                // Must stay bright and comfortable to read over dark midnight navy (lum ~0.08).
                Assert.InRange(lum, 0.80f, 1.0f);
                // Warm ivory/gold tint: red and green stay above blue without harsh neon shifts.
                Assert.True(c.R >= c.B, $"Expected warm title tint at t={t}, i={i}: {c}");
            }
        }

        // Seamless periodic loop across period boundary.
        for (int i = 0; i < len; i++)
        {
            var start = ModListJacketMath.ComputeTitleCharColor(0f, i, len, hoverEase: 0.5f);
            var end = ModListJacketMath.ComputeTitleCharColor(ModListJacketMath.TitleWavePeriodSeconds, i, len, hoverEase: 0.5f);
            Assert.InRange(Math.Abs(start.R - end.R), 0, 1);
            Assert.InRange(Math.Abs(start.G - end.G), 0, 1);
            Assert.InRange(Math.Abs(start.B - end.B), 0, 1);
        }
    }

    [Fact]
    public void ComputeVersionColor_IsSecondaryToTitleYetReadable()
    {
        for (int step = 0; step < 30; step++)
        {
            float t = step * (ModListJacketMath.TitleWavePeriodSeconds / 30f);
            var version = ModListJacketMath.ComputeVersionColor(t, hoverEase: 0f);
            var title = ModListJacketMath.ComputeTitleCharColor(t, 0, 18, hoverEase: 0f);

            float versionLum = ModListJacketMath.RelativeLuminance(version);
            float titleLum = ModListJacketMath.RelativeLuminance(title);

            // Clearly readable over midnight navy, yet visibly calmer than the title.
            Assert.InRange(versionLum, 0.55f, 0.78f);
            Assert.True(titleLum - versionLum >= 0.12f, $"Expected clear title/version hierarchy: title={titleLum}, version={versionLum}");
        }

        var idle = ModListJacketMath.ComputeVersionColor(1.5f, hoverEase: 0f);
        var hovered = ModListJacketMath.ComputeVersionColor(1.5f, hoverEase: 1f);
        Assert.True(ModListJacketMath.RelativeLuminance(hovered) > ModListJacketMath.RelativeLuminance(idle));
    }

    [Fact]
    public void ComputeEnabledTextColor_BreathsSmoothlyAndBrightensOnHover()
    {
        float p0 = ModListJacketMath.ComputeEnabledGlowPulse(0f);
        float pEnd = ModListJacketMath.ComputeEnabledGlowPulse(ModListJacketMath.EnabledGlowPeriodSeconds);
        Assert.InRange(MathF.Abs(p0 - pEnd), 0f, 0.001f);

        var idle = ModListJacketMath.ComputeEnabledTextColor(0.75f, cardHoverEase: 0f, buttonHovered: false);
        var hovered = ModListJacketMath.ComputeEnabledTextColor(0.75f, cardHoverEase: 1f, buttonHovered: true);

        Assert.True(idle.G > idle.R && idle.G > idle.B, $"Expected emerald green dominance: {idle}");
        Assert.True(ModListJacketMath.RelativeLuminance(hovered) > ModListJacketMath.RelativeLuminance(idle));
    }
}
