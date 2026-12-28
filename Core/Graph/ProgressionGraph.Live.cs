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

public static partial class ProgressionGraph
{
    /// <summary>
    /// Recomputes live-world obtainability from downed bosses, Main.hardMode, NPC spawn gates,
    /// live shop conditions, world tiles, finite supply counts, and recipe propagation.
    /// </summary>
    public static bool RefreshLiveAvailability(bool force = false)
    {
        if (!IsBuilt || Main.gameMenu) return false;

        int sig = ComputeDownedSignature();
        int now = (int)Main.GameUpdateCount;
        if (!force && sig == _lastDownedSignature && now - LastLiveRefreshTick < 180)
            return false;

        _lastDownedSignature = sig;
        LastLiveRefreshTick = now;

        float worldProg = BossDiscovery.GetCurrentWorldProgression();
        bool hardMode = Main.hardMode;

        // Build lookup of downed stages & live spawnable/present Town NPCs (vanilla + modded CanTownNPCSpawn)
        var downedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "start" };
        foreach (StageEntry st in BossDiscovery.Stages)
            if (st.IsDowned()) downedKeys.Add(st.Key);

        RefreshLiveTownNpcAvailability(hardMode);
        RefreshDynamicActiveShops();
        HashSet<int> liveModTravelItems = ProbeModdedTravelShop();
        WorldSourceScanner.ScanIfNeeded(force: false);

        int maxLivePickPower = 35; // Starting Copper Pickaxe power
        Player localPlayer = Main.LocalPlayer;
        PlannerPlayer localModPlayer = null;
        if (localPlayer != null && localPlayer.active)
        {
            localModPlayer = localPlayer.GetModPlayer<PlannerPlayer>();
            maxLivePickPower = OwnershipScanner.GetMaxOwnedPickPower(localPlayer, defaultPower: 35);
        }

        // Seed base live availability from downed bosses, spawnable non-boss mobs, available shops,
        // user overrides, and natural world sources (respecting pickaxe power, Hardmode, and World Evil).
        foreach (ItemNode node in AllNodes)
        {
            node.IsLiveObtainable = false;
            node.LiveMaxSupply = 0;
            node.LiveReason = "";

            if (node.HasOverrideStage)
            {
                if (downedKeys.Contains(node.AssignedStageKey) ||
                    (node.MinProgression <= worldProg + 0.001f && (hardMode || node.MinProgression < 7f)))
                {
                    node.IsLiveObtainable = true;
                    node.LiveMaxSupply = InfiniteSupply;
                    node.LiveReason = "User Override";
                    if (node.PickPower > maxLivePickPower) maxLivePickPower = node.PickPower;
                }
                continue;
            }

            // Hardmode crates, opposite-evil Pre-Hardmode crates, & boss/biome-gated lockboxes require their real world stage
            if (node.IsHardmodeCrate && !hardMode) continue;
            if (node.CrateStageRequirement > 0f && !IsTierGateMet(node.CrateStageRequirement)) continue;
            if (node.IsBagOrCrate && !hardMode && !Main.drunkWorld && IsOppositeEvilCrate(node.DisplayName)) continue;

            // Dynamic ModItem.CanUseItem progression gate (e.g. CalamityMod/Roxcalibur checks Main.hardMode)
            if (!NpcSpawnAnalyzer.CanItemBeUsedLive(node.ItemType)) continue;

            // Direct boss and event drops (owning stage must be downed and drop conditions met).
            bool anyBossDropDowned = false;
            string downedBossName = "";
            foreach (DropSourceInfo d in node.Drops)
            {
                if (d.IsBoss)
                {
                    if (downedKeys.Contains(d.StageKey) && AreDropConditionsLiveMet(d, localPlayer))
                    {
                        anyBossDropDowned = true;
                        downedBossName = d.NpcName;
                        break;
                    }
                }
                else if (d.IsEvent)
                {
                    // Multi-tier events (Blood Moon, Goblin Army, Acid Rain, Old One's Army, modded events) enforce
                    // their detected tier, Hardmode, vanilla rarity, and drop conditions without blocking custom ModRarity.
                    bool vanillaHmRare = node.Rare >= ItemRarityID.LightRed && !IsCustomModRarity(node.Rare);
                    bool hmOk = hardMode || (d.StageProgression < 6.9f && !vanillaHmRare);
                    bool tierOk = IsTierGateMet(d.StageProgression) && IsRarityLiveUnlocked(node.Rare);
                    if (hmOk && tierOk && downedKeys.Contains(d.StageKey) && AreDropConditionsLiveMet(d, localPlayer))
                    {
                        anyBossDropDowned = true;
                        downedBossName = d.NpcName;
                        break;
                    }
                }
            }

            if (anyBossDropDowned)
            {
                node.IsLiveObtainable = true;
                node.LiveMaxSupply = InfiniteSupply;
                node.LiveReason = $"Boss / Event: {downedBossName}";
                if (node.PickPower > maxLivePickPower) maxLivePickPower = node.PickPower;
                continue;
            }

            // Boss Treasure Bags never unlock except by defeating their owning boss
            if (node.IsBossLockedBag)
                continue;

            // Regular mob and global biome drops (boss minions are already bound to their boss stage).
            foreach (DropSourceInfo d in node.Drops)
            {
                if (IsNonBossDropLiveObtainable(d, node, localPlayer, worldProg, hardMode, maxLivePickPower))
                {
                    node.IsLiveObtainable = true;
                    node.LiveMaxSupply = InfiniteSupply;
                    node.LiveReason = d.IsGlobalDrop ? "Biome / Global Drop" : $"Mob Drop: {d.NpcName}";
                    break;
                }
            }
            if (node.IsLiveObtainable)
            {
                if (node.PickPower > maxLivePickPower) maxLivePickPower = node.PickPower;
                continue;
            }

            // Town NPC shops (NPC must be moved in or spawnable, and all conditions reachable).
            foreach (ShopSourceInfo s in node.Shops)
            {
                if (!IsShopLiveUnlocked(s, node, hardMode)) continue;
                node.IsLiveObtainable = true;
                node.LiveMaxSupply = InfiniteSupply;
                node.LiveReason = $"Shop: {s.NpcName}";
                break;
            }
            if (node.IsLiveObtainable)
            {
                if (node.PickPower > maxLivePickPower) maxLivePickPower = node.PickPower;
                continue;
            }

            // IL-analyzed native sources (Traveling Merchant, fishing, Angler rewards, tree shaking).
            if (node.DynamicSources.Count > 0)
            {
                foreach (DynamicSourceEntry dyn in node.DynamicSources)
                {
                    if (!IsDynamicSourceLiveUnlocked(dyn, hardMode)) continue;
                    node.IsLiveObtainable = true;
                    node.LiveMaxSupply = InfiniteSupply;
                    node.LiveReason = dyn.SourceLabel;
                    break;
                }
                if (node.IsLiveObtainable)
                {
                    if (node.PickPower > maxLivePickPower) maxLivePickPower = node.PickPower;
                    continue;
                }
            }
            if (liveModTravelItems.Contains(node.ItemType))
            {
                node.IsLiveObtainable = true;
                node.LiveMaxSupply = InfiniteSupply;
                node.LiveReason = "Shop: Traveling Merchant";
                if (node.PickPower > maxLivePickPower) maxLivePickPower = node.PickPower;
                continue;
            }

            // Banners bound to their owning NPCs via Item.NPCtoBanner / ModNPC.BannerItem.
            if (node.BannerNpcIds.Count > 0)
            {
                foreach (int bNpcId in node.BannerNpcIds)
                {
                    if (IsBannerNpcKillableLive(bNpcId, downedKeys, worldProg, hardMode))
                    {
                        string mobName = Lang.GetNPCNameValue(bNpcId);
                        node.IsLiveObtainable = true;
                        node.LiveMaxSupply = InfiniteSupply;
                        node.LiveReason = string.IsNullOrWhiteSpace(mobName) ? "Mob Banner" : $"Banner: {mobName}";
                        break;
                    }
                }
                if (node.IsLiveObtainable)
                    continue;
            }

            // World sources: evaluate renewable sources (crates, liquid formation, abundant tiles) before finite
            // chest or decorative bar stacks so a few chests never cap a fishable crate below InfiniteSupply.
            {
                bool tileHmOk = hardMode || !node.RequiresHardmodeTile;
                int ownedNow = localModPlayer != null ? OwnershipScanner.Get(node.ItemType, localModPlayer).TotalOwnedNow : 0;
                int chestCount = WorldSourceScanner.WorldChestItemCounts.TryGetValue(node.ItemType, out int cc) ? cc : 0;

                bool hasAnalyzedFishingSource = node.DynamicSources.Any(d => d.Kind == DynamicSourceKind.Fishing);
                if (ProgressionRules.ShouldUseFishingCrateFallback(
                    node.IsFishingCrate,
                    hasAnalyzedFishingSource,
                    node.IsHardmodeCrate,
                    hardMode,
                    IsTierGateMet(node.CrateStageRequirement)))
                {
                    node.IsLiveObtainable = true;
                    node.LiveMaxSupply = InfiniteSupply;
                    node.LiveReason = "Fishing Crate";
                    continue;
                }

                if (node.ItemType == ItemID.FallenStar)
                {
                    node.IsLiveObtainable = true;
                    node.LiveMaxSupply = InfiniteSupply;
                    node.LiveReason = "Natural Sky Fall";
                    continue;
                }
                if ((node.CreateTile == TileID.Obsidian || node.CreateTile == TileID.HoneyBlock || node.CreateTile == TileID.CrispyHoneyBlock) &&
                    node.RequiredPickPower <= maxLivePickPower)
                {
                    node.IsLiveObtainable = true;
                    node.LiveMaxSupply = InfiniteSupply;
                    node.LiveReason = node.RequiredPickPower > 0 ? $"Liquid Formation (Pick {node.RequiredPickPower}%)" : "Liquid Formation";
                    continue;
                }

                if (tileHmOk &&
                    WorldSourceScanner.WorldTileItemMinPick.TryGetValue(node.ItemType, out int tileMinPick) &&
                    tileMinPick <= maxLivePickPower)
                {
                    int tileCount = WorldSourceScanner.WorldTileItemCounts.TryGetValue(node.ItemType, out int tc) ? tc : 1;
                    bool isMetalBarOnly = WorldSourceScanner.WorldMetalBarItems.Contains(node.ItemType);
                    int supply = ProgressionRules.ComputeWorldTileSupply(tileCount, isMetalBarOnly, chestCount, ownedNow, InfiniteSupply);
                    bool isFiniteDecorative = supply < InfiniteSupply;
                    node.IsLiveObtainable = true;
                    node.LiveMaxSupply = supply;
                    node.LiveReason = isFiniteDecorative
                        ? $"World Tile ({tileCount} in world)"
                        : (tileMinPick > 0 ? $"World Tile (Pick {tileMinPick}%)" : "World Tile / Harvest");
                    if (node.PickPower > maxLivePickPower) maxLivePickPower = node.PickPower;
                    continue;
                }

                if (WorldSourceScanner.WorldChestItems.Contains(node.ItemType) &&
                    !ProgressionRules.IsPreHardmodeChestItemBlocked(node.Rare, ItemRarityID.Count, node.RequiresHardmodeTile, hardMode))
                {
                    node.IsLiveObtainable = true;
                    node.LiveMaxSupply = Math.Min(InfiniteSupply, Math.Max(1, chestCount) + ownedNow);
                    node.LiveReason = chestCount > 1 ? $"World Chest / Shrine ({chestCount} in world)" : "World Chest / Shrine";
                    if (node.PickPower > maxLivePickPower) maxLivePickPower = node.PickPower;
                    continue;
                }
            }

            // Scripted or milestone rewards whose tooltip names a boss, event, or biome trigger.
            if (node.ScriptedReward != null && node.ScriptedReward.RequiredItemType <= 0 &&
                IsScriptedRewardLiveMet(node.ScriptedReward, downedKeys, localPlayer, hardMode))
            {
                node.IsLiveObtainable = true;
                node.LiveMaxSupply = InfiniteSupply;
                node.LiveReason = $"Milestone Reward: {node.ScriptedReward.SourceClause}";
                if (node.PickPower > maxLivePickPower) maxLivePickPower = node.PickPower;
                continue;
            }

            // Catchable critters (item.makeNPC > 0): check the critter NPC's own spawnability so mod-added
            // Hardmode recipes (like Golden Dipping Vat) do not lock Pre-Hardmode critters.
            if (node.IsCatchableNpc && node.BannerNpcIds.Count == 0 &&
                ContentSamples.ItemsByType != null && ContentSamples.ItemsByType.TryGetValue(node.ItemType, out Item critSample) &&
                critSample.makeNPC > 0)
            {
                int critNpc = critSample.makeNPC;
                bool hmOk = hardMode || node.Rare < ItemRarityID.LightRed || IsCustomModRarity(node.Rare);
                if (hmOk && IsBannerNpcKillableLive(critNpc, downedKeys, worldProg, hardMode))
                {
                    node.IsLiveObtainable = true;
                    node.LiveMaxSupply = InfiniteSupply;
                    node.LiveReason = "Bug Net / Critter";
                    continue;
                }
            }

            // Real ownership fallback: if the player owns this item in inventory, banks, Magic Storage,
            // or player chests (never unlooted world-gen chests), unlock it with its owned count.
            if (localModPlayer != null)
            {
                int heldQty = OwnershipScanner.Get(node.ItemType, localModPlayer).TotalOwnedNow;
                if (heldQty > 0)
                {
                    node.IsLiveObtainable = true;
                    node.LiveMaxSupply = Math.Min(InfiniteSupply, heldQty);
                    node.LiveReason = "Owned in Storage";
                    if (node.PickPower > maxLivePickPower) maxLivePickPower = node.PickPower;
                }
            }
        }

