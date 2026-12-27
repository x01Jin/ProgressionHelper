using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.ID;
using ProgressionHelper.Core;

namespace ProgressionHelper.UI;

public enum GrindViewMode
{
    Trees,
    ActionPlan
}

public sealed partial class PlannerUIState
{
    private GrindViewMode _grindView = GrindViewMode.Trees;
    private readonly Dictionary<int, GrindTreeNode> _cachedGrindTrees = new();
    private GrindActionPlan _cachedActionPlan;
    private int _grindCacheTick = -999;

    private void InvalidateGrindCache()
    {
        _cachedGrindTrees.Clear();
        _cachedActionPlan = null;
        _grindCacheTick = -999;
    }

    private GrindTreeNode GetCachedTree(int itemType, PlannerPlayer mp)
    {
        int now = (int)Main.GameUpdateCount;
        if (now - _grindCacheTick > 60)
        {
            _cachedGrindTrees.Clear();
            _cachedActionPlan = null;
            _grindCacheTick = now;
        }
        if (!_cachedGrindTrees.TryGetValue(itemType, out GrindTreeNode tree))
        {
            tree = GrindPlanner.BuildTree(itemType, 1, mp, mp.ProgressionMode, maxDepth: 3);
            _cachedGrindTrees[itemType] = tree;
        }
        return tree;
    }

    private GrindActionPlan GetCachedActionPlan(PlannerPlayer mp)
    {
        int now = (int)Main.GameUpdateCount;
        if (_cachedActionPlan == null || now - _grindCacheTick > 60)
        {
            _cachedGrindTrees.Clear();
            _cachedActionPlan = GrindPlanner.BuildActionPlan(mp, mp.ProgressionMode);
            _grindCacheTick = now;
        }
        return _cachedActionPlan;
    }

    private void DrawGrindListTab(SpriteBatch sb, Rectangle pane, Player player, PlannerPlayer mp,
        PlannerThemePalette pal, Point mouse, bool leftClick)
    {
        DrawFramedBox(sb, pane, pal.PanelBg, pal.Border, useSlotFrame: false);

        int ownedPinned = mp.PinnedGrindIds.Count(fid =>
        {
            int t = ProgressionGraph.ResolveFullId(fid);
            return t > 0 && OwnershipScanner.Get(t, mp).TotalOwnedNow > 0;
        });

        DrawCleanText(sb, $"GRIND PLANNER ({ownedPinned}/{mp.PinnedGrindIds.Count} Owned)", new Vector2(pane.X + 10, pane.Y + 10), pal.Accent, 0.90f);

        // View mode switcher + quick actions
        int ay = pane.Y + 38;
        Rectangle listBtn = new(pane.X + 8, ay, 130, 28);
        if (DrawMiniToggle(sb, listBtn, "Pinned Targets", _grindView == GrindViewMode.Trees, pal, mouse, leftClick))
        {
            _grindView = GrindViewMode.Trees;
            _centerScroll = 0f;
            _centerMaxScroll = 0f;
        }

        Rectangle planBtn = new(listBtn.Right + 6, ay, 118, 28);
        if (DrawMiniToggle(sb, planBtn, "Action Plan", _grindView == GrindViewMode.ActionPlan, pal, mouse, leftClick))
        {
            _grindView = GrindViewMode.ActionPlan;
            _centerScroll = 0f;
            _centerMaxScroll = 0f;
            InvalidateGrindCache();
        }

        Rectangle clearOwnedBtn = new(planBtn.Right + 10, ay, 114, 28);
        if (DrawButton(sb, clearOwnedBtn, "Clear Owned", pal, pal.Owned, mouse, leftClick))
        {
            int removed = mp.PinnedGrindIds.RemoveAll(fid =>
            {
                int t = ProgressionGraph.ResolveFullId(fid);
                return t > 0 && OwnershipScanner.Get(t, mp).TotalOwnedNow > 0;
            });
            OwnershipScanner.ScanIfStale(player, 0, force: true);
            InvalidateGrindCache();
            ShowToast($"Cleared {removed} owned items from Grind Planner");
        }

        Rectangle rescanBtn = new(clearOwnedBtn.Right + 6, ay, 116, 28);
        if (DrawIconButton(sb, rescanBtn, PlannerIconId.Reload, "Rescan", pal, pal.Secondary, mouse, leftClick))
        {
            OwnershipScanner.ScanIfStale(player, 0, force: true);
            ProgressionGraph.RefreshLiveAvailability(force: true);
            InvalidateGrindCache();
            ShowToast($"Scanned {OwnershipScanner.MagicStorageHeartsFound} Magic Storage + {OwnershipScanner.WorldChestsScanned} chests");
        }

        Rectangle view = new(pane.X + 8, ay + 36, pane.Width - 24, pane.Bottom - (ay + 36) - 8);
        Rectangle sbTrack = new(view.Right + 4, view.Y, 6, view.Height);

        if (mp.PinnedGrindIds.Count == 0)
        {
            DrawCleanTextCentered(sb,
                "Grind Planner is empty.\nRight-click any item in Obtainable, click 'Pin Missing' on a Recipe,\nor click 'Pin Miss' on a Build to build a full farm & craft plan.",
                view, pal.Muted, 0.82f);
            return;
        }

        if (_grindView == GrindViewMode.Trees)
            DrawGrindPinnedTargetsView(sb, view, sbTrack, player, mp, pal, mouse, leftClick);
        else
            DrawGrindActionPlanView(sb, view, sbTrack, mp, pal, mouse, leftClick);
    }

