using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;

namespace ProgressionHelper.Core;

public static partial class GrindPlanner
{
    public static string FormatCoins(int copper)
    {
        if (copper <= 0) return "Free";
        int p = copper / 1000000;
        int g = (copper % 1000000) / 10000;
        int s = (copper % 10000) / 100;
        int c = copper % 100;
        var parts = new List<string>();
        if (p > 0) parts.Add($"{p}p");
        if (g > 0) parts.Add($"{g}g");
        if (s > 0) parts.Add($"{s}s");
        if (c > 0 && p == 0 && g == 0) parts.Add($"{c}c");
        return parts.Count > 0 ? string.Join(" ", parts) : "1c";
    }

    /// <summary>
    /// Builds a cycle-safe, multi-route recursive acquisition tree for any item.
    /// Always populates routes/children for the root node (and all nodes when expandOwned is true)
    /// so players can inspect crafting trees and mob sources even for items they already own.
    /// </summary>
    public static GrindTreeNode BuildTree(int itemType, int requiredCount, PlannerPlayer mp, bool progMode, int maxDepth = 3, bool expandOwned = false)
    {
        var visited = new HashSet<int>();
        return BuildTreeRecursive(itemType, Math.Max(1, requiredCount), mp, progMode, 0, maxDepth, visited, expandOwned);
    }

