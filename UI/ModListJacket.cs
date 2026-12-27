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
/// Renders a fluid, continuously looping animated Midnight Gold mod jacket for Progression Helper
/// inside tModLoader's Mods List: scrolling parallax mountain silhouettes, drifting blueprint grid,
/// two-depth twinkling starfield, live flowing constellation lines with arc-length golden comet,
/// dual-layer rotating Compass Rose (placed cleanly left of Config/Info buttons), rising wisps,
/// and the animated floating book icon.
/// </summary>
public static class ModListJacket
{
    private delegate void DrawOrig(UIElement self, SpriteBatch spriteBatch);
    private delegate void DrawHook(DrawOrig orig, UIElement self, SpriteBatch spriteBatch);

    private static Type _uiModItemType;
    private static MethodInfo _getModName;
    private static FieldInfo _modIconField;
    private static bool _loaded;

    private static float _lastTime = -1f;
    private static float _hoverBlend;
    private static float _ringAngle;

    private static readonly Color Outline = new(16, 12, 28);
    private static readonly Color BgTop = new(15, 20, 40);
    private static readonly Color BgMid = new(21, 30, 56);
    private static readonly Color BgBot = new(27, 40, 74);
    private static readonly Color MtnFar = new(16, 24, 48);
    private static readonly Color MtnNear = new(10, 15, 32);
    private static readonly Color WireBase = new(56, 86, 144);
    private static readonly Color GoldHi = new(246, 212, 100);
    private static readonly Color GoldMid = new(207, 148, 42);
    private static readonly Color GoldDk = new(136, 87, 22);
    private static readonly Color EmeraldHi = new(158, 255, 218);
    private static readonly Color EmeraldMid = new(36, 198, 116);
    private static readonly Color StarCore = new(255, 246, 204);
    private static readonly Color StarArm = new(116, 192, 255);

    // Constellation polyline positioned in the unobstructed center-right stage (x = 96..158 in 240x46 space),
    // cleanly right of "Enabled" (~38%) and well left of Config / Info / Folder buttons (~76%..98%).
    private const float CompassLogicalX = 158f;
    private const float CompassLogicalY = 24f;

    private static readonly Vector2[] WirePoints =
    {
        new(96f, 32f),
        new(106f, 32f),
        new(106f, 20f),
        new(116f, 20f),
        new(124f, 20f),
        new(124f, 30f),
        new(134f, 30f),
        new(142f, 30f),
        new(142f, 24f),
        new(CompassLogicalX, CompassLogicalY)
    };

    private static readonly float[] WireCumDist = BuildCumulativeLengths(WirePoints);
    private static readonly float WireTotalLen = WireCumDist[WireCumDist.Length - 1];

    private static readonly Vector2[] NodePositions = { new(96f, 32f), new(116f, 20f), new(134f, 30f) };
    private static readonly float[] NodeArcFracs = ComputeNodeArcFracs();

    private static float[] BuildCumulativeLengths(Vector2[] pts)
    {
        var cum = new float[pts.Length];
        float total = 0f;
        for (int i = 1; i < pts.Length; i++)
        {
            total += Vector2.Distance(pts[i - 1], pts[i]);
            cum[i] = total;
        }
        return cum;
    }

    private static float[] ComputeNodeArcFracs()
    {
        // Indices in WirePoints corresponding to NodePositions: 0, 3, 6
        return new[]
        {
            WireCumDist[0] / WireTotalLen,
            WireCumDist[3] / WireTotalLen,
            WireCumDist[6] / WireTotalLen
        };
    }

