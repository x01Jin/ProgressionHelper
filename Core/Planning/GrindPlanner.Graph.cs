using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;

namespace ProgressionHelper.Core;

public static partial class GrindPlanner
{
    /// <summary>
    /// Builds a complete, cycle-safe, cleanly laid-out Left-to-Right visual acquisition graph
    /// (Target -> Ingredients / Bags / Shimmer -> Mobs / Bosses / Shops / World Sources)
    /// for the dedicated interactive pan-and-zoom Graph Modal.
    /// </summary>
    public static AcquisitionGraph BuildAcquisitionGraph(
        int rootItemType,
        PlannerPlayer mp,
        bool progMode,
        int maxDepth = 5,
        bool hideOwnedBranches = false,
        bool showAllMobs = false,
        bool showAltRoutes = true)
    {
        var graph = new AcquisitionGraph { RootItemType = rootItemType };
        if (rootItemType <= 0) return graph;

        const float itemW = 236f;
        const float itemH = 66f;
        const float srcW = 228f;
        const float srcH = 56f;
        const float colGap = 86f;
        const float rowGap = 14f;
        const float groupExtraGap = 12f;
        const int maxNodes = 260;

        int nextId = 1;
        var pathVisited = new HashSet<int>();

        int BuildNode(int itemType, int reqCount, int depth)
        {
            if (graph.Nodes.Count >= maxNodes) return -1;
            if (pathVisited.Contains(itemType)) return -1;

            ProgressionGraph.ItemsById.TryGetValue(itemType, out ItemNode node);
            OwnershipInfo own = OwnershipScanner.Get(itemType, mp);
            int owned = own.TotalOwnedNow;
            bool isOwned = owned >= reqCount;

            string displayName = node?.DisplayName ?? Lang.GetItemNameValue(itemType);

            // Collect live acquisition routes for this item
            var liveShops = node == null ? new List<ShopSourceInfo>() : node.Shops
                .Where(s => !progMode || ProgressionGraph.IsShopLiveUnlocked(s, node, Main.hardMode))
                .OrderBy(s => s.PriceCopper)
                .ToList();

            var liveDrops = node == null ? new List<DropSourceInfo>() : node.Drops
                .Where(d => !progMode || ProgressionGraph.IsDropLiveObtainable(d, node, Main.LocalPlayer))
                .GroupBy(d => d.NpcName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(x => x.DropRate).ThenByDescending(x => x.IsBoss).First())
                .OrderByDescending(d => d.DropRate)
                .ThenByDescending(d => !d.IsGlobalDrop && ProgressionGraph.HasKilledNpc(d.NpcType))
                .ThenBy(d => d.NpcName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var liveBags = node == null ? new List<BagSourceInfo>() : node.FromBags
                .Where(b => !pathVisited.Contains(b.BagItemType) &&
                            ProgressionGraph.ItemsById.TryGetValue(b.BagItemType, out ItemNode bn) &&
                            (!progMode || ((bn.IsLiveObtainable || OwnershipScanner.Get(b.BagItemType, mp).TotalOwnedNow > 0) &&
                                           ProgressionGraph.AreBagConditionsLiveMet(b, Main.LocalPlayer))))
                .OrderByDescending(b => OwnershipScanner.Get(b.BagItemType, mp).TotalOwnedNow)
                .ThenByDescending(b => b.DropRate)
                .ToList();

            var liveShimmers = node == null ? new List<int>() : node.ShimmerFrom
                .Where(s => !pathVisited.Contains(s) &&
                            !IsReversibleShimmerPair(itemType, s) &&
                            ProgressionGraph.ItemsById.TryGetValue(s, out ItemNode sn) &&
                            !ProgressionGraph.IsShimmerTransformLockedLive(s) &&
                            (!progMode || sn.IsLiveObtainable || OwnershipScanner.Get(s, mp).TotalOwnedNow > 0))
                .OrderByDescending(s => OwnershipScanner.Get(s, mp).TotalOwnedNow)
                .ToList();

            bool isBaseResource = depth > 0 && IsBaseWorldResource(node);
            bool hasDirectNonCraftSource = isBaseResource || liveDrops.Count > 0 || liveShops.Count > 0 ||
                WorldSourceScanner.WorldChestItems.Contains(itemType);

            // Never chase reversible Wall<->Block, Ore<->Ore, Bar<->Bar, or Evil-Swap conversions,
            // Treat naturally harvestable raw terrain and ore blocks as leaf resources.
            RecipeSourceInfo bestRecipe = (node == null || isBaseResource)
                ? null
                : SelectBestRecipe(node, mp, progMode, pathVisited, allowReversible: !hasDirectNonCraftSource && depth == 0);

            GrindActionKind routeKind;
            string stationLabel = "";
            string subtitle;

            if (bestRecipe != null)
            {
                routeKind = GrindActionKind.Craft;
                stationLabel = bestRecipe.RequiredTiles.Count == 0
                    ? "By Hand"
                    : string.Join(", ", bestRecipe.RequiredTiles.Select(ProgressionGraph.GetStationName));
                subtitle = $"@ {stationLabel}";
                graph.CraftNodeCount++;
            }
            else if (isBaseResource)
            {
                routeKind = GrindActionKind.Mine;
                int pwr = WorldSourceScanner.WorldTileItemMinPick.TryGetValue(itemType, out int tp) && tp > 0
                    ? tp : (node?.RequiredPickPower ?? 0);
                subtitle = pwr > 0 ? $"Mine in World (Pick {pwr}%)" : "Harvest / Gather in World";
            }
            else if (liveDrops.Count > 0)
            {
                routeKind = GrindActionKind.Farm;
                subtitle = liveDrops.Count == 1 ? "Drops from 1 mob" : $"Drops from {liveDrops.Count} mobs";
            }
            else if (liveShops.Count > 0)
            {
                routeKind = GrindActionKind.Buy;
                subtitle = $"Sold by {liveShops[0].NpcName}";
            }
            else if (liveBags.Count > 0)
            {
                routeKind = GrindActionKind.OpenBag;
                subtitle = "Loot Bag / Crate";
            }
            else if (liveShimmers.Count > 0)
            {
                routeKind = GrindActionKind.Shimmer;
                subtitle = "Shimmer Transmutation";
            }
            else if (node != null && (node.RequiredPickPower > 0 || node.IsOreOrBar || WorldSourceScanner.WorldTileItemMinPick.ContainsKey(itemType)))
            {
                routeKind = GrindActionKind.Mine;
                int pwr = WorldSourceScanner.WorldTileItemMinPick.TryGetValue(itemType, out int tp) && tp > 0 ? tp : (node.RequiredPickPower);
                subtitle = pwr > 0 ? $"Mine (Pick {pwr}%)" : "Harvest in World";
            }
            else
            {
                routeKind = GrindActionKind.Explore;
                subtitle = node?.ScriptedReward != null && (!progMode || node.IsLiveObtainable)
                    ? "Milestone Reward"
                    : (WorldSourceScanner.WorldChestItems.Contains(itemType) ? "World Chest / Shrine" : (node?.LiveReason ?? "Explore / World"));
            }

            if (!isOwned) graph.MissingItemCount++;

            var gNode = new AcqGraphNode
            {
                Id = nextId++,
                Kind = AcqGraphNodeKind.Item,
                Depth = depth,
                ItemType = itemType,
                Title = displayName,
                Subtitle = isOwned ? $"Owned: {own.FormatLocations()}" : subtitle,
                StationLabel = stationLabel,
                RequiredCount = reqCount,
                OwnedCount = owned,
                RouteKind = routeKind,
                Width = itemW,
                Height = itemH
            };
            graph.Nodes.Add(gNode);
            graph.NodesById[gNode.Id] = gNode;

            // Respect Hide Owned Branches for non-root nodes (root always expands so owned gear stays inspectable).
            if (hideOwnedBranches && isOwned && depth > 0)
                return gNode.Id;

            if (depth >= maxDepth)
                return gNode.Id;

            pathVisited.Add(itemType);

            // 1. Expand Crafting Recipe ingredients
            if (bestRecipe != null)
            {
                int needForCraft = (isOwned && depth == 0) ? reqCount : Math.Max(1, reqCount - owned);
                int craftsNeeded = (int)Math.Ceiling((double)needForCraft / Math.Max(1, bestRecipe.ResultStack));

                foreach (var (ingType, ingStack) in bestRecipe.Ingredients)
                {
                    if (pathVisited.Contains(ingType)) continue;
                    int totalNeed = ingStack * craftsNeeded;
                    int cid = BuildNode(ingType, totalNeed, depth + 1);
                    if (cid > 0)
                    {
                        gNode.ChildIds.Add(cid);
                        graph.ParentById[cid] = gNode.Id;
                        int ingOwned = ProgressionGraph.GetOwnedForIngredientOrGroup(ingType, bestRecipe.AcceptedGroups, mp);
                        graph.Edges.Add(new AcqGraphEdge
                        {
                            FromId = gNode.Id,
                            ToId = cid,
                            Label = $"x{totalNeed}",
                            Kind = GrindActionKind.Craft,
                            IsSatisfied = ingOwned >= totalNeed
                        });
                    }
                }
            }

            // 1b. Attach World Tile / Harvest source directly for base world resources (Cloud, Cobweb, Iron Ore, Obsidian, Sand, etc.)
            if (isBaseResource && graph.Nodes.Count < maxNodes)
            {
                int pwr = WorldSourceScanner.WorldTileItemMinPick.TryGetValue(itemType, out int tp) && tp > 0
                    ? tp : (node?.RequiredPickPower ?? 0);
                string wTitle = itemType == ItemID.FallenStar
                    ? "Natural Sky Fall"
                    : (pwr > 0 ? $"World Tile (Pick {pwr}%)" : "World Tile / Harvest");
                string wSub = itemType == ItemID.FallenStar
                    ? "Falls from the sky at night"
                    : "Gather directly in your world";
                var wNode = new AcqGraphNode
                {
                    Id = nextId++,
                    Kind = AcqGraphNodeKind.WorldSource,
                    Depth = depth + 1,
                    ItemType = itemType,
                    Title = wTitle,
                    Subtitle = wSub,
                    RouteKind = GrindActionKind.Mine,
                    TooltipText = $"{wTitle}\n{wSub}",
                    Width = srcW,
                    Height = srcH
                };
                graph.Nodes.Add(wNode);
                graph.NodesById[wNode.Id] = wNode;
                gNode.ChildIds.Add(wNode.Id);
                graph.ParentById[wNode.Id] = gNode.Id;
                graph.Edges.Add(new AcqGraphEdge
                {
                    FromId = gNode.Id,
                    ToId = wNode.Id,
                    Label = pwr > 0 ? $"Pick {pwr}%" : "Harvest",
                    Kind = GrindActionKind.Mine,
                    IsSatisfied = isOwned
                });
            }

            // 2. Expand Bag/Crate sources (primary when not crafting/base resource, or alternative when showAltRoutes is ON)
            if (!isBaseResource && liveBags.Count > 0 && ((bestRecipe == null && liveDrops.Count == 0) || (showAltRoutes && depth <= 2)))
            {
                int bagLimit = bestRecipe == null && liveDrops.Count == 0 ? 2 : 1;
                foreach (BagSourceInfo bag in liveBags.Take(bagLimit))
                {
                    if (graph.Nodes.Count >= maxNodes || pathVisited.Contains(bag.BagItemType)) break;
                    int cid = BuildNode(bag.BagItemType, 1, depth + 1);
                    if (cid > 0)
                    {
                        gNode.ChildIds.Add(cid);
                        graph.ParentById[cid] = gNode.Id;
                        string rateLbl = bag.DropRate > 0f ? $"Open {bag.DropRate * 100f:0.#}%" : "Open";
                        graph.Edges.Add(new AcqGraphEdge
                        {
                            FromId = gNode.Id,
                            ToId = cid,
                            Label = rateLbl,
                            Kind = GrindActionKind.OpenBag,
                            IsSatisfied = OwnershipScanner.Get(bag.BagItemType, mp).TotalOwnedNow > 0
                        });
                    }
                }
            }

            // 3. Expand Shimmer source (primary when no recipe/drop/shop/base resource, or alternative when showAltRoutes is ON)
            if (!isBaseResource && liveShimmers.Count > 0 && ((bestRecipe == null && liveDrops.Count == 0 && liveShops.Count == 0) || (showAltRoutes && depth <= 2)))
            {
                int srcId = liveShimmers[0];
                if (!pathVisited.Contains(srcId) && graph.Nodes.Count < maxNodes)
                {
                    int shimmerQty = (isOwned && depth == 0) ? reqCount : Math.Max(1, reqCount - owned);
                    int cid = BuildNode(srcId, shimmerQty, depth + 1);
                    if (cid > 0)
                    {
                        gNode.ChildIds.Add(cid);
                        graph.ParentById[cid] = gNode.Id;
                        graph.Edges.Add(new AcqGraphEdge
                        {
                            FromId = gNode.Id,
                            ToId = cid,
                            Label = "Shimmer",
                            Kind = GrindActionKind.Shimmer,
                            IsSatisfied = OwnershipScanner.Get(srcId, mp).TotalOwnedNow >= shimmerQty
                        });
                    }
                }
            }

            // 4. Expand Item-gated Milestone Reward (e.g. placing a Tier 2 Stellaglyph)
            if (bestRecipe == null && node?.ScriptedReward != null && node.ScriptedReward.RequiredItemType > 0 &&
                !pathVisited.Contains(node.ScriptedReward.RequiredItemType) &&
                (!progMode || node.IsLiveObtainable))
            {
                int cid = BuildNode(node.ScriptedReward.RequiredItemType, 1, depth + 1);
                if (cid > 0)
                {
                    gNode.ChildIds.Add(cid);
                    graph.ParentById[cid] = gNode.Id;
                    graph.Edges.Add(new AcqGraphEdge
                    {
                        FromId = gNode.Id,
                        ToId = cid,
                        Label = "Unlock",
                        Kind = GrindActionKind.Explore,
                        IsSatisfied = OwnershipScanner.Get(node.ScriptedReward.RequiredItemType, mp).TotalOwnedNow > 0
                    });
                }
            }

            // 5. Attach Mob / Boss / Event Drop source cards with live mob sprites
            if (liveDrops.Count > 0 && ((bestRecipe == null && !isBaseResource) || showAltRoutes || depth == 0))
            {
                int mobLimit = showAllMobs ? 10 : (depth == 0 ? 6 : 3);
                if ((bestRecipe != null || isBaseResource) && !showAllMobs) mobLimit = Math.Min(mobLimit, isBaseResource ? 1 : 2);

                foreach (DropSourceInfo d in liveDrops.Take(mobLimit))
                {
                    if (graph.Nodes.Count >= maxNodes) break;
                    bool killed = !d.IsGlobalDrop && ProgressionGraph.HasKilledNpc(d.NpcType);
                    string rateTxt = d.DropRate > 0f ? $"{d.DropRate * 100f:0.#}%" : "Pool";
                    string bioTxt = string.IsNullOrWhiteSpace(d.BestiaryBiomes) ? "Any / Special Biome" : d.BestiaryBiomes;
                    string killTxt = d.IsGlobalDrop ? "Global biome drop" : (killed ? "Bestiary: Killed in this world" : "Bestiary: Not killed yet");

                    var mobNode = new AcqGraphNode
                    {
                        Id = nextId++,
                        Kind = AcqGraphNodeKind.MobDrop,
                        Depth = depth + 1,
                        ItemType = itemType,
                        NpcType = d.NpcType,
                        Title = d.NpcName,
                        Subtitle = bioTxt,
                        RouteKind = GrindActionKind.Farm,
                        DropRate = d.DropRate,
                        IsBoss = d.IsBoss,
                        IsEvent = d.IsEvent,
                        IsGlobalDrop = d.IsGlobalDrop,
                        KilledInWorld = killed,
                        TooltipText = $"{d.NpcName}\nDrops: {displayName} ({rateTxt})\nBiome: {bioTxt}\n{killTxt}",
                        Width = srcW,
                        Height = srcH
                    };
                    graph.Nodes.Add(mobNode);
                    graph.NodesById[mobNode.Id] = mobNode;
                    graph.MobSourceCount++;
                    gNode.ChildIds.Add(mobNode.Id);
                    graph.ParentById[mobNode.Id] = gNode.Id;
                    graph.Edges.Add(new AcqGraphEdge
                    {
                        FromId = gNode.Id,
                        ToId = mobNode.Id,
                        Label = rateTxt,
                        Kind = GrindActionKind.Farm,
                        IsSatisfied = isOwned
                    });
                }
            }

            // 6. Attach Town NPC Shop source cards
            if (liveShops.Count > 0 && ((bestRecipe == null && !isBaseResource) || showAltRoutes || depth == 0))
            {
                int shopLimit = (bestRecipe == null && !isBaseResource) ? 2 : 1;
                foreach (ShopSourceInfo s in liveShops.Take(shopLimit))
                {
                    if (graph.Nodes.Count >= maxNodes) break;
                    string price = FormatCoins(s.PriceCopper);
                    bool stock = s.Conditions.All(ProgressionGraph.IsConditionReachableLive);
                    var shopNode = new AcqGraphNode
                    {
                        Id = nextId++,
                        Kind = AcqGraphNodeKind.ShopNpc,
                        Depth = depth + 1,
                        ItemType = itemType,
                        NpcType = s.NpcType,
                        Title = s.NpcName,
                        Subtitle = $"{price} ({(stock ? "In Stock" : "Locked")})",
                        RouteKind = GrindActionKind.Buy,
                        PriceCopper = s.PriceCopper,
                        InStock = stock,
                        TooltipText = $"Town NPC: {s.NpcName}\nSells: {displayName}\nPrice: {price}\nStatus: {(stock ? "In Stock Now" : "Condition Locked")}",
                        Width = srcW,
                        Height = srcH
                    };
                    graph.Nodes.Add(shopNode);
                    graph.NodesById[shopNode.Id] = shopNode;
                    gNode.ChildIds.Add(shopNode.Id);
                    graph.ParentById[shopNode.Id] = gNode.Id;
                    graph.Edges.Add(new AcqGraphEdge
                    {
                        FromId = gNode.Id,
                        ToId = shopNode.Id,
                        Label = price,
                        Kind = GrindActionKind.Buy,
                        IsSatisfied = isOwned
                    });
                }
            }

            // 7. Attach World / Tile / Chest / Milestone leaf source card if no children were attached
            if (gNode.ChildIds.Count == 0 && node != null && graph.Nodes.Count < maxNodes)
            {
                string srcTitle = null;
                string srcSub = "";
                GrindActionKind wKind = GrindActionKind.Explore;

                if (node.ScriptedReward != null && (!progMode || node.IsLiveObtainable))
                {
                    srcTitle = "Milestone Reward";
                    srcSub = node.ScriptedReward.SourceClause;
                }
                else if (WorldSourceScanner.WorldTileItemMinPick.TryGetValue(itemType, out int tilePick))
                {
                    wKind = GrindActionKind.Mine;
                    srcTitle = tilePick > 0 ? $"World Tile (Pick {tilePick}%)" : "World Tile / Harvest";
                    srcSub = "Found in your current world";
                }
                else if (WorldSourceScanner.WorldChestItems.Contains(itemType))
                {
                    srcTitle = "World Chest / Shrine";
                    srcSub = "Found in an unlocked world chest";
                }
                else if (!string.IsNullOrWhiteSpace(node.LiveReason) && node.LiveReason != "Owned in Storage")
                {
                    srcTitle = node.LiveReason;
                    srcSub = node.RequiredPickPower > 0 ? $"Requires {node.RequiredPickPower}% pickaxe" : "Exploration / Fishing / World";
                    if (node.RequiredPickPower > 0) wKind = GrindActionKind.Mine;
                }

                if (!string.IsNullOrEmpty(srcTitle))
                {
                    var wNode = new AcqGraphNode
                    {
                        Id = nextId++,
                        Kind = AcqGraphNodeKind.WorldSource,
                        Depth = depth + 1,
                        ItemType = itemType,
                        Title = srcTitle,
                        Subtitle = srcSub,
                        RouteKind = wKind,
                        TooltipText = $"{srcTitle}\n{srcSub}",
                        Width = srcW,
                        Height = srcH
                    };
                    graph.Nodes.Add(wNode);
                    graph.NodesById[wNode.Id] = wNode;
                    gNode.ChildIds.Add(wNode.Id);
                    graph.ParentById[wNode.Id] = gNode.Id;
                    graph.Edges.Add(new AcqGraphEdge
                    {
                        FromId = gNode.Id,
                        ToId = wNode.Id,
                        Label = wKind == GrindActionKind.Mine ? "Mine" : "World",
                        Kind = wKind,
                        IsSatisfied = isOwned
                    });
                }
            }

            pathVisited.Remove(itemType);
            return gNode.Id;
        }

        int rootId = BuildNode(rootItemType, 1, 0);
        if (rootId <= 0 || graph.Nodes.Count == 0) return graph;

        // Bottom-up subtree-height layout (left-to-right, col = Depth, no node overlap).
        var byId = graph.NodesById;
        var subtreeH = new Dictionary<int, float>(graph.Nodes.Count);

        float ComputeSubtreeH(int id)
        {
            AcqGraphNode n = byId[id];
            if (n.ChildIds.Count == 0)
            {
                subtreeH[id] = n.Height;
                return n.Height;
            }
            float sum = 0f;
            for (int i = 0; i < n.ChildIds.Count; i++)
            {
                sum += ComputeSubtreeH(n.ChildIds[i]);
                if (i < n.ChildIds.Count - 1)
                {
                    AcqGraphNode curC = byId[n.ChildIds[i]];
                    AcqGraphNode nxtC = byId[n.ChildIds[i + 1]];
                    sum += rowGap + (curC.ChildIds.Count > 0 || nxtC.ChildIds.Count > 0 ? groupExtraGap : 0f);
                }
            }
            float h = Math.Max(n.Height, sum);
            subtreeH[id] = h;
            return h;
        }

        ComputeSubtreeH(rootId);

        void PlaceSubtree(int id, float topY)
        {
            AcqGraphNode n = byId[id];
            n.X = n.Depth * (itemW + colGap);

            if (n.ChildIds.Count == 0)
            {
                n.Y = topY + (subtreeH[id] - n.Height) * 0.5f;
                return;
            }

            float curY = topY;
            float firstChildCenter = 0f;
            float lastChildCenter = 0f;
            for (int i = 0; i < n.ChildIds.Count; i++)
            {
                int cid = n.ChildIds[i];
                PlaceSubtree(cid, curY);
                AcqGraphNode c = byId[cid];
                float cMid = c.Y + c.Height * 0.5f;
                if (i == 0) firstChildCenter = cMid;
                lastChildCenter = cMid;

                curY += subtreeH[cid];
                if (i < n.ChildIds.Count - 1)
                {
                    AcqGraphNode nxtC = byId[n.ChildIds[i + 1]];
                    curY += rowGap + (c.ChildIds.Count > 0 || nxtC.ChildIds.Count > 0 ? groupExtraGap : 0f);
                }
            }

            n.Y = (firstChildCenter + lastChildCenter) * 0.5f - n.Height * 0.5f;
        }

        PlaceSubtree(rootId, 0f);

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (AcqGraphNode n in graph.Nodes)
        {
            if (n.X < minX) minX = n.X;
            if (n.Y < minY) minY = n.Y;
            if (n.X + n.Width > maxX) maxX = n.X + n.Width;
            if (n.Y + n.Height > maxY) maxY = n.Y + n.Height;
        }
        graph.BoundsMinX = minX;
        graph.BoundsMinY = minY;
        graph.BoundsMaxX = maxX;
        graph.BoundsMaxY = maxY;

        return graph;
    }

}