        // Fixed-point propagation across recipes, Shimmer, bags/crates, pickaxe tiers, and item rewards.
        // Enforces finite world supply so sparse placed bars (e.g. 5 Hellstone Bars) cannot unlock 20-bar recipes.
        var recipeSupplyBuf = new List<(int Available, int Required)>(8);
        for (int pass = 0; pass < 14; pass++)
        {
            bool changed = false;
            foreach (ItemNode node in AllNodes)
            {
                if ((node.IsLiveObtainable && node.LiveMaxSupply >= InfiniteSupply) || node.IsBossLockedBag) continue;
                if (!NpcSpawnAnalyzer.CanItemBeUsedLive(node.ItemType)) continue;
                if (node.IsHardmodeCrate && !hardMode) continue;
                if (node.CrateStageRequirement > 0f && !IsTierGateMet(node.CrateStageRequirement)) continue;
                if (node.IsBagOrCrate && !hardMode && !Main.drunkWorld && IsOppositeEvilCrate(node.DisplayName)) continue;

                // Natural mineable tile/ore unlocked by a newly reachable pickaxe tier (also upgrades finite
                // held/chest supply to full world supply once the required pickaxe becomes obtainable).
                if ((hardMode || !node.RequiresHardmodeTile) &&
                    WorldSourceScanner.WorldTileItemMinPick.TryGetValue(node.ItemType, out int tileMinPick) &&
                    tileMinPick > 0 && tileMinPick <= maxLivePickPower)
                {
                    int tileCount = WorldSourceScanner.WorldTileItemCounts.TryGetValue(node.ItemType, out int tc) ? tc : 1;
                    bool isMetalBarOnly = WorldSourceScanner.WorldMetalBarItems.Contains(node.ItemType);
                    int chestCount = WorldSourceScanner.WorldChestItemCounts.TryGetValue(node.ItemType, out int cc) ? cc : 0;
                    int ownedNow = localModPlayer != null ? OwnershipScanner.Get(node.ItemType, localModPlayer).TotalOwnedNow : 0;
                    int supply = ProgressionRules.ComputeWorldTileSupply(tileCount, isMetalBarOnly, chestCount, ownedNow, InfiniteSupply);
                    if (!node.IsLiveObtainable || supply > node.LiveMaxSupply)
                    {
                        bool isFiniteDecorative = supply < InfiniteSupply;
                        node.IsLiveObtainable = true;
                        node.LiveMaxSupply = Math.Max(node.LiveMaxSupply, supply);
                        node.LiveReason = isFiniteDecorative
                            ? $"Mineable ({tileCount} in world, Pick {tileMinPick}%)"
                            : $"Mineable (Pick {tileMinPick}%)";
                        changed = true;
                    }
                    if (node.LiveMaxSupply >= InfiniteSupply) continue;
                }
                if ((hardMode || !node.RequiresHardmodeTile) &&
                    (node.CreateTile == TileID.Obsidian || node.CreateTile == TileID.HoneyBlock || node.CreateTile == TileID.CrispyHoneyBlock) &&
                    node.RequiredPickPower <= maxLivePickPower)
                {
                    node.IsLiveObtainable = true;
                    node.LiveMaxSupply = InfiniteSupply;
                    node.LiveReason = node.RequiredPickPower > 0 ? $"Liquid Formation (Pick {node.RequiredPickPower}%)" : "Liquid Formation";
                    changed = true;
                    continue;
                }
                if ((hardMode || !node.RequiresHardmodeTile) &&
                    node.Drops.Count == 0 && node.Shops.Count == 0 && node.Recipes.Count == 0 &&
                    node.DynamicSources.Count == 0 && node.BannerNpcIds.Count == 0 && node.ScriptedReward == null)
                {
                    bool vanillaHmRare = node.Rare >= ItemRarityID.LightRed && !IsCustomModRarity(node.Rare);
                    if (!vanillaHmRare && node.CreateTile != -1 && node.RequiredPickPower > 0 && node.RequiredPickPower <= maxLivePickPower &&
                        IsTierGateMet(node.MinProgression) && IsRarityLiveUnlocked(node.Rare) && node.MinProgression <= worldProg + 0.001f)
                    {
                        node.IsLiveObtainable = true;
                        node.LiveMaxSupply = InfiniteSupply;
                        node.LiveReason = $"Mineable (Pick {node.RequiredPickPower}%)";
                        changed = true;
                        continue;
                    }
                }

                // Item-dependent scripted rewards (e.g. "Obtained after placing a Tier 2 Stellaglyph")
                if (!node.IsLiveObtainable && node.ScriptedReward != null && node.ScriptedReward.RequiredItemType > 0 &&
                    IsScriptedRewardLiveMet(node.ScriptedReward, downedKeys, localPlayer, hardMode))
                {
                    node.IsLiveObtainable = true;
                    node.LiveMaxSupply = InfiniteSupply;
                    node.LiveReason = $"Milestone Reward: {node.ScriptedReward.SourceClause}";
                    if (node.PickPower > maxLivePickPower) maxLivePickPower = node.PickPower;
                    changed = true;
                    continue;
                }

                // Loot Bags / Crates / Grab Bags: bag must be live obtainable, meet any lockbox/crate tier requirement,
                // and pass every bag drop rule condition live.
                foreach (BagSourceInfo bagSrc in node.FromBags)
                {
                    if (ItemsById.TryGetValue(bagSrc.BagItemType, out ItemNode bag) && bag.IsLiveObtainable &&
                        IsTierGateMet(bag.CrateStageRequirement) &&
                        AreBagConditionsLiveMet(bagSrc, localPlayer))
                    {
                        int bagSupply = bag.LiveMaxSupply >= InfiniteSupply ? InfiniteSupply : Math.Max(1, bag.LiveMaxSupply);
                        if (!node.IsLiveObtainable || bagSupply > node.LiveMaxSupply)
                        {
                            node.IsLiveObtainable = true;
                            node.LiveMaxSupply = Math.Max(node.LiveMaxSupply, bagSupply);
                            node.LiveReason = $"Bag/Crate: {bag.DisplayName}";
                            if (node.PickPower > maxLivePickPower) maxLivePickPower = node.PickPower;
                            changed = true;
                        }
                        if (node.LiveMaxSupply >= InfiniteSupply) break;
                    }
                }
                if (node.IsLiveObtainable && node.LiveMaxSupply >= InfiniteSupply) continue;

                // Shimmer from any live obtainable item, honoring Terraria's native Post-Moon Lord Shimmer transform lock
                foreach (int srcId in node.ShimmerFrom)
                {
                    if (ItemsById.TryGetValue(srcId, out ItemNode src) && src.IsLiveObtainable &&
                        !IsShimmerTransformLockedLive(srcId))
                    {
                        int shimSupply = src.LiveMaxSupply;
                        if (!node.IsLiveObtainable || shimSupply > node.LiveMaxSupply)
                        {
                            node.IsLiveObtainable = true;
                            node.LiveMaxSupply = Math.Max(node.LiveMaxSupply, shimSupply);
                            node.LiveReason = $"Shimmer: {src.DisplayName}";
                            if (node.PickPower > maxLivePickPower) maxLivePickPower = node.PickPower;
                            changed = true;
                        }
                        if (node.LiveMaxSupply >= InfiniteSupply) break;
                    }
                }
                if (node.IsLiveObtainable && node.LiveMaxSupply >= InfiniteSupply) continue;

                // Crafting recipe where ALL ingredients (including RecipeGroups) have sufficient live supply,
                // stations are reachable, and progression conditions are met
                foreach (RecipeSourceInfo rec in node.Recipes)
                {
                    if (!AreRecipeTilesLiveObtainable(rec.RequiredTiles, hardMode))
                        continue;
                    if (!AreRecipeProgressConditionsMet(rec.Conditions))
                        continue;

                    recipeSupplyBuf.Clear();
                    foreach (var (ingType, reqStack) in rec.Ingredients)
                        recipeSupplyBuf.Add((GetIngredientOrGroupLiveSupply(ingType, rec.AcceptedGroups), reqStack));

                    int craftSupply = ProgressionRules.ComputeRecipeCraftSupply(recipeSupplyBuf, rec.ResultStack, InfiniteSupply);
                    if (craftSupply > 0 && (!node.IsLiveObtainable || craftSupply > node.LiveMaxSupply))
                    {
                        node.IsLiveObtainable = true;
                        node.LiveMaxSupply = Math.Max(node.LiveMaxSupply, craftSupply);
                        node.LiveReason = rec.Ingredients.Count > 0
                            ? $"Craft ({string.Join(" + ", rec.Ingredients.Take(2).Select(x => Lang.GetItemNameValue(x.ItemType)))})"
                            : "Craftable";
                        if (node.PickPower > maxLivePickPower) maxLivePickPower = node.PickPower;
                        changed = true;
                        if (node.LiveMaxSupply >= InfiniteSupply) break;
                    }
                }
            }

            if (!changed) break;
        }

