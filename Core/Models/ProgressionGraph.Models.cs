using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Terraria;
using Terraria.GameContent.Bestiary;
using Terraria.GameContent.ItemDropRules;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.UI;

namespace ProgressionHelper.Core;

public enum PlannerCategory
{
    All,
    Weapons,
    Armor,
    Accessories,
    Potions,
    Tools,
    Materials
}

public sealed class DropSourceInfo
{
    public int NpcType { get; init; }
    public string NpcName { get; init; } = "";
    public string BestiaryBiomes { get; init; } = "";
    public string StageKey { get; set; } = "";
    public float StageProgression { get; set; }
    public float NpcSpawnProgression { get; set; }
    public float DropConditionProgression { get; set; }
    public float DropRate { get; set; }
    public bool IsBoss { get; set; }
    public bool IsEvent { get; init; }
    public bool IsGlobalDrop { get; init; }
    public bool IsUnmatchedBossPart { get; set; }
    public bool IsCorruptionOnlyMob { get; init; }
    public bool IsCrimsonOnlyMob { get; init; }
    public List<IItemDropRuleCondition> Conditions { get; set; } = new();
}

public sealed class RecipeSourceInfo
{
    public int ResultItemType { get; init; }
    public List<(int ItemType, int Stack)> Ingredients { get; init; } = new();
    public List<int> AcceptedGroups { get; init; } = new();
    public List<int> RequiredTiles { get; init; } = new();
    public List<Condition> Conditions { get; init; } = new();
    public int ResultStack { get; init; } = 1;
    public bool IsVanillaRecipe { get; init; }
}

public sealed class ShopSourceInfo
{
    public int NpcType { get; init; }
    public string NpcName { get; init; } = "";
    public int PriceCopper { get; init; }
    public List<Condition> Conditions { get; init; } = new();
    public float EstimatedProgression { get; init; }
    public bool IsDynamicLiveEntry { get; init; }
}

public sealed class BagSourceInfo
{
    public int BagItemType { get; init; }
    public float DropRate { get; init; }
    public List<IItemDropRuleCondition> Conditions { get; init; } = new();
}

public sealed class ScriptedRewardInfo
{
    public string SourceClause { get; init; } = "";
    public List<string> RequiredStageKeys { get; } = new();
    public bool RequireAllStages { get; set; } = true;
    public float RequiredVanillaTier { get; set; }
    public int RequiredItemType { get; set; }
    public bool RequiresHardmode { get; set; }
    public bool RequiresHardcore { get; set; }
    public bool RequiresPirates { get; set; }
    public bool RequiresMartians { get; set; }
    public bool RequiresPumpking { get; set; }
    public bool RequiresIceQueen { get; set; }
    public bool IsAnytimeBiome { get; set; }
    public bool IsRecognized =>
        RequiredStageKeys.Count > 0 ||
        RequiredVanillaTier > 0f ||
        RequiredItemType > 0 ||
        RequiresHardmode ||
        RequiresHardcore ||
        RequiresPirates ||
        RequiresMartians ||
        RequiresPumpking ||
        RequiresIceQueen ||
        IsAnytimeBiome;
}

