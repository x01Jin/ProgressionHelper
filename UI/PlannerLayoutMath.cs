using System;

namespace ProgressionHelper.UI;

/// <summary>
/// Pure, Terraria-independent layout math for the responsive floating toggle book button
/// (nearest-edge anchoring across resolution/UI-scale changes, matching Boss Checklist's
/// bottom-right default behavior) and non-overlapping toast placement.
/// </summary>
public static class PlannerLayoutMath
{
    public const int BookFrameWidth = 36;
    public const int BookFrameHeight = 40;
    public const int BookScreenMargin = 6;

    // Default sits directly to the left of Boss Checklist's green book at the bottom-right
    // (above "Customize tools" and beside the defense shield) at any screen resolution.
    public const int DefaultBookOffsetX = -340;
    public const int DefaultBookOffsetY = -120;

    /// <summary>
    /// Resolves a signed edge-anchored offset into clamped screen coordinates.
    /// Negative offsets anchor to the right/bottom edge (screenSize + offset);
    /// non-negative offsets anchor to the left/top edge.
    /// </summary>
    public static (int X, int Y) ResolveBookPosition(
        int offsetX,
        int offsetY,
        int screenWidth,
        int screenHeight,
        int frameWidth = BookFrameWidth,
        int frameHeight = BookFrameHeight,
        int margin = BookScreenMargin)
    {
        int rawX = offsetX < 0 ? screenWidth + offsetX : offsetX;
        int rawY = offsetY < 0 ? screenHeight + offsetY : offsetY;

        int maxX = Math.Max(margin, screenWidth - frameWidth - margin);
        int maxY = Math.Max(margin, screenHeight - frameHeight - margin);

        int x = Math.Clamp(rawX, margin, maxX);
        int y = Math.Clamp(rawY, margin, maxY);
        return (x, y);
    }

    /// <summary>
    /// Encodes a screen coordinate into a resolution-responsive signed offset anchored to
    /// whichever horizontal/vertical screen edge is nearest to the book's center.
    /// </summary>
    public static (int OffsetX, int OffsetY) EncodeBookOffset(
        int x,
        int y,
        int screenWidth,
        int screenHeight,
        int frameWidth = BookFrameWidth,
        int frameHeight = BookFrameHeight,
        int margin = BookScreenMargin)
    {
        int maxX = Math.Max(margin, screenWidth - frameWidth - margin);
        int maxY = Math.Max(margin, screenHeight - frameHeight - margin);
        int cx = Math.Clamp(x, margin, maxX);
        int cy = Math.Clamp(y, margin, maxY);

        bool anchorRight = (cx + frameWidth / 2f) >= screenWidth * 0.5f;
        bool anchorBottom = (cy + frameHeight / 2f) >= screenHeight * 0.5f;

        int offsetX = anchorRight ? cx - screenWidth : cx;
        int offsetY = anchorBottom ? cy - screenHeight : cy;
        return (offsetX, offsetY);
    }

    /// <summary>
    /// Places toast notifications outside the main window frame (below by default, above if
    /// the window is near the bottom edge) so toasts never cover Tools footer controls.
    /// </summary>
    public static int ComputeToastY(
        int windowTop,
        int windowBottom,
        int screenHeight,
        int toastHeight = 30,
        int gap = 8,
        int screenMargin = 6)
    {
        int belowY = windowBottom + gap;
        if (belowY + toastHeight <= screenHeight - screenMargin)
            return belowY;

        int aboveY = windowTop - gap - toastHeight;
        if (aboveY >= screenMargin)
            return aboveY;

        return Math.Max(screenMargin, screenHeight - toastHeight - screenMargin);
    }
}