    private void DrawGrindPinnedTargetsView(SpriteBatch sb, Rectangle view, Rectangle sbTrack, Player player,
        PlannerPlayer mp, PlannerThemePalette pal, Point mouse, bool leftClick)
    {
        const int cardH = 62;
        const int cardGap = 6;
        int validCount = mp.PinnedGrindIds.Count(fid => ProgressionGraph.ResolveFullId(fid) > 0);
        _centerContentHeight = validCount * (cardH + cardGap) + 6;
        _centerMaxScroll = Math.Max(0f, _centerContentHeight - view.Height);
        _centerScroll = Math.Clamp(_centerScroll, 0f, _centerMaxScroll);

        int hoveredItem = 0;
        string removeId = null;
        int openGraphItem = 0;

        WithClip(sb, view, () =>
        {
            int y = view.Y - (int)_centerScroll;

            foreach (string fid in mp.PinnedGrindIds)
            {
                int itemType = ProgressionGraph.ResolveFullId(fid);
                if (itemType <= 0) continue;

                Rectangle card = new(view.X + 2, y, view.Width - 4, cardH);
                if (card.Bottom >= view.Y && card.Y <= view.Bottom)
                {
                    OwnershipInfo own = OwnershipScanner.Get(itemType, mp);
                    GrindTreeNode rootTree = GetCachedTree(itemType, mp);
                    bool isSel = itemType == _selectedItemType;
                    Color bdr = own.TotalOwnedNow > 0 ? pal.Owned : (isSel ? pal.Accent : pal.Border);
                    DrawFramedBox(sb, card, pal.CardBg, bdr, useSlotFrame: false);

                    Rectangle slot = new(card.X + 8, card.Y + 10, 42, 42);
                    DrawItemSlot(sb, slot, itemType, own, isSel, slot.Contains(mouse) && view.Contains(mouse), pal);
                    if (slot.Contains(mouse) && view.Contains(mouse))
                    {
                        hoveredItem = itemType;
                        if (leftClick) { SelectItem(itemType, pushHistory: false); SoundEngine.PlaySound(SoundID.MenuTick); }
                    }

                    ProgressionGraph.ItemsById.TryGetValue(itemType, out ItemNode node);
                    string name = node?.DisplayName ?? Lang.GetItemNameValue(itemType);
                    int textMaxChars = Math.Max(22, (card.Width - 208) / 7);
                    DrawCleanText(sb, $"{Truncate(name, 28)} ({node?.ModName ?? "Terraria"})", new Vector2(slot.Right + 10, card.Y + 6), Color.White, 0.84f);

                    Color actCol = GetActionColor(rootTree.Kind, pal);
                    string badgeTxt = $"[{GetActionTag(rootTree.Kind)}] {rootTree.ActionSummary}";
                    DrawCleanText(sb, Truncate(badgeTxt, textMaxChars), new Vector2(slot.Right + 10, card.Y + 25), actCol, 0.74f);

                    string subLine;
                    if (rootTree.MobDrops.Count > 0 && (rootTree.RouteKind == GrindActionKind.Farm || rootTree.IsComplete))
                    {
                        var topMobs = rootTree.MobDrops.Take(3).Select(m =>
                            m.DropRate > 0f ? $"{m.NpcName} ({m.DropRate * 100f:0.#}%)" : m.NpcName);
                        string extra = rootTree.MobDrops.Count > 3 ? $" +{rootTree.MobDrops.Count - 3} more" : "";
                        subLine = "Drops from: " + string.Join(", ", topMobs) + extra;
                    }
                    else if (rootTree.IsComplete && !string.IsNullOrEmpty(rootTree.RouteSummary) && rootTree.RouteKind != GrindActionKind.Have)
                    {
                        subLine = $"Route: {rootTree.RouteSummary}";
                    }
                    else if (rootTree.AlternateRoutes.Count > 0)
                    {
                        subLine = "Also: " + string.Join(" | ", rootTree.AlternateRoutes.Take(2));
                    }
                    else
                    {
                        subLine = own.FormatLocations();
                    }
                    DrawCleanText(sb, Truncate(subLine, textMaxChars), new Vector2(slot.Right + 10, card.Y + 42), pal.Muted, 0.70f);

                    // Open Interactive Visual Acquisition Graph Modal
                    Rectangle graphBtn = new(card.Right - 134, card.Y + 18, 94, 26);
                    if (DrawIconButton(sb, graphBtn, PlannerIconId.Crystal, "Graph", pal, pal.Accent, mouse, leftClick && view.Contains(mouse)))
                    {
                        openGraphItem = itemType;
                    }

                    // Remove from Grind List
                    Rectangle delBtn = new(card.Right - 34, card.Y + 18, 26, 26);
                    if (DrawIconOnlyButton(sb, delBtn, PlannerIconId.Trash, pal, pal.Missing, mouse, leftClick && view.Contains(mouse)))
                    {
                        removeId = fid;
                    }
                }

                y += cardH + cardGap;
            }
        });

        if (openGraphItem > 0)
            OpenGraphModal(openGraphItem, pushHistory: false);

        if (removeId != null)
        {
            mp.TogglePin(removeId);
            OwnershipScanner.ScanIfStale(player, 0, force: true);
            InvalidateGrindCache();
        }

        DrawScrollbar(sb, sbTrack, _centerScroll, _centerContentHeight, view.Height, pal);

        if (hoveredItem > 0)
            SetVanillaItemTooltip(hoveredItem);
    }

