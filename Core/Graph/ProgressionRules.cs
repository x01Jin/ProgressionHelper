using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace ProgressionHelper.Core;

/// <summary>
/// Pure, Terraria-independent progression rules, finite-supply recipe math, crate/lockbox gating,
/// and flag-name classifiers. Shared by the runtime graph and the standalone regression test suite.
/// </summary>
public static class ProgressionRules
{
    public const int InfiniteSupply = 999999;
    public const int VanillaLightRedRarity = 4;

    private static readonly Regex TerrariaTagRegex = new(@"\[(?:c\/[0-9a-fA-F]+:([^\]]+)|[^\]]+)\]", RegexOptions.Compiled);

    /// <summary>
    /// Strips Terraria chat formatting tags such as [c/9F5DDE:Umbral Resonance] or [i:123]
    /// while preserving readable inner colored text.
    /// </summary>
    public static string StripTerrariaTags(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        string cleaned = TerrariaTagRegex.Replace(s, m => m.Groups[1].Success ? m.Groups[1].Value : "");
        return cleaned.Replace('\n', ' ').Replace('\r', ' ').Trim();
    }

    /// <summary>
    /// Formats a 64-bit Terraria copper amount into compact platinum/gold/silver/copper notation
    /// without 32-bit overflow on large shopping totals.
    /// </summary>
    public static string FormatCoins(long copper)
    {
        if (copper <= 0) return "Free";
        long p = copper / 1_000_000L;
        long g = (copper % 1_000_000L) / 10_000L;
        long s = (copper % 10_000L) / 100L;
        long c = copper % 100L;
        var parts = new List<string>(4);
        if (p > 0) parts.Add($"{p}p");
        if (g > 0) parts.Add($"{g}g");
        if (s > 0) parts.Add($"{s}s");
        if (c > 0 && p == 0 && g == 0) parts.Add($"{c}c");
        return parts.Count > 0 ? string.Join(" ", parts) : "1c";
    }

