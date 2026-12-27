using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.GameContent.UI.Elements;
using Terraria.ModLoader;
using Terraria.UI;

namespace ProgressionHelper.UI;

/// <summary>
/// Renders an animated Midnight Gold card ("mod jacket") and live floating book icon
/// for Progression Helper inside tModLoader's Mods List via MonoModHooks.
/// Hooks UIPanel.DrawSelf (public base) for reliable card replacement alongside other mod jackets,
/// and UIModItem.Draw for the live animated book icon overlay.
/// </summary>
public static class ModListJacket
{
    private delegate void DrawOrig(UIElement self, SpriteBatch spriteBatch);
    private delegate void DrawHook(DrawOrig orig, UIElement self, SpriteBatch spriteBatch);

    private static Type _uiModItemType;
    private static MethodInfo _getModName;
    private static FieldInfo _modIconField;
    private static bool _loaded;

    private static readonly Color Outline = new(16, 12, 28);
    private static readonly Color BgTop = new(15, 20, 40);
    private static readonly Color BgMid = new(21, 30, 56);
    private static readonly Color BgBot = new(27, 40, 74);
    private static readonly Color GridCol = new(44, 64, 110, 55);
    private static readonly Color GoldHi = new(246, 212, 100);
    private static readonly Color GoldMid = new(207, 148, 42);
    private static readonly Color GoldDk = new(136, 87, 22);
    private static readonly Color EmeraldHi = new(158, 255, 218);
    private static readonly Color EmeraldMid = new(36, 198, 116);
    private static readonly Color StarCore = new(255, 246, 204);
    private static readonly Color StarArm = new(116, 192, 255);