    private void DrawGrindActionPlanView(SpriteBatch sb, Rectangle view, Rectangle sbTrack,
        PlannerPlayer mp, PlannerThemePalette pal, Point mouse, bool leftClick)
    {
        GrindActionPlan plan = GetCachedActionPlan(mp);
        _centerScroll = Math.Clamp(_centerScroll, 0f, _centerMaxScroll);

        int hoveredItem = 0;
        int measuredY = 0;

        WithClip(sb, view, () =>
        {
            int y = view.Y - (int)_centerScroll;
            int startY = y;

            bool empty = plan.ReadyToCraft.Count == 0 && plan.NpcPurchases.Count == 0 &&
                         plan.MobFarms.Count == 0 && plan.ResourcesToGather.Count == 0;
            if (empty)
            {
                DrawCleanTextCentered(sb, "Every pinned item in your Grind Planner is already owned!", view, pal.Owned, 0.86f);
                measuredY = 40;
                return;
            }

            void SectionHeader(string text, Color col)
            {
                Rectangle hdr = new(view.X + 2, y, view.Width - 4, 24);
                if (hdr.Bottom >= view.Y && hdr.Y <= view.Bottom)
                {
                    DrawSolidRect(sb, hdr, Blend(pal.BgDark, col, 0.16f));
                    DrawBorder(sb, hdr, col);
                    DrawCleanText(sb, text, new Vector2(hdr.X + 8, hdr.Y + 3), col, 0.80f);
                }
                y += 28;
            }

            void ActionItemRow(int itemType, string leftText, string rightText, Color rightCol)
            {
                Rectangle row = new(view.X + 6, y, view.Width - 12, 24);
                if (row.Bottom >= view.Y && row.Y <= view.Bottom)
                {
                    bool h = row.Contains(mouse) && view.Contains(mouse);
                    if (h)
                    {
                        DrawSolidRect(sb, row, Blend(pal.CardBg, pal.Secondary, 0.22f));
                        hoveredItem = itemType;
                        if (leftClick) { SelectItem(itemType, pushHistory: false); SoundEngine.PlaySound(SoundID.MenuTick); }
                    }
                    DrawItemIcon(sb, itemType, new Rectangle(row.X + 2, row.Y + 2, 20, 20));
                    DrawCleanText(sb, Truncate(leftText, Math.Max(18, (row.Width - 180) / 7)), new Vector2(row.X + 28, row.Y + 3), Color.White, 0.76f);
                    DrawCleanText(sb, Truncate(rightText, 24), new Vector2(row.Right - 170, row.Y + 3), rightCol, 0.74f);
                }
                y += 26;
            }

            if (plan.ReadyToCraft.Count > 0)
            {
                SectionHeader($"1. READY TO CRAFT RIGHT NOW ({plan.ReadyToCraft.Count})", pal.Owned);
                foreach (CraftActionStep step in plan.ReadyToCraft)
                    ActionItemRow(step.ItemType, $"{step.DisplayName} x{step.MissingCount}", $"@ {step.StationName}", pal.Owned);
                y += 8;
            }

            if (plan.NpcPurchases.Count > 0)
            {
                int totalCopper = plan.NpcPurchases.Sum(g => g.TotalCopper);
                SectionHeader($"2. BUY FROM TOWN NPCS (Est. Total: {GrindPlanner.FormatCoins(totalCopper)})", pal.Accent);
                foreach (NpcBuyGroup grp in plan.NpcPurchases)
                {
                    DrawCleanText(sb, $"{grp.NpcName} ({GrindPlanner.FormatCoins(grp.TotalCopper)})", new Vector2(view.X + 8, y + 2), pal.Accent, 0.78f);
                    y += 22;
                    foreach (NpcBuyItem it in grp.Items)
                        ActionItemRow(it.ItemType, $"{it.DisplayName} x{it.CountNeeded}",
                            $"{GrindPlanner.FormatCoins(it.UnitPriceCopper * it.CountNeeded)} {(it.InStockNow ? "[Stock]" : "[Locked]")}",
                            it.InStockNow ? pal.Owned : pal.Missing);
                }
                y += 8;
            }

            if (plan.MobFarms.Count > 0)
            {
                SectionHeader($"3. MOBS & BOSSES TO FARM ({plan.MobFarms.Count} targets)", pal.Missing);
                foreach (MobFarmGroup grp in plan.MobFarms)
                {
                    string bio = string.IsNullOrEmpty(grp.Biomes) ? "" : $"  [{grp.Biomes}]";
                    string hdr = (grp.IsBoss ? "[BOSS] " : "") + grp.MobName + bio;
                    DrawCleanText(sb, Truncate(hdr, Math.Max(24, (view.Width - 20) / 7)), new Vector2(view.X + 8, y + 2), grp.IsBoss ? pal.Accent : pal.Secondary, 0.78f);
                    y += 22;
                    foreach (MobFarmItem it in grp.Items)
                    {
                        string rate = it.DropRate > 0f ? $"{it.DropRate * 100f:0.#}% drop" : "Guaranteed/Pool";
                        ActionItemRow(it.ItemType, $"Need {it.DisplayName} x{it.CountNeeded}", rate, pal.Muted);
                        if (it.AlternateMobs.Count > 0)
                        {
                            string altLine = "Also drops from: " + string.Join(", ", it.AlternateMobs);
                            Rectangle altR = new(view.X + 34, y - 2, view.Width - 44, 18);
                            if (altR.Bottom >= view.Y && altR.Y <= view.Bottom)
                                DrawCleanText(sb, Truncate(altLine, Math.Max(22, altR.Width / 7)), new Vector2(altR.X, altR.Y), pal.Muted, 0.68f);
                            y += 18;
                        }
                    }
                }
                y += 8;
            }

            if (plan.ResourcesToGather.Count > 0)
            {
                SectionHeader($"4. MINE & GATHER RESOURCES ({plan.ResourcesToGather.Count})", pal.Secondary);
                foreach (GatherResourceStep res in plan.ResourcesToGather)
                {
                    string pickTxt = res.RequiredPickPower > 0 ? $"Min Pick {res.RequiredPickPower}%" : "Gather / Explore";
                    ActionItemRow(res.ItemType, $"{res.DisplayName} x{res.CountNeeded}", pickTxt, pal.Secondary);
                }
                y += 8;
            }

            if (plan.StationsNeeded.Count > 0)
            {
                SectionHeader($"5. CRAFTING STATIONS REFERENCED ({plan.StationsNeeded.Count})", pal.Muted);
                DrawWrappedText(sb, string.Join(", ", plan.StationsNeeded), new Vector2(view.X + 10, y), view.Width - 20, Color.White, 0.76f, 3);
                y += 42;
            }

            measuredY = y - startY + 10;
        });

        _centerContentHeight = measuredY;
        _centerMaxScroll = Math.Max(0f, _centerContentHeight - view.Height);
        _centerScroll = Math.Clamp(_centerScroll, 0f, _centerMaxScroll);
        DrawScrollbar(sb, sbTrack, _centerScroll, _centerContentHeight, view.Height, pal);

        if (hoveredItem > 0)
            SetVanillaItemTooltip(hoveredItem);
    }

    private static string GetActionTag(GrindActionKind kind) => kind switch
    {
        GrindActionKind.Have => "HAVE",
        GrindActionKind.Craft => "CRAFT",
        GrindActionKind.Buy => "BUY",
        GrindActionKind.Farm => "FARM",
        GrindActionKind.Shimmer => "SHIM",
        GrindActionKind.OpenBag => "OPEN",
        GrindActionKind.Mine => "MINE",
        _ => "FIND"
    };

    private static Color GetActionColor(GrindActionKind kind, PlannerThemePalette pal) => kind switch
    {
        GrindActionKind.Have => pal.Owned,
        GrindActionKind.Craft => pal.Secondary,
        GrindActionKind.Buy => pal.Accent,
        GrindActionKind.Farm => pal.Missing,
        GrindActionKind.Shimmer => new Color(196, 148, 255),
        GrindActionKind.OpenBag => pal.Acquired,
        GrindActionKind.Mine => pal.Owned,
        _ => pal.Muted
    };
}