    /// <summary>
    /// Normalizes a boss, stage, or alias string into a lowercase hyphenated slug.
    /// Returns an empty string when no alphanumeric characters are present.
    /// </summary>
    public static string NormalizeSlug(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new System.Text.StringBuilder(text.Length);
        bool prevDash = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsLetterOrDigit(c))
            {
                if (i > 0 && char.IsUpper(c) && char.IsLower(text[i - 1]) && !prevDash)
                    sb.Append('-');
                sb.Append(char.ToLowerInvariant(c));
                prevDash = false;
            }
            else if (!prevDash && sb.Length > 0)
            {
                sb.Append('-');
                prevDash = true;
            }
        }
        return sb.ToString().Trim('-');
    }

    public static bool IsCustomModRarity(int rare, int vanillaRarityCount) => rare >= vanillaRarityCount;

    /// <summary>
    /// Computes the maximum craftable output quantity for a recipe given each ingredient's
    /// live available supply and required stack. Returns 0 if any ingredient is short.
    /// </summary>
    public static int ComputeRecipeCraftSupply(
        IReadOnlyList<(int Available, int Required)> ingredients,
        int resultStack,
        int infiniteSupply = InfiniteSupply)
    {
        if (ingredients == null) return infiniteSupply;
        int craftSupply = infiniteSupply;
        int outStack = Math.Max(1, resultStack);

        for (int i = 0; i < ingredients.Count; i++)
        {
            int avail = ingredients[i].Available;
            int req = Math.Max(1, ingredients[i].Required);
            if (avail < req)
                return 0;

            if (avail < infiniteSupply)
            {
                int crafts = avail / req;
                int outQty = (int)Math.Min(infiniteSupply, (long)Math.Max(1, crafts) * outStack);
                if (outQty < craftSupply)
                    craftSupply = outQty;
            }
        }

        return craftSupply;
    }

    /// <summary>
    /// Converts a raw scanned tile-cell count into placed object instances for multi-tile objects
    /// (for example, 18 cells of a 3x2 tile represent 3 placed objects, not 18).
    /// </summary>
    public static int ComputeMultiTileObjectCount(int rawCellCount, int cellsPerObject)
    {
        if (rawCellCount <= 0) return 0;
        int footprint = Math.Max(1, cellsPerObject);
        return Math.Max(1, (rawCellCount + footprint - 1) / footprint);
    }

    /// <summary>
    /// Returns true when a recipe or shop condition description clearly represents a progression,
    /// boss, mode, or schematic/research gate rather than a transient positional biome check.
    /// Prevents conditions like "Decipher the Jungle Schematic" from matching positional "jungle".
    /// </summary>
    public static bool IsProgressionConditionText(string lowerText)
    {
        if (string.IsNullOrWhiteSpace(lowerText)) return false;
        return lowerText.Contains("downed") || lowerText.Contains("defeat") || lowerText.Contains("hardmode") ||
               lowerText.Contains("expert") || lowerText.Contains("master") || lowerText.Contains("boss") ||
               lowerText.Contains("world") || lowerText.Contains("mode") || lowerText.Contains("killed") ||
               lowerText.Contains("slain") || lowerText.Contains("post") ||
               lowerText.Contains("schematic") || lowerText.Contains("decipher") || lowerText.Contains("arsenal") ||
               lowerText.Contains("tier") || lowerText.Contains("unlock") || lowerText.Contains("research") ||
               lowerText.Contains("knowledge") || lowerText.Contains("cipher") || lowerText.Contains("codex");
    }

    /// <summary>
    /// Computes the live finite or infinite supply of a placed world tile source.
    /// Decorative metal bar stacks and sparse tiles (&lt; 20 tiles) stay finite so small world-gen
    /// accents (such as 5 placed Hellstone Bars) cannot unlock high-cost recipes.
    /// </summary>
    public static int ComputeWorldTileSupply(
        int tileCount,
        bool isMetalBarOnly,
        int chestCount,
        int ownedNow,
        int infiniteSupply = InfiniteSupply)
    {
        bool isFinite = isMetalBarOnly || tileCount < 20;
        if (!isFinite) return infiniteSupply;
        long total = Math.Max(0, tileCount) + Math.Max(0, chestCount) + Math.Max(0, ownedNow);
        return (int)Math.Min(infiniteSupply, Math.Max(1L, total));
    }

    /// <summary>
    /// Estimates progression tier requirements for fishing crates and Dungeon/Underworld lockboxes.
    /// Restricted strictly to crates and lockboxes so raw materials like Obsidian are never misclassified.
    /// </summary>
    public static float EstimateCrateOrLockboxStage(string itemName, bool isFishingCrate, bool isHmCrate)
    {
        if (isHmCrate) return 7f;
        if (string.IsNullOrWhiteSpace(itemName)) return 0f;
        string s = itemName.ToLowerInvariant();
        bool isLockbox = s.Contains("lock box") || s.Contains("lockbox");
        if (!isFishingCrate && !isLockbox) return 0f;
        if (s.Contains("dungeon") || s.Contains("stockade") || isLockbox)
            return 5f;
        if (s.Contains("obsidian") || s.Contains("hellstone"))
            return 3f;
        return 0f;
    }

    /// <summary>
    /// Allows the generic fishing-crate fallback only when IL CatchFish analysis found no explicit
    /// fishing source for the crate. When CatchFish IL already analyzed a crate (for example,
    /// Calamity's Monolith Crate requiring Hardmode Astral Infection), its live fishing gate is
    /// authoritative and must not be bypassed by the fallback.
    /// </summary>
    public static bool ShouldUseFishingCrateFallback(
        bool isFishingCrate,
        bool hasAnalyzedFishingSource,
        bool isHardmodeCrate,
        bool hardMode,
        bool crateStageGateMet)
    {
        return isFishingCrate &&
               !hasAnalyzedFishingSource &&
               (hardMode || !isHardmodeCrate) &&
               crateStageGateMet;
    }

    /// <summary>
    /// Blocks opposite-evil Pre-Hardmode fishing crates in non-Drunk worlds.
    /// </summary>
    public static bool IsOppositeEvilCrate(string displayName, bool isCrimsonWorld, bool hardMode, bool drunkWorld)
    {
        if (hardMode || drunkWorld || string.IsNullOrWhiteSpace(displayName)) return false;
        string s = displayName.ToLowerInvariant();
        if (!s.Contains("crate")) return false;
        if (isCrimsonWorld && (s.Contains("corrupt") || s.Contains("defiled"))) return true;
        if (!isCrimsonWorld && (s.Contains("crimson") || s.Contains("hematic"))) return true;
        return false;
    }

    /// <summary>
    /// Prevents unlocked modded Hardmode-structure chests (for example, biomes generated at worldgen
    /// with Hardmode bars or LightRed+ weapons) from leaking Hardmode items into Pre-Hardmode.
    /// Custom ModRarity IDs (&gt;= vanillaRarityCount) are never assumed Hardmode.
    /// </summary>
    public static bool IsPreHardmodeChestItemBlocked(int rare, int vanillaRarityCount, bool requiresHardmodeTile, bool hardMode)
    {
        if (hardMode) return false;
        if (requiresHardmodeTile) return true;
        return rare >= VanillaLightRedRarity && !IsCustomModRarity(rare, vanillaRarityCount);
    }

    /// <summary>
    /// Classifies static bool fields and zero-argument static bool getters as permanent
    /// world-progression flags vs difficulty/world-mode flags.
    /// </summary>
    public static void ClassifyStaticFlag(string declaringType, string memberName, out bool accepted, out bool isProgressionCore)
    {
        accepted = false;
        isProgressionCore = false;
        if (string.IsNullOrWhiteSpace(memberName)) return;

        string m = memberName.ToLowerInvariant();
        if (m.StartsWith("get_")) m = m[4..];
        string t = (declaringType ?? "").ToLowerInvariant();

        if (m == "hardmode" || m.StartsWith("downed") || m.Contains("downed") ||
            m.Contains("hasdefeated") ||
            (t == "npc" && m.StartsWith("saved")))
        {
            accepted = true;
            isProgressionCore = true;
            return;
        }

        if (m == "expertmode" || m == "mastermode" || m == "revenge" || m == "death" ||
            m == "eternitymode" || m == "masochistmode" ||
            m == "getfixedboi" || m == "fortheworthy" || m == "zenithworld")
        {
            accepted = true;
            isProgressionCore = false;
        }
    }

    public static bool IsWorldSeedOrModeFlag(string memberName)
    {
        if (string.IsNullOrWhiteSpace(memberName)) return false;
        string m = memberName.ToLowerInvariant();
        if (m.StartsWith("get_")) m = m[4..];
        return m is "remixworld" or "drunkworld" or "notthebeesworld" or "getgoodworld"
            or "tenthanniversaryworld" or "dontstarveworld" or "notrapsworld" or "zenithworld"
            or "crimson" or "xmas" or "halloween";
    }

    /// <summary>
    /// Maps progression-gated zone or biome helper names (vanilla Zone* getters and common mod
    /// helpers like InAstral, PillarZone, ZoneAbyssLayer*) to a canonical gate tag.
    /// Returns null for Pre-Boss reachable zones (Forest, Snow, Jungle, Underworld, etc.).
    /// </summary>
    public static string ClassifyGatedZoneTag(string zoneOrHelperName)
    {
        if (string.IsNullOrWhiteSpace(zoneOrHelperName)) return null;
        string z = zoneOrHelperName.ToLowerInvariant();
        if (z.StartsWith("get_")) z = z[4..];

        // Ignore negative/exclusion helpers such as NoZoneAllowWater or NotInHallow
        if (z.StartsWith("no") || z.Contains("notin")) return null;

        if (z.Contains("hallow") || z.Contains("astral")) return "hardmode";
        if (z.Contains("dungeon") || z.Contains("abyss")) return "skeletron";
        if (z.Contains("lihzhard") || z.Contains("temple")) return "golem";
        if (z.Contains("meteor")) return "evilboss";
        if (z.Contains("tower") || z.Contains("pillar")) return "cultist";
        if (z.Contains("corrupt")) return "corrupt";
        if (z.Contains("crimson")) return "crimson";
        return null;
    }
}
