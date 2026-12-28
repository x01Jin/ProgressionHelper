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
    private void RebuildFilteredItems(PlannerPlayer mp, StageEntry selectedStage)
    {
        _dirty = false;
        _filteredItems.Clear();
        if (!ProgressionGraph.IsBuilt || selectedStage == null) return;

        bool progMode = mp?.ProgressionMode ?? true;
        float worldProg = BossDiscovery.GetCurrentWorldProgression();
        float targetProg = _scopeMode == StageScopeMode.UnlockedNow ? worldProg : selectedStage.Progression;
        if (progMode && targetProg > worldProg)
            targetProg = worldProg;

        string classFilter = (_classFilterIdx > 0 && _classFilterIdx < ProgressionGraph.AvailableClasses.Count)
            ? ProgressionGraph.AvailableClasses[_classFilterIdx]
            : null;
        string modFilter = (_modFilterIdx > 0 && _modFilterIdx < ProgressionGraph.AvailableMods.Count)
            ? ProgressionGraph.AvailableMods[_modFilterIdx]
            : null;
        string q = _searchQuery?.Trim() ?? "";

        foreach (ItemNode node in ProgressionGraph.AllNodes)
        {
            // Live spoiler guard: hide items from undefeated bosses and locked stages
            if (progMode && !node.IsLiveObtainable)
                continue;

            if (_hideVanity && node.IsVanity)
                continue;

            if (_scopeMode == StageScopeMode.NewAtStage)
            {
                if (!node.AssignedStageKey.Equals(selectedStage.Key, StringComparison.OrdinalIgnoreCase))
                    continue;
            }
            else if (_scopeMode == StageScopeMode.UpToStage)
            {
                if (node.MinProgression > targetProg + 0.001f)
                    continue;
            }
            else // UnlockedNow: tied directly to live world state (actual downed bosses, Hardmode, live shops & craft trees)
            {
                if (!node.IsLiveObtainable)
                    continue;
            }

            if (_catFilter != PlannerCategory.All && node.Category != _catFilter)
                continue;

            if (!MatchesSubFilter(node, _catFilter, _subFilter))
                continue;

            if (!MatchesSourceFilter(node, _sourceFilter, mp, progMode))
                continue;

            // Class relevance filter across all item categories
            if (classFilter != null && !node.MatchesClassFilter(classFilter, _includeUniversalForClass))
                continue;

            if (modFilter != null && !node.ModName.Equals(modFilter, StringComparison.OrdinalIgnoreCase))
                continue;

            if (_ownFilter != OwnershipFilterMode.All)
            {
                OwnershipInfo own = OwnershipScanner.Get(node.ItemType, mp);
                if (_ownFilter == OwnershipFilterMode.Missing && own.TotalOwnedNow > 0) continue;
                if (_ownFilter == OwnershipFilterMode.OwnedNow && own.TotalOwnedNow <= 0) continue;
                if (_ownFilter == OwnershipFilterMode.Pinned && !own.IsPinned) continue;
            }

            if (q.Length > 0)
            {
                if (!node.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                    !node.ModName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                    !node.InternalName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                    !node.TooltipPreview.Contains(q, StringComparison.OrdinalIgnoreCase))
                    continue;
            }

            _filteredItems.Add(node);
        }

        // Sort according to active SortMode (direct class matches still float above universal when a class is chosen)
        _filteredItems.Sort((a, b) =>
        {
            if (classFilter != null && _sortMode != ItemSortMode.Name)
            {
                int aMatch = a.RelevantClasses.Contains(classFilter) ? 1 : 0;
                int bMatch = b.RelevantClasses.Contains(classFilter) ? 1 : 0;
                int mc = bMatch.CompareTo(aMatch);
                if (mc != 0) return mc;
            }

            int primary = _sortMode switch
            {
                ItemSortMode.Damage => b.Damage.CompareTo(a.Damage),
                ItemSortMode.Dps => b.EstimatedDps.CompareTo(a.EstimatedDps),
                ItemSortMode.Defense => b.Defense.CompareTo(a.Defense),
                ItemSortMode.Tool => b.ToolPower.CompareTo(a.ToolPower),
                ItemSortMode.Rarity => b.Rare.CompareTo(a.Rare),
                ItemSortMode.Value => b.Value.CompareTo(a.Value),
                ItemSortMode.Name => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase),
                _ => b.MinProgression.CompareTo(a.MinProgression)
            };
            if (primary != 0) return primary;

            int c = b.MinProgression.CompareTo(a.MinProgression);
            if (c != 0) return c;
            c = b.Rare.CompareTo(a.Rare);
            if (c != 0) return c;
            c = (b.Damage + b.Defense).CompareTo(a.Damage + a.Defense);
            if (c != 0) return c;
            return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
        });
    }


    private void DrawObtainableTab(SpriteBatch sb, Rectangle pane, PlannerPlayer mp, StageEntry selected,
        PlannerThemePalette pal, Point mouse, bool leftClick, bool rightClick)
    {
        DrawFramedBox(sb, pane, pal.PanelBg, pal.Border, useSlotFrame: false);

        // Row 1: Search bar + Scope + Ownership filter
        int r1y = pane.Y + 8;
        int searchW = Math.Max(150, pane.Width - 320);
        Rectangle searchBox = new(pane.X + 8, r1y, searchW, 30);
        bool searchHover = searchBox.Contains(mouse);
        if (rightClick && searchHover)
        {
            if (!string.IsNullOrEmpty(_searchQuery))
            {
                _searchQuery = "";
                _centerScroll = 0f;
                _dirty = true;
                Main.clrInput();
            }
            _searchFocused = false;
        }
        else if (leftClick)
        {
            if (searchHover && !_searchFocused)
                Main.clrInput();
            _searchFocused = searchHover;
        }
        if (searchHover && !string.IsNullOrEmpty(_searchQuery))
            Main.hoverItemName = "Right-click to clear search";

        DrawFramedBox(sb, searchBox, pal.BgDark, _searchFocused ? pal.Accent : pal.Border, useSlotFrame: false);
        PlannerAssets.DrawIcon(sb, PlannerIconId.Search, new Rectangle(searchBox.X + 7, searchBox.Y + 7, 16, 16), _searchFocused ? pal.Accent : pal.Muted);
        string searchDisp = string.IsNullOrEmpty(_searchQuery)
            ? (_searchFocused ? "|" : "Search name, mod, or tooltip...")
            : (_searchFocused ? _searchQuery + "|" : _searchQuery);
        DrawCleanText(sb, Truncate(searchDisp, Math.Max(14, (searchW - 54) / 8)), new Vector2(searchBox.X + 28, searchBox.Y + 7),
            string.IsNullOrEmpty(_searchQuery) && !_searchFocused ? pal.Muted : Color.White, 0.80f);

        if (!string.IsNullOrEmpty(_searchQuery))
        {
            Rectangle clrBtn = new(searchBox.Right - 24, searchBox.Y + 4, 20, 22);
            if (DrawButton(sb, clrBtn, "x", pal, pal.Missing, mouse, leftClick))
            {
                _searchQuery = "";
                _centerScroll = 0f;
                _dirty = true;
                Main.clrInput();
            }
        }

        string[] scopeOpts = { "Unlocked Now", "New @ Stage", "Up To Stage" };
        string scopeLabel = _scopeMode switch
        {
            StageScopeMode.UnlockedNow => "Scope: Unlocked",
            StageScopeMode.NewAtStage => "Scope: @Stage",
            _ => "Scope: <=Stage"
        };
        Rectangle scopeBtn = new(searchBox.Right + 6, r1y, 150, 30);
        DrawDropdownTrigger(sb, scopeBtn, "scope", scopeLabel, pal.Secondary, pal, mouse, leftClick, rightClick,
            scopeOpts, (int)_scopeMode,
            idx => { _scopeMode = (StageScopeMode)idx; _centerScroll = 0f; _dirty = true; },
            () => { _scopeMode = StageScopeMode.UnlockedNow; _centerScroll = 0f; _dirty = true; });

        string[] ownOpts = { "All Items", "Missing Only", "Owned Now", "Pinned Only" };
        string ownLabel = _ownFilter switch
        {
            OwnershipFilterMode.Missing => "Owned: Missing",
            OwnershipFilterMode.OwnedNow => "Owned: Have",
            OwnershipFilterMode.Pinned => "Owned: Pinned",
            _ => "Owned: All"
        };
        Color ownCol = _ownFilter switch
        {
            OwnershipFilterMode.Missing => pal.Missing,
            OwnershipFilterMode.OwnedNow => pal.Owned,
            OwnershipFilterMode.Pinned => pal.Accent,
            _ => Color.White
        };
        Rectangle ownBtn = new(scopeBtn.Right + 6, r1y, pane.Right - scopeBtn.Right - 14, 30);
        DrawDropdownTrigger(sb, ownBtn, "owned", ownLabel, ownCol, pal, mouse, leftClick, rightClick,
            ownOpts, (int)_ownFilter,
            idx => { _ownFilter = (OwnershipFilterMode)idx; _centerScroll = 0f; _dirty = true; },
            () => { _ownFilter = OwnershipFilterMode.All; _centerScroll = 0f; _dirty = true; });

        // Row 2: Category pills
        int r2y = r1y + 36;
        PlannerCategory[] cats = { PlannerCategory.All, PlannerCategory.Weapons, PlannerCategory.Armor, PlannerCategory.Accessories, PlannerCategory.Potions, PlannerCategory.Tools, PlannerCategory.Materials };
        int cw = (pane.Width - 16 - (cats.Length - 1) * 4) / cats.Length;
        for (int i = 0; i < cats.Length; i++)
        {
            Rectangle r = new(pane.X + 8 + i * (cw + 4), r2y, cw, 26);
            string lbl = cats[i].ToString();
            if (DrawMiniToggle(sb, r, lbl, _catFilter == cats[i], pal, mouse, leftClick))
            {
                _catFilter = cats[i];
                _subFilter = "All";
                _centerScroll = 0f;
                _centerMaxScroll = 0f;
                _dirty = true;
            }
        }

        // Row 3: Dynamic Class filter + Class Mode (+Universal / Class Only) + Hide Vanity + Mod filter
        int r3y = r2y + 32;
        int curX = pane.X + 8;

        if (_cachedClassOpts == null || _cachedClassOpts.Length != ProgressionGraph.AvailableClasses.Count)
            _cachedClassOpts = ProgressionGraph.AvailableClasses.ToArray();
        string curClass = _cachedClassOpts.Length > 0
            ? _cachedClassOpts[Math.Clamp(_classFilterIdx, 0, _cachedClassOpts.Length - 1)]
            : "All";
        bool hasClassFilter = _classFilterIdx > 0;
        Rectangle clsBtn = new(curX, r3y, 140, 26);
        DrawDropdownTrigger(sb, clsBtn, "class", $"Class: {curClass}", hasClassFilter ? pal.Accent : Color.White,
            pal, mouse, leftClick, rightClick, _cachedClassOpts, _classFilterIdx,
            idx => { _classFilterIdx = idx; EnsureValidSubFilter(); _centerScroll = 0f; _dirty = true; },
            () => { _classFilterIdx = 0; EnsureValidSubFilter(); _centerScroll = 0f; _dirty = true; });
        curX = clsBtn.Right + 6;

        if (hasClassFilter)
        {
            Rectangle uniBtn = new(curX, r3y, 108, 26);
            string uniTxt = _includeUniversalForClass ? "+ Universal" : "Class Only";
            if (DrawMiniToggle(sb, uniBtn, uniTxt, !_includeUniversalForClass, pal, mouse, leftClick))
            {
                _includeUniversalForClass = !_includeUniversalForClass;
                _centerScroll = 0f;
                _dirty = true;
                ShowToast(_includeUniversalForClass
                    ? $"Showing {curClass} and universal items"
                    : $"Showing {curClass}-specific items only");
            }
            curX = uniBtn.Right + 6;
        }

        Rectangle vanityBtn = new(curX, r3y, 118, 26);
        if (DrawMiniToggle(sb, vanityBtn, _hideVanity ? "No Vanity: ON" : "Vanity: Shown", _hideVanity, pal, mouse, leftClick))
        {
            _hideVanity = !_hideVanity;
            _centerScroll = 0f;
            _dirty = true;
        }
        curX = vanityBtn.Right + 6;

        if (_cachedModOpts == null || _cachedModOpts.Length != ProgressionGraph.AvailableMods.Count)
            _cachedModOpts = ProgressionGraph.AvailableMods.ToArray();
        string curMod = _cachedModOpts.Length > 0
            ? _cachedModOpts[Math.Clamp(_modFilterIdx, 0, _cachedModOpts.Length - 1)]
            : "All";
        int modW = Math.Max(110, pane.Right - curX - 8);
        Rectangle modBtn = new(curX, r3y, modW, 26);
        DrawDropdownTrigger(sb, modBtn, "mod", $"Mod: {curMod}", _modFilterIdx > 0 ? pal.Secondary : Color.White,
            pal, mouse, leftClick, rightClick, _cachedModOpts, _modFilterIdx,
            idx => { _modFilterIdx = idx; _centerScroll = 0f; _dirty = true; },
            () => { _modFilterIdx = 0; _centerScroll = 0f; _dirty = true; });

        // Row 4: Sub-type dropdown + Source dropdown (CraftNow/Drops/Shops/Shimmer/Bags) + Sort dropdown + Reset
        int r4y = r3y + 30;
        int r4x = pane.X + 8;

        string[] subOpts = GetSubFiltersForCategory(_catFilter, curClass);
        if (subOpts.Length > 1)
        {
            int subIdx = Array.FindIndex(subOpts, s => s.Equals(_subFilter, StringComparison.OrdinalIgnoreCase));
            if (subIdx < 0)
            {
                _subFilter = "All";
                subIdx = 0;
                _dirty = true;
            }
            bool subActive = subIdx > 0;
            Rectangle subBtn = new(r4x, r4y - 1, 144, 24);
            DrawDropdownTrigger(sb, subBtn, "sub", $"Type: {_subFilter}", subActive ? pal.Accent : pal.Muted,
                pal, mouse, leftClick, rightClick, subOpts, subIdx,
                idx => { _subFilter = subOpts[idx]; _centerScroll = 0f; _dirty = true; },
                () => { _subFilter = "All"; _centerScroll = 0f; _dirty = true; });
            r4x = subBtn.Right + 5;
        }

        string[] srcOpts = { "All Sources", "Craftable Now", "Mob/Boss Drops", "Town NPC Shops", "Shimmer", "Bags & Crates" };
        string srcLabel = _sourceFilter == SourceFilterMode.CraftNow ? "Src: CraftNow" : $"Src: {_sourceFilter}";
        Color srcCol = _sourceFilter == SourceFilterMode.CraftNow ? pal.Owned : (_sourceFilter != SourceFilterMode.All ? pal.Secondary : pal.Muted);
        Rectangle srcBtn = new(r4x, r4y - 1, 122, 24);
        DrawDropdownTrigger(sb, srcBtn, "src", srcLabel, srcCol,
            pal, mouse, leftClick, rightClick, srcOpts, (int)_sourceFilter,
            idx => { _sourceFilter = (SourceFilterMode)idx; _centerScroll = 0f; _dirty = true; },
            () => { _sourceFilter = SourceFilterMode.All; _centerScroll = 0f; _dirty = true; });
        r4x = srcBtn.Right + 6;

        bool anyFilterActive = _classFilterIdx != 0 || _modFilterIdx != 0 || _ownFilter != OwnershipFilterMode.All ||
            _sourceFilter != SourceFilterMode.All || !_subFilter.Equals("All", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(_searchQuery) || _sortMode != ItemSortMode.Tier;

        int rightEdge = pane.Right - 8;
        if (anyFilterActive)
        {
            Rectangle resetBtn = new(rightEdge - 70, r4y - 1, 70, 24);
            if (DrawButton(sb, resetBtn, "Reset", pal, pal.Missing, mouse, leftClick))
            {
                CloseDropdown();
                _classFilterIdx = 0;
                _modFilterIdx = 0;
                _ownFilter = OwnershipFilterMode.All;
                _sourceFilter = SourceFilterMode.All;
                _subFilter = "All";
                _sortMode = ItemSortMode.Tier;
                _searchQuery = "";
                _hideVanity = true;
                _includeUniversalForClass = true;
                _centerScroll = 0f;
                _dirty = true;
            }
            rightEdge = resetBtn.X - 5;
        }

        string[] sortOpts = { "Tier / Stage", "Highest Damage", "Est. Weapon DPS", "Highest Defense", "Tool Power", "Rarity", "Sell Value", "Name (A-Z)" };
        Rectangle sortBtn = new(rightEdge - 110, r4y - 1, 110, 24);
        DrawDropdownTrigger(sb, sortBtn, "sort", $"Sort: {_sortMode}", _sortMode == ItemSortMode.Tier ? pal.Muted : pal.Secondary,
            pal, mouse, leftClick, rightClick, sortOpts, (int)_sortMode,
            idx => { _sortMode = (ItemSortMode)idx; _centerScroll = 0f; _dirty = true; },
            () => { _sortMode = ItemSortMode.Tier; _centerScroll = 0f; _dirty = true; });

        string summary = _filteredItems.Count == 1 ? "1 item" : $"{_filteredItems.Count} items";
        if (sortBtn.X - r4x > 46)
            DrawCleanText(sb, Truncate(summary, Math.Max(8, (sortBtn.X - r4x - 4) / 7)), new Vector2(r4x + 2, r4y + 3), pal.Muted, 0.74f);

        // Item Grid
        Rectangle gridRect = new(pane.X + 8, r4y + 26, pane.Width - 24, pane.Bottom - (r4y + 26) - 8);
        Rectangle sbTrack = new(gridRect.Right + 4, gridRect.Y, 6, gridRect.Height);

        int slotSize = Math.Clamp(PlannerConfig.Instance?.ItemSlotSize ?? 42, 36, 52);
        int gap = 6;
        int cols = Math.Max(1, (gridRect.Width - 4) / (slotSize + gap));
        int totalRows = (_filteredItems.Count + cols - 1) / cols;
        _centerContentHeight = totalRows * (slotSize + gap) + 8;
        _centerMaxScroll = Math.Max(0f, _centerContentHeight - gridRect.Height);
        _centerScroll = Math.Clamp(_centerScroll, 0f, _centerMaxScroll);

        ItemNode hoveredNode = null;

        WithClip(sb, gridRect, () =>
        {
            if (_filteredItems.Count == 0)
            {
                DrawCleanTextCentered(sb, "No items match these filters.\nTry clearing search or clicking Reset.", gridRect, pal.Muted, 0.84f);
                return;
            }

            int startRow = Math.Max(0, (int)(_centerScroll / (slotSize + gap)) - 1);
            int endRow = Math.Min(totalRows - 1, startRow + gridRect.Height / (slotSize + gap) + 3);

            for (int r = startRow; r <= endRow; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    int idx = r * cols + c;
                    if (idx >= _filteredItems.Count) break;

                    ItemNode node = _filteredItems[idx];
                    int sx = gridRect.X + 2 + c * (slotSize + gap);
                    int sy = gridRect.Y + 2 + r * (slotSize + gap) - (int)_centerScroll;
                    Rectangle slot = new(sx, sy, slotSize, slotSize);

                    OwnershipInfo own = OwnershipScanner.Get(node.ItemType, mp);
                    bool isSel = node.ItemType == _selectedItemType;
                    bool hover = slot.Contains(mouse) && gridRect.Contains(mouse);
                    bool directClassMatch = hasClassFilter && node.RelevantClasses.Contains(curClass);

                    DrawItemSlot(sb, slot, node.ItemType, own, isSel, hover, pal, directClassMatch);

                    if (hover)
                    {
                        hoveredNode = node;
                        if (leftClick)
                        {
                            if (Main.keyState.IsKeyDown(Keys.LeftShift) || Main.keyState.IsKeyDown(Keys.RightShift))
                            {
                                bool acq = mp.ToggleAcquired(node.FullId);
                                OwnershipScanner.ScanIfStale(Main.LocalPlayer, 0, force: true);
                                ShowToast(acq ? $"Marked acquired: {node.DisplayName}" : $"Cleared acquired: {node.DisplayName}");
                            }
                            else
                            {
                                SelectItem(node.ItemType, pushHistory: false);
                            }
                            SoundEngine.PlaySound(SoundID.MenuTick);
                        }
                        else if (rightClick)
                        {
                            bool pinned = mp.TogglePin(node.FullId);
                            OwnershipScanner.ScanIfStale(Main.LocalPlayer, 0, force: true);
                            InvalidateGrindCache();
                            SoundEngine.PlaySound(SoundID.MenuTick);
                            ShowToast(pinned ? $"Pinned to Grind Planner: {node.DisplayName}" : $"Unpinned: {node.DisplayName}");
                        }
                    }
                }
            }
        });

        DrawScrollbar(sb, sbTrack, _centerScroll, _centerContentHeight, gridRect.Height, pal);

        if (hoveredNode != null && !(HasOpenDropdown && GetDropdownPopupRect().Contains(mouse)))
            SetVanillaItemTooltip(hoveredNode.ItemType);
    }


    private void EnsureValidSubFilter()
    {
        string curClass = ProgressionGraph.AvailableClasses.Count > 0
            ? ProgressionGraph.AvailableClasses[Math.Clamp(_classFilterIdx, 0, ProgressionGraph.AvailableClasses.Count - 1)]
            : "All";
        string[] valid = GetSubFiltersForCategory(_catFilter, curClass);
        if (Array.FindIndex(valid, s => s.Equals(_subFilter, StringComparison.OrdinalIgnoreCase)) < 0)
            _subFilter = "All";
    }

    private static string[] GetSubFiltersForCategory(PlannerCategory cat, string className) => cat switch
    {
        PlannerCategory.Weapons => ProgressionGraph.GetWeaponSubTypesForClass(className),
        PlannerCategory.Armor => new[] { "All", "Head", "Body", "Legs" },
        PlannerCategory.Accessories => new[] { "All", "Wings", "Mobility", "Damage", "Defense" },
        PlannerCategory.Potions => new[] { "All", "Buffs", "Food", "Healing", "Mana", "Flasks" },
        PlannerCategory.Tools => new[] { "All", "Pickaxes", "Axes", "Hammers", "Fishing", "Hooks", "Mounts", "Light Pets" },
        PlannerCategory.Materials => new[] { "All", "Ores/Bars", "Stations", "Summons", "Bags/Crates" },
        _ => new[] { "All" }
    };

    private static bool MatchesSubFilter(ItemNode n, PlannerCategory cat, string sub)
    {
        if (string.IsNullOrEmpty(sub) || sub.Equals("All", StringComparison.OrdinalIgnoreCase))
            return true;

        return cat switch
        {
            PlannerCategory.Weapons => n.WeaponSubTypes.Contains(sub),
            PlannerCategory.Armor => sub switch
            {
                "Head" => n.HeadSlot >= 0,
                "Body" => n.BodySlot >= 0,
                "Legs" => n.LegSlot >= 0,
                _ => true
            },
            PlannerCategory.Accessories => sub switch
            {
                "Wings" => n.IsWing,
                "Mobility" => n.IsMobilityAcc,
                "Damage" => n.IsDamageAcc,
                "Defense" => n.IsDefenseAcc,
                _ => true
            },
            PlannerCategory.Potions => sub switch
            {
                "Buffs" => n.IsPotion && !n.IsHealingPotion && !n.IsManaPotion && !n.IsFlask,
                "Food" => n.IsFood,
                "Healing" => n.IsHealingPotion,
                "Mana" => n.IsManaPotion,
                "Flasks" => n.IsFlask,
                _ => true
            },
            PlannerCategory.Tools => sub switch
            {
                "Pickaxes" => n.PickPower > 0,
                "Axes" => n.AxePower > 0,
                "Hammers" => n.HammerPower > 0,
                "Fishing" => n.FishingPower > 0,
                "Hooks" => n.IsHook,
                "Mounts" => n.IsMount,
                "Light Pets" => n.IsLightPet,
                _ => true
            },
            PlannerCategory.Materials => sub switch
            {
                "Ores/Bars" => n.IsOreOrBar,
                "Stations" => n.CreateTile >= 0 && ProgressionGraph.TileStationNames.ContainsKey(n.CreateTile),
                "Summons" => n.IsBossSummon,
                "Bags/Crates" => n.IsBagOrCrate,
                _ => true
            },
            _ => true
        };
    }

    private static bool MatchesSourceFilter(ItemNode n, SourceFilterMode src, PlannerPlayer mp, bool progMode) => src switch
    {
        SourceFilterMode.CraftNow => ProgressionGraph.IsCraftableNow(n, mp),
        SourceFilterMode.Drops => n.Drops.Any(d => !progMode || ProgressionGraph.IsDropLiveObtainable(d, n, Main.LocalPlayer)),
        SourceFilterMode.Shops => n.Shops.Any(s => !progMode || ProgressionGraph.IsShopLiveUnlocked(s, n, Main.hardMode)) ||
                                  n.DynamicSources.Any(d => d.Kind == DynamicSourceKind.TravelShop && (!progMode || (ProgressionGraph.IsTownNpcLiveAvailable(NPCID.TravellingMerchant) && d.IsLiveMet()))),
        SourceFilterMode.Shimmer => n.ShimmerFrom.Any(srcId => !progMode || (ProgressionGraph.ItemsById.TryGetValue(srcId, out ItemNode sn) && sn.IsLiveObtainable && !ProgressionGraph.IsShimmerTransformLockedLive(srcId))),
        SourceFilterMode.Bags => n.FromBags.Any(b => !progMode || (ProgressionGraph.ItemsById.TryGetValue(b.BagItemType, out ItemNode bn) && bn.IsLiveObtainable && ProgressionGraph.AreBagConditionsLiveMet(b, Main.LocalPlayer))),
        _ => true
    };

}
