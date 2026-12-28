using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xna.Framework;
using Terraria.ModLoader.Config;

namespace ProgressionHelper.Core;

public enum PlannerThemePreset
{
    MidnightGold,
    CrimsonEmber,
    StarlightViolet,
    EmeraldForest,
    ObsidianMinimal,
    CustomJson
}

public sealed class PlannerThemePalette
{
    public Color BgDark { get; init; }
    public Color PanelBg { get; init; }
    public Color CardBg { get; init; }
    public Color Border { get; init; }
    public Color Accent { get; init; }
    public Color Secondary { get; init; }
    public Color Owned { get; init; }
    public Color Acquired { get; init; }
    public Color Missing { get; init; }
    public Color Muted { get; init; }
}

public sealed class CustomThemeDoc
{
    [JsonPropertyName("bgDark")] public string BgDark { get; set; } = "#121724F2";
    [JsonPropertyName("panelBg")] public string PanelBg { get; set; } = "#1A2134EB";
    [JsonPropertyName("cardBg")] public string CardBg { get; set; } = "#202940EB";
    [JsonPropertyName("border")] public string Border { get; set; } = "#4E6694DC";
    [JsonPropertyName("accent")] public string Accent { get; set; } = "#F5C85CFF";
    [JsonPropertyName("secondary")] public string Secondary { get; set; } = "#66B2FFFF";
    [JsonPropertyName("owned")] public string Owned { get; set; } = "#4CD97BFF";
    [JsonPropertyName("acquired")] public string Acquired { get; set; } = "#5ABEEBFF";
    [JsonPropertyName("missing")] public string Missing { get; set; } = "#EB6969FF";
    [JsonPropertyName("muted")] public string Muted { get; set; } = "#A5B2CDFF";
}

public sealed class PlannerConfig : ModConfig
{
    public override ConfigScope Mode => ConfigScope.ClientSide;
    public static PlannerConfig Instance { get; private set; }

    [Header("Appearance")]
    [DefaultValue(PlannerThemePreset.MidnightGold)]
    public PlannerThemePreset Theme { get; set; } = PlannerThemePreset.MidnightGold;

    [Slider]
    [Range(65, 95)]
    [DefaultValue(86)]
    public int WindowWidthPercent { get; set; } = 86;

    [Slider]
    [Range(65, 95)]
    [DefaultValue(84)]
    public int WindowHeightPercent { get; set; } = 84;

    [Slider]
    [Range(36, 52)]
    [DefaultValue(42)]
    public int ItemSlotSize { get; set; } = 42;

    [Header("ControlsAndHud")]
    [DefaultValue(true)]
    public bool ShowInventoryButton { get; set; } = true;

    [DefaultValue(false)]
    public bool AlwaysShowButton { get; set; } = false;

    [DefaultValue(true)]
    public bool DedicatedMenuMode { get; set; } = true;

    [Slider]
    [Range(-1920, 1920)]
    [DefaultValue(-340)]
    public int BookButtonOffsetX { get; set; } = -340;

    [Slider]
    [Range(-1080, 1080)]
    [DefaultValue(-120)]
    public int BookButtonOffsetY { get; set; } = -120;

    [DefaultValue(true)]
    public bool DefaultNoSpoilers { get; set; } = true;

    [Header("StorageScanner")]
    [DefaultValue(true)]
    public bool ScanMagicStorage { get; set; } = true;

    [DefaultValue(true)]
    public bool ScanWorldChests { get; set; } = true;

    [Slider]
    [Range(1, 10)]
    [DefaultValue(2)]
    public int HeavyScanIntervalSeconds { get; set; } = 2;

    private static PlannerThemePalette _customPalette;
    private static readonly JsonSerializerOptions ThemeJsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly PlannerThemePalette MidnightGoldPalette = new()
    {
        BgDark = new Color(12, 16, 27, 246),
        PanelBg = new Color(19, 26, 43, 244),
        CardBg = new Color(27, 36, 59, 245),
        Border = new Color(90, 118, 173, 235),
        Accent = new Color(255, 212, 100),
        Secondary = new Color(116, 192, 255),
        Owned = new Color(82, 224, 136),
        Acquired = new Color(100, 200, 245),
        Missing = new Color(242, 114, 114),
        Muted = new Color(157, 174, 201)
    };

    private static readonly PlannerThemePalette CrimsonEmberPalette = new()
    {
        BgDark = new Color(26, 14, 18, 244),
        PanelBg = new Color(38, 20, 26, 236),
        CardBg = new Color(48, 25, 33, 236),
        Border = new Color(148, 62, 74, 220),
        Accent = new Color(255, 186, 82),
        Secondary = new Color(245, 110, 125),
        Owned = new Color(82, 224, 134),
        Acquired = new Color(115, 198, 245),
        Missing = new Color(255, 96, 96),
        Muted = new Color(195, 162, 170)
    };