    public static void Load()
    {
        if (_loaded || Main.dedServ)
            return;

        try
        {
            _uiModItemType = typeof(Mod).Assembly.GetType("Terraria.ModLoader.UI.UIModItem");
            if (_uiModItemType == null)
                return;

            _getModName = _uiModItemType.GetProperty("ModName", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetGetMethod(true);
            _modIconField = _uiModItemType.GetField("_modIcon", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo panelDrawSelf = typeof(UIPanel).GetMethod("DrawSelf", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo itemDraw = _uiModItemType.GetMethod("Draw", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (_getModName == null || panelDrawSelf == null || itemDraw == null)
                return;

            MonoModHooks.Add(panelDrawSelf, new Action<Action<UIPanel, SpriteBatch>, UIPanel, SpriteBatch>(HookPanelDrawSelf));
            MonoModHooks.Add(itemDraw, new DrawHook(HookDraw));
            _loaded = true;
        }
        catch
        {
            // Keep default tModLoader row rendering if internal UI types change.
        }
    }

    public static void Unload()
    {
        _uiModItemType = null;
        _getModName = null;
        _modIconField = null;
        _loaded = false;
    }

    private static bool IsOurModItem(UIElement self)
    {
        if (_uiModItemType == null || _getModName == null || self == null)
            return false;
        if (self.GetType() != _uiModItemType)
            return false;
        try
        {
            return _getModName.Invoke(self, null) is string name &&
                   name.Equals("ProgressionHelper", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static void HookPanelDrawSelf(Action<UIPanel, SpriteBatch> orig, UIPanel self, SpriteBatch sb)
    {
        if (!IsOurModItem(self))
        {
            orig(self, sb);
            return;
        }

        Texture2D pixel = TextureAssets.MagicPixel?.Value;
        Rectangle rect = self.GetDimensions().ToRectangle();
        if (pixel == null || rect.Width < 40 || rect.Height < 40)
        {
            orig(self, sb);
            return;
        }

        // Replace default rounded blue UIPanel background with our animated Midnight Gold jacket.
        DrawJacketCard(sb, pixel, rect, Main.GlobalTimeWrappedHourly, self.IsMouseHovering);
    }

    private static void HookDraw(DrawOrig orig, UIElement self, SpriteBatch sb)
    {
        orig(self, sb);
        if (!IsOurModItem(self))
            return;

        Texture2D pixel = TextureAssets.MagicPixel?.Value;
        Texture2D bookSheet = PlannerAssets.GetLoaded(PlannerAssets.AnimatedBook);
        if (pixel == null || bookSheet == null || _modIconField == null)
            return;

        if (_modIconField.GetValue(self) is not UIElement iconEl)
            return;

        Rectangle iconRect = iconEl.GetDimensions().ToRectangle();
        if (iconRect.Width < 24 || iconRect.Height < 24)
            return;

        DrawAnimatedIconTile(sb, pixel, bookSheet, iconRect, Main.GlobalTimeWrappedHourly, self.IsMouseHovering);
    }

    private static void DrawJacketCard(SpriteBatch sb, Texture2D px, Rectangle r, float t, bool hover)
    {
        Color top = hover ? Color.Lerp(BgTop, new Color(28, 40, 78), 0.35f) : BgTop;
        Color mid = hover ? Color.Lerp(BgMid, new Color(36, 52, 96), 0.35f) : BgMid;
        Color bot = hover ? Color.Lerp(BgBot, new Color(46, 66, 118), 0.35f) : BgBot;

        Rectangle inner = new(r.X + 3, r.Y + 3, Math.Max(0, r.Width - 6), Math.Max(0, r.Height - 6));
        int h1 = inner.Height * 3 / 8;
        int h2 = inner.Height * 5 / 7;
        sb.Draw(px, new Rectangle(inner.X, inner.Y, inner.Width, h1), top);
        sb.Draw(px, new Rectangle(inner.X, inner.Y + h1, inner.Width, h2 - h1), mid);
        sb.Draw(px, new Rectangle(inner.X, inner.Y + h2, inner.Width, inner.Height - h2), bot);

        // Slow drifting blueprint grid echoing the Acquisition Graph canvas
        int spacing = 18;
        int scrollX = (int)(t * 10f) % spacing;
        Color grid = hover ? new Color(72, 104, 168, 72) : GridCol;
        for (int gx = inner.X + spacing - scrollX; gx < inner.Right; gx += spacing)
            sb.Draw(px, new Rectangle(gx, inner.Y, 1, inner.Height), grid);
        for (int gy = inner.Y + 14; gy < inner.Bottom; gy += spacing)
            sb.Draw(px, new Rectangle(inner.X, gy, inner.Width, 1), grid);

        // Animated progression node chain across the right half of the card
        DrawProgressionConstellation(sb, px, inner, t, hover);

        // Offset twinkling 4-point stars and rising emerald motes
        DrawAmbientStarsAndMotes(sb, px, inner, t, hover);

        // Soft diagonal sheen gliding across the card on hover
        if (hover)
        {
            float sweep = (t * 1.4f) % 2.4f;
            if (sweep < 1.2f)
            {
                int cx = inner.X + (int)(sweep / 1.2f * (inner.Width + 80)) - 40;
                for (int row = 0; row < inner.Height; row += 2)
                {
                    int sx = cx - row / 2;
                    int x0 = Math.Max(inner.X, sx);
                    int x1 = Math.Min(inner.Right, sx + 22);
                    if (x1 > x0)
                        sb.Draw(px, new Rectangle(x0, inner.Y + row, x1 - x0, 2), new Color(255, 224, 130, 22));
                }
            }
        }

        // Gilded title divider
        int divX = r.X + 94;
        int divY = r.Y + 34;
        int divW = Math.Max(0, r.Right - divX - 12);
        if (divW > 20)
            sb.Draw(px, new Rectangle(divX, divY, divW, 1), new Color(GoldMid.R, GoldMid.G, GoldMid.B, hover ? 175 : 110));

        DrawBeveledGoldBorder(sb, px, r, hover);
    }

    private static void DrawProgressionConstellation(SpriteBatch sb, Texture2D px, Rectangle inner, float t, bool hover)
    {
        if (inner.Width < 260)
            return;

        int startX = inner.X + Math.Max(150, inner.Width / 2 - 20);
        int endX = inner.Right - 96;
        if (endX - startX < 90)
            return;

        int yA = inner.Y + inner.Height / 2 + 12;
        int yB = inner.Y + inner.Height / 2 - 4;
        int seg = (endX - startX) / 3;
        int x0 = startX;
        int x1 = startX + seg;
        int x2 = startX + seg * 2;
        int x3 = endX;

        Color wireCol = hover ? new Color(110, 165, 235, 95) : new Color(84, 122, 184, 62);

        sb.Draw(px, new Rectangle(x0, yA, seg / 2, 2), wireCol);
        sb.Draw(px, new Rectangle(x0 + seg / 2, yB, 2, yA - yB + 2), wireCol);
        sb.Draw(px, new Rectangle(x0 + seg / 2, yB, seg - seg / 2, 2), wireCol);
        sb.Draw(px, new Rectangle(x1, yB, seg, 2), wireCol);
        sb.Draw(px, new Rectangle(x2, yB, seg / 2, 2), wireCol);
        sb.Draw(px, new Rectangle(x2 + seg / 2, yB, 2, yA - yB + 2), wireCol);
        sb.Draw(px, new Rectangle(x2 + seg / 2, yA, x3 - (x2 + seg / 2), 2), wireCol);

        float p = (t * 0.45f) % 1f;
        int pxPos;
        int pyPos;
        if (p < 0.33f)
        {
            float u = p / 0.33f;
            pxPos = x0 + (int)(u * seg);
            pyPos = u < 0.5f ? yA : yB;
        }
        else if (p < 0.66f)
        {
            float u = (p - 0.33f) / 0.33f;
            pxPos = x1 + (int)(u * seg);
            pyPos = yB;
        }
        else
        {
            float u = (p - 0.66f) / 0.34f;
            pxPos = x2 + (int)(u * (x3 - x2));
            pyPos = u < 0.5f ? yB : yA;
        }
        sb.Draw(px, new Rectangle(pxPos - 2, pyPos - 2, 5, 5), new Color(255, 224, 118, hover ? 205 : 145));

        int[] nxs = { x0, x1, x2, x3 };
        int[] nys = { yA, yB, yB, yA };
        for (int i = 0; i < 4; i++)
        {
            bool unlocked = i < 3;
            float nodePulse = 0.65f + 0.35f * (float)Math.Sin(t * 3.0f - i * 0.9f);
            Color c = unlocked
                ? new Color(EmeraldMid.R, EmeraldMid.G, EmeraldMid.B, (int)((hover ? 190 : 135) * nodePulse))
                : new Color(GoldHi.R, GoldHi.G, GoldHi.B, (int)((hover ? 215 : 160) * nodePulse));
            sb.Draw(px, new Rectangle(nxs[i] - 3, nys[i] - 3, 7, 7), Outline);
            sb.Draw(px, new Rectangle(nxs[i] - 2, nys[i] - 2, 5, 5), c);
        }
    }

    private static void DrawAmbientStarsAndMotes(SpriteBatch sb, Texture2D px, Rectangle inner, float t, bool hover)
    {
        float[] sxFrac = { 0.24f, 0.43f, 0.62f, 0.78f, 0.91f };
        float[] syFrac = { 0.22f, 0.76f, 0.20f, 0.78f, 0.26f };
        for (int i = 0; i < sxFrac.Length; i++)
        {
            int sx = inner.X + (int)(inner.Width * sxFrac[i]);
            int sy = inner.Y + (int)(inner.Height * syFrac[i]);
            float cycle = (t * 0.85f + i * 0.37f) % 2.6f;
            if (cycle > 0.72f)
                continue;

            int stage = (int)(cycle / 0.18f);
            int a = hover ? 220 : 165;
            DrawPixelStar(sb, px, sx, sy, stage, new Color(StarCore.R, StarCore.G, StarCore.B, a), new Color(StarArm.R, StarArm.G, StarArm.B, a * 2 / 3));
        }

        float[] mxFrac = { 0.34f, 0.56f, 0.84f };
        for (int i = 0; i < mxFrac.Length; i++)
        {
            float u = (t * 0.22f + i * 0.33f) % 1f;
            int mx = inner.X + (int)(inner.Width * mxFrac[i]) + (int)(Math.Sin(u * MathHelper.TwoPi) * 4f);
            int my = inner.Bottom - 8 - (int)(u * (inner.Height - 16));
            float fade = u < 0.2f ? u / 0.2f : (1f - u) / 0.8f;
            int alpha = (int)(fade * (hover ? 175 : 120));
            if (alpha > 8)
                sb.Draw(px, new Rectangle(mx, my, 2, 2), new Color(EmeraldHi.R, EmeraldHi.G, EmeraldHi.B, alpha));
        }
    }

    private static void DrawPixelStar(SpriteBatch sb, Texture2D px, int cx, int cy, int stage, Color core, Color arm)
    {
        if (stage == 0)
        {
            sb.Draw(px, new Rectangle(cx, cy, 2, 2), core);
        }
        else if (stage == 1)
        {
            sb.Draw(px, new Rectangle(cx, cy, 2, 2), core);
            sb.Draw(px, new Rectangle(cx - 2, cy, 2, 2), arm);
            sb.Draw(px, new Rectangle(cx + 2, cy, 2, 2), arm);
            sb.Draw(px, new Rectangle(cx, cy - 2, 2, 2), arm);
            sb.Draw(px, new Rectangle(cx, cy + 2, 2, 2), arm);
        }
        else if (stage == 2)
        {
            sb.Draw(px, new Rectangle(cx, cy, 2, 2), core);
            sb.Draw(px, new Rectangle(cx - 2, cy, 2, 2), core);
            sb.Draw(px, new Rectangle(cx + 2, cy, 2, 2), core);
            sb.Draw(px, new Rectangle(cx, cy - 2, 2, 2), core);
            sb.Draw(px, new Rectangle(cx, cy + 2, 2, 2), core);
            sb.Draw(px, new Rectangle(cx - 4, cy, 2, 2), arm);
            sb.Draw(px, new Rectangle(cx + 4, cy, 2, 2), arm);
            sb.Draw(px, new Rectangle(cx, cy - 4, 2, 2), arm);
            sb.Draw(px, new Rectangle(cx, cy + 4, 2, 2), arm);
        }
        else
        {
            sb.Draw(px, new Rectangle(cx, cy, 2, 2), arm);
        }
    }

    private static void DrawAnimatedIconTile(SpriteBatch sb, Texture2D px, Texture2D bookSheet, Rectangle r, float t, bool hover)
    {
        Rectangle inner = new(r.X + 3, r.Y + 3, Math.Max(0, r.Width - 6), Math.Max(0, r.Height - 6));
        int h1 = inner.Height * 3 / 8;
        int h2 = inner.Height * 5 / 7;
        sb.Draw(px, new Rectangle(inner.X, inner.Y, inner.Width, h1), BgTop);
        sb.Draw(px, new Rectangle(inner.X, inner.Y + h1, inner.Width, h2 - h1), BgMid);
        sb.Draw(px, new Rectangle(inner.X, inner.Y + h2, inner.Width, inner.Height - h2), BgBot);

        // Smooth ease-in/ease-out vertical levitation and coupled floor shadow
        float bob = (float)Math.Sin(t * 2.8f);
        int liftPx = (int)Math.Round((bob + 1f) * 2.0f); // 0..4px smooth float
        int shW = Math.Max(16, (int)(inner.Width * (0.48f - liftPx * 0.035f)));
        int shX = inner.X + (inner.Width - shW) / 2;
        int shY = inner.Bottom - 7;
        sb.Draw(px, new Rectangle(shX, shY, shW, 3), new Color(10, 14, 28, Math.Max(65, 165 - liftPx * 20)));

        // Pure uninterrupted 8-frame travelling-wave silk ribbon loop (never snaps or resets on hover)
        int frameCount = Math.Max(1, bookSheet.Width / 36);
        int frameIdx = (int)(t * 4.5f) % Math.Min(8, frameCount);

        int drawW = (int)(inner.Width * 0.72f);
        int drawH = (int)(drawW * (40f / 36f));
        int bx = inner.X + (inner.Width - drawW) / 2;
        int by = inner.Y + (inner.Height - drawH) / 2 + 2 - liftPx;
        Rectangle src = new(frameIdx * 36, 0, 36, 40);
        sb.Draw(bookSheet, new Rectangle(bx, by, drawW, drawH), src, Color.White);

        // Decoupled 4-stage corner star twinkles in the icon sky (never touches ribbon animation)
        float starCycle = (t * 0.9f) % 2.4f;
        if (starCycle < 0.72f)
            DrawPixelStar(sb, px, inner.X + 10, inner.Y + 14, (int)(starCycle / 0.18f), StarCore, StarArm);
        float starCycle2 = (t * 0.9f + 1.15f) % 2.4f;
        if (starCycle2 < 0.72f || hover)
        {
            int st = hover ? (int)(t * 4.0f) % 3 : (int)(starCycle2 / 0.18f);
            DrawPixelStar(sb, px, inner.Right - 11, inner.Y + 15, st, Color.White, EmeraldHi);
        }

        DrawBeveledGoldBorder(sb, px, r, hover);
    }

    private static void DrawBeveledGoldBorder(SpriteBatch sb, Texture2D px, Rectangle r, bool hover)
    {
        Color hi = hover ? new Color(255, 232, 138) : GoldHi;
        Color mid = hover ? new Color(230, 174, 62) : GoldMid;
        Color dk = GoldDk;

        sb.Draw(px, new Rectangle(r.X, r.Y, r.Width, 1), Outline);
        sb.Draw(px, new Rectangle(r.X, r.Bottom - 1, r.Width, 1), Outline);
        sb.Draw(px, new Rectangle(r.X, r.Y, 1, r.Height), Outline);
        sb.Draw(px, new Rectangle(r.Right - 1, r.Y, 1, r.Height), Outline);

        sb.Draw(px, new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, 1), hi);
        sb.Draw(px, new Rectangle(r.X + 1, r.Y + 2, r.Width - 2, 1), mid);
        sb.Draw(px, new Rectangle(r.X + 1, r.Y + 1, 1, r.Height - 2), hi);
        sb.Draw(px, new Rectangle(r.X + 2, r.Y + 1, 1, r.Height - 2), mid);
        sb.Draw(px, new Rectangle(r.X + 1, r.Bottom - 3, r.Width - 2, 2), dk);
        sb.Draw(px, new Rectangle(r.Right - 3, r.Y + 1, 2, r.Height - 2), dk);

        sb.Draw(px, new Rectangle(r.X + 3, r.Y + 3, r.Width - 6, 1), Outline);
        sb.Draw(px, new Rectangle(r.X + 3, r.Bottom - 4, r.Width - 6, 1), Outline);
        sb.Draw(px, new Rectangle(r.X + 3, r.Y + 3, 1, r.Height - 6), Outline);
        sb.Draw(px, new Rectangle(r.Right - 4, r.Y + 3, 1, r.Height - 6), Outline);

        int rv = 5;
        sb.Draw(px, new Rectangle(r.X + 1, r.Y + 1, rv, rv), mid);
        sb.Draw(px, new Rectangle(r.X + 1, r.Y + 1, rv - 2, rv - 2), hi);

        sb.Draw(px, new Rectangle(r.Right - 1 - rv, r.Y + 1, rv, rv), mid);
        sb.Draw(px, new Rectangle(r.Right - 1 - rv, r.Y + 1, rv - 2, rv - 2), hi);

        sb.Draw(px, new Rectangle(r.X + 1, r.Bottom - 1 - rv, rv, rv), mid);
        sb.Draw(px, new Rectangle(r.X + 1, r.Bottom - 1 - rv, rv - 2, rv - 2), hi);

        sb.Draw(px, new Rectangle(r.Right - 1 - rv, r.Bottom - 1 - rv, rv, rv), mid);
        sb.Draw(px, new Rectangle(r.Right - 1 - rv, r.Bottom - 1 - rv, rv - 2, rv - 2), hi);
    }
}
