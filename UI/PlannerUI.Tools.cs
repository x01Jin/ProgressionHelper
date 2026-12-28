using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.ID;
using ProgressionHelper.Core;

namespace ProgressionHelper.UI;

public sealed partial class PlannerUIState
{
    private ProgressionCompassSnapshot _cachedCompass;
    private int _compassCacheTick = -999;
    private int _exportClassIdx = 0; // 0 = Auto, 1..N = ProgressionGraph.AvailableClasses

    private ProgressionCompassSnapshot GetCachedCompass(Player player, PlannerPlayer mp)
    {
        int now = PlannerSystem.UiTick;
        if (_cachedCompass == null || now - _compassCacheTick > 120)
        {
            _cachedCompass = GrindPlanner.BuildCompass(player, mp);
            _compassCacheTick = now;
        }
        return _cachedCompass;
    }

    private void DrawToolsTab(SpriteBatch sb, Rectangle pane, Player player, PlannerPlayer mp,
        PlannerThemePalette pal, Point mouse, bool leftClick)
    {
        DrawFramedBox(sb, pane, pal.PanelBg, pal.Border, useSlotFrame: false);
        DrawCleanText(sb, "PROGRESSION COMPASS & TOOLS", new Vector2(pane.X + 12, pane.Y + 10), pal.Accent, 0.90f);

        Rectangle view = new(pane.X + 8, pane.Y + 38, pane.Width - 24, pane.Bottom - (pane.Y + 38) - 8);
        Rectangle sbTrack = new(view.Right + 4, view.Y, 6, view.Height);
        _centerScroll = Math.Clamp(_centerScroll, 0f, _centerMaxScroll);

        ProgressionCompassSnapshot compass = GetCachedCompass(player, mp);
        int hoveredItem = 0;
        int measuredY = 0;

        WithClip(sb, view, () =>
        {
            int y = view.Y - (int)_centerScroll;
            int startY = y;
            int fullW = view.Width - 6;

            // Next objective and gear check compass
            int compassH = 128;
            Rectangle compCard = new(view.X + 2, y, fullW, compassH);
            if (compCard.Bottom >= view.Y && compCard.Y <= view.Bottom)
            {
                DrawFramedBox(sb, compCard, pal.CardBg, pal.Accent, useSlotFrame: false);
                DrawCleanText(sb, "NEXT OBJECTIVES", new Vector2(compCard.X + 10, compCard.Y + 8), pal.Accent, 0.82f);

                int cy = compCard.Y + 32;
                // Next Boss row (spoiler-safe).
                string nextBossTxt = compass.NextBoss == null
                    ? "All discovered bosses defeated"
                    : mp.ProgressionMode
                        ? $"Next Boss: ??? (Tier {compass.NextBoss.Progression:0.#} | {compass.NextBoss.ModSource})"
                        : $"Next Boss: {compass.NextBoss.DisplayName} ({compass.NextBoss.ModSource})";
                DrawCleanText(sb, Truncate(nextBossTxt, Math.Max(24, (fullW - 150) / 7)), new Vector2(compCard.X + 10, cy), Color.White, 0.78f);

                if (compass.NextBossSummonItem > 0)
                {
                    bool canShowSummon = !mp.ProgressionMode ||
                        (ProgressionGraph.ItemsById.TryGetValue(compass.NextBossSummonItem, out ItemNode sn) && sn.IsLiveObtainable);
                    if (canShowSummon)
                    {
                        Rectangle pinSumBtn = new(compCard.Right - 134, cy - 3, 124, 24);
                        if (DrawButton(sb, pinSumBtn, "Pin Summon", pal, pal.Accent, mouse, leftClick && view.Contains(mouse)))
                        {
                            string fid = ProgressionGraph.GetFullId(compass.NextBossSummonItem);
                            if (!string.IsNullOrEmpty(fid))
                            {
                                mp.Pin(fid);
                                OwnershipScanner.ScanIfStale(player, 0, force: true);
                                InvalidateGrindCache();
                                SelectItem(compass.NextBossSummonItem, pushHistory: false);
                                ShowToast($"Pinned summon item: {Lang.GetItemNameValue(compass.NextBossSummonItem)}");
                            }
                        }
                    }
                }
                cy += 30;

                // Pickaxe upgrade check
                if (compass.BestObtainablePickaxe != null)
                {
                    DrawCleanText(sb, $"Pickaxe Upgrade: {compass.BestObtainablePickaxe.DisplayName} ({compass.BestObtainablePickaxe.PickPower}% vs your {compass.CurrentPickPower}%)",
                        new Vector2(compCard.X + 10, cy), pal.Owned, 0.76f);
                    Rectangle pinPickBtn = new(compCard.Right - 134, cy - 3, 124, 24);
                    if (DrawButton(sb, pinPickBtn, "Inspect / Pin", pal, pal.Owned, mouse, leftClick && view.Contains(mouse)))
                    {
                        mp.Pin(compass.BestObtainablePickaxe.FullId);
                        OwnershipScanner.ScanIfStale(player, 0, force: true);
                        InvalidateGrindCache();
                        SelectItem(compass.BestObtainablePickaxe.ItemType, pushHistory: false);
                        ShowToast($"Pinned {compass.BestObtainablePickaxe.DisplayName}");
                    }
                }
                else
                {
                    DrawCleanText(sb, $"Pickaxe Tier: Up to date ({compass.CurrentPickPower}% power)", new Vector2(compCard.X + 10, cy), pal.Muted, 0.76f);
                }
                cy += 30;

                // Wings check
                if (!compass.HasWings && compass.BestObtainableWings != null)
                {
                    DrawCleanText(sb, $"Wings Available: {compass.BestObtainableWings.DisplayName} (Not equipped)",
                        new Vector2(compCard.X + 10, cy), pal.Secondary, 0.76f);
                    Rectangle pinWingBtn = new(compCard.Right - 134, cy - 3, 124, 24);
                    if (DrawButton(sb, pinWingBtn, "Inspect / Pin", pal, pal.Secondary, mouse, leftClick && view.Contains(mouse)))
                    {
                        mp.Pin(compass.BestObtainableWings.FullId);
                        OwnershipScanner.ScanIfStale(player, 0, force: true);
                        InvalidateGrindCache();
                        SelectItem(compass.BestObtainableWings.ItemType, pushHistory: false);
                        ShowToast($"Pinned {compass.BestObtainableWings.DisplayName}");
                    }
                }
                else
                {
                    DrawCleanText(sb, compass.HasWings ? "Mobility: Wings equipped" : "Mobility: No wings unlocked at this stage yet",
                        new Vector2(compCard.X + 10, cy), pal.Muted, 0.76f);
                }
            }
            y += compassH + 10;

            // Permanent character upgrades checklist
            int upgRows = (compass.PermanentUpgrades.Count + 1) / 2;
            int upgH = 44 + upgRows * 26;
            Rectangle upgCard = new(view.X + 2, y, fullW, upgH);
            if (upgCard.Bottom >= view.Y && upgCard.Y <= view.Bottom)
            {
                DrawFramedBox(sb, upgCard, pal.CardBg, pal.Border, useSlotFrame: false);
                int doneUpg = compass.PermanentUpgrades.Count(u => u.Done);
                DrawCleanText(sb, $"PERMANENT CHARACTER UPGRADES ({doneUpg}/{compass.PermanentUpgrades.Count})", new Vector2(upgCard.X + 10, upgCard.Y + 8), pal.Secondary, 0.82f);

                Rectangle pinUpgBtn = new(upgCard.Right - 156, upgCard.Y + 5, 146, 24);
                if (DrawButton(sb, pinUpgBtn, "Pin Missing Upgrades", pal, pal.Accent, mouse, leftClick && view.Contains(mouse)))
                {
                    int added = 0;
                    foreach (UpgradeCheckItem u in compass.PermanentUpgrades)
                    {
                        if (!u.Done && u.PinItemType > 0)
                        {
                            mp.Pin(ProgressionGraph.GetFullId(u.PinItemType));
                            added++;
                        }
                    }
                    OwnershipScanner.ScanIfStale(player, 0, force: true);
                    InvalidateGrindCache();
                    ShowToast(added > 0 ? $"Pinned {added} missing permanent {(added == 1 ? "upgrade" : "upgrades")}" : "All tracked permanent upgrades complete");
                }

                int colW = (upgCard.Width - 24) / 2;
                for (int i = 0; i < compass.PermanentUpgrades.Count; i++)
                {
                    UpgradeCheckItem u = compass.PermanentUpgrades[i];
                    int ux = upgCard.X + 10 + (i % 2) * (colW + 6);
                    int uy = upgCard.Y + 36 + (i / 2) * 26;
                    Rectangle uRow = new(ux, uy, colW, 22);
                    bool uh = uRow.Contains(mouse) && view.Contains(mouse);
                    if (uh && u.PinItemType > 0)
                    {
                        DrawSolidRect(sb, uRow, Blend(pal.BgDark, pal.Secondary, 0.25f));
                        hoveredItem = u.PinItemType;
                        if (leftClick) { SelectItem(u.PinItemType, pushHistory: false); SoundEngine.PlaySound(SoundID.MenuTick); }
                    }

                    PlannerAssets.DrawIcon(sb, u.Done ? PlannerIconId.Check : PlannerIconId.Star,
                        new Rectangle(uRow.X + 2, uRow.Y + 4, 14, 14), u.Done ? pal.Owned : pal.Accent);
                    DrawCleanText(sb, Truncate($"{u.Label}: {u.Status}", Math.Max(16, (colW - 24) / 7)),
                        new Vector2(uRow.X + 20, uRow.Y + 2), u.Done ? pal.Owned : Color.White, 0.72f);
                }
            }
            y += upgH + 10;

            // Customization and quick actions
            int btnW = (fullW - 8) / 2;
            PlannerThemePreset curTheme = PlannerConfig.Instance?.Theme ?? PlannerThemePreset.MidnightGold;
            string[] themeOpts = { "Midnight Gold", "Crimson Ember", "Starlight Violet", "Emerald Forest", "Obsidian Minimal", "Custom (theme.json)" };
            int curThemeIdx = Math.Clamp((int)curTheme, 0, themeOpts.Length - 1);
            Rectangle themeBtn = new(view.X + 2, y, btnW, 32);
            DrawDropdownTrigger(sb, themeBtn, "theme", $"Theme: {themeOpts[curThemeIdx]}", pal.Accent, pal, mouse,
                leftClick && view.Contains(mouse), false, themeOpts, curThemeIdx,
                idx =>
                {
                    if (PlannerConfig.Instance != null)
                    {
                        PlannerConfig.Instance.Theme = (PlannerThemePreset)idx;
                        PlannerConfig.ReloadCustomTheme();
                        PlannerConfig.SaveCurrentConfig();
                        ShowToast($"Theme switched to {themeOpts[idx]}");
                    }
                });

            Rectangle reloadBtn = new(themeBtn.Right + 8, y, btnW, 32);
            if (DrawIconButton(sb, reloadBtn, PlannerIconId.Reload, "Reload JSON & Theme", pal, pal.Owned, mouse, leftClick && view.Contains(mouse)))
            {
                BuildStore.ReloadAll(ProgressionHelper.Instance);
                InvalidateGrindCache();
                _cachedCompass = null;
                _dirty = true;
                ShowToast(BuildStore.LastStatusMessage);
            }
            y += 38;

            Rectangle scanBtn = new(view.X + 2, y, btnW, 32);
            if (DrawIconButton(sb, scanBtn, PlannerIconId.Chest, "Force Storage Rescan", pal, pal.Secondary, mouse, leftClick && view.Contains(mouse)))
            {
                WorldSourceScanner.ScanIfNeeded(force: true);
                OwnershipScanner.ScanIfStale(player, 0, force: true);
                ProgressionGraph.RefreshLiveAvailability(force: true);
                InvalidateGrindCache();
                _cachedCompass = null;
                _dirty = true;
                ShowToast($"Scanned {OwnershipScanner.MagicStorageHeartsFound} Magic Storage hearts, {OwnershipScanner.WorldChestsScanned} chests");
            }

            Rectangle exportBtn = new(scanBtn.Right + 8, y, btnW, 32);
            if (DrawIconButton(sb, exportBtn, PlannerIconId.Star, "Export Live Snapshot", pal, pal.Accent, mouse, leftClick && view.Contains(mouse)))
            {
                BuildStore.ExportLiveSnapshot(player);
                ShowToast(BuildStore.LastStatusMessage);
            }
            y += 38;

            Rectangle folderBtn = new(view.X + 2, y, btnW, 32);
            if (DrawIconButton(sb, folderBtn, PlannerIconId.Chest, "Open Data Folder", pal, Color.White, mouse, leftClick && view.Contains(mouse)))
            {
                try
                {
                    BuildStore.EnsureDirectories();
                    Utils.OpenFolder(BuildStore.RootDir);
                    ShowToast("Opened Mods/ProgressionHelper folder");
                }
                catch (Exception ex) { ShowToast($"Could not open folder: {ex.Message}"); }
            }

            Rectangle resetBtnPos = new(folderBtn.Right + 8, y, btnW, 32);
            if (DrawIconButton(sb, resetBtnPos, PlannerIconId.Reload, "Reset Book Position", pal, pal.Secondary, mouse, leftClick && view.Contains(mouse)))
            {
                mp.EntryButtonX = -1f;
                mp.EntryButtonY = -1f;
                if (PlannerConfig.Instance != null)
                {
                    PlannerConfig.Instance.BookButtonOffsetX = PlannerLayoutMath.DefaultBookOffsetX;
                    PlannerConfig.Instance.BookButtonOffsetY = PlannerLayoutMath.DefaultBookOffsetY;
                    PlannerConfig.SaveCurrentConfig();
                }
                ShowToast("Floating book reset to default position");
            }
            y += 38;

            Rectangle cleanAcqBtn = new(view.X + 2, y, fullW, 30);
            if (DrawIconButton(sb, cleanAcqBtn, PlannerIconId.Trash, "Rebuild Acquired History from Storage", pal, pal.Missing, mouse, leftClick && view.Contains(mouse)))
            {
                mp.AcquiredItemIds.Clear();
                OwnershipScanner.Reset();
                OwnershipScanner.ScanIfStale(player, 0, force: true);
                OnOwnershipChanged();
                ShowToast($"Rebuilt Acquired history: {mp.AcquiredItemIds.Count} owned {(mp.AcquiredItemIds.Count == 1 ? "item" : "items")}");
            }
            y += 38;

            // Live modpack diagnostics
            int diagH = 222;
            Rectangle diag = new(view.X + 2, y, fullW, diagH);
            if (diag.Bottom >= view.Y && diag.Y <= view.Bottom)
            {
                DrawFramedBox(sb, diag, pal.CardBg, pal.Border, useSlotFrame: false);
                int dy = diag.Y + 10;
                DrawCleanText(sb, "MODPACK DIAGNOSTICS", new Vector2(diag.X + 12, dy), pal.Accent, 0.82f);
                dy += 24;

                void Line(string label, string value, Color valCol)
                {
                    DrawCleanText(sb, label, new Vector2(diag.X + 12, dy), pal.Muted, 0.76f);
                    DrawCleanText(sb, value, new Vector2(diag.X + 190, dy), valCol, 0.76f);
                    dy += 20;
                }

                int liveObtainableCount = ProgressionGraph.AllNodes.Count(n => n.IsLiveObtainable);
                int vanityCount = ProgressionGraph.AllNodes.Count(n => n.IsVanity);
                int townUnlocked = ProgressionGraph.LiveTownNpcAvailable.Values.Count(v => v);
                int townTotal = ProgressionGraph.LiveTownNpcAvailable.Count;
                int totalStages = BossDiscovery.Stages.Count(s => s.Kind != StageKind.Start);
                int downedStages = BossDiscovery.Stages.Count(s => s.Kind != StageKind.Start && s.IsDowned());
                Line("Boss Integration:", BossDiscovery.UsedBossChecklist ? "BossChecklist API (Live)" : "Vanilla Fallback", BossDiscovery.UsedBossChecklist ? pal.Owned : pal.Accent);
                Line("Discovered Stages:", $"{totalStages} total ({downedStages} downed)", Color.White);
                Line("Town NPC Shops:", $"{townUnlocked}/{townTotal} available", pal.Owned);
                Line("Indexed Items:", $"{ProgressionGraph.AllNodes.Count} ({liveObtainableCount} live obtainable, {vanityCount} vanity)", Color.White);
                Line("Detected Classes:", Truncate(string.Join(", ", ProgressionGraph.AvailableClasses.Skip(1)), 38), pal.Secondary);
                Line("Loaded Builds:", $"{BuildStore.Builds.Count} JSON profiles | {BuildStore.Overrides.ItemOverrides.Count} overrides", pal.Owned);
                Line("Storage Scanned:", $"{OwnershipScanner.MagicStorageHeartsFound} Magic Storage | {OwnershipScanner.WorldChestsScanned} Player Chests", pal.Owned);
                Line("Toggle Keybind:", $"[{ProgressionHelper.GetToggleKeyDisplay()}] (change in Terraria Controls)", pal.Accent);
                Line("Ever Acquired:", $"{mp.AcquiredItemIds.Count} unique items recorded", pal.Acquired);
            }
            y += diagH + 8;

            // Compact Markdown report utility footer
            Rectangle mdBar = new(view.X + 2, y, fullW, 24);
            if (mdBar.Bottom >= view.Y && mdBar.Y <= view.Bottom)
            {
                if (_cachedExportClassOpts == null || _cachedExportClassOpts.Length != ProgressionGraph.AvailableClasses.Count + 1)
                {
                    _cachedExportClassOpts = new string[ProgressionGraph.AvailableClasses.Count + 1];
                    _cachedExportClassOpts[0] = "Auto";
                    for (int i = 0; i < ProgressionGraph.AvailableClasses.Count; i++)
                        _cachedExportClassOpts[i + 1] = ProgressionGraph.AvailableClasses[i];
                }
                string[] exportClassOpts = _cachedExportClassOpts;
                _exportClassIdx = Math.Clamp(_exportClassIdx, 0, exportClassOpts.Length - 1);
                string reqClass = _exportClassIdx == 0 ? "Auto" : exportClassOpts[_exportClassIdx];

                DrawCleanText(sb, "Markdown Summary:", new Vector2(mdBar.X + 4, mdBar.Y + 4), pal.Muted, 0.70f);

                int saveW = 76;
                int copyW = 86;
                int clsW = 104;
                Rectangle saveBtn = new(mdBar.Right - saveW, mdBar.Y, saveW, 22);
                Rectangle copyBtn = new(saveBtn.X - 6 - copyW, mdBar.Y, copyW, 22);
                Rectangle clsBtn = new(copyBtn.X - 6 - clsW, mdBar.Y, clsW, 22);

                DrawDropdownTrigger(sb, clsBtn, "exportClass", exportClassOpts[_exportClassIdx], pal.Muted, pal, mouse,
                    leftClick && view.Contains(mouse), false, exportClassOpts, _exportClassIdx,
                    idx => _exportClassIdx = idx,
                    () => _exportClassIdx = 0);

                if (DrawButton(sb, copyBtn, "Copy .md", pal, pal.Muted, mouse, leftClick && view.Contains(mouse)))
                {
                    ProgressionExporter.CopyReportToClipboard(player, mp, reqClass, mp.ProgressionMode, out _, out string msg);
                    ShowToast(msg);
                }

                if (DrawButton(sb, saveBtn, "Save .md", pal, pal.Muted, mouse, leftClick && view.Contains(mouse)))
                {
                    var res = ProgressionExporter.BuildMarkdownReport(player, mp, reqClass, mp.ProgressionMode);
                    string savedPath = ProgressionExporter.SaveReportFile(res.Markdown);
                    ShowToast(!string.IsNullOrEmpty(savedPath)
                        ? $"Saved progression_summary.md ({res.Markdown.Length} chars)"
                        : "Could not save summary file");
                }
            }
            y += 30;

            measuredY = y - startY + 8;
        });

        _centerContentHeight = measuredY;
        _centerMaxScroll = Math.Max(0f, _centerContentHeight - view.Height);
        _centerScroll = Math.Clamp(_centerScroll, 0f, _centerMaxScroll);
        DrawScrollbar(sb, sbTrack, _centerScroll, _centerContentHeight, view.Height, pal);

        if (hoveredItem > 0)
            SetVanillaItemTooltip(hoveredItem);
    }
}
