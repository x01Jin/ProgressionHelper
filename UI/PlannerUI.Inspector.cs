using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using ReLogic.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.UI;
using ProgressionHelper.Core;

namespace ProgressionHelper.UI;

public sealed partial class PlannerUIState
{
    private void DrawItemInspector(SpriteBatch sb, Rectangle pane, PlannerPlayer mp,
        PlannerThemePalette pal, Point mouse, bool leftClick)
    {
        DrawFramedBox(sb, pane, pal.PanelBg, pal.Border, useSlotFrame: false);

        if (_selectedItemType <= 0 || !ProgressionGraph.ItemsById.TryGetValue(_selectedItemType, out ItemNode node))
        {
            DrawCleanTextCentered(sb, "Select any item to inspect\nstorage, drops, recipes,\nand upgrade paths.", pane, pal.Muted, 0.84f);
            return;
        }

        OwnershipInfo own = OwnershipScanner.Get(node.ItemType, mp);
        int topY = pane.Y + 10;

        if (_itemHistory.Count > 0)
        {
            Rectangle backBtn = new(pane.X + 8, topY, 86, 26);
            if (DrawIconButton(sb, backBtn, PlannerIconId.Back, "Back", pal, pal.Secondary, mouse, leftClick))
            {
                _selectedItemType = _itemHistory.Pop();
                _detailScroll = 0f;
                return;
            }
            topY += 32;
        }

        Rectangle iconRect = new(pane.X + 10, topY, 50, 50);
        DrawItemSlot(sb, iconRect, node.ItemType, own, isSelected: true, hover: iconRect.Contains(mouse), pal);
        if (iconRect.Contains(mouse))
            SetVanillaItemTooltip(node.ItemType);

        DrawCleanText(sb, Truncate(node.DisplayName, 22), new Vector2(iconRect.Right + 10, topY + 1), pal.Accent, 0.88f);
        DrawCleanText(sb, Truncate(node.FullId, 26), new Vector2(iconRect.Right + 10, topY + 20), pal.Muted, 0.72f);

        StageEntry stage = BossDiscovery.ResolveStage(node.AssignedStageKey);
        bool stageHidden = mp.ProgressionMode && stage != null && !stage.IsDowned() && stage.Kind != StageKind.Start;
        string stLabel = stageHidden ? "???" : (stage?.DisplayName ?? "Start");
        DrawCleanText(sb, Truncate($"{node.Category} | {node.FormatClassSummary()} | {stLabel}", 28),
            new Vector2(iconRect.Right + 10, topY + 36), pal.Secondary, 0.72f);

        int btnY = iconRect.Bottom + 10;
        bool hasEditBuild = _activeEditBuild != null;
        int btnCount = hasEditBuild ? 4 : 3;
        int bw = (pane.Width - 20 - (btnCount - 1) * 5) / btnCount;

        Rectangle pinBtn = new(pane.X + 10, btnY, bw, 28);
        if (DrawIconButton(sb, pinBtn, PlannerIconId.Star, own.IsPinned ? "Pinned" : "Pin", pal, own.IsPinned ? pal.Accent : Color.White, mouse, leftClick))
        {
            bool p = mp.TogglePin(node.FullId);
            OwnershipScanner.ScanIfStale(Main.LocalPlayer, 0, force: true);
            InvalidateGrindCache();
            ShowToast(p ? $"Pinned {node.DisplayName}" : $"Unpinned {node.DisplayName}");
        }

        Rectangle acqBtn = new(pinBtn.Right + 5, btnY, bw, 28);
        if (acqBtn.Contains(mouse))
            Main.hoverItemName = own.EverAcquired ? "Marked as ever acquired (click to clear)" : "Mark item as ever acquired";
        if (DrawIconButton(sb, acqBtn, PlannerIconId.Check, own.EverAcquired ? "Got" : "Got?", pal, own.EverAcquired ? pal.Owned : pal.Muted, mouse, leftClick))
        {
            bool a = mp.ToggleAcquired(node.FullId);
            OwnershipScanner.ScanIfStale(Main.LocalPlayer, 0, force: true);
            ShowToast(a ? $"Marked acquired: {node.DisplayName}" : $"Cleared acquired: {node.DisplayName}");
        }

        Rectangle graphBtn = new(acqBtn.Right + 5, btnY, bw, 28);
        if (DrawIconButton(sb, graphBtn, PlannerIconId.Crystal, "Graph", pal, pal.Secondary, mouse, leftClick))
        {
            OpenGraphModal(node.ItemType, pushHistory: false);
        }

        if (hasEditBuild)
        {
            Rectangle addBldBtn = new(graphBtn.Right + 5, btnY, pane.Right - 10 - (graphBtn.Right + 5), 28);
            bool inBuild = _activeEditBuild.AllItemIds().Any(id => id.Equals(node.FullId, StringComparison.OrdinalIgnoreCase));
            if (DrawIconButton(sb, addBldBtn, inBuild ? PlannerIconId.Trash : PlannerIconId.Plus, "Build", pal, inBuild ? pal.Missing : pal.Owned, mouse, leftClick))
            {
                string msg = BuildStore.AddOrToggleItemInBuild(_activeEditBuild, node);
                ShowToast(msg);
            }
        }

        Rectangle detailRect = new(pane.X + 8, btnY + 36, pane.Width - 22, pane.Bottom - (btnY + 36) - 8);
        Rectangle sbTrack = new(detailRect.Right + 4, detailRect.Y, 6, detailRect.Height);
        _detailScroll = Math.Clamp(_detailScroll, 0f, _detailMaxScroll);

        int clickNavigateId = 0;
        int hoveredSubItem = 0;
        int measuredY = 0;

        WithClip(sb, detailRect, () =>
        {
            int y = detailRect.Y - (int)_detailScroll;
            int startY = y;

            // Storage Status card
            Rectangle ownBox = new(detailRect.X + 2, y, detailRect.Width - 4, 56);
            Color ownCol = own.TotalOwnedNow > 0 ? pal.Owned : (own.EverAcquired ? pal.Acquired : pal.Missing);
            DrawFramedBox(sb, ownBox, pal.CardBg, ownCol, useSlotFrame: false);
            string ownHdr = own.TotalOwnedNow > 0 ? $"OWNED NOW (x{own.TotalOwnedNow})"
                : own.EverAcquired ? "PREVIOUSLY ACQUIRED" : "NOT OWNED YET";
            DrawCleanText(sb, ownHdr, new Vector2(ownBox.X + 8, ownBox.Y + 6), ownCol, 0.80f);
            DrawWrappedText(sb, own.FormatLocations(), new Vector2(ownBox.X + 8, ownBox.Y + 25), ownBox.Width - 16, Color.White, 0.74f, 2);
            y += 64;

            // Stats & Class Relevance
            var stats = new List<string>();
            if (node.Damage > 0) stats.Add($"Dmg: {node.Damage}");
            if (node.EstimatedDps > 1f && node.Category == PlannerCategory.Weapons) stats.Add($"~{node.EstimatedDps:0} DPS");
            if (node.Defense > 0) stats.Add($"Def: {node.Defense}");
            if (node.PickPower > 0) stats.Add($"Pick {node.PickPower}%");
            if (node.AxePower > 0) stats.Add($"Axe {node.AxePower}%");
            if (node.HammerPower > 0) stats.Add($"Hammer {node.HammerPower}%");
            if (node.FishingPower > 0) stats.Add($"Fish {node.FishingPower}%");
            if (node.Category == PlannerCategory.Weapons)
            {
                if (node.IsMinion && node.MinionSlots > 0f)
                    stats.Add($"Minion ({node.MinionSlots:0.##} slot{(node.MinionSlots > 1.001f ? "s" : "")})");
                else if (!string.IsNullOrEmpty(node.PrimaryWeaponType))
                    stats.Add(node.PrimaryWeaponType);

                if (node.WeaponSubTypes.Contains("True Melee") &&
                    !string.Equals(node.PrimaryWeaponType, "True Melee", StringComparison.OrdinalIgnoreCase))
                    stats.Add("True Melee");
            }
            else
            {
                if (node.IsWhip) stats.Add("Whip");
                if (node.IsMinion) stats.Add("Minion");
                if (node.IsSentry) stats.Add("Sentry");
            }
            if (node.IsWing) stats.Add("Wings");
            if (node.IsVanity) stats.Add("Vanity");
            else if (node.RelevantClasses.Count > 0) stats.Add("Benefits: " + string.Join(", ", node.RelevantClasses));
            else if (node.IsUniversalBenefit) stats.Add("Universal");

            if (stats.Count > 0)
            {
                y += DrawWrappedText(sb, string.Join(" | ", stats), new Vector2(detailRect.X + 4, y), detailRect.Width - 8, pal.Secondary, 0.76f, 2) + 4;
            }

            if (!string.IsNullOrWhiteSpace(node.LiveReason))
            {
                string prefix = node.IsLiveObtainable ? "Unlocked via: " : "Locked: ";
                string supplySuffix = node.IsLiveObtainable && node.LiveMaxSupply < ProgressionGraph.InfiniteSupply
                    ? $" (finite supply: {node.LiveMaxSupply})"
                    : "";
                Color col = node.IsLiveObtainable ? pal.Owned : pal.Missing;
                y += DrawWrappedText(sb, prefix + node.LiveReason + supplySuffix, new Vector2(detailRect.X + 4, y), detailRect.Width - 8, col, 0.72f, 2) + 4;
            }

            // Item Tooltip Preview
            if (!string.IsNullOrWhiteSpace(node.TooltipPreview))
            {
                y += DrawWrappedText(sb, node.TooltipPreview, new Vector2(detailRect.X + 4, y), detailRect.Width - 8, pal.Muted, 0.74f, 4) + 6;
            }

            // Custom Tip
            if (!string.IsNullOrWhiteSpace(node.CustomTip))
            {
                DrawCleanText(sb, "-- Custom Tip --", new Vector2(detailRect.X + 4, y), pal.Accent, 0.78f);
                y += 19;
                y += DrawWrappedText(sb, node.CustomTip, new Vector2(detailRect.X + 6, y), detailRect.Width - 12, Color.White, 0.74f, 4) + 6;
            }

            float worldProg = BossDiscovery.GetCurrentWorldProgression();

            // Scripted / Milestone Reward (e.g. Starfarer gifts, quest rewards)
            if (node.ScriptedReward != null)
            {
                DrawCleanText(sb, "-- Milestone Reward --", new Vector2(detailRect.X + 4, y), pal.Accent, 0.78f);
                y += 20;
                bool hideReward = mp.ProgressionMode && !node.IsLiveObtainable;
                string rewardTxt = hideReward ? "??? (Locked Milestone)" : node.ScriptedReward.SourceClause;
                y += DrawWrappedText(sb, rewardTxt, new Vector2(detailRect.X + 8, y), detailRect.Width - 14, hideReward ? pal.Muted : pal.Owned, 0.74f, 3) + 6;
            }

            // Drops
            if (node.Drops.Count > 0)
            {
                DrawCleanText(sb, $"-- Drops ({node.Drops.Count}) --", new Vector2(detailRect.X + 4, y), pal.Accent, 0.78f);
                y += 20;
                foreach (DropSourceInfo d in node.Drops.Take(8))
                {
                    bool dropLive = ProgressionGraph.IsDropLiveObtainable(d, node, Main.LocalPlayer);
                    bool stageDowned = !d.IsBoss || (BossDiscovery.ByKey.TryGetValue(d.StageKey, out StageEntry dSt) && dSt.IsDowned());
                    bool hideDrop = mp.ProgressionMode && !dropLive && (!stageDowned || d.StageProgression > worldProg + 0.001f);
                    string rateTxt = d.DropRate > 0f ? $" ({d.DropRate * 100f:0.#}%)" : "";
                    string bioTxt = !string.IsNullOrEmpty(d.BestiaryBiomes) ? $" [{d.BestiaryBiomes}]" : "";
                    string hiddenLabel = d.IsBoss || d.IsEvent ? "??? (Locked Boss)" : "??? (Locked Mob)";
                    string line = hideDrop ? hiddenLabel : $"{d.NpcName}{bioTxt}{rateTxt}";
                    DrawCleanText(sb, Truncate(line, 34), new Vector2(detailRect.X + 8, y), hideDrop ? pal.Muted : Color.White, 0.74f);
                    y += 19;
                }
                y += 6;
            }

            // Shops
            if (node.Shops.Count > 0)
            {
                DrawCleanText(sb, $"-- Shops ({node.Shops.Count}) --", new Vector2(detailRect.X + 4, y), pal.Accent, 0.78f);
                y += 20;
                foreach (ShopSourceInfo s in node.Shops.Take(6))
                {
                    bool npcAvail = ProgressionGraph.IsTownNpcLiveAvailable(s.NpcType);
                    bool met = npcAvail && ProgressionGraph.IsShopLiveUnlocked(s, node, Main.hardMode);
                    bool hideNpc = mp.ProgressionMode && !npcAvail;
                    string priceTxt = s.PriceCopper > 0 ? $" {GrindPlanner.FormatCoins(s.PriceCopper)}" : "";
                    string stateTxt = met ? "In Stock" : (!npcAvail ? "NPC Locked" : "Locked");
                    string shopLine = hideNpc ? "??? (Locked NPC)" : $"{s.NpcName}{priceTxt} ({stateTxt})";
                    DrawCleanText(sb, Truncate(shopLine, 34),
                        new Vector2(detailRect.X + 8, y), met ? pal.Owned : pal.Muted, 0.74f);
                    y += 19;
                }
                y += 6;
            }

            // Dynamic Native Sources (Traveling Merchant, Fishing, Angler Quest Rewards, Tree Shaking)
            if (node.DynamicSources.Count > 0)
            {
                DrawCleanText(sb, "-- World & Quest Sources --", new Vector2(detailRect.X + 4, y), pal.Accent, 0.78f);
                y += 20;
                foreach (DynamicSourceEntry dyn in node.DynamicSources.Take(4))
                {
                    bool met = dyn.IsLiveMet() &&
                        (dyn.Kind != DynamicSourceKind.TravelShop || ProgressionGraph.IsTownNpcLiveAvailable(NPCID.TravellingMerchant)) &&
                        (dyn.Kind != DynamicSourceKind.AnglerReward || ProgressionGraph.IsTownNpcLiveAvailable(NPCID.Angler));
                    string stateTxt = met ? "Available" : "Locked";
                    DrawCleanText(sb, Truncate($"{dyn.SourceLabel} ({stateTxt})", 34),
                        new Vector2(detailRect.X + 8, y), met ? pal.Owned : pal.Muted, 0.74f);
                    y += 19;
                }
                y += 6;
            }

            // Loot Bags / Crates
            if (node.FromBags.Count > 0)
            {
                var visibleBags = node.FromBags
                    .Where(b => ProgressionGraph.ItemsById.TryGetValue(b.BagItemType, out ItemNode bn) &&
                                (!mp.ProgressionMode || (bn.IsLiveObtainable && ProgressionGraph.AreBagConditionsLiveMet(b, Main.LocalPlayer))))
                    .Take(5)
                    .ToList();
                if (visibleBags.Count > 0)
                {
                    DrawCleanText(sb, "-- Bags / Crates --", new Vector2(detailRect.X + 4, y), pal.Secondary, 0.78f);
                    y += 20;
                    foreach (BagSourceInfo bagSrc in visibleBags)
                    {
                        int bagId = bagSrc.BagItemType;
                        Rectangle r = new(detailRect.X + 4, y, detailRect.Width - 8, 24);
                        bool h = r.Contains(mouse) && detailRect.Contains(mouse);
                        if (h)
                        {
                            DrawSolidRect(sb, r, Blend(pal.CardBg, pal.Secondary, 0.28f));
                            hoveredSubItem = bagId;
                            if (leftClick) clickNavigateId = bagId;
                        }
                        DrawItemIcon(sb, bagId, new Rectangle(r.X + 2, r.Y + 2, 20, 20));
                        string rate = bagSrc.DropRate > 0f ? $" ({bagSrc.DropRate * 100f:0.#}%)" : "";
                        DrawCleanText(sb, Truncate(Lang.GetItemNameValue(bagId) + rate, 28), new Vector2(r.X + 26, r.Y + 3), Color.White, 0.76f);
                        y += 25;
                    }
                    y += 6;
                }
            }

            // Shimmer
            if (node.ShimmerFrom.Count > 0)
            {
                var visibleShimmer = node.ShimmerFrom
                    .Where(srcId => !mp.ProgressionMode ||
                                    (ProgressionGraph.ItemsById.TryGetValue(srcId, out ItemNode sn) &&
                                     sn.IsLiveObtainable &&
                                     !ProgressionGraph.IsShimmerTransformLockedLive(srcId)))
                    .Take(5)
                    .ToList();
                if (visibleShimmer.Count > 0)
                {
                    DrawCleanText(sb, "-- Shimmer From --", new Vector2(detailRect.X + 4, y), pal.Secondary, 0.78f);
                    y += 20;
                    foreach (int srcId in visibleShimmer)
                    {
                        Rectangle r = new(detailRect.X + 4, y, detailRect.Width - 8, 24);
                        bool h = r.Contains(mouse) && detailRect.Contains(mouse);
                        if (h)
                        {
                            DrawSolidRect(sb, r, Blend(pal.CardBg, pal.Secondary, 0.28f));
                            hoveredSubItem = srcId;
                            if (leftClick) clickNavigateId = srcId;
                        }
                        DrawItemIcon(sb, srcId, new Rectangle(r.X + 2, r.Y + 2, 20, 20));
                        DrawCleanText(sb, Truncate(Lang.GetItemNameValue(srcId), 28), new Vector2(r.X + 26, r.Y + 3), Color.White, 0.76f);
                        y += 25;
                    }
                    y += 6;
                }
            }

            // Crafting Recipes
            if (node.Recipes.Count > 0)
            {
                bool hardMode = Main.hardMode;
                var visibleRecipes = mp.ProgressionMode
                    ? node.Recipes.Where(r =>
                        ProgressionGraph.AreRecipeTilesLiveObtainable(r.RequiredTiles, hardMode) &&
                        ProgressionGraph.AreRecipeProgressConditionsMet(r.Conditions) &&
                        r.Ingredients.All(ing => ProgressionGraph.GetIngredientOrGroupLiveSupply(ing.ItemType, r.AcceptedGroups) > 0))
                        .ToList()
                    : node.Recipes;

                if (visibleRecipes.Count > 0)
                {
                    DrawSolidRect(sb, new Rectangle(detailRect.X + 4, y, detailRect.Width - 8, 1), pal.Border * 0.5f);
                    y += 6;
                    DrawCleanText(sb, $"-- Crafting ({visibleRecipes.Count}) --", new Vector2(detailRect.X + 4, y), pal.Accent, 0.78f);

                    // Pin missing ingredients for the best live recipe (honoring RecipeGroups like Any Wood / Any Iron Bar).
                    Rectangle pinMatsBtn = new(detailRect.Right - 108, y - 2, 102, 20);
                    if (DrawButton(sb, pinMatsBtn, "Pin Missing", pal, pal.Secondary, mouse, leftClick && detailRect.Contains(mouse)))
                    {
                        int added = 0;
                        RecipeSourceInfo primaryRec = GrindPlanner.SelectBestRecipe(node, mp, mp.ProgressionMode) ?? visibleRecipes[0];
                        foreach (var (ingType, reqStack) in primaryRec.Ingredients)
                        {
                            if (ProgressionGraph.GetOwnedForIngredientOrGroup(ingType, primaryRec.AcceptedGroups, mp) < reqStack)
                            {
                                int targetIng = ProgressionGraph.ResolveBestGroupItem(ingType, primaryRec.AcceptedGroups, mp);
                                string fid = ProgressionGraph.GetFullId(targetIng);
                                if (!string.IsNullOrEmpty(fid))
                                {
                                    mp.Pin(fid);
                                    added++;
                                }
                            }
                        }
                        OwnershipScanner.ScanIfStale(Main.LocalPlayer, 0, force: true);
                        InvalidateGrindCache();
                        ShowToast(added > 0 ? $"Pinned {added} missing {(added == 1 ? "ingredient" : "ingredients")} to Grind Planner" : "You already have all ingredients");
                    }

                    y += 22;
                    int recNum = 0;
                    foreach (RecipeSourceInfo rec in visibleRecipes.Take(4))
                    {
                        recNum++;
                        string stations = rec.RequiredTiles.Count == 0
                            ? "By Hand"
                            : string.Join(", ", rec.RequiredTiles.Select(ProgressionGraph.GetStationName));
                        DrawCleanText(sb, Truncate($"#{recNum}: {stations}", 33), new Vector2(detailRect.X + 6, y), pal.Secondary, 0.74f);
                        y += 19;

                        foreach (var (ingType, reqStack) in rec.Ingredients)
                        {
                            Rectangle row = new(detailRect.X + 6, y, detailRect.Width - 12, 24);
                            bool h = row.Contains(mouse) && detailRect.Contains(mouse);
                            if (h)
                            {
                                DrawSolidRect(sb, row, Blend(pal.CardBg, pal.Accent, 0.22f));
                                hoveredSubItem = ingType;
                                if (leftClick) clickNavigateId = ingType;
                            }

                            int ownedCount = ProgressionGraph.GetOwnedForIngredientOrGroup(ingType, rec.AcceptedGroups, mp);
                            Color cntCol = ownedCount >= reqStack ? pal.Owned
                                : ownedCount > 0 ? pal.Accent : pal.Missing;

                            DrawItemIcon(sb, ingType, new Rectangle(row.X + 2, row.Y + 2, 20, 20));
                            DrawCleanText(sb, Truncate(Lang.GetItemNameValue(ingType), 20), new Vector2(row.X + 26, row.Y + 3), Color.White, 0.74f);
                            string qty = $"{ownedCount}/{reqStack}";
                            Vector2 qsz = FontAssets.MouseText.Value.MeasureString(qty) * 0.74f;
                            DrawCleanText(sb, qty, new Vector2(row.Right - qsz.X - 4, row.Y + 3), cntCol, 0.74f);
                            y += 25;
                        }
                        y += 6;
                    }
                }
            }

            // Reverse "Used In" upgrade list (filtered to live-obtainable items when No Spoilers is on).
            var visibleUsedIn = node.UsedInItems
                .Where(id => ProgressionGraph.ItemsById.TryGetValue(id, out ItemNode un) &&
                             (!mp.ProgressionMode || un.IsLiveObtainable))
                .Take(14)
                .ToList();

            if (visibleUsedIn.Count > 0)
            {
                DrawCleanText(sb, $"-- Used In ({visibleUsedIn.Count}) --", new Vector2(detailRect.X + 4, y), pal.Secondary, 0.78f);
                y += 20;
                foreach (int dstId in visibleUsedIn)
                {
                    Rectangle row = new(detailRect.X + 6, y, detailRect.Width - 12, 24);
                    bool h = row.Contains(mouse) && detailRect.Contains(mouse);
                    if (h)
                    {
                        DrawSolidRect(sb, row, Blend(pal.CardBg, pal.Secondary, 0.25f));
                        hoveredSubItem = dstId;
                        if (leftClick) clickNavigateId = dstId;
                    }

                    OwnershipInfo dstOwn = OwnershipScanner.Get(dstId, mp);
                    DrawItemIcon(sb, dstId, new Rectangle(row.X + 2, row.Y + 2, 20, 20));
                    DrawCleanText(sb, Truncate(Lang.GetItemNameValue(dstId), 24), new Vector2(row.X + 26, row.Y + 3),
                        dstOwn.TotalOwnedNow > 0 ? pal.Owned : Color.White, 0.74f);
                    y += 25;
                }
                y += 6;
            }

            measuredY = y - startY + 8;
        });

        _detailContentHeight = measuredY;
        _detailMaxScroll = Math.Max(0f, _detailContentHeight - detailRect.Height);
        _detailScroll = Math.Clamp(_detailScroll, 0f, _detailMaxScroll);
        DrawScrollbar(sb, sbTrack, _detailScroll, _detailContentHeight, detailRect.Height, pal);

        if (hoveredSubItem > 0)
            SetVanillaItemTooltip(hoveredSubItem);

        if (clickNavigateId > 0)
        {
            SelectItem(clickNavigateId, pushHistory: true);
            SoundEngine.PlaySound(SoundID.MenuTick);
        }
    }

}
