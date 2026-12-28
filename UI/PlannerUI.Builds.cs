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
    private void DrawBuildsTab(SpriteBatch sb, Rectangle pane, Player player, PlannerPlayer mp, StageEntry selected,
        PlannerThemePalette pal, Point mouse, bool leftClick, bool rightClick)
    {
        DrawFramedBox(sb, pane, pal.PanelBg, pal.Border, useSlotFrame: false);

        bool stageLocked = mp.ProgressionMode && selected != null && !selected.IsDowned() && selected.Kind != StageKind.Start;
        string title = stageLocked ? "Builds | ??? (Undefeated Stage)" : $"Builds | {selected?.DisplayName ?? "Start"}";
        DrawCleanText(sb, Truncate(title, 40), new Vector2(pane.X + 10, pane.Y + 10), pal.Accent, 0.90f);

        int ay = pane.Y + 38;
        Rectangle saveBtn = new(pane.X + 8, ay, 138, 28);
        if (DrawIconButton(sb, saveBtn, PlannerIconId.Plus, "Save My Gear", pal, pal.Owned, mouse, leftClick))
        {
            if (selected != null)
            {
                var created = BuildStore.SaveCurrentPlayerGear(player, selected, $"My {selected.DisplayName}");
                _activeEditBuild = created;
                ShowToast(BuildStore.LastStatusMessage);
            }
        }

        Rectangle blankBtn = new(saveBtn.Right + 6, ay, 118, 28);
        if (DrawIconButton(sb, blankBtn, PlannerIconId.Plus, "New Blank", pal, pal.Secondary, mouse, leftClick))
        {
            if (selected != null)
            {
                var doc = new PlannerBuildDoc
                {
                    Id = $"custom_{DateTime.Now:yyyyMMdd_HHmmss}",
                    Name = $"Custom {selected.DisplayName}",
                    StageKey = selected.Key,
                    StageAlias = selected.Slug,
                    ClassTag = "All",
                    Notes = "Select any item in Obtainable and press '+ Build' in the right inspector to add gear.",
                    ResolvedStageKey = selected.Key
                };
                BuildStore.SaveBuildFile(doc);
                BuildStore.Builds.Add(doc);
                _activeEditBuild = doc;
                ShowToast($"Created '{doc.Name}' (editing active)");
            }
        }

        Rectangle reloadBtn = new(blankBtn.Right + 6, ay, 126, 28);
        if (DrawIconButton(sb, reloadBtn, PlannerIconId.Reload, "Reload JSON", pal, pal.Accent, mouse, leftClick))
        {
            BuildStore.ReloadAll(ProgressionHelper.Instance);
            ShowToast(BuildStore.LastStatusMessage);
        }

        int listTop = ay + 34;
        if (_activeEditBuild != null)
        {
            Rectangle editBanner = new(pane.X + 8, listTop, pane.Width - 16, 28);
            DrawFramedBox(sb, editBanner, Blend(pal.CardBg, pal.Accent, 0.16f), pal.Accent, useSlotFrame: false);
            DrawCleanText(sb, Truncate($"Editing Build: {_activeEditBuild.Name} (use '+ Build' in Inspector)", 58),
                new Vector2(editBanner.X + 10, editBanner.Y + 6), pal.Accent, 0.78f);
            Rectangle doneBtn = new(editBanner.Right - 66, editBanner.Y + 4, 60, 20);
            if (DrawButton(sb, doneBtn, "Done", pal, pal.Owned, mouse, leftClick))
                _activeEditBuild = null;
            listTop = editBanner.Bottom + 6;
        }

        Rectangle view = new(pane.X + 8, listTop, pane.Width - 24, pane.Bottom - listTop - 8);
        Rectangle sbTrack = new(view.Right + 4, view.Y, 6, view.Height);

        if (stageLocked)
        {
            DrawCleanTextCentered(sb, "Hidden while No Spoilers is on.\nClear this stage or turn No Spoilers off.", view, pal.Muted, 0.84f);
            return;
        }

        List<PlannerBuildDoc> builds = BuildStore.GetBuildsForStage(selected);
        if (builds.Count == 0)
        {
            // Find nearest earlier/equal downed stage that has builds so the view does not stall on an empty event.
            StageEntry nearestWithBuilds = BossDiscovery.Stages
                .Where(s => (!mp.ProgressionMode || s.IsDowned() || s.Kind == StageKind.Start) &&
                            s.Progression <= (selected?.Progression ?? 0f) + 0.001f &&
                            BuildStore.Builds.Any(b => b.ResolvedStageKey.Equals(s.Key, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(s => s.Progression)
                .FirstOrDefault();

            DrawCleanTextCentered(sb,
                $"No builds saved directly for '{selected?.DisplayName ?? "this stage"}'.\nClick 'Save My Gear', 'New Blank', or pick a stage with a build count badge.",
                new Rectangle(view.X, view.Y + view.Height / 2 - 54, view.Width, 56), pal.Muted, 0.82f);

            if (nearestWithBuilds != null)
            {
                int cnt = BuildStore.GetBuildsForStage(nearestWithBuilds).Count;
                Rectangle jumpBtn = new(view.X + (view.Width - 310) / 2, view.Y + view.Height / 2 + 12, 310, 34);
                if (DrawIconButton(sb, jumpBtn, PlannerIconId.Star, $"Jump to {Truncate(nearestWithBuilds.DisplayName, 18)} ({cnt} {(cnt == 1 ? "build" : "builds")})", pal, pal.Accent, mouse, leftClick))
                {
                    mp.SelectedStageKey = nearestWithBuilds.Key;
                    _dirty = true;
                    _centerScroll = 0f;
                }
            }
            return;
        }

        // Pre-compute total build list height so _centerScroll clamps before drawing (prevents bottom bounce).
        int totalBuildsH = 0;
        foreach (PlannerBuildDoc b in builds)
        {
            int ch = 42;
            if (b.Weapons.Count > 0) ch += 46;
            if (b.Armor.Count > 0) ch += 46;
            if (b.Accessories.Count > 0) ch += 46;
            if (b.Potions.Count > 0 || b.Food.Count > 0) ch += 46;
            if (b.ExtraSections != null) ch += b.ExtraSections.Count * 20;
            if (!string.IsNullOrWhiteSpace(b.Notes)) ch += 42;
            totalBuildsH += ch + 18;
        }
        _centerContentHeight = totalBuildsH;
        _centerMaxScroll = Math.Max(0f, _centerContentHeight - view.Height);
        _centerScroll = Math.Clamp(_centerScroll, 0f, _centerMaxScroll);

        ItemNode hoveredNode = null;
        int measuredY = 0;

        WithClip(sb, view, () =>
        {
            int curY = view.Y - (int)_centerScroll;

            foreach (PlannerBuildDoc b in builds)
            {
                int ownedCount = 0;
                int totalCount = 0;
                foreach (string fid in b.AllItemIds())
                {
                    int t = ProgressionGraph.ResolveFullId(fid);
                    if (t <= 0) continue;
                    totalCount++;
                    if (OwnershipScanner.Get(t, mp).TotalOwnedNow > 0) ownedCount++;
                }

                int cardH = 42;
                if (b.Weapons.Count > 0) cardH += 46;
                if (b.Armor.Count > 0) cardH += 46;
                if (b.Accessories.Count > 0) cardH += 46;
                if (b.Potions.Count > 0 || b.Food.Count > 0) cardH += 46;
                if (b.ExtraSections != null) cardH += b.ExtraSections.Count * 20;
                if (!string.IsNullOrWhiteSpace(b.Notes)) cardH += 42;
                cardH += 10;

                Rectangle card = new(view.X + 2, curY, view.Width - 4, cardH);
                if (card.Bottom >= view.Y && card.Y <= view.Bottom)
                {
                    bool isEditing = _activeEditBuild == b;
                    DrawFramedBox(sb, card, pal.CardBg, isEditing ? pal.Accent : pal.Border, useSlotFrame: false);

                    Color readyCol = totalCount > 0 && ownedCount == totalCount ? pal.Owned : pal.Accent;
                    DrawCleanText(sb, Truncate(b.Name, 28), new Vector2(card.X + 12, card.Y + 8), isEditing ? pal.Accent : Color.White, 0.88f);

                    Rectangle readyBar = new(card.Right - 294, card.Y + 10, 84, 18);
                    DrawSolidRect(sb, readyBar, pal.BgDark);
                    if (totalCount > 0 && ownedCount > 0)
                    {
                        float rPct = (float)ownedCount / totalCount;
                        DrawSolidRect(sb, new Rectangle(readyBar.X + 1, readyBar.Y + 1, Math.Max(2, (int)((readyBar.Width - 2) * rPct)), readyBar.Height - 2),
                            Blend(readyCol, pal.BgDark, 0.45f));
                    }
                    DrawBorder(sb, readyBar, readyCol);
                    DrawCleanTextCentered(sb, $"{ownedCount}/{totalCount}", readyBar, Color.White, 0.72f);

                    bool inViewClick = leftClick && view.Contains(mouse);
                    string buildKey = !string.IsNullOrEmpty(b.FilePath) ? b.FilePath : b.Id;
                    Rectangle delBtn = new(card.Right - 32, card.Y + 6, 26, 26);
                    bool confirmDel = !string.IsNullOrEmpty(buildKey) && _pendingDeleteBuildId == buildKey && _pendingDeleteTicks > 0;
                    if (DrawIconOnlyButton(sb, delBtn, PlannerIconId.Trash, pal, confirmDel ? pal.Missing : pal.Muted, mouse, inViewClick))
                    {
                        if (confirmDel)
                        {
                            if (_activeEditBuild == b) _activeEditBuild = null;
                            BuildStore.DeleteBuild(b);
                            _pendingDeleteBuildId = "";
                            ShowToast($"Deleted build '{b.Name}'");
                            break;
                        }
                        else
                        {
                            _pendingDeleteBuildId = buildKey;
                            _pendingDeleteTicks = 180;
                            ShowToast("Click Trash again to confirm delete");
                        }
                    }

                    Rectangle pinMissBtn = new(delBtn.X - 92, card.Y + 6, 86, 26);
                    if (DrawButton(sb, pinMissBtn, "Pin Missing", pal, pal.Secondary, mouse, inViewClick))
                    {
                        int pinned = 0;
                        foreach (string fid in b.AllItemIds())
                        {
                            int t = ProgressionGraph.ResolveFullId(fid);
                            if (t > 0 && OwnershipScanner.Get(t, mp).TotalOwnedNow == 0)
                            {
                                mp.Pin(fid);
                                pinned++;
                            }
                        }
                        OwnershipScanner.ScanIfStale(player, 0, force: true);
                        InvalidateGrindCache();
                        ShowToast(pinned > 0 ? $"Pinned {pinned} missing {(pinned == 1 ? "item" : "items")} from '{b.Name}'" : "You already own everything in this build");
                    }

                    Rectangle editBtn = new(pinMissBtn.X - 52, card.Y + 6, 46, 26);
                    if (DrawButton(sb, editBtn, isEditing ? "Stop" : "Edit", pal, isEditing ? pal.Owned : pal.Accent, mouse, inViewClick))
                    {
                        _activeEditBuild = isEditing ? null : b;
                        ShowToast(isEditing ? "Finished editing build" : $"Editing '{b.Name}': select items and click '+ Build'");
                    }

                    Rectangle favBtn = new(editBtn.X - 30, card.Y + 6, 26, 26);
                    if (DrawIconOnlyButton(sb, favBtn, PlannerIconId.Star, pal, b.Favorite ? pal.Accent : pal.Muted, mouse, inViewClick))
                    {
                        BuildStore.ToggleFavorite(b);
                        ShowToast(b.Favorite ? $"Favorited '{b.Name}'" : $"Unfavorited '{b.Name}'");
                    }

                    int rowY = card.Y + 40;
                    void DrawBuildSlotRow(string lbl, List<string> ids)
                    {
                        if (ids == null || ids.Count == 0) return;
                        DrawCleanText(sb, lbl, new Vector2(card.X + 12, rowY + 10), pal.Muted, 0.78f);
                        int sx = card.X + 104;
                        foreach (string fid in ids)
                        {
                            int t = ProgressionGraph.ResolveFullId(fid);
                            if (t <= 0) continue;
                            if (sx + 40 > card.Right - 8) break;
                            Rectangle slot = new(sx, rowY, 38, 38);
                            OwnershipInfo own = OwnershipScanner.Get(t, mp);
                            bool hover = slot.Contains(mouse) && view.Contains(mouse);
                            DrawItemSlot(sb, slot, t, own, t == _selectedItemType, hover, pal);
                            if (hover)
                            {
                                if (ProgressionGraph.ItemsById.TryGetValue(t, out ItemNode n))
                                    hoveredNode = n;
                                if (leftClick)
                                {
                                    SelectItem(t, pushHistory: false);
                                    SoundEngine.PlaySound(SoundID.MenuTick);
                                }
                                else if (rightClick)
                                {
                                    bool p = mp.TogglePin(fid);
                                    OwnershipScanner.ScanIfStale(player, 0, force: true);
                                    SoundEngine.PlaySound(SoundID.MenuTick);
                                    ShowToast(p ? $"Pinned {Lang.GetItemNameValue(t)}" : $"Unpinned {Lang.GetItemNameValue(t)}");
                                }
                            }
                            sx += 42;
                        }
                        rowY += 46;
                    }

                    DrawBuildSlotRow("Weapons", b.Weapons);
                    DrawBuildSlotRow("Armor", b.Armor);
                    DrawBuildSlotRow("Accessories", b.Accessories);
                    if (b.Potions.Count > 0 || b.Food.Count > 0)
                        DrawBuildSlotRow("Buffs/Food", b.Potions.Concat(b.Food).ToList());

                    if (b.ExtraSections != null)
                    {
                        foreach (ExtraBuildSection sec in b.ExtraSections)
                        {
                            string line = $"{sec.Label}: {sec.Value}";
                            DrawCleanText(sb, Truncate(line, Math.Max(24, (card.Width - 24) / 7)), new Vector2(card.X + 12, rowY), pal.Secondary, 0.76f);
                            rowY += 20;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(b.Notes))
                    {
                        DrawWrappedText(sb, b.Notes, new Vector2(card.X + 12, rowY + 2), card.Width - 24, pal.Muted, 0.74f, 2);
                    }
                }

                curY += cardH + 8;
                measuredY += cardH + 8;
            }
        });

        _centerContentHeight = measuredY;
        _centerMaxScroll = Math.Max(0f, _centerContentHeight - view.Height);
        _centerScroll = Math.Clamp(_centerScroll, 0f, _centerMaxScroll);
        DrawScrollbar(sb, sbTrack, _centerScroll, _centerContentHeight, view.Height, pal);

        if (hoveredNode != null && !(HasOpenDropdown && GetDropdownPopupRect().Contains(mouse)))
            SetVanillaItemTooltip(hoveredNode.ItemType);
    }

}