    private static GrindTreeNode BuildTreeRecursive(
        int itemType, int requiredCount, PlannerPlayer mp, bool progMode, int depth, int maxDepth, HashSet<int> visited, bool expandOwned)
    {
        ProgressionGraph.ItemsById.TryGetValue(itemType, out ItemNode node);
        OwnershipInfo own = OwnershipScanner.Get(itemType, mp);
        int owned = own.TotalOwnedNow;
        bool isComplete = owned >= requiredCount;

        var tree = new GrindTreeNode
        {
            ItemType = itemType,
            DisplayName = node?.DisplayName ?? Lang.GetItemNameValue(itemType),
            RequiredCount = requiredCount,
            OwnedCount = owned,
            Depth = depth
        };

        // For nested ingredients that are already owned, stop recursing unless expandOwned is explicitly requested.
        // For the root item (depth == 0), always resolve its recipe and mob sources so clicking Graph shows them.
        if (isComplete && depth > 0 && !expandOwned)
        {
            tree.Kind = GrindActionKind.Have;
            tree.RouteKind = GrindActionKind.Have;
            tree.ActionSummary = $"Owned ({own.FormatLocations()})";
            tree.RouteSummary = tree.ActionSummary;
            return tree;
        }

        if (node == null)
        {
            tree.Kind = isComplete ? GrindActionKind.Have : GrindActionKind.Explore;
            tree.RouteKind = GrindActionKind.Explore;
            tree.RouteSummary = "World / Exploration";
            tree.ActionSummary = isComplete ? $"Owned ({own.FormatLocations()})" : tree.RouteSummary;
            return tree;
        }

        // Gather all viable acquisition routes so every alternative source is visible.
        var liveShops = node.Shops
            .Where(s => !progMode || ProgressionGraph.IsShopLiveUnlocked(s, node, Main.hardMode))
            .ToList();
        var liveDrops = node.Drops
            .Where(d => !progMode || ProgressionGraph.IsDropLiveObtainable(d, node, Main.LocalPlayer))
            .GroupBy(d => d.NpcName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.DropRate).ThenByDescending(x => x.IsBoss).First())
            .OrderByDescending(d => d.DropRate)
            .ThenByDescending(d => !d.IsGlobalDrop && ProgressionGraph.HasKilledNpc(d.NpcType))
            .ThenBy(d => d.NpcName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (DropSourceInfo d in liveDrops.Take(16))
        {
            tree.MobDrops.Add(new GrindMobDropEntry
            {
                NpcType = d.NpcType,
                NpcName = d.NpcName,
                Biomes = d.BestiaryBiomes ?? "",
                DropRate = d.DropRate,
                IsBoss = d.IsBoss,
                IsEvent = d.IsEvent,
                IsGlobalDrop = d.IsGlobalDrop,
                KilledInWorld = !d.IsGlobalDrop && ProgressionGraph.HasKilledNpc(d.NpcType)
            });
        }
        var liveBags = node.FromBags
            .Where(b => ProgressionGraph.ItemsById.TryGetValue(b.BagItemType, out ItemNode bn) &&
                        (!progMode || ((bn.IsLiveObtainable || OwnershipScanner.Get(b.BagItemType, mp).TotalOwnedNow > 0) &&
                                       ProgressionGraph.AreBagConditionsLiveMet(b, Main.LocalPlayer))))
            .OrderByDescending(b => OwnershipScanner.Get(b.BagItemType, mp).TotalOwnedNow)
            .Select(b => b.BagItemType)
            .ToList();
        var liveShimmers = node.ShimmerFrom
            .Where(s => ProgressionGraph.ItemsById.TryGetValue(s, out ItemNode sn) &&
                        !ProgressionGraph.IsShimmerTransformLockedLive(s) &&
                        (!progMode || sn.IsLiveObtainable || OwnershipScanner.Get(s, mp).TotalOwnedNow > 0))
            .OrderByDescending(s => OwnershipScanner.Get(s, mp).TotalOwnedNow)
            .ToList();
        RecipeSourceInfo bestRecipe = (depth > 0 && IsBaseWorldResource(node))
            ? null
            : SelectBestRecipe(node, mp, progMode, visited, allowReversible: false);

        // Pick the smartest primary route (Buy in-stock > Craft > Farm > OpenBag > Shimmer > Mine > Explore)
        bool pickedPrimary = false;

        if (bestRecipe != null && !pickedPrimary)
        {
            pickedPrimary = true;
            tree.Kind = GrindActionKind.Craft;
            string station = bestRecipe.RequiredTiles.Count == 0
                ? "By Hand"
                : string.Join(", ", bestRecipe.RequiredTiles.Select(ProgressionGraph.GetStationName));
            bool readyNow = ProgressionGraph.IsCraftableNow(node, mp);
            tree.ActionSummary = readyNow ? $"READY TO CRAFT at {station}" : $"Craft at {station}";

            int missing = isComplete ? requiredCount : Math.Max(1, requiredCount - owned);
            int craftsNeeded = (int)Math.Ceiling((double)missing / Math.Max(1, bestRecipe.ResultStack));

            if (depth < maxDepth && visited.Add(itemType))
            {
                foreach (var (ingType, ingStack) in bestRecipe.Ingredients)
                {
                    int totalIngNeed = ingStack * craftsNeeded;
                    tree.Children.Add(BuildTreeRecursive(ingType, totalIngNeed, mp, progMode, depth + 1, maxDepth, visited, expandOwned));
                }
                visited.Remove(itemType);
            }
        }

        if (liveShops.Count > 0)
        {
            ShopSourceInfo s = liveShops[0];
            string desc = $"Buy from {s.NpcName} ({FormatCoins(s.PriceCopper)})";
            if (!pickedPrimary)
            {
                pickedPrimary = true;
                tree.Kind = GrindActionKind.Buy;
                tree.ActionSummary = desc;
            }
            else tree.AlternateRoutes.Add(desc);
        }

        if (liveDrops.Count > 0)
        {
            DropSourceInfo d = liveDrops[0];
            string rate = d.DropRate > 0f ? $" {d.DropRate * 100f:0.#}%" : "";
            string bio = !string.IsNullOrEmpty(d.BestiaryBiomes) ? $" [{d.BestiaryBiomes}]" : "";
            string desc = $"Farm {d.NpcName}{bio}{rate}";
            if (!pickedPrimary)
            {
                pickedPrimary = true;
                tree.Kind = GrindActionKind.Farm;
                tree.ActionSummary = desc;
                if (liveDrops.Count > 1)
                    tree.SecondaryInfo = $"+{liveDrops.Count - 1} other mob(s)";
            }
            else
            {
                string extra = liveDrops.Count > 1 ? $" (+{liveDrops.Count - 1} more)" : "";
                tree.AlternateRoutes.Add(desc + extra);
            }
        }

        if (liveBags.Count > 0)
        {
            int bagId = liveBags[0];
            string desc = $"Open {Lang.GetItemNameValue(bagId)}";
            if (!pickedPrimary)
            {
                pickedPrimary = true;
                tree.Kind = GrindActionKind.OpenBag;
                tree.ActionSummary = desc;
                if (depth < maxDepth && visited.Add(itemType))
                {
                    tree.Children.Add(BuildTreeRecursive(bagId, 1, mp, progMode, depth + 1, maxDepth, visited, expandOwned));
                    visited.Remove(itemType);
                }
            }
            else tree.AlternateRoutes.Add(desc);
        }

        if (liveShimmers.Count > 0)
        {
            int srcId = liveShimmers[0];
            string desc = $"Shimmer {Lang.GetItemNameValue(srcId)}";
            if (!pickedPrimary)
            {
                pickedPrimary = true;
                tree.Kind = GrindActionKind.Shimmer;
                tree.ActionSummary = desc;
                if (depth < maxDepth && visited.Add(itemType))
                {
                    int shimmerQty = isComplete ? requiredCount : Math.Max(1, requiredCount - owned);
                    tree.Children.Add(BuildTreeRecursive(srcId, shimmerQty, mp, progMode, depth + 1, maxDepth, visited, expandOwned));
                    visited.Remove(itemType);
                }
            }
            else tree.AlternateRoutes.Add(desc);
        }

        if (!pickedPrimary)
        {
            if (node.ScriptedReward != null && (!progMode || node.IsLiveObtainable))
            {
                tree.Kind = GrindActionKind.Explore;
                tree.ActionSummary = node.ScriptedReward.SourceClause;
                if (node.ScriptedReward.RequiredItemType > 0 && depth < maxDepth && visited.Add(itemType))
                {
                    tree.Children.Add(BuildTreeRecursive(node.ScriptedReward.RequiredItemType, 1, mp, progMode, depth + 1, maxDepth, visited, expandOwned));
                    visited.Remove(itemType);
                }
            }
            else if (node.RequiredPickPower > 0 || node.IsOreOrBar)
            {
                tree.Kind = GrindActionKind.Mine;
                tree.ActionSummary = node.RequiredPickPower > 0
                    ? $"Mine ore/tile (Min Pick: {node.RequiredPickPower}%)"
                    : "Mine / Gather in world";
            }
            else
            {
                tree.Kind = GrindActionKind.Explore;
                tree.ActionSummary = "Explore chests, fishing, or world loot";
            }
        }

        tree.RouteKind = tree.Kind;
        tree.RouteSummary = tree.ActionSummary;
        if (isComplete)
        {
            tree.Kind = GrindActionKind.Have;
            tree.ActionSummary = $"Owned ({own.FormatLocations()})";
        }

        return tree;
    }