        // Populate concise, spoiler-safe lock diagnostics for items not currently obtainable
        PopulateLockReasons(hardMode, maxLivePickPower);

        return true;
    }

    private static void PopulateLockReasons(bool hardMode, int maxLivePickPower)
    {
        foreach (ItemNode node in AllNodes)
        {
            if (node.IsLiveObtainable) continue;

            if (!NpcSpawnAnalyzer.CanItemBeUsedLive(node.ItemType))
            {
                List<string> useGates = NpcSpawnAnalyzer.GetItemUseGateLabels(node.ItemType);
                bool hmGate = !hardMode && useGates.Any(g => g.Contains("hardMode", StringComparison.OrdinalIgnoreCase));
                node.LiveReason = hmGate ? "Hardmode required to use" : "Locked until progression milestone met";
                continue;
            }
            if (!hardMode && (node.IsHardmodeCrate || node.RequiresHardmodeTile))
            {
                node.LiveReason = "Hardmode required";
                continue;
            }
            if (node.IsBossLockedBag)
            {
                node.LiveReason = "Undefeated boss bag";
                continue;
            }
            if (WorldSourceScanner.WorldTileItemMinPick.TryGetValue(node.ItemType, out int tilePick) && tilePick > maxLivePickPower)
            {
                node.LiveReason = $"Requires {tilePick}% pickaxe power";
                continue;
            }
            if (node.RequiredPickPower > maxLivePickPower)
            {
                node.LiveReason = $"Requires {node.RequiredPickPower}% pickaxe power";
                continue;
            }
            if (node.ScriptedReward != null)
            {
                if (!hardMode && (node.ScriptedReward.RequiresHardmode || node.ScriptedReward.RequiredVanillaTier >= 7f))
                    node.LiveReason = "Hardmode required";
                else if (node.ScriptedReward.RequiresHardcore)
                    node.LiveReason = "Hardcore character required";
                else if (node.ScriptedReward.RequiredItemType > 0)
                    node.LiveReason = $"Requires {Lang.GetItemNameValue(node.ScriptedReward.RequiredItemType)}";
                else
                    node.LiveReason = "Undefeated boss or milestone reward";
                continue;
            }
            if (node.Recipes.Count > 0)
            {
                // Find the closest recipe's first locked or insufficient-supply ingredient
                string missingMsg = null;
                foreach (RecipeSourceInfo rec in node.Recipes)
                {
                    foreach (var (ingType, reqStack) in rec.Ingredients)
                    {
                        int avail = GetIngredientOrGroupLiveSupply(ingType, rec.AcceptedGroups);
                        if (avail < reqStack)
                        {
                            string ingName = Lang.GetItemNameValue(ingType);
                            missingMsg = avail > 0
                                ? $"Needs {reqStack} {ingName} (only {avail} available)"
                                : $"Needs {ingName}";
                            break;
                        }
                    }
                    if (missingMsg != null) break;
                }
                if (!string.IsNullOrWhiteSpace(missingMsg))
                {
                    node.LiveReason = missingMsg;
                    continue;
                }
                node.LiveReason = "Crafting station or condition not met";
                continue;
            }
            if (node.Drops.Any(d => d.IsBoss || d.IsEvent))
            {
                node.LiveReason = "Undefeated boss or event";
                continue;
            }
            if (node.Drops.Count > 0)
            {
                node.LiveReason = "Mob or drop condition not unlocked yet";
                continue;
            }
            if (node.BannerNpcIds.Count > 0)
            {
                node.LiveReason = "Associated enemy not unlocked yet";
                continue;
            }
            if (node.DynamicSources.Count > 0)
            {
                node.LiveReason = !hardMode && node.DynamicSources.All(d => d.MinEstimatedProgression >= 6.9f)
                    ? "Hardmode required"
                    : "Shop, fishing, or quest condition not met";
                continue;
            }
            if (node.Shops.Count > 0)
            {
                node.LiveReason = "Town NPC or shop condition not met";
                continue;
            }
            if (node.FromBags.Count > 0)
            {
                node.LiveReason = "Locked bag, crate, or lockbox";
                continue;
            }
            if (!hardMode && node.Rare >= ItemRarityID.LightRed && !IsCustomModRarity(node.Rare))
            {
                node.LiveReason = "Hardmode required";
                continue;
            }
            node.LiveReason = "Later progression stage";
        }
    }

    internal static int GetIngredientOrGroupLiveSupply(int ingType, List<int> acceptedGroups)
    {
        int best = 0;
        if (ItemsById.TryGetValue(ingType, out ItemNode ingNode) && ingNode.IsLiveObtainable)
            best = ingNode.LiveMaxSupply;

        if (best >= InfiniteSupply) return InfiniteSupply;

        if (acceptedGroups != null && acceptedGroups.Count > 0)
        {
            foreach (int groupId in acceptedGroups)
            {
                if (!RecipeGroup.recipeGroups.TryGetValue(groupId, out RecipeGroup grp) || grp?.ValidItems == null)
                    continue;
                if (!grp.ValidItems.Contains(ingType))
                    continue;
                long sum = 0;
                foreach (int validId in grp.ValidItems)
                {
                    if (ItemsById.TryGetValue(validId, out ItemNode alt) && alt.IsLiveObtainable)
                    {
                        if (alt.LiveMaxSupply >= InfiniteSupply) return InfiniteSupply;
                        sum += alt.LiveMaxSupply;
                    }
                }
                if (sum > best) best = (int)Math.Min(InfiniteSupply, sum);
            }
        }
        return best;
    }

    private static bool IsTierGateMet(float tier)
    {
        if (tier >= 18f) return NPC.downedMoonlord;
        if (tier >= 16f) return NPC.downedAncientCultist;
        if (tier >= 13f) return NPC.downedGolemBoss;
        if (tier >= 12f) return NPC.downedPlantBoss;
        if (tier >= 11f) return NPC.downedMechBoss1 && NPC.downedMechBoss2 && NPC.downedMechBoss3;
        if (tier >= 9f) return NPC.downedMechBossAny;
        if (tier >= 7f) return Main.hardMode;
        if (tier >= 5f) return NPC.downedBoss3;
        if (tier >= 4f) return NPC.downedQueenBee;
        if (tier >= 3f) return NPC.downedBoss2;
        if (tier >= 2f) return NPC.downedBoss1;
        if (tier >= 1f) return NPC.downedSlimeKing || NPC.downedBoss1;
        return true;
    }

    private static bool IsRarityLiveUnlocked(int rare) => rare switch
    {
        // White..Orange are Pre-Hardmode; custom ModRarity IDs (>= ItemRarityID.Count) carry no inherent Hardmode gate.
        <= ItemRarityID.Orange or >= ItemRarityID.Count => true,
        ItemRarityID.LightRed => Main.hardMode,
        ItemRarityID.Pink => Main.hardMode && NPC.downedMechBossAny,
        ItemRarityID.LightPurple => Main.hardMode && NPC.downedMechBoss1 && NPC.downedMechBoss2 && NPC.downedMechBoss3,
        ItemRarityID.Lime => Main.hardMode && NPC.downedPlantBoss,
        ItemRarityID.Yellow => Main.hardMode && NPC.downedGolemBoss,
        ItemRarityID.Cyan or ItemRarityID.Red => Main.hardMode && NPC.downedAncientCultist,
        ItemRarityID.Purple => Main.hardMode && NPC.downedMoonlord
    };

    public static bool IsShimmerTransformLockedLive(int srcItemType)
    {
        try { return Terraria.GameContent.ShimmerTransforms.IsItemTransformLocked(srcItemType); }
        catch { return false; }
    }


    public static bool AreBagConditionsLiveMet(BagSourceInfo bagSrc, Player player)
    {
        if (bagSrc?.Conditions == null || bagSrc.Conditions.Count == 0)
            return true;

        Player targetPlayer = player ?? Main.LocalPlayer;
        if (targetPlayer == null) return true;

        var attempt = new DropAttemptInfo
        {
            npc = new NPC(),
            player = targetPlayer,
            rng = Main.rand,
            IsExpertMode = Main.expertMode,
            IsMasterMode = Main.masterMode,
            IsInSimulation = false
        };

        foreach (IItemDropRuleCondition cond in bagSrc.Conditions)
        {
            if (cond == null) continue;
            string typeName = cond.GetType().Name.ToLowerInvariant();
            if (typeName.Contains("statue") || typeName.Contains("firsttime") || typeName.Contains("legacyhack"))
                continue;
            try
            {
                if (!cond.CanDrop(attempt))
                    return false;
            }
            catch { }
        }
        return true;
    }

    private static bool IsOppositeEvilCrate(string displayName)
        => ProgressionRules.IsOppositeEvilCrate(displayName, WorldGen.crimson, Main.hardMode, Main.drunkWorld);

    /// <summary>
    /// Single source of truth for whether a mob drop is currently spawnable and droppable in the live world.
    /// Separates mob spawnability (IL SpawnChance flags, Bestiary biomes/stats, Bestiary kill proof)
    /// from drop-specific progression conditions (Hardmode/Post-Boss loot table additions).
    /// </summary>
    public static bool IsNonBossDropLiveObtainable(
        DropSourceInfo d,
        ItemNode node,
        Player player,
        float worldProg,
        bool hardMode,
        int maxLivePickPower = 1000)
    {
        if (d == null || node == null || d.IsBoss || d.IsEvent || d.IsUnmatchedBossPart)
            return false;

        if (!hardMode && !Main.drunkWorld)
        {
            if (WorldGen.crimson && d.IsCorruptionOnlyMob) return false;
            if (!WorldGen.crimson && d.IsCrimsonOnlyMob) return false;
        }

        // Town NPC death drops (e.g. Tax Collector's Classy Cane, Stylist's Scissors, Princess's Resonance Scepter)
        // require that Town NPC to actually be unlocked/available in the live world.
        if (!d.IsGlobalDrop && d.NpcType > 0 && ContentSamples.NpcsByNetId != null &&
            ContentSamples.NpcsByNetId.TryGetValue(d.NpcType, out NPC dropNpcSample) && dropNpcSample.townNPC)
        {
            if (!IsTownNpcLiveAvailable(d.NpcType))
                return false;
        }

        bool killedInWorld = !d.IsGlobalDrop && HasKilledNpc(d.NpcType);
        bool hasExplicitGate = !d.IsGlobalDrop && NpcSpawnAnalyzer.HasExplicitProgressionGate(d.NpcType);
        bool explicitGateMet = d.IsGlobalDrop || NpcSpawnAnalyzer.CanNpcSpawnLive(d.NpcType);

        // Concrete IL progression gates (Main.hardMode, NPC.downed*, DownedBossSystem.*) are never bypassed
        // by Bestiary kill credits (which can be shared across variants or granted by statues).
        if (hasExplicitGate && !explicitGateMet)
            return false;

        bool npcTierOk = IsTierGateMet(d.NpcSpawnProgression) &&
                         (d.NpcSpawnProgression <= 18f || d.NpcSpawnProgression <= worldProg + 0.001f);
        bool npcCanSpawn = d.IsGlobalDrop ||
            (!hasExplicitGate && killedInWorld) ||
            (explicitGateMet && npcTierOk);
        if (!npcCanSpawn) return false;

        bool dropCondTierOk = IsTierGateMet(d.DropConditionProgression) &&
                              (d.DropConditionProgression <= 18f || d.DropConditionProgression <= worldProg + 0.001f);
        if (!dropCondTierOk) return false;

        bool hmOk = hardMode ||
            (d.DropConditionProgression < 6.9f &&
             !node.RequiresHardmodeTile &&
             ((!hasExplicitGate && killedInWorld) || d.NpcSpawnProgression < 6.9f));
        if (!hmOk) return false;

        bool orePickOk = node.RequiredPickPower <= 0 || node.RequiredPickPower <= maxLivePickPower ||
                         IsTierGateMet(EstimatePickPowerProgression(node.RequiredPickPower));
        if (!orePickOk) return false;

        return AreDropConditionsLiveMet(d, player);
    }

    public static bool IsDropLiveObtainable(DropSourceInfo d, ItemNode node, Player player)
    {
        if (d == null || node == null) return false;
        bool hardMode = Main.hardMode;
        if (d.IsBoss)
            return BossDiscovery.ByKey.TryGetValue(d.StageKey, out StageEntry st) && st.IsDowned() && AreDropConditionsLiveMet(d, player);
        if (d.IsEvent)
        {
            bool vanillaHmRare = node.Rare >= ItemRarityID.LightRed && !IsCustomModRarity(node.Rare);
            bool hmOk = hardMode || (d.StageProgression < 6.9f && !vanillaHmRare);
            bool tierOk = IsTierGateMet(d.StageProgression) && IsRarityLiveUnlocked(node.Rare);
            return hmOk && tierOk &&
                   BossDiscovery.ByKey.TryGetValue(d.StageKey, out StageEntry ev) && ev.IsDowned() &&
                   AreDropConditionsLiveMet(d, player);
        }
        return IsNonBossDropLiveObtainable(d, node, player, BossDiscovery.GetCurrentWorldProgression(), hardMode);
    }

    private static bool AreDropConditionsLiveMet(DropSourceInfo drop, Player player)
    {
        if (drop.Conditions == null || drop.Conditions.Count == 0)
            return true;

        NPC sampleNpc = drop.NpcType > 0 && ContentSamples.NpcsByNetId != null &&
                        ContentSamples.NpcsByNetId.TryGetValue(drop.NpcType, out NPC n)
            ? n : new NPC();

        Player targetPlayer = player ?? Main.LocalPlayer;
        if (targetPlayer == null) return true;

        var attempt = new DropAttemptInfo
        {
            npc = sampleNpc,
            player = targetPlayer,
            rng = Main.rand,
            IsExpertMode = Main.expertMode,
            IsMasterMode = Main.masterMode,
            IsInSimulation = false
        };

        foreach (IItemDropRuleCondition cond in drop.Conditions)
        {
            if (cond == null) continue;
            string typeName = cond.GetType().Name.ToLowerInvariant();
            string desc = (cond.GetConditionDescription() ?? "").ToLowerInvariant();
            string combined = typeName + " " + desc;

            // Combined positional + Hardmode soul conditions (would falsely return false while standing in Forest)
            if (typeName.Contains("soulofnight") || typeName.Contains("souloflight") || typeName.Contains("soulofplight"))
            {
                if (!Main.hardMode) return false;
                continue;
            }
            if (typeName.Contains("keycondition"))
            {
                if (!Main.hardMode) return false;
                continue;
            }

            // One-time / first-kill boss drop guards (e.g. MagicStorage Shadow Diamond) return false AFTER the boss is defeated
            if (drop.IsBoss && (typeName.Contains("firsttime") || typeName.Contains("firstkill") ||
                                typeName.Contains("notdropped") || typeName.Contains("shadowdiamond") ||
                                desc.Contains("first time") || desc.Contains("first kill")))
                continue;

            // Ignore transient checks that depend on where the player is standing right now.
            bool isLocalEnv =
                typeName.Contains("statue") ||
                typeName.Contains("isday") || typeName.Contains("isnight") ||
                typeName.Contains("rain") || typeName.Contains("windy") ||
                typeName.Contains("surface") || typeName.Contains("underground") ||
                typeName.Contains("cavern") || typeName.Contains("underworld") ||
                typeName.Contains("ocean") || typeName.Contains("jungle") ||
                typeName.Contains("snow") || typeName.Contains("desert") ||
                typeName.Contains("dungeon") || typeName.Contains("graveyard") ||
                typeName.Contains("bloodmoon") || typeName.Contains("goblin") ||
                typeName.Contains("firsttime") || typeName.Contains("legacyhack");

            bool isProgressionGate =
                combined.Contains("downed") || combined.Contains("hardmode") ||
                combined.Contains("after defeating") || combined.Contains("defeat") ||
                combined.Contains("hallow") || combined.Contains("astral") ||
                combined.Contains("temple") || combined.Contains("eclipse") ||
                combined.Contains("plantera") || combined.Contains("golem") ||
                combined.Contains("mech") || combined.Contains("moon") ||
                combined.Contains("expert") || combined.Contains("master") ||
                combined.Contains("crimson") || combined.Contains("corruption") ||
                !isLocalEnv;

            if (!isProgressionGate)
                continue;

            try
            {
                if (!cond.CanDrop(attempt))
                    return false;
            }
            catch { }
        }

        return true;
    }


    private static void RefreshLiveTownNpcAvailability(bool hardMode)
    {
        LiveTownNpcAvailable.Clear();
        int activeTownNpcCount = 0;
        if (Main.npc != null)
        {
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (n != null && n.active && n.townNPC)
                    activeTownNpcCount++;
            }
        }

        var shopNpcIds = new HashSet<int>
        {
            NPCID.TravellingMerchant,
            NPCID.SkeletonMerchant,
            NPCID.Angler
        };
        foreach (AbstractNPCShop sh in NPCShopDatabase.AllShops)
            if (sh != null && sh.NpcType > 0) shopNpcIds.Add(sh.NpcType);

        foreach (int npcType in shopNpcIds)
        {
            LiveTownNpcAvailable[npcType] = EvaluateTownNpcLiveAvailable(npcType, activeTownNpcCount, hardMode);
        }
    }

    private static bool EvaluateTownNpcLiveAvailable(int npcType, int activeTownNpcCount, bool hardMode)
    {
        if (npcType <= 0) return true;

        // If the Town NPC is already living in the world, their shop is available.
        try { if (NPC.AnyNPCs(npcType)) return true; } catch { }

        // Vanilla Town NPC spawn/unlock checks
        if (npcType < NPCID.Count)
        {
            return npcType switch
            {
                NPCID.TravellingMerchant => activeTownNpcCount >= 2,
                NPCID.SkeletonMerchant => true,
                NPCID.Dryad => NPC.downedBoss1 || NPC.downedBoss2 || NPC.downedBoss3,
                NPCID.GoblinTinkerer => NPC.downedGoblins || NPC.savedGoblin,
                NPCID.Mechanic => NPC.downedBoss3 || NPC.savedMech,
                NPCID.Clothier => NPC.downedBoss3,
                NPCID.WitchDoctor => NPC.downedQueenBee,
                NPCID.DD2Bartender => NPC.downedBoss2 || NPC.savedBartender,
                NPCID.Stylist => NPC.savedStylist,
                NPCID.Angler => NPC.savedAngler,
                NPCID.Golfer => NPC.savedGolfer,
                NPCID.Painter => activeTownNpcCount >= 8,
                NPCID.PartyGirl => activeTownNpcCount >= 14,
                NPCID.Wizard => hardMode && NPC.savedWizard,
                NPCID.TaxCollector or NPCID.Truffle => hardMode,
                NPCID.Pirate => hardMode && NPC.downedPirates,
                NPCID.Steampunker => hardMode && NPC.downedMechBossAny,
                NPCID.Cyborg or NPCID.Princess => hardMode && NPC.downedPlantBoss,
                NPCID.SantaClaus => hardMode && NPC.downedFrost && Main.xMas,
                _ => true
            };
        }

        // Modded Town NPCs (AlchemistNPCLite Operator/Brewer/Tinkerer, Calamity Archmage/Bandit/Sea King/Brimstone Witch,
        // Fargo's Deviantt/Abominationn/Mutant, etc.): ask tModLoader's native ModNPC.CanTownNPCSpawn() directly.
        ModNPC mn = NPCLoader.GetNPC(npcType);
        if (mn != null)
        {
            try
            {
                return mn.CanTownNPCSpawn(activeTownNpcCount);
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    public static void ClearDynamicShopEntries()
    {
        foreach (ItemNode node in AllNodes)
            node.Shops.RemoveAll(s => s.IsDynamicLiveEntry);
        LiveShopRemovedByModifyActiveShop.Clear();
        CachedModTravelItems.Clear();
        _lastTravelShopProbeSignature = -1;
        LastLiveRefreshTick = -999;
        _lastDownedSignature = -1;
    }

    /// <summary>
    /// Probes live AbstractNPCShop.FillShop and NPCLoader.ModifyActiveShop on active Town NPCs so
    /// stock added OR removed/replaced in ModifyActiveShop (e.g. CalamityOverhaul Pre-Hardmode Truffle)
    /// matches live in-game shops. Clears prior entries first so stock does not leak across worlds.
    /// </summary>
    private static void RefreshDynamicActiveShops()
    {
        foreach (ItemNode node in AllNodes)
            node.Shops.RemoveAll(s => s.IsDynamicLiveEntry);
        LiveShopRemovedByModifyActiveShop.Clear();

        if (Main.npc == null) return;
        var activeNpcByType = new Dictionary<int, NPC>();
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC n = Main.npc[i];
            if (n != null && n.active && n.townNPC && !activeNpcByType.ContainsKey(n.type))
                activeNpcByType[n.type] = n;
        }
        if (activeNpcByType.Count == 0) return;

        var buf = new Item[Chest.maxItems];
        for (int i = 0; i < buf.Length; i++) buf[i] = new Item();
        var preModifyByNpc = new Dictionary<int, HashSet<int>>();
        var postModifyByNpc = new Dictionary<int, HashSet<int>>();

        void CollectBufferTypes(Dictionary<int, HashSet<int>> map, int npcType)
        {
            if (!map.TryGetValue(npcType, out HashSet<int> set))
                map[npcType] = set = new HashSet<int>();
            for (int i = 0; i < buf.Length; i++)
            {
                Item it = buf[i];
                if (it != null && !it.IsAir && it.type > ItemID.None)
                    set.Add(it.type);
            }
        }

        void RecordShopBuffer(int npcType, string npcName)
        {
            for (int i = 0; i < buf.Length; i++)
            {
                Item it = buf[i];
                if (it == null || it.IsAir || it.type <= ItemID.None) continue;
                if (!ItemsById.TryGetValue(it.type, out ItemNode node)) continue;
                if (!node.Shops.Any(s => s.NpcType == npcType))
                {
                    int price = 0;
                    try { price = it.GetStoreValue(); } catch { price = it.value; }
                    node.Shops.Add(new ShopSourceInfo
                    {
                        NpcType = npcType,
                        NpcName = string.IsNullOrWhiteSpace(npcName) ? $"NPC #{npcType}" : npcName,
                        PriceCopper = price,
                        Conditions = new List<Condition>(),
                        EstimatedProgression = 0f,
                        IsDynamicLiveEntry = true
                    });
                }
            }
        }

        Player lp = Main.LocalPlayer;
        bool hasPlayer = lp != null && lp.active;

        foreach (AbstractNPCShop shop in NPCShopDatabase.AllShops)
        {
            if (shop == null || !activeNpcByType.TryGetValue(shop.NpcType, out NPC liveNpc))
                continue;
            string npcName = Lang.GetNPCNameValue(shop.NpcType);

            try
            {
                // Probe shop inventory with the player's current state first.
                for (int i = 0; i < buf.Length; i++) buf[i].TurnToAir();
                bool full = false;
                shop.FillShop(buf, liveNpc, out full);
                CollectBufferTypes(preModifyByNpc, shop.NpcType);
                NPCLoader.ModifyActiveShop(liveNpc, shop.FullName, buf);
                CollectBufferTypes(postModifyByNpc, shop.NpcType);
                RecordShopBuffer(shop.NpcType, npcName);

                // Pass B: also probe with reachable biomes enabled (restored immediately in finally)
                // so biome-conditional ModifyActiveShop stock (e.g. Truffle in Glowing Mushroom, Witch Doctor in Jungle,
                // Hallow/Dungeon/Underworld shops) is discovered even when the player is standing elsewhere.
                if (hasPlayer)
                {
                    bool zGlow = lp.ZoneGlowshroom, zJungle = lp.ZoneJungle, zSnow = lp.ZoneSnow,
                         zDesert = lp.ZoneDesert, zBeach = lp.ZoneBeach, zGrave = lp.ZoneGraveyard,
                         zCorrupt = lp.ZoneCorrupt, zCrimson = lp.ZoneCrimson,
                         zHallow = lp.ZoneHallow, zDungeon = lp.ZoneDungeon, zUnderworld = lp.ZoneUnderworldHeight;
                    try
                    {
                        lp.ZoneGlowshroom = true;
                        lp.ZoneJungle = true;
                        lp.ZoneSnow = true;
                        lp.ZoneDesert = true;
                        lp.ZoneBeach = true;
                        lp.ZoneGraveyard = true;
                        lp.ZoneUnderworldHeight = true;
                        if (Main.hardMode) lp.ZoneHallow = true;
                        if (NPC.downedBoss3) lp.ZoneDungeon = true;
                        if (!WorldGen.crimson || Main.hardMode || Main.drunkWorld) lp.ZoneCorrupt = true;
                        if (WorldGen.crimson || Main.hardMode || Main.drunkWorld) lp.ZoneCrimson = true;

                        for (int i = 0; i < buf.Length; i++) buf[i].TurnToAir();
                        shop.FillShop(buf, liveNpc, out full);
                        CollectBufferTypes(preModifyByNpc, shop.NpcType);
                        NPCLoader.ModifyActiveShop(liveNpc, shop.FullName, buf);
                        CollectBufferTypes(postModifyByNpc, shop.NpcType);
                        RecordShopBuffer(shop.NpcType, npcName);
                    }
                    finally
                    {
                        lp.ZoneGlowshroom = zGlow;
                        lp.ZoneJungle = zJungle;
                        lp.ZoneSnow = zSnow;
                        lp.ZoneDesert = zDesert;
                        lp.ZoneBeach = zBeach;
                        lp.ZoneGraveyard = zGrave;
                        lp.ZoneCorrupt = zCorrupt;
                        lp.ZoneCrimson = zCrimson;
                        lp.ZoneHallow = zHallow;
                        lp.ZoneDungeon = zDungeon;
                        lp.ZoneUnderworldHeight = zUnderworld;
                    }
                }
            }
            catch { }
        }

        // Any item placed by static FillShop that ModifyActiveShop stripped in every pass is blocked live.
        foreach (var kv in preModifyByNpc)
        {
            postModifyByNpc.TryGetValue(kv.Key, out HashSet<int> kept);
            foreach (int itemId in kv.Value)
            {
                if (kept == null || !kept.Contains(itemId))
                    LiveShopRemovedByModifyActiveShop.Add((kv.Key, itemId));
            }
        }
    }

    private static HashSet<int> ProbeModdedTravelShop()
    {
        if (!IsTownNpcLiveAvailable(NPCID.TravellingMerchant))
        {
            CachedModTravelItems.Clear();
            _lastTravelShopProbeSignature = -1;
            return CachedModTravelItems;
        }

        int probeSig = Main.hardMode ? 1 : 0;
        for (int i = 0; i < BossDiscovery.Stages.Count; i++)
        {
            if (BossDiscovery.Stages[i].IsDowned())
                probeSig = unchecked(probeSig * 31 + i + 7);
        }
        probeSig ^= unchecked(Main.worldID * 397);

        if (probeSig == _lastTravelShopProbeSignature)
            return CachedModTravelItems;

        _lastTravelShopProbeSignature = probeSig;
        CachedModTravelItems.Clear();

        Terraria.Utilities.UnifiedRandom savedRand = Main.rand;
        try
        {
            // Use a local deterministic RNG so probing modded SetupTravelShop never mutates gameplay RNG
            // or flickers chance-based stock across periodic refreshes.
            Main.rand = new Terraria.Utilities.UnifiedRandom(unchecked(1337 ^ probeSig));
            int[] tempShop = new int[Chest.maxItems];
            for (int pass = 0; pass < 4; pass++)
            {
                Array.Clear(tempShop, 0, tempShop.Length);
                int nextSlot = 0;
                NPCLoader.SetupTravelShop(tempShop, ref nextSlot);
                for (int i = 0; i < tempShop.Length; i++)
                    if (tempShop[i] > ItemID.None && tempShop[i] < ItemLoader.ItemCount)
                        CachedModTravelItems.Add(tempShop[i]);
            }
        }
        catch { }
        finally
        {
            Main.rand = savedRand;
        }

        return CachedModTravelItems;
    }

    private static bool IsDynamicSourceLiveUnlocked(DynamicSourceEntry dyn, bool hardMode)
    {
        if (dyn == null) return false;
        if (dyn.Kind == DynamicSourceKind.TravelShop && !IsTownNpcLiveAvailable(NPCID.TravellingMerchant))
            return false;
        if (dyn.Kind == DynamicSourceKind.AnglerReward && !IsTownNpcLiveAvailable(NPCID.Angler))
            return false;
        if (!hardMode && dyn.MinEstimatedProgression >= 6.9f)
            return false;
        return dyn.IsLiveMet();
    }

    private static bool IsBannerNpcKillableLive(int npcId, HashSet<string> downedKeys, float worldProg, bool hardMode)
    {
        if (npcId == 0) return false;
        if (ContentSamples.NpcsByNetId != null &&
            ContentSamples.NpcsByNetId.TryGetValue(npcId, out NPC sample))
        {
            if (sample.townNPC)
                return IsTownNpcLiveAvailable(npcId);
            // Skip spell-projectile dummy NPCs (e.g. Dark Caster's Water Sphere, Chaos Ball, Burning Sphere)
            // and Bestiary-hidden non-critter parts so they never unlock their caster's banner early.
            if (sample.aiStyle == NPCAIStyleID.Spell)
                return false;
            if (!sample.CountsAsACritter &&
                NPCID.Sets.NPCBestiaryDrawOffset.TryGetValue(npcId, out var mods) && mods.Hide)
                return false;
        }

        // O(1) lookup for BossChecklist boss/event stage ownership
        if (NpcToStageCache.TryGetValue(npcId, out StageEntry ownerStage))
            return downedKeys.Contains(ownerStage.Key);

        // Cache per-NPC Bestiary evil exclusivity and base progression once per session
        if (!NpcMetaCache.TryGetValue(npcId, out var meta))
        {
            DetectNpcEvilExclusivity(npcId, out bool corruptOnly, out bool crimsonOnly);
            float bProg = Math.Max(EstimateNpcBestiaryProgression(npcId), NpcSpawnAnalyzer.GetEstimatedMinProgression(npcId));
            meta = (bProg, corruptOnly, crimsonOnly);
            NpcMetaCache[npcId] = meta;
        }

        if (!hardMode && !Main.drunkWorld)
        {
            if (WorldGen.crimson && meta.IsCorruptOnly) return false;
            if (!WorldGen.crimson && meta.IsCrimsonOnly) return false;
        }

        bool hasExplicitGate = NpcSpawnAnalyzer.HasExplicitProgressionGate(npcId);
        bool explicitGateMet = NpcSpawnAnalyzer.CanNpcSpawnLive(npcId);
        if (hasExplicitGate && !explicitGateMet) return false;

        float bestiaryProg = meta.BestiaryProg;
        if (!hardMode && bestiaryProg >= 6.9f) return false;

        bool killed = HasKilledNpc(npcId);
        if (!hasExplicitGate && killed) return true;

        return explicitGateMet && IsTierGateMet(bestiaryProg) &&
               (bestiaryProg <= 18f || bestiaryProg <= worldProg + 0.001f);
    }

    public static bool IsTownNpcLiveAvailable(int npcType)
    {
        if (npcType <= 0) return true;
        if (LiveTownNpcAvailable.TryGetValue(npcType, out bool avail))
            return avail;
        return EvaluateTownNpcLiveAvailable(npcType, 0, Main.hardMode);
    }

    public static bool IsShopLiveUnlocked(ShopSourceInfo s, ItemNode node, bool hardMode)
    {
        // First: Town NPC must be moved in OR able to spawn right now (vanilla flags / ModNPC.CanTownNPCSpawn)
        if (!IsTownNpcLiveAvailable(s.NpcType))
            return false;

        // If ModifyActiveShop explicitly stripped this static entry from the live NPC's shop, honor that removal.
        if (!s.IsDynamicLiveEntry && LiveShopRemovedByModifyActiveShop.Contains((s.NpcType, node.ItemType)))
            return false;

        // If the shop entry has explicit C# Conditions, evaluate them via IsConditionReachableLive
        // so transient conditions (Moon Phase, Time of Day, Biome standing, Happiness/Pylons) do not
        // falsely lock reachable stock while progression/world conditions are enforced exactly.
        if (s.Conditions != null && s.Conditions.Count > 0)
            return s.Conditions.All(IsConditionReachableLive);

        // Unconditioned shop entry safety guard against vanilla Hardmode items leaking in Pre-Hardmode
        // (custom ModRarity IDs >= ItemRarityID.Count are never assumed Hardmode).
        if (!hardMode && node.Rare >= ItemRarityID.LightRed && !IsCustomModRarity(node.Rare))
            return false;
        return true;
    }

    public static bool IsCraftableNow(ItemNode node, PlannerPlayer mp)
    {
        if (node == null || node.Recipes.Count == 0) return false;
        bool hardMode = Main.hardMode;
        foreach (RecipeSourceInfo rec in node.Recipes)
        {
            if (rec.Ingredients.Count == 0) continue;
            if (!AreRecipeTilesLiveObtainable(rec.RequiredTiles, hardMode)) continue;
            if (!AreRecipeProgressConditionsMet(rec.Conditions)) continue;
            bool ok = true;
            foreach (var (ingType, reqStack) in rec.Ingredients)
            {
                if (GetOwnedForIngredientOrGroup(ingType, rec.AcceptedGroups, mp) < reqStack)
                {
                    ok = false;
                    break;
                }
            }
            if (ok) return true;
        }
        return false;
    }

    internal static int ResolveBestGroupItem(int ingType, List<int> acceptedGroups, PlannerPlayer mp)
    {
        if (acceptedGroups == null || acceptedGroups.Count == 0)
            return ingType;

        int bestOwnedId = 0;
        int bestOwnedQty = 0;
        int firstLiveId = 0;

        foreach (int groupId in acceptedGroups)
        {
            if (!RecipeGroup.recipeGroups.TryGetValue(groupId, out RecipeGroup grp) || grp?.ValidItems == null)
                continue;
            if (!grp.ValidItems.Contains(ingType))
                continue;

            foreach (int validId in grp.ValidItems)
            {
                int qty = OwnershipScanner.Get(validId, mp).TotalOwnedNow;
                if (qty > bestOwnedQty)
                {
                    bestOwnedQty = qty;
                    bestOwnedId = validId;
                }
                if (firstLiveId == 0 && ItemsById.TryGetValue(validId, out ItemNode alt) && alt.IsLiveObtainable)
                    firstLiveId = validId;
            }
        }

        if (bestOwnedId > 0) return bestOwnedId;
        if (ItemsById.TryGetValue(ingType, out ItemNode orig) && orig.IsLiveObtainable) return ingType;
        return firstLiveId > 0 ? firstLiveId : ingType;
    }

    public static int GetOwnedForIngredientOrGroup(int ingType, List<int> acceptedGroups, PlannerPlayer mp)
    {
        int best = OwnershipScanner.Get(ingType, mp).TotalOwnedNow;
        if (acceptedGroups != null && acceptedGroups.Count > 0)
        {
            foreach (int groupId in acceptedGroups)
            {
                if (!RecipeGroup.recipeGroups.TryGetValue(groupId, out RecipeGroup grp) || grp?.ValidItems == null)
                    continue;
                if (!grp.ValidItems.Contains(ingType))
                    continue;
                int sum = 0;
                foreach (int validId in grp.ValidItems)
                    sum += OwnershipScanner.Get(validId, mp).TotalOwnedNow;
                if (sum > best) best = sum;
            }
        }
        return best;
    }


    public static bool HasKilledNpc(int npcId)
    {
        if (npcId == 0) return false;
        try
        {
            if (ContentSamples.NpcBestiaryCreditIdsByNpcNetIds != null &&
                ContentSamples.NpcBestiaryCreditIdsByNpcNetIds.TryGetValue(npcId, out string creditId))
            {
                return (Main.BestiaryTracker?.Kills?.GetKillCount(creditId) ?? 0) > 0;
            }
        }
        catch { }
        return false;
    }


    internal static bool AreRecipeTilesLiveObtainable(List<int> tiles, bool hardMode)
    {
        if (tiles == null || tiles.Count == 0) return true;
        foreach (int t in tiles)
        {
            float tp = EstimateSingleTileProgression(t);
            if (!hardMode && tp >= 6.9f) return false;
            if (!IsTierGateMet(tp)) return false;

            // If this crafting station is already standing in an accessible region of the live world
            // (e.g. Demon/Crimson Altar, Celestriad Root, Loom, Work Bench), it is immediately reachable.
            if (WorldSourceScanner.WorldAccessibleTileTypes.Contains(t))
                continue;

            if (TileToPlacingItems.TryGetValue(t, out List<int> placingIds) && placingIds.Count > 0)
            {
                bool anyReachable = false;
                foreach (int stId in placingIds)
                {
                    if (!ItemsById.TryGetValue(stId, out ItemNode stNode)) continue;
                    bool vanillaHmRare = stNode.Rare >= ItemRarityID.LightRed && !IsCustomModRarity(stNode.Rare);
                    bool isWorldNaturalStation = stNode.Recipes.Count == 0 && stNode.Shops.Count == 0 && stNode.Drops.Count == 0 && stNode.ScriptedReward == null;
                    if (stNode.IsLiveObtainable || (isWorldNaturalStation && !stNode.RequiresHardmodeTile && (hardMode || !vanillaHmRare)))
                    {
                        anyReachable = true;
                        break;
                    }
                }
                if (!anyReachable) return false;
            }
        }
        return true;
    }

    private static readonly HashSet<Condition> AlwaysReachableTransientConditions = new()
    {
        Condition.NearWater, Condition.NearLava, Condition.NearHoney, Condition.NearShimmer,
        Condition.TimeDay, Condition.TimeNight,
        Condition.InJungle, Condition.InSnow, Condition.InDesert, Condition.InGlowshroom,
        Condition.InUndergroundDesert, Condition.InSkyHeight, Condition.InSpace,
        Condition.InOverworldHeight, Condition.InDirtLayerHeight, Condition.InRockLayerHeight,
        Condition.InUnderworldHeight, Condition.InUnderworld, Condition.InBeach,
        Condition.InRain, Condition.InSandstorm, Condition.InGranite, Condition.InMarble,
        Condition.InHive, Condition.InGemCave, Condition.InGraveyard, Condition.InAether,
        Condition.InShoppingZoneForest, Condition.InBelowSurface, Condition.InEvilBiome,
        Condition.NotInEvilBiome, Condition.NotInHallow, Condition.NotInGraveyard, Condition.NotInUnderworld,
        Condition.InWaterCandle, Condition.InPeaceCandle,
        Condition.NotBloodMoon, Condition.NotEclipse, Condition.NotEclipseAndNotBloodMoon,
        Condition.Thunderstorm, Condition.BirthdayParty, Condition.LanternNight, Condition.HappyWindyDay,
        Condition.NightOrEclipse, Condition.HappyEnough, Condition.HappyEnoughToSellPylons,
        Condition.AnotherTownNPCNearby, Condition.IsNpcShimmered,
        Condition.MoonPhaseFull, Condition.MoonPhaseWaningGibbous, Condition.MoonPhaseThirdQuarter,
        Condition.MoonPhaseWaningCrescent, Condition.MoonPhaseNew, Condition.MoonPhaseWaxingCrescent,
        Condition.MoonPhaseFirstQuarter, Condition.MoonPhaseWaxingGibbous,
        Condition.MoonPhasesQuarter0, Condition.MoonPhasesQuarter1, Condition.MoonPhasesQuarter2, Condition.MoonPhasesQuarter3,
        Condition.MoonPhasesHalf0, Condition.MoonPhasesHalf1, Condition.MoonPhasesEven, Condition.MoonPhasesOdd,
        Condition.MoonPhasesNearNew, Condition.MoonPhasesEvenQuarters, Condition.MoonPhasesOddQuarters,
        Condition.MoonPhases04, Condition.MoonPhases15, Condition.MoonPhases26, Condition.MoonPhases37
    };

    private static bool IsBloodMoonStageDowned()
    {
        if (Main.bloodMoon) return true;
        foreach (StageEntry st in BossDiscovery.Stages)
            if (st.Kind == StageKind.Event && st.DisplayName.Contains("Blood Moon", StringComparison.OrdinalIgnoreCase) && st.IsDowned())
                return true;
        return false;
    }

    public static bool IsConditionReachableLive(Condition c)
    {
        if (c == null) return true;

        // Singleton checks for transient positional, time, moon-phase, and happiness conditions.
        if (AlwaysReachableTransientConditions.Contains(c))
            return true;

        // Singleton checks for progression-gated biomes and events.
        if (ReferenceEquals(c, Condition.InDungeon)) return NPC.downedBoss3;
        if (ReferenceEquals(c, Condition.InLihzhardTemple)) return NPC.downedGolemBoss;
        if (ReferenceEquals(c, Condition.InHallow)) return Main.hardMode;
        if (ReferenceEquals(c, Condition.InMeteor) || ReferenceEquals(c, Condition.InOldOneArmy)) return NPC.downedBoss2;
        if (ReferenceEquals(c, Condition.InCorrupt)) return !WorldGen.crimson || Main.hardMode || Main.drunkWorld;
        if (ReferenceEquals(c, Condition.InCrimson)) return WorldGen.crimson || Main.hardMode || Main.drunkWorld;
        if (ReferenceEquals(c, Condition.InTowerSolar) || ReferenceEquals(c, Condition.InTowerVortex) ||
            ReferenceEquals(c, Condition.InTowerNebula) || ReferenceEquals(c, Condition.InTowerStardust))
            return NPC.downedAncientCultist;
        if (ReferenceEquals(c, Condition.Eclipse)) return Main.hardMode && NPC.downedMechBossAny;
        if (ReferenceEquals(c, Condition.BloodMoon)) return IsBloodMoonStageDowned();
        if (ReferenceEquals(c, Condition.BloodMoonOrHardmode)) return Main.hardMode || IsBloodMoonStageDowned();
        if (ReferenceEquals(c, Condition.EclipseOrBloodMoon)) return (Main.hardMode && NPC.downedMechBossAny) || IsBloodMoonStageDowned();

        // Custom modded conditions: evaluate explicit progression/boss/world conditions live first
        // so text like "After defeating Polterghast in the Dungeon" is never bypassed by biome hints.
        string txt = ((c.Description?.Value ?? "") + " " + (c.Description?.Key ?? "")).ToLowerInvariant();
        bool looksLikeProgression = ProgressionRules.IsProgressionConditionText(txt);
        if (looksLikeProgression)
            return ItemNode.SafeConditionMet(c);

        if (txt.Contains("moon phase") || txt.Contains("moonphase"))
            return true;
        if ((txt.Contains("hallow") || txt.Contains("astral")) && !txt.Contains("not in "))
            return Main.hardMode;
        if (txt.Contains("eclipse") && !txt.Contains("not "))
            return Main.hardMode && NPC.downedMechBossAny;
        if (txt.Contains("dungeon") && !txt.Contains("not "))
            return NPC.downedBoss3;
        if (txt.Contains("meteor") && !txt.Contains("not "))
            return NPC.downedBoss2;
        if (txt.Contains("crimson") && !txt.Contains("corrupt") && !txt.Contains("world"))
            return WorldGen.crimson || Main.hardMode || Main.drunkWorld;
        if (txt.Contains("corrupt") && !txt.Contains("crimson") && !txt.Contains("world"))
            return !WorldGen.crimson || Main.hardMode || Main.drunkWorld;

        if (EnvironmentConditionHints.Any(h => txt.Contains(h)))
            return true;

        return ItemNode.SafeConditionMet(c);
    }

    internal static bool AreRecipeProgressConditionsMet(List<Condition> conds)
    {
        if (conds == null || conds.Count == 0) return true;
        foreach (Condition c in conds)
        {
            if (!IsConditionReachableLive(c))
                return false;
        }
        return true;
    }

    private static int ComputeDownedSignature()
    {
        int hash = Main.hardMode ? 1 : 0;
        for (int i = 0; i < BossDiscovery.Stages.Count; i++)
        {
            if (BossDiscovery.Stages[i].IsDowned())
                hash = unchecked(hash * 31 + i + 7);
        }
        if (Main.npc != null)
        {
            int townCount = 0;
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (n != null && n.active && n.townNPC) townCount++;
            }
            hash = unchecked(hash * 31 + townCount);
        }
        Player p = Main.LocalPlayer;
        if (p != null && p.active)
            hash = unchecked(hash * 31 + OwnershipScanner.GetMaxOwnedPickPower(p, defaultPower: 0));
        return hash;
    }
}