    private static readonly PlannerThemePalette StarlightVioletPalette = new()
    {
        BgDark = new Color(20, 16, 36, 244),
        PanelBg = new Color(30, 24, 54, 236),
        CardBg = new Color(38, 31, 68, 236),
        Border = new Color(122, 96, 182, 220),
        Accent = new Color(242, 208, 122),
        Secondary = new Color(168, 132, 255),
        Owned = new Color(88, 226, 156),
        Acquired = new Color(112, 212, 255),
        Missing = new Color(242, 108, 136),
        Muted = new Color(180, 172, 212)
    };

    private static readonly PlannerThemePalette EmeraldForestPalette = new()
    {
        BgDark = new Color(14, 24, 22, 244),
        PanelBg = new Color(20, 36, 32, 236),
        CardBg = new Color(26, 46, 40, 236),
        Border = new Color(68, 136, 106, 220),
        Accent = new Color(242, 208, 104),
        Secondary = new Color(110, 222, 176),
        Owned = new Color(96, 238, 132),
        Acquired = new Color(102, 206, 232),
        Missing = new Color(240, 112, 108),
        Muted = new Color(164, 196, 184)
    };

    private static readonly PlannerThemePalette ObsidianMinimalPalette = new()
    {
        BgDark = new Color(16, 17, 20, 246),
        PanelBg = new Color(24, 25, 30, 240),
        CardBg = new Color(32, 34, 40, 240),
        Border = new Color(86, 90, 104, 220),
        Accent = new Color(240, 240, 245),
        Secondary = new Color(148, 188, 255),
        Owned = new Color(86, 218, 134),
        Acquired = new Color(104, 192, 236),
        Missing = new Color(236, 104, 104),
        Muted = new Color(162, 166, 178)
    };

    public override void OnLoaded()
    {
        Instance = this;
        ReloadCustomTheme();
    }

    public override void OnChanged()
    {
        Instance = this;
        ReloadCustomTheme();
    }

    public static void UnloadConfig()
    {
        Instance = null;
        _customPalette = null;
    }

    public static void SaveCurrentConfig()
    {
        if (Instance == null) return;
        try
        {
            MethodInfo saveMethod = typeof(ConfigManager).GetMethod(
                "Save",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                null,
                new[] { typeof(ModConfig) },
                null);
            saveMethod?.Invoke(null, new object[] { Instance });
        }
        catch { }
    }

    public static void ReloadCustomTheme()
    {
        try
        {
            string path = BuildStore.ThemePath;
            if (!File.Exists(path)) return;
            var doc = JsonSerializer.Deserialize<CustomThemeDoc>(File.ReadAllText(path), ThemeJsonOpts);
            if (doc == null) return;
            _customPalette = new PlannerThemePalette
            {
                BgDark = ParseHex(doc.BgDark, new Color(18, 23, 36, 242)),
                PanelBg = ParseHex(doc.PanelBg, new Color(26, 33, 52, 235)),
                CardBg = ParseHex(doc.CardBg, new Color(32, 41, 64, 235)),
                Border = ParseHex(doc.Border, new Color(78, 102, 148, 220)),
                Accent = ParseHex(doc.Accent, new Color(245, 200, 92)),
                Secondary = ParseHex(doc.Secondary, new Color(102, 178, 255)),
                Owned = ParseHex(doc.Owned, new Color(76, 217, 123)),
                Acquired = ParseHex(doc.Acquired, new Color(90, 190, 235)),
                Missing = ParseHex(doc.Missing, new Color(235, 105, 105)),
                Muted = ParseHex(doc.Muted, new Color(165, 178, 205))
            };
        }
        catch { }
    }

    public static PlannerThemePalette GetActivePalette()
    {
        PlannerThemePreset preset = Instance?.Theme ?? PlannerThemePreset.MidnightGold;
        if (preset == PlannerThemePreset.CustomJson && _customPalette != null)
            return _customPalette;

        return preset switch
        {
            PlannerThemePreset.CrimsonEmber => CrimsonEmberPalette,
            PlannerThemePreset.StarlightViolet => StarlightVioletPalette,
            PlannerThemePreset.EmeraldForest => EmeraldForestPalette,
            PlannerThemePreset.ObsidianMinimal => ObsidianMinimalPalette,
            _ => MidnightGoldPalette
        };
    }

    private static Color ParseHex(string hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        string s = hex.Trim().TrimStart('#');
        try
        {
            if (s.Length == 6)
                return new Color(Convert.ToByte(s[..2], 16), Convert.ToByte(s[2..4], 16), Convert.ToByte(s[4..6], 16), (byte)255);
            if (s.Length == 8)
                return new Color(Convert.ToByte(s[..2], 16), Convert.ToByte(s[2..4], 16), Convert.ToByte(s[4..6], 16), Convert.ToByte(s[6..8], 16));
        }
        catch { }
        return fallback;
    }
}