    /// <summary>
    /// Detects 1-ingredient reversible conversion recipes (Wall <-> Block, Platform <-> Wood,
    /// Ore <-> Alt-Ore, Bar <-> Alt-Bar, Evil-Swap like Vertebra <-> Rotten Chunk) dynamically with zero hardcoding.
    /// </summary>
    private static bool IsReversibleConversionRecipe(int resultType, RecipeSourceInfo rec)
    {
        if (rec == null || rec.Ingredients.Count != 1) return false;
        int ingType = rec.Ingredients[0].ItemType;
        if (ingType == resultType) return true;
        if (!ProgressionGraph.ItemsById.TryGetValue(ingType, out ItemNode ingNode)) return false;

        foreach (RecipeSourceInfo rev in ingNode.Recipes)
        {
            if (rev.Ingredients.Count == 1 && rev.Ingredients[0].ItemType == resultType)
                return true;
        }
        return false;
    }

    private static bool IsReversibleShimmerPair(int itemA, int itemB)
    {
        if (itemA == itemB) return true;
        if (ProgressionGraph.ItemsById.TryGetValue(itemB, out ItemNode nodeB) && nodeB.ShimmerFrom.Contains(itemA))
            return true;
        return false;
    }

    /// <summary>
    /// Identifies raw naturally harvestable world resources (natural terrain blocks, ores, Fallen Stars, Cobweb,
    /// Obsidian, Cloud, Sand, Stone, Wood) that have no non-reversible vanilla crafting recipe so the graph treats
    /// them as clean base gather/mine leaves instead of chasing wall-conversion or mod-swap loops.
    /// </summary>
    private static bool IsBaseWorldResource(ItemNode node)
    {
        if (node == null) return false;
        if (node.ItemType == ItemID.FallenStar) return true;
        if (node.CreateTile >= 0 && node.CreateTile < TileID.Sets.Ore.Length && TileID.Sets.Ore[node.CreateTile])
            return true;

        if (node.CreateTile >= 0 && node.CreateTile != TileID.MetalBars &&
            WorldSourceScanner.WorldTileItemMinPick.ContainsKey(node.ItemType))
        {
            bool hasRealVanillaCraft = node.Recipes.Any(r =>
                r.IsVanillaRecipe && r.Ingredients.Count > 0 && !IsReversibleConversionRecipe(node.ItemType, r));
            if (!hasRealVanillaCraft)
                return true;
        }
        return false;
    }

