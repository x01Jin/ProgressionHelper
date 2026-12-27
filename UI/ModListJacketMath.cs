using System;

namespace ProgressionHelper.UI;

/// <summary>
/// Pure math and text-splitting helpers for Progression Helper's Mods List jacket typography
/// and status badge animations. Kept free of XNA/tModLoader types so it can be unit-tested directly.
/// </summary>
public static class ModListJacketMath
{
    public readonly record struct RgbColor(byte R, byte G, byte B);

    // Synchronized with the jacket's 3.0s / 6.0s animation clock.
    public const float TitleWavePeriodSeconds = 6.0f;
    public const float EnabledGlowPeriodSeconds = 3.0f;

    // Warm Starlight Ivory <-> Champagne Gold palette for comfortable high-contrast reading
    // over the dark midnight-navy blueprint background.
    public static readonly RgbColor TitleIvory = new(248, 243, 226);
    public static readonly RgbColor TitleGold = new(246, 212, 114);
    public static readonly RgbColor TitleSheen = new(255, 250, 228);

    // Understated Starlight Slate-Blue version tone (secondary visual hierarchy, harmonized with
    // the card's blueprint grid and starlight accents).
    public static readonly RgbColor VersionIdle = new(144, 166, 206);
    public static readonly RgbColor VersionBreath = new(168, 192, 228);
    public static readonly RgbColor VersionHover = new(194, 210, 234);

    // Luminous Emerald palette matching the book gem, constellation nodes, and compass core.
    public static readonly RgbColor EnabledBase = new(78, 234, 148);
    public static readonly RgbColor EnabledBright = new(156, 255, 210);
    public static readonly RgbColor EnabledHover = new(184, 255, 224);

    /// <summary>
    /// Splits a tModLoader mod header string such as "Progression Helper v0.2.0" into
    /// ("Progression Helper", "v0.2.0"). Splits on the last " v" followed by an ASCII digit
    /// so mod names containing "v" are preserved safely.
    /// </summary>
    public static (string Title, string Version) SplitModTitleAndVersion(string fullText)
    {
        if (string.IsNullOrEmpty(fullText))
            return (string.Empty, string.Empty);

        int searchEnd = fullText.Length;
        while (searchEnd > 0)
        {
            int idx = fullText.LastIndexOf(" v", searchEnd - 1, StringComparison.Ordinal);
            if (idx < 0)
                break;

            int digitIdx = idx + 2;
            if (digitIdx < fullText.Length && fullText[digitIdx] >= '0' && fullText[digitIdx] <= '9')
            {
                string title = fullText.Substring(0, idx).TrimEnd();
                string version = fullText.Substring(idx + 1).Trim();
                if (title.Length > 0 && version.Length > 1)
                    return (title, version);
            }

            searchEnd = idx;
        }

        return (fullText, string.Empty);
    }

    /// <summary>
    /// Computes the smooth per-character animated color for the mod title.
    /// Keeps every glyph in a high-contrast warm ivory/champagne-gold band so it stays calm,
    /// neat, and comfortable to read alongside the animated jacket.
    /// </summary>
    public static RgbColor ComputeTitleCharColor(float timeSeconds, int charIndex, int charCount, float hoverEase)
    {
        float clampedHover = Math.Clamp(hoverEase, 0f, 1f);
        float cycle = PositiveMod(timeSeconds / TitleWavePeriodSeconds, 1f);
        float twoPi = MathF.PI * 2f;

        // Gentle left-to-right champagne-gold drift across the title.
        float wave = 0.5f + 0.5f * MathF.Sin(cycle * twoPi - charIndex * 0.22f);
        float goldMix = 0.18f + 0.68f * wave;
        RgbColor baseColor = Lerp(TitleIvory, TitleGold, goldMix);

        // Subtle periodic starlight sheen sweeping cleanly across the letters once per 6.0s.
        float denom = Math.Max(1, charCount - 1);
        float normalizedX = Math.Clamp(charIndex / denom, 0f, 1f);
        float glintCenter = cycle * 2.2f - 0.35f;
        float dist = MathF.Abs(normalizedX - glintCenter);
        float glint = dist < 0.24f ? MathF.Cos(dist / 0.24f * (MathF.PI * 0.5f)) : 0f;
        glint *= glint;

        float sheenMix = Math.Clamp(glint * (0.34f + 0.26f * clampedHover) + clampedHover * 0.14f, 0f, 0.72f);
        return Lerp(baseColor, TitleSheen, sheenMix);
    }

    /// <summary>
    /// Computes the understated version text color so the version remains secondary to the
    /// mod name while breathing gently with the midnight star-chart palette.
    /// </summary>
    public static RgbColor ComputeVersionColor(float timeSeconds, float hoverEase)
    {
        float clampedHover = Math.Clamp(hoverEase, 0f, 1f);
        float cycle = PositiveMod(timeSeconds / TitleWavePeriodSeconds, 1f);
        float breath = 0.5f + 0.5f * MathF.Sin(cycle * MathF.PI * 2f);

        RgbColor idle = Lerp(VersionIdle, VersionBreath, breath * 0.65f);
        return Lerp(idle, VersionHover, clampedHover * 0.75f);
    }

    /// <summary>
    /// Computes the normalized [0, 1] breathing pulse for the glowing Enabled badge,
    /// synchronized to the jacket's 3.0s emerald loop.
    /// </summary>
    public static float ComputeEnabledGlowPulse(float timeSeconds)
    {
        float cycle = PositiveMod(timeSeconds / EnabledGlowPeriodSeconds, 1f);
        return 0.5f + 0.5f * MathF.Sin(cycle * MathF.PI * 2f);
    }

    /// <summary>
    /// Computes the luminous emerald foreground color for the Enabled state badge.
    /// </summary>
    public static RgbColor ComputeEnabledTextColor(float timeSeconds, float cardHoverEase, bool buttonHovered)
    {
        float pulse = ComputeEnabledGlowPulse(timeSeconds);
        float hoverBoost = buttonHovered ? 1f : Math.Clamp(cardHoverEase, 0f, 1f) * 0.45f;

        RgbColor breathing = Lerp(EnabledBase, EnabledBright, 0.22f + 0.58f * pulse);
        return Lerp(breathing, EnabledHover, hoverBoost * 0.55f);
    }

    public static RgbColor Lerp(RgbColor a, RgbColor b, float t)
    {
        float u = Math.Clamp(t, 0f, 1f);
        byte r = (byte)Math.Clamp((int)MathF.Round(a.R + (b.R - a.R) * u), 0, 255);
        byte g = (byte)Math.Clamp((int)MathF.Round(a.G + (b.G - a.G) * u), 0, 255);
        byte bl = (byte)Math.Clamp((int)MathF.Round(a.B + (b.B - a.B) * u), 0, 255);
        return new RgbColor(r, g, bl);
    }

    /// <summary>
    /// Relative WCAG-style sRGB luminance approximation in [0, 1] for readability verification.
    /// </summary>
    public static float RelativeLuminance(RgbColor c)
    {
        return (0.2126f * c.R + 0.7152f * c.G + 0.0722f * c.B) / 255f;
    }

    private static float PositiveMod(float value, float modulus)
    {
        float r = value % modulus;
        return r < 0f ? r + modulus : r;
    }
}
