using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria.GameContent;
using Terraria.ModLoader;

namespace ProgressionHelper.UI;

public enum PlannerIconId
{
    Check = 0,
    Star = 1,
    Lock = 2,
    Search = 3,
    Chest = 4,
    Crystal = 5,
    Reload = 6,
    Back = 7,
    Trash = 8,
    Plus = 9
}

public static class PlannerAssets
{
    public static Asset<Texture2D> PanelFrame { get; private set; }
    public static Asset<Texture2D> SlotFrame { get; private set; }
    public static Asset<Texture2D> Icons { get; private set; }
    public static Asset<Texture2D> ModIconSmall { get; private set; }
    public static Asset<Texture2D> AnimatedBook { get; private set; }
    public static Asset<Texture2D> ModListJacket { get; private set; }
    public static Asset<Texture2D> CompassRose { get; private set; }

    public static void Load()
    {
        PanelFrame = ModContent.Request<Texture2D>("ProgressionHelper/Assets/PanelFrame", AssetRequestMode.AsyncLoad);
        SlotFrame = ModContent.Request<Texture2D>("ProgressionHelper/Assets/SlotFrame", AssetRequestMode.AsyncLoad);
        Icons = ModContent.Request<Texture2D>("ProgressionHelper/Assets/Icons", AssetRequestMode.AsyncLoad);
        ModIconSmall = ModContent.Request<Texture2D>("ProgressionHelper/Assets/ModIconSmall", AssetRequestMode.AsyncLoad);
        AnimatedBook = ModContent.Request<Texture2D>("ProgressionHelper/Assets/AnimatedBook", AssetRequestMode.AsyncLoad);
        ModListJacket = ModContent.Request<Texture2D>("ProgressionHelper/Assets/ModListJacket", AssetRequestMode.AsyncLoad);
        CompassRose = ModContent.Request<Texture2D>("ProgressionHelper/Assets/CompassRose", AssetRequestMode.AsyncLoad);
    }

    public static void Unload()
    {
        PanelFrame = null;
        SlotFrame = null;
        Icons = null;
        ModIconSmall = null;
        AnimatedBook = null;
        ModListJacket = null;
        CompassRose = null;
    }

    public static void DrawNineSlice(SpriteBatch sb, Texture2D tex, Rectangle dest, int corner, Color tint)
    {
        if (tex == null || dest.Width <= 0 || dest.Height <= 0)
        {
            sb.Draw(TextureAssets.MagicPixel.Value, dest, tint);
            return;
        }

        int tw = tex.Width;
        int th = tex.Height;
        int c = Math.Min(corner, Math.Min(dest.Width / 2, dest.Height / 2));
        int midW = dest.Width - c * 2;
        int midH = dest.Height - c * 2;
        int srcMidW = tw - corner * 2;
        int srcMidH = th - corner * 2;

        // Corners
        sb.Draw(tex, new Rectangle(dest.X, dest.Y, c, c), new Rectangle(0, 0, corner, corner), tint);
        sb.Draw(tex, new Rectangle(dest.Right - c, dest.Y, c, c), new Rectangle(tw - corner, 0, corner, corner), tint);
        sb.Draw(tex, new Rectangle(dest.X, dest.Bottom - c, c, c), new Rectangle(0, th - corner, corner, corner), tint);
        sb.Draw(tex, new Rectangle(dest.Right - c, dest.Bottom - c, c, c), new Rectangle(tw - corner, th - corner, corner, corner), tint);

        // Edges
        if (midW > 0)
        {
            sb.Draw(tex, new Rectangle(dest.X + c, dest.Y, midW, c), new Rectangle(corner, 0, srcMidW, corner), tint);
            sb.Draw(tex, new Rectangle(dest.X + c, dest.Bottom - c, midW, c), new Rectangle(corner, th - corner, srcMidW, corner), tint);
        }
        if (midH > 0)
        {
            sb.Draw(tex, new Rectangle(dest.X, dest.Y + c, c, midH), new Rectangle(0, corner, corner, srcMidH), tint);
            sb.Draw(tex, new Rectangle(dest.Right - c, dest.Y + c, c, midH), new Rectangle(tw - corner, corner, corner, srcMidH), tint);
        }
        // Center
        if (midW > 0 && midH > 0)
            sb.Draw(tex, new Rectangle(dest.X + c, dest.Y + c, midW, midH), new Rectangle(corner, corner, srcMidW, srcMidH), tint);
    }

    public static Texture2D GetLoaded(Asset<Texture2D> asset)
    {
        return asset != null && asset.IsLoaded ? asset.Value : null;
    }

    public static void DrawIcon(SpriteBatch sb, PlannerIconId id, Rectangle dest, Color tint)
    {
        Texture2D tex = GetLoaded(Icons);
        if (tex == null) return;
        Rectangle src = new((int)id * 16, 0, 16, 16);
        sb.Draw(tex, dest, src, tint);
    }
}