    private static RecipeSourceInfo SelectBestRecipe(
        ItemNode node,
        PlannerPlayer mp,
        bool progMode,
        HashSet<int> forbiddenAncestors = null,
        bool allowReversible = true)
    {
        if (node == null || node.Recipes.Count == 0) return null;
        RecipeSourceInfo best = null;
        int bestScore = int.MinValue;

        foreach (RecipeSourceInfo rec in node.Recipes)
        {
            if (rec.Ingredients.Count == 0) continue;

            bool reversible = IsReversibleConversionRecipe(node.ItemType, rec);
            if (reversible && !allowReversible)
                continue;

            int score = 0;
            bool allLive = true;
            bool hitsAncestor = false;

            foreach (var (ingType, reqStack) in rec.Ingredients)
            {
                if (forbiddenAncestors != null && forbiddenAncestors.Contains(ingType))
                {
                    hitsAncestor = true;
                    break;
                }
                if (progMode && ProgressionGraph.ItemsById.TryGetValue(ingType, out ItemNode ing) && !ing.IsLiveObtainable)
                    allLive = false;
                int owned = ProgressionGraph.GetOwnedForIngredientOrGroup(ingType, rec.AcceptedGroups, mp);
                if (owned >= reqStack) score += 16;
                else if (owned > 0) score += 4;
            }

            if (hitsAncestor) continue;
            if (!allLive && progMode) continue;

            // Prefer canonical vanilla / real crafting recipes over reversible 1-to-1 conversions or mod-added swaps
            if (rec.IsVanillaRecipe) score += 12;
            if (reversible) score -= 200;
            score -= rec.Ingredients.Count * 2;

            if (score > bestScore)
            {
                bestScore = score;
                best = rec;
            }
        }
        return best;
    }

