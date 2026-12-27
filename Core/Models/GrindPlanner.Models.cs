using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;

namespace ProgressionHelper.Core;

public enum GrindActionKind
{
    Have,
    Craft,
    Buy,
    Farm,
    Shimmer,
    OpenBag,
    Mine,
    Explore
}

public sealed class GrindMobDropEntry
{
    public int NpcType { get; init; }
    public string NpcName { get; init; } = "";
    public string Biomes { get; init; } = "";
    public float DropRate { get; init; }
    public bool IsBoss { get; init; }
    public bool IsEvent { get; init; }
    public bool IsGlobalDrop { get; init; }
    public bool KilledInWorld { get; init; }
}

public sealed class GrindTreeNode
{
    public int ItemType { get; init; }
    public string DisplayName { get; init; } = "";
    public int RequiredCount { get; init; } = 1;
    public int OwnedCount { get; init; }
    public int Depth { get; init; }
    public GrindActionKind Kind { get; set; }
    public GrindActionKind RouteKind { get; set; }
    public string ActionSummary { get; set; } = "";
    public string RouteSummary { get; set; } = "";
    public string SecondaryInfo { get; set; } = "";
    public List<string> AlternateRoutes { get; } = new();
    public List<GrindMobDropEntry> MobDrops { get; } = new();
    public List<GrindTreeNode> Children { get; } = new();
    public bool IsComplete => OwnedCount >= RequiredCount;
}

public enum AcqGraphNodeKind
{
    Item,
    MobDrop,
    ShopNpc,
    WorldSource
}

public sealed class AcqGraphNode
{
    public int Id { get; init; }
    public AcqGraphNodeKind Kind { get; init; }
    public int Depth { get; init; }
    public int ItemType { get; init; }
    public int NpcType { get; init; }
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string StationLabel { get; init; } = "";
    public int RequiredCount { get; init; } = 1;
    public int OwnedCount { get; init; }
    public bool IsOwned => Kind == AcqGraphNodeKind.Item && OwnedCount >= RequiredCount;
    public GrindActionKind RouteKind { get; init; }
    public float DropRate { get; init; }
    public bool IsBoss { get; init; }
    public bool IsEvent { get; init; }
    public bool IsGlobalDrop { get; init; }
    public bool KilledInWorld { get; init; }
    public int PriceCopper { get; init; }
    public bool InStock { get; init; }
    public string TooltipText { get; init; } = "";

    public float X { get; set; }
    public float Y { get; set; }
    public float Width { get; set; }
    public float Height { get; set; }
    public List<int> ChildIds { get; } = new();
}

public sealed class AcqGraphEdge
{
    public int FromId { get; init; }
    public int ToId { get; init; }
    public string Label { get; init; } = "";
    public GrindActionKind Kind { get; init; }
    public bool IsSatisfied { get; init; }
}

public sealed class AcquisitionGraph
{
    public int RootItemType { get; init; }
    public List<AcqGraphNode> Nodes { get; } = new();
    public Dictionary<int, AcqGraphNode> NodesById { get; } = new();
    public Dictionary<int, int> ParentById { get; } = new();
    public List<AcqGraphEdge> Edges { get; } = new();
    public float BoundsMinX { get; set; }
    public float BoundsMinY { get; set; }
    public float BoundsMaxX { get; set; }
    public float BoundsMaxY { get; set; }
    public int CraftNodeCount { get; set; }
    public int MobSourceCount { get; set; }
    public int MissingItemCount { get; set; }
}

public sealed class CraftActionStep
{
    public int ItemType { get; init; }
    public string DisplayName { get; init; } = "";
    public string StationName { get; init; } = "By Hand";
    public int MissingCount { get; init; }
}

public sealed class NpcBuyItem
{
    public int ItemType { get; init; }
    public string DisplayName { get; init; } = "";
    public int CountNeeded { get; set; }
    public int UnitPriceCopper { get; init; }
    public bool InStockNow { get; init; }
}

public sealed class NpcBuyGroup
{
    public string NpcName { get; init; } = "";
    public List<NpcBuyItem> Items { get; } = new();
    public int TotalCopper => Items.Sum(i => i.UnitPriceCopper * i.CountNeeded);
}

public sealed class MobFarmItem
{
    public int ItemType { get; init; }
    public string DisplayName { get; init; } = "";
    public int CountNeeded { get; set; }
    public float DropRate { get; init; }
    public List<string> AlternateMobs { get; } = new();
}

public sealed class MobFarmGroup
{
    public string MobName { get; init; } = "";
    public string Biomes { get; init; } = "";
    public bool IsBoss { get; init; }
    public List<MobFarmItem> Items { get; } = new();
}

public sealed class GatherResourceStep
{
    public int ItemType { get; init; }
    public string DisplayName { get; init; } = "";
    public int CountNeeded { get; set; }
    public int RequiredPickPower { get; init; }
    public string Hint { get; init; } = "";
}

public sealed class GrindActionPlan
{
    public List<CraftActionStep> ReadyToCraft { get; } = new();
    public List<NpcBuyGroup> NpcPurchases { get; } = new();
    public List<MobFarmGroup> MobFarms { get; } = new();
    public List<GatherResourceStep> ResourcesToGather { get; } = new();
    public List<string> StationsNeeded { get; } = new();
}

public sealed class UpgradeCheckItem
{
    public string Label { get; init; } = "";
    public string Status { get; init; } = "";
    public bool Done { get; init; }
    public int PinItemType { get; init; }
}

public sealed class ProgressionCompassSnapshot
{
    public StageEntry NextBoss { get; init; }
    public int NextBossSummonItem { get; init; }
    public int CurrentPickPower { get; init; }
    public ItemNode BestObtainablePickaxe { get; init; }
    public bool HasWings { get; init; }
    public ItemNode BestObtainableWings { get; init; }
    public List<UpgradeCheckItem> PermanentUpgrades { get; } = new();
}