    private static Vector2 SampleWire(float frac)
    {
        float target = Math.Clamp(frac, 0f, 1f) * WireTotalLen;
        for (int i = 1; i < WireCumDist.Length; i++)
        {
            if (target <= WireCumDist[i] || i == WireCumDist.Length - 1)
            {
                float segLen = Math.Max(0.0001f, WireCumDist[i] - WireCumDist[i - 1]);
                float u = Math.Clamp((target - WireCumDist[i - 1]) / segLen, 0f, 1f);
                return Vector2.Lerp(WirePoints[i - 1], WirePoints[i], u);
            }
        }
        return WirePoints[WirePoints.Length - 1];
    }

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
        _lastTime = -1f;
        _hoverBlend = 0f;
        _ringAngle = 0f;
        _loaded = false;
    }

    private static bool IsOurModItem(UIElement self)
    {
        if (_uiModItemType == null || _getModName == null || self == null)
            return false;
        if (!_uiModItemType.IsInstanceOfType(self))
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

    private static void AdvanceAnimation(float t, bool hover)
    {
        float dt = _lastTime < 0f ? 0.016f : t - _lastTime;
        if (dt < 0f || dt > 0.25f)
            dt = 0.016f;
        _lastTime = t;

        float target = hover ? 1f : 0f;
        _hoverBlend = MathHelper.Clamp(_hoverBlend + (target - _hoverBlend) * Math.Min(1f, dt * 8.5f), 0f, 1f);
        float hoverEase = _hoverBlend * _hoverBlend * (3f - 2f * _hoverBlend);
        // Smooth continuous outer compass ring rotation (~12s full turn idle, faster on hover)
        _ringAngle = (_ringAngle + dt * (MathHelper.TwoPi / 12f) * (1f + 1.4f * hoverEase)) % MathHelper.TwoPi;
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

        float t = Main.GlobalTimeWrappedHourly;
        AdvanceAnimation(t, self.IsMouseHovering);
        float hoverEase = _hoverBlend * _hoverBlend * (3f - 2f * _hoverBlend);
        DrawJacketCard(sb, pixel, rect, t, hoverEase);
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

    private static void DrawJacketCard(SpriteBatch sb, Texture2D px, Rectangle r, float t, float hoverEase)
    {
        Rectangle inner = new(r.X + 4, r.Y + 4, Math.Max(0, r.Width - 8), Math.Max(0, r.Height - 8));
        Texture2D banner = PlannerAssets.GetLoaded(PlannerAssets.ModListJacket);
        if (banner != null)
        {
            Color tint = Color.Lerp(new Color(235, 240, 252), Color.White, hoverEase);
            sb.Draw(banner, r, tint);
        }
        else
        {
            int h1 = inner.Height * 3 / 8;
            int h2 = inner.Height * 5 / 7;
            sb.Draw(px, new Rectangle(inner.X, inner.Y, inner.Width, h1), BgTop);
            sb.Draw(px, new Rectangle(inner.X, inner.Y + h1, inner.Width, h2 - h1), BgMid);
            sb.Draw(px, new Rectangle(inner.X, inner.Y + h2, inner.Width, inner.Height - h2), BgBot);
        }

        // Layer 1: Scrolling blueprint lattice + two-depth parallax twinkling starfield
        DrawParallaxSky(sb, px, inner, t, hoverEase);

        // Layer 2: Seamlessly looping two-depth parallax mountain silhouettes along bottom horizon
        DrawScrollingMountains(sb, px, inner, t);

        // Layer 3: Live animated constellation circuit lines (marching mana pulses + arc-length comet + node blooms)
        DrawAnimatedConstellation(sb, px, r, t, hoverEase);

        // Layer 4: Dual-layer 60 FPS rotating gilded Compass Rose + breathing emerald core + arrival ripple
        DrawRotatingCompassRose(sb, px, r, t, hoverEase);

        // Layer 5: Curved floating emerald & gold magic wisps
        DrawFloatingWisps(sb, px, inner, t, hoverEase);

        // Layer 6: Smooth diagonal hover sheen + beveled gold border (drawn last so nothing overlaps frame)
        if (hoverEase > 0.02f)
        {
            float sweep = (t * 1.1f) % 2.4f;
            if (sweep < 1.2f)
            {
                int cx = inner.X + (int)(sweep / 1.2f * (inner.Width + 100)) - 50;
                int sheenA = (int)(28 * hoverEase);
                for (int row = 0; row < inner.Height; row += 2)
                {
                    int sx = cx - row / 2;
                    int x0 = Math.Max(inner.X, sx);
                    int x1 = Math.Min(inner.Right, sx + 28);
                    if (x1 > x0)
                        sb.Draw(px, new Rectangle(x0, inner.Y + row, x1 - x0, 2), new Color(255, 232, 150, sheenA));
                }
            }
        }
        DrawBeveledGoldBorder(sb, px, r, hoverEase);
    }

    private static void DrawParallaxSky(SpriteBatch sb, Texture2D px, Rectangle inner, float t, float hoverEase)
    {
        int gridLeft = inner.X + Math.Min(92, inner.Width / 4);
        int spacing = 22;
        int scrollX = (int)(t * 10f) % spacing;
        int gridA = (int)MathHelper.Lerp(26f, 50f, hoverEase);
        Color gridC = new(72, 110, 182, gridA);
        for (int gx = gridLeft + spacing - scrollX; gx < inner.Right; gx += spacing)
            sb.Draw(px, new Rectangle(gx, inner.Y, 1, inner.Height), gridC);

        int scrollY = (int)(t * 4f) % spacing;
        for (int gy = inner.Y + spacing - scrollY; gy < inner.Bottom; gy += spacing)
            sb.Draw(px, new Rectangle(gridLeft, gy, Math.Max(0, inner.Right - gridLeft), 1), new Color(72, 110, 182, gridA * 2 / 3));

        // 14 two-depth drifting parallax stars with continuous sine twinkle
        int skyW = Math.Max(1, inner.Width - 94);
        for (int i = 0; i < 14; i++)
        {
            bool near = i % 2 == 0;
            float speed = near ? 9.0f : 4.0f;
            float seedX = (i * 67.3f) % skyW;
            float xOff = (seedX - t * speed) % skyW;
            if (xOff < 0f) xOff += skyW;

            int sx = inner.X + 90 + (int)xOff;
            int sy = inner.Y + 5 + (int)(((i * 31.7f) % 100f) / 100f * Math.Max(10, inner.Height - 24));
            float tw = 0.5f + 0.5f * (float)Math.Sin(t * (near ? 2.4f : 1.6f) + i * 1.37f);
            int a = (int)((near ? 180f : 105f) * (0.25f + 0.75f * tw) * (1f + 0.25f * hoverEase));
            a = Math.Clamp(a, 0, 255);

            Color col = (i % 3 == 0) ? new Color(StarCore.R, StarCore.G, StarCore.B, a)
                      : (i % 3 == 1) ? new Color(StarArm.R, StarArm.G, StarArm.B, a)
                      : new Color(EmeraldHi.R, EmeraldHi.G, EmeraldHi.B, a);

            sb.Draw(px, new Rectangle(sx, sy, 2, 2), col);
            if (near && tw > 0.76f)
            {
                int armA = (int)(a * (tw - 0.76f) / 0.24f * 0.72f);
                Color arm = new(col.R, col.G, col.B, armA);
                sb.Draw(px, new Rectangle(sx - 2, sy, 2, 2), arm);
                sb.Draw(px, new Rectangle(sx + 2, sy, 2, 2), arm);
                sb.Draw(px, new Rectangle(sx, sy - 2, 2, 2), arm);
                sb.Draw(px, new Rectangle(sx, sy + 2, 2, 2), arm);
            }
        }
    }

    private static void DrawScrollingMountains(SpriteBatch sb, Texture2D px, Rectangle inner, float t)
    {
        // Pixel-stepped seamless harmonic silhouettes scrolling continuously at two parallax speeds
        const int colStep = 4;
        float farScroll = t * 6f;
        float nearScroll = t * 13f;

        for (int x = inner.X; x < inner.Right; x += colStep)
        {
            int w = Math.Min(colStep, inner.Right - x);
            float lxFar = (x - inner.X + farScroll) * 0.022f;
            int hFar = 10 + (int)(Math.Sin(lxFar) * 5.0 + Math.Cos(lxFar * 2.3f) * 3.0);
            hFar = Math.Clamp(hFar, 4, inner.Height / 3);
            sb.Draw(px, new Rectangle(x, inner.Bottom - hFar, w, hFar), MtnFar);

            float lxNear = (x - inner.X + nearScroll) * 0.034f + 1.4f;
            int hNear = 6 + (int)(Math.Sin(lxNear) * 3.5 + Math.Cos(lxNear * 2.1f) * 2.0);
            hNear = Math.Clamp(hNear, 3, inner.Height / 4);
            sb.Draw(px, new Rectangle(x, inner.Bottom - hNear, w, hNear), MtnNear);
        }
    }

    private static void DrawAnimatedConstellation(SpriteBatch sb, Texture2D px, Rectangle r, float t, float hoverEase)
    {
        if (r.Width < 260)
            return;

        int MapX(float lx) => r.X + (int)(lx / 240f * r.Width);
        int MapY(float ly) => r.Y + (int)(ly / 46f * r.Height);

        // 1. Draw crisp live orthogonal constellation track
        Color trackCol = new(WireBase.R, WireBase.G, WireBase.B, (int)MathHelper.Lerp(155f, 215f, hoverEase));
        for (int i = 1; i < WirePoints.Length; i++)
        {
            int x0 = MapX(WirePoints[i - 1].X);
            int y0 = MapY(WirePoints[i - 1].Y);
            int x1 = MapX(WirePoints[i].X);
            int y1 = MapY(WirePoints[i].Y);
            if (x0 == x1)
                sb.Draw(px, new Rectangle(x0 - 1, Math.Min(y0, y1), 2, Math.Abs(y1 - y0) + 2), trackCol);
            else
                sb.Draw(px, new Rectangle(Math.Min(x0, x1), y0 - 1, Math.Abs(x1 - x0) + 2, 2), trackCol);
        }

        // 2. Continuously flowing luminous mana dashes marching along the wire into the compass
        float flowShift = (t * 0.34f) % 1f;
        const int dashCount = 6;
        for (int d = 0; d < dashCount; d++)
        {
            float df = (flowShift + (float)d / dashCount) % 1f;
            Vector2 p0 = SampleWire(df);
            int dx = MapX(p0.X);
            int dy = MapY(p0.Y);
            int da = (int)((0.55f + 0.45f * Math.Sin(df * MathHelper.Pi)) * (110 + 55 * hoverEase));
            sb.Draw(px, new Rectangle(dx - 1, dy - 1, 3, 3), new Color(StarArm.R, StarArm.G, StarArm.B, da));
        }

        // 3. Synchronized 3.0s loop: smooth golden comet travels along the arc-length polyline into the compass
        float cycle = (t / 3.0f) % 1.0f;
        float headFrac = Math.Min(1f, cycle / 0.78f);

        // 4. Draw 3 emerald milestone diamond sockets that bloom smoothly when the comet passes through them
        for (int i = 0; i < NodePositions.Length; i++)
        {
            float dist = Math.Abs(headFrac - NodeArcFracs[i]);
            float hit = cycle <= 0.84f ? Math.Max(0f, 1f - dist / 0.14f) : 0f;
            float idlePulse = 0.5f + 0.5f * (float)Math.Sin(t * (MathHelper.TwoPi / 3.0f) - i * 1.1f);
            float intensity = Math.Min(1f, 0.45f + 0.25f * idlePulse + hit * 0.85f);

            int nx = MapX(NodePositions[i].X);
            int ny = MapY(NodePositions[i].Y);

            // Soft expanding glow halo on comet pass
            if (hit > 0.05f)
            {
                int halo = 9 + (int)(hit * 6f);
                sb.Draw(px, new Rectangle(nx - halo / 2, ny - halo / 2, halo, halo),
                    new Color(EmeraldHi.R, EmeraldHi.G, EmeraldHi.B, (int)(hit * 105)));
            }

            // Crisp emerald diamond node
            sb.Draw(px, new Rectangle(nx - 4, ny - 4, 8, 8), Outline);
            sb.Draw(px, new Rectangle(nx - 3, ny - 3, 6, 6), new Color(EmeraldMid.R, EmeraldMid.G, EmeraldMid.B, (int)(175 + 80 * intensity)));
            sb.Draw(px, new Rectangle(nx - 1, ny - 1, 2, 2), new Color(235, 255, 245, (int)(195 + 60 * intensity)));
        }

        // 5. 10-segment tapered golden-emerald comet gliding continuously along the wire
        if (cycle < 0.88f)
        {
            float fadeOut = cycle > 0.78f ? 1f - (cycle - 0.78f) / 0.10f : 1f;
            const int trailSteps = 10;
            for (int s = trailSteps - 1; s >= 0; s--)
            {
                float sf = headFrac - s * 0.019f;
                if (sf < 0f || sf > 1f)
                    continue;

                Vector2 pos = SampleWire(sf);
                int pxPos = MapX(pos.X);
                int pyPos = MapY(pos.Y);
                float k = 1f - (float)s / trailSteps;
                int size = s == 0 ? 5 : (s <= 3 ? 4 : 3);
                int half = size / 2;
                int a = (int)(k * k * fadeOut * (220 + 35 * hoverEase));

                Color col = s == 0
                    ? new Color(255, 254, 232, a)
                    : Color.Lerp(new Color(EmeraldHi.R, EmeraldHi.G, EmeraldHi.B, a), new Color(GoldHi.R, GoldHi.G, GoldHi.B, a), k);
                sb.Draw(px, new Rectangle(pxPos - half, pyPos - half, size, size), col);
            }
        }
    }

    private static void DrawRotatingCompassRose(SpriteBatch sb, Texture2D px, Rectangle r, float t, float hoverEase)
    {
        if (r.Width < 260)
            return;

        // Round center to exact integer coordinates so all 4 concentric circular layers align identically.
        Vector2 center = new(
            (float)Math.Round(r.X + (CompassLogicalX / 240f) * r.Width),
            (float)Math.Round(r.Y + (CompassLogicalY / 46f) * r.Height));

        float cycle = (t / 3.0f) % 1.0f;
        float breath = 0.5f + 0.5f * (float)Math.Sin(t * (MathHelper.TwoPi / 3.0f));
        float arrivalBloom = (cycle >= 0.74f && cycle <= 0.98f)
            ? (float)Math.Sin((cycle - 0.74f) / 0.24f * MathHelper.Pi)
            : 0f;

        Texture2D compass = PlannerAssets.GetLoaded(PlannerAssets.CompassRose);
        if (compass != null)
        {
            float baseScale = (r.Height * 0.70f) / 64f;
            Vector2 origin = new(32f, 32f);

            // Tile 2: Concentric soft circular emerald glow disc pulsing smoothly behind the compass
            if (compass.Width >= 192)
            {
                Rectangle glowSrc = new(128, 0, 64, 64);
                float glowScale = baseScale * (0.96f + 0.14f * breath + 0.18f * arrivalBloom + 0.08f * hoverEase);
                float glowOpacity = Math.Clamp(0.32f + 0.24f * breath + 0.34f * arrivalBloom + 0.14f * hoverEase, 0f, 1f);
                sb.Draw(compass, center, glowSrc, Color.White * glowOpacity, 0f, origin, glowScale, SpriteEffects.None, 0f);
            }

            // Tile 3: Concentric circular emerald-mint pulse ring expanding smoothly outward on comet arrival
            if (compass.Width >= 256 && cycle >= 0.74f)
            {
                float ru = (cycle - 0.74f) / 0.26f;
                float easeOut = 1f - (1f - ru) * (1f - ru);
                float ringScale = baseScale * (0.72f + 0.58f * easeOut);
                float ringAlpha = (1f - ru) * (0.72f + 0.22f * hoverEase);
                Rectangle pulseSrc = new(192, 0, 64, 64);
                sb.Draw(compass, center, pulseSrc, Color.White * ringAlpha, 0f, origin, ringScale, SpriteEffects.None, 0f);
            }

            // Tile 0: Outer gilded dial ring rotating smoothly at 60 FPS
            Rectangle ringSrc = new(0, 0, 64, 64);
            Color ringTint = Color.Lerp(new Color(238, 238, 248), Color.White, hoverEase);
            sb.Draw(compass, center, ringSrc, ringTint, _ringAngle, origin, baseScale, SpriteEffects.None, 0f);

            // Tile 1: 8-point gilded star + faceted emerald crystal oscillating smoothly on the 3.0s harmonic
            float needleAngle = (float)Math.Sin(t * (MathHelper.TwoPi / 3.0f)) * 0.22f
                              + (float)Math.Sin(t * (MathHelper.TwoPi / 6.0f)) * 0.10f;
            Rectangle starSrc = new(64, 0, 64, 64);
            float starScale = baseScale * (1f + 0.05f * arrivalBloom + 0.04f * hoverEase);
            sb.Draw(compass, center, starSrc, Color.White, needleAngle, origin, starScale, SpriteEffects.None, 0f);
        }

        if (arrivalBloom > 0.15f)
        {
            int ga = (int)(arrivalBloom * 230);
            DrawPixelStar(sb, px, (int)center.X - 1, (int)center.Y - 1, arrivalBloom > 0.62f ? 2 : 1,
                new Color(255, 255, 255, ga), new Color(EmeraldHi.R, EmeraldHi.G, EmeraldHi.B, ga * 3 / 4));
        }
    }

    private static void DrawFloatingWisps(SpriteBatch sb, Texture2D px, Rectangle inner, float t, float hoverEase)
    {
        float[] baseFracs = { 0.28f, 0.42f, 0.54f, 0.66f, 0.78f, 0.88f, 0.94f };
        for (int i = 0; i < baseFracs.Length; i++)
        {
            float period = i % 2 == 0 ? 6.0f : 3.0f;
            float u = (t / period + i * 0.17f) % 1f;
            float sway = (float)Math.Sin(u * MathHelper.TwoPi + i) * 6f;
            int mx = inner.X + (int)(inner.Width * baseFracs[i] + sway);
            int my = inner.Bottom - 6 - (int)(u * (inner.Height - 12));
            float fade = u < 0.2f ? u / 0.2f : (1f - u) / 0.8f;
            int alpha = (int)(fade * (125 + 65 * hoverEase));
            if (alpha <= 6)
                continue;

            bool isGold = i % 3 == 0;
            Color col = isGold
                ? new Color(GoldHi.R, GoldHi.G, GoldHi.B, alpha)
                : new Color(EmeraldHi.R, EmeraldHi.G, EmeraldHi.B, alpha);
            sb.Draw(px, new Rectangle(mx, my, 2, 2), col);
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

        // Smooth ease-in/ease-out levitation synchronized to 3.0s loop + coupled floor shadow
        float bob = (float)Math.Sin(t * (MathHelper.TwoPi / 3.0f));
        int liftPx = (int)Math.Round((bob + 1f) * 2.0f);
        int shW = Math.Max(16, (int)(inner.Width * (0.48f - liftPx * 0.035f)));
        int shX = inner.X + (inner.Width - shW) / 2;
        int shY = inner.Bottom - 7;
        sb.Draw(px, new Rectangle(shX, shY, shW, 3), new Color(10, 14, 28, Math.Max(65, 165 - liftPx * 20)));

        // Uninterrupted 8-frame zero-kink silk pendulum loop
        int frameCount = Math.Max(1, bookSheet.Width / 36);
        int frameIdx = (int)(t * 4.5f) % Math.Min(8, frameCount);

        int drawW = (int)(inner.Width * 0.72f);
        int drawH = (int)(drawW * (40f / 36f));
        int bx = inner.X + (inner.Width - drawW) / 2;
        int by = inner.Y + (inner.Height - drawH) / 2 + 2 - liftPx;
        Rectangle src = new(frameIdx * 36, 0, 36, 40);
        sb.Draw(bookSheet, new Rectangle(bx, by, drawW, drawH), src, Color.White);

        float starCycle = (t / 3.0f) % 1.0f;
        if (starCycle < 0.28f)
            DrawPixelStar(sb, px, inner.X + 10, inner.Y + 14, (int)(starCycle / 0.07f), StarCore, StarArm);
        float starCycle2 = (t / 3.0f + 0.50f) % 1.0f;
        if (starCycle2 < 0.28f || hover)
        {
            int st = hover ? (int)(t * 4.0f) % 3 : (int)(starCycle2 / 0.07f);
            DrawPixelStar(sb, px, inner.Right - 11, inner.Y + 15, st, Color.White, EmeraldHi);
        }

        DrawBeveledGoldBorder(sb, px, r, hover ? 1f : _hoverBlend);
    }

    private static void DrawBeveledGoldBorder(SpriteBatch sb, Texture2D px, Rectangle r, float hoverEase)
    {
        Color hi = Color.Lerp(GoldHi, new Color(255, 236, 150), hoverEase);
        Color mid = Color.Lerp(GoldMid, new Color(235, 180, 70), hoverEase);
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