    /// <summary>
    /// Aggregates all pinned Grind Checklist items into a single consolidated Action Plan:
    /// Craft Now -> Buy From NPCs -> Farm Mobs (grouped by Mob + Biome) -> Mine/Gather -> Stations Needed.
    /// </summary>
    public static GrindActionPlan BuildActionPlan(PlannerPlayer mp, bool progMode)
    {
        var plan = new GrindActionPlan();
        if (mp == null || mp.PinnedGrindIds.Count == 0) return plan;

        var buyByNpc = new Dictionary<string, NpcBuyGroup>(StringComparer.OrdinalIgnoreCase);
        var farmByMob = new Dictionary<string, MobFarmGroup>(StringComparer.OrdinalIgnoreCase);
        var gatherByItem = new Dictionary<int, GatherResourceStep>();
        var stationsNeeded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void CollectLeaves(GrindTreeNode n)
        {
            if (n == null || n.IsComplete) return;
            int missing = Math.Max(1, n.RequiredCount - n.OwnedCount);
            ProgressionGraph.ItemsById.TryGetValue(n.ItemType, out ItemNode itemNode);

            if (n.Kind == GrindActionKind.Craft)
            {
                // Track missing crafting stations
                if (itemNode != null)
                {
                    RecipeSourceInfo rec = SelectBestRecipe(itemNode, mp, progMode);
                    if (rec != null)
                    {
                        foreach (int tile in rec.RequiredTiles)
                        {
                            string stName = ProgressionGraph.GetStationName(tile);
                            if (ProgressionGraph.TileToPlacingItems.TryGetValue(tile, out List<int> stItems) &&
                                stItems.Count > 0 &&
                                !stItems.Any(id => OwnershipScanner.Get(id, mp).TotalOwnedNow > 0))
                                stationsNeeded.Add(stName);
                        }
                    }
                }

                bool allChildrenOwned = n.Children.Count > 0 && n.Children.All(c => c.IsComplete);
                if (allChildrenOwned)
                {
                    if (!plan.ReadyToCraft.Any(r => r.ItemType == n.ItemType))
                    {
                        plan.ReadyToCraft.Add(new CraftActionStep
                        {
                            ItemType = n.ItemType,
                            DisplayName = n.DisplayName,
                            StationName = n.ActionSummary.Replace("READY TO CRAFT at ", "").Replace("Craft at ", ""),
                            MissingCount = missing
                        });
                    }
                }
                else
                {
                    foreach (GrindTreeNode child in n.Children)
                        CollectLeaves(child);
                }
                return;
            }

            if (n.Kind == GrindActionKind.Buy && itemNode != null && itemNode.Shops.Count > 0)
            {
                ShopSourceInfo s = itemNode.Shops.FirstOrDefault(sh => !progMode || ProgressionGraph.IsShopLiveUnlocked(sh, itemNode, Main.hardMode)) ?? itemNode.Shops[0];
                if (!buyByNpc.TryGetValue(s.NpcName, out NpcBuyGroup grp))
                {
                    grp = new NpcBuyGroup { NpcName = s.NpcName };
                    buyByNpc[s.NpcName] = grp;
                }
                var existing = grp.Items.FirstOrDefault(i => i.ItemType == n.ItemType);
                if (existing != null) existing.CountNeeded += missing;
                else grp.Items.Add(new NpcBuyItem
                {
                    ItemType = n.ItemType,
                    DisplayName = n.DisplayName,
                    CountNeeded = missing,
                    UnitPriceCopper = s.PriceCopper,
                    InStockNow = s.Conditions.All(ProgressionGraph.IsConditionReachableLive)
                });
                return;
            }

            if (n.Kind == GrindActionKind.Farm && itemNode != null && itemNode.Drops.Count > 0)
            {
                var rankedDrops = itemNode.Drops
                    .Where(dr => !progMode || ProgressionGraph.IsDropLiveObtainable(dr, itemNode, Main.LocalPlayer))
                    .GroupBy(dr => dr.NpcName, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderByDescending(x => x.DropRate).ThenByDescending(x => x.IsBoss).First())
                    .OrderByDescending(dr => dr.DropRate)
                    .ThenByDescending(dr => !dr.IsGlobalDrop && ProgressionGraph.HasKilledNpc(dr.NpcType))
                    .ToList();

                DropSourceInfo d = rankedDrops.FirstOrDefault() ?? itemNode.Drops[0];

                if (!farmByMob.TryGetValue(d.NpcName, out MobFarmGroup grp))
                {
                    grp = new MobFarmGroup
                    {
                        MobName = d.NpcName,
                        Biomes = d.BestiaryBiomes,
                        IsBoss = d.IsBoss
                    };
                    farmByMob[d.NpcName] = grp;
                }
                var existing = grp.Items.FirstOrDefault(i => i.ItemType == n.ItemType);
                if (existing != null) existing.CountNeeded += missing;
                else
                {
                    var mfItem = new MobFarmItem
                    {
                        ItemType = n.ItemType,
                        DisplayName = n.DisplayName,
                        CountNeeded = missing,
                        DropRate = d.DropRate
                    };
                    foreach (DropSourceInfo alt in rankedDrops.Skip(1).Take(4))
                    {
                        string altRate = alt.DropRate > 0f ? $" ({alt.DropRate * 100f:0.#}%)" : "";
                        mfItem.AlternateMobs.Add($"{alt.NpcName}{altRate}");
                    }
                    grp.Items.Add(mfItem);
                }
                return;
            }

            if ((n.Kind == GrindActionKind.OpenBag || n.Kind == GrindActionKind.Shimmer) && n.Children.Count > 0)
            {
                foreach (GrindTreeNode child in n.Children)
                    CollectLeaves(child);
                return;
            }

            if (!gatherByItem.TryGetValue(n.ItemType, out GatherResourceStep gs))
            {
                gs = new GatherResourceStep
                {
                    ItemType = n.ItemType,
                    DisplayName = n.DisplayName,
                    CountNeeded = missing,
                    RequiredPickPower = itemNode?.RequiredPickPower ?? 0,
                    Hint = n.ActionSummary
                };
                gatherByItem[n.ItemType] = gs;
            }
            else
            {
                gs.CountNeeded += missing;
            }
        }

        foreach (string fid in mp.PinnedGrindIds)
        {
            int itemType = ProgressionGraph.ResolveFullId(fid);
            if (itemType <= 0) continue;
            if (OwnershipScanner.Get(itemType, mp).TotalOwnedNow > 0) continue;
            GrindTreeNode tree = BuildTree(itemType, 1, mp, progMode, maxDepth: 3);
            CollectLeaves(tree);
        }

        plan.NpcPurchases.AddRange(buyByNpc.Values.OrderBy(g => g.NpcName));
        plan.MobFarms.AddRange(farmByMob.Values.OrderByDescending(g => g.IsBoss).ThenByDescending(g => g.Items.Count));
        plan.ResourcesToGather.AddRange(gatherByItem.Values.OrderByDescending(g => g.RequiredPickPower).ThenBy(g => g.DisplayName));
        plan.StationsNeeded.AddRange(stationsNeeded.OrderBy(s => s));
        return plan;
    }