public sealed class ItemNode
{
    public int ItemType { get; init; }
    public string FullId { get; init; } = "";
    public string ModName { get; init; } = "Terraria";
    public string InternalName { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public PlannerCategory Category { get; init; }
    public string ClassName { get; init; } = "Other";
    public HashSet<string> RelevantClasses { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool IsUniversalBenefit { get; set; }
    public bool IsVanity { get; set; }
    public bool IsBossLockedBag { get; set; }
    public bool IsTool { get; init; }
    public bool IsCatchableNpc { get; init; }
    public string TooltipPreview { get; set; } = "";
    public bool IsWhip { get; init; }
    public bool IsMinion { get; init; }
    public bool IsSentry { get; init; }
    public float MinionSlots { get; init; }
    public string PrimaryWeaponType { get; set; } = "";
    public HashSet<string> WeaponSubTypes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool IsWing { get; init; }
    public bool IsPotion { get; init; }
    public bool IsFood { get; init; }
    public bool IsFlask { get; init; }
    public bool IsHealingPotion { get; init; }
    public bool IsManaPotion { get; init; }
    public bool IsHook { get; init; }
    public bool IsMount { get; init; }
    public bool IsLightPet { get; init; }
    public bool IsAutoReuse { get; init; }
    public bool IsMobilityAcc { get; set; }
    public bool IsDamageAcc { get; set; }
    public bool IsDefenseAcc { get; set; }
    public bool IsOreOrBar { get; init; }
    public bool IsBossSummon { get; set; }
    public bool IsBagOrCrate { get; set; }
    public bool IsFishingCrate { get; init; }
    public bool IsHardmodeCrate { get; init; }
    public float CrateStageRequirement { get; init; }
    public bool HasVanillaRecipe { get; set; }
    public int Damage { get; init; }
    public float EstimatedDps { get; init; }
    public int Crit { get; init; }
    public int Defense { get; init; }
    public int Rare { get; init; }
    public int Value { get; init; }
    public int CreateTile { get; init; } = -1;
    public int HeadSlot { get; init; } = -1;
    public int BodySlot { get; init; } = -1;
    public int LegSlot { get; init; } = -1;
    public int PickPower { get; init; }
    public int AxePower { get; init; }
    public int HammerPower { get; init; }
    public int FishingPower { get; init; }
    public int ToolPower => Math.Max(Math.Max(PickPower, AxePower), Math.Max(HammerPower, FishingPower));
    public int RequiredPickPower { get; init; }
    public bool RequiresHardmodeTile { get; init; }

    public List<DropSourceInfo> Drops { get; } = new();
    public List<RecipeSourceInfo> Recipes { get; } = new();
    public List<int> UsedInItems { get; } = new();
    public List<ShopSourceInfo> Shops { get; } = new();
    public List<int> ShimmerFrom { get; } = new();
    public List<BagSourceInfo> FromBags { get; } = new();
    public List<int> BannerNpcIds { get; } = new();
    public List<DynamicSourceEntry> DynamicSources { get; } = new();
    public ScriptedRewardInfo ScriptedReward { get; set; }

    public float MinProgression { get; set; } = float.MaxValue;
    public string AssignedStageKey { get; set; } = "start";
    public bool HasVerifiedSource { get; set; }
    public bool HasOverrideStage { get; set; }
    public string CustomTip { get; set; } = "";

    // Computed from live world state (actual downed bosses, Hardmode, live shop conditions, live craftability)
    public bool IsLiveObtainable { get; set; }
    public int LiveMaxSupply { get; set; }
    public string LiveReason { get; set; } = "";

    public bool MatchesClassFilter(string className, bool includeUniversal)
    {
        if (string.IsNullOrEmpty(className) || className.Equals("All", StringComparison.OrdinalIgnoreCase))
            return true;
        // Real utility tools (pickaxes, axes, hammers, fishing rods, hooks, mounts) apply to every class
        if (Category == PlannerCategory.Tools && IsTool && RelevantClasses.Count == 0)
            return true;
        if (RelevantClasses.Contains(className))
            return true;
        if (includeUniversal && IsUniversalBenefit && RelevantClasses.Count == 0)
            return true;
        return false;
    }

    public string FormatClassSummary()
    {
        if (IsVanity) return "Vanity";
        if (IsCatchableNpc) return "NPC / Critter";
        if (RelevantClasses.Count > 0) return string.Join(" / ", RelevantClasses);
        return IsUniversalBenefit ? "Universal" : "General";
    }

    public static bool SafeConditionMet(Condition c)
    {
        try { return c == null || c.IsMet(); }
        catch { return false; }
    }
}