    /// <summary>
    /// Builds the live Progression Compass for the current character and world.
    /// </summary>
    public static ProgressionCompassSnapshot BuildCompass(Player player, PlannerPlayer mp)
    {
        StageEntry nextBoss = BossDiscovery.Stages
            .Where(s => s.Kind == StageKind.Boss && !s.IsDowned())
            .OrderBy(s => s.Progression)
            .FirstOrDefault();

        int nextSummon = nextBoss?.SpawnItems.FirstOrDefault(id => id > 0) ?? 0;

        int curPick = 35;
        bool hasWings = false;
        if (player != null)
        {
            foreach (Item it in player.inventory)
                if (it != null && !it.IsAir && it.pick > curPick) curPick = it.pick;

            // Check live Terraria wing state (covers WingSlotExtra & all ModAccessorySlots) + armor + extra slots
            if (player.wings > 0 || player.wingsLogic > 0)
                hasWings = true;
            if (!hasWings)
            {
                foreach (Item it in player.armor)
                    if (it != null && !it.IsAir && it.wingSlot > 0) { hasWings = true; break; }
            }
            if (!hasWings)
            {
                foreach (Item it in OwnershipScanner.GetEquippedModAccessorySlots(player))
                    if (it != null && !it.IsAir && it.wingSlot > 0) { hasWings = true; break; }
            }
        }

        ItemNode bestPick = ProgressionGraph.AllNodes
            .Where(n => n.IsLiveObtainable && n.PickPower > curPick)
            .OrderByDescending(n => n.PickPower)
            .FirstOrDefault();

        ItemNode bestWings = ProgressionGraph.AllNodes
            .Where(n => n.IsLiveObtainable && n.IsWing)
            .OrderByDescending(n => n.MinProgression)
            .ThenByDescending(n => n.Rare)
            .FirstOrDefault();

        var snap = new ProgressionCompassSnapshot
        {
            NextBoss = nextBoss,
            NextBossSummonItem = nextSummon,
            CurrentPickPower = curPick,
            BestObtainablePickaxe = bestPick,
            HasWings = hasWings,
            BestObtainableWings = bestWings
        };

        if (player != null)
        {
            int targetLife = Main.hardMode && NPC.downedMechBossAny ? 500 : 400;
            snap.PermanentUpgrades.Add(new UpgradeCheckItem
            {
                Label = "Max Life",
                Status = $"{player.statLifeMax}/{targetLife}",
                Done = player.statLifeMax >= targetLife,
                PinItemType = player.statLifeMax < 400 ? ItemID.LifeCrystal : ItemID.LifeFruit
            });
            snap.PermanentUpgrades.Add(new UpgradeCheckItem
            {
                Label = "Max Mana",
                Status = $"{player.statManaMax}/200",
                Done = player.statManaMax >= 200,
                PinItemType = ItemID.ManaCrystal
            });
            snap.PermanentUpgrades.Add(new UpgradeCheckItem
            {
                Label = "Vital Crystal (Shimmer Life Crystal)",
                Status = player.usedAegisCrystal ? "Used" : "Missing",
                Done = player.usedAegisCrystal,
                PinItemType = ItemID.AegisCrystal
            });
            snap.PermanentUpgrades.Add(new UpgradeCheckItem
            {
                Label = "Arcane Crystal (Shimmer Mana Crystal)",
                Status = player.usedArcaneCrystal ? "Used" : "Missing",
                Done = player.usedArcaneCrystal,
                PinItemType = ItemID.ArcaneCrystal
            });
            snap.PermanentUpgrades.Add(new UpgradeCheckItem
            {
                Label = "Ambrosia (Shimmer Fruit)",
                Status = player.usedAmbrosia ? "Used" : "Missing",
                Done = player.usedAmbrosia,
                PinItemType = ItemID.Ambrosia
            });
            snap.PermanentUpgrades.Add(new UpgradeCheckItem
            {
                Label = "Gummy Worm (Shimmer Gold Worm)",
                Status = player.usedGummyWorm ? "Used" : "Missing",
                Done = player.usedGummyWorm,
                PinItemType = ItemID.GummyWorm
            });
            snap.PermanentUpgrades.Add(new UpgradeCheckItem
            {
                Label = "Galaxy Pearl (Shimmer Pink Pearl)",
                Status = player.usedGalaxyPearl ? "Used" : "Missing",
                Done = player.usedGalaxyPearl,
                PinItemType = ItemID.GalaxyPearl
            });
            snap.PermanentUpgrades.Add(new UpgradeCheckItem
            {
                Label = "Torch God's Favor",
                Status = player.unlockedBiomeTorches ? "Unlocked" : "Missing",
                Done = player.unlockedBiomeTorches,
                PinItemType = ItemID.TorchGodsFavor
            });
            if (Main.hardMode)
            {
                snap.PermanentUpgrades.Add(new UpgradeCheckItem
                {
                    Label = "Demon Heart (+1 Accessory Slot)",
                    Status = player.extraAccessory ? "Used" : "Missing",
                    Done = player.extraAccessory,
                    PinItemType = ItemID.DemonHeart
                });
                snap.PermanentUpgrades.Add(new UpgradeCheckItem
                {
                    Label = "Aegis Fruit (+4 Defense, Shimmer Life Fruit)",
                    Status = player.usedAegisFruit ? "Used" : "Missing",
                    Done = player.usedAegisFruit,
                    PinItemType = ItemID.AegisFruit
                });
            }
        }

        return snap;
    }
}
