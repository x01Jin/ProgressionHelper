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

public enum PlannerTab
{
    Obtainable,
    Builds,
    GrindList,
    Tools
}

public enum StageScopeMode
{
    UnlockedNow,
    NewAtStage,
    UpToStage
}

public enum OwnershipFilterMode
{
    All,
    Missing,
    OwnedNow,
    Pinned
}

public enum StageKindFilter
{
    All,
    Bosses,
    Events
}

public enum ItemSortMode
{
    Tier,
    Damage,
    Dps,
    Defense,
    Tool,
    Rarity,
    Value,
    Name
}

public enum SourceFilterMode
{
    All,
    CraftNow,
    Drops,
    Shops,
    Shimmer,
    Bags
}

public sealed partial class PlannerUIState : UIState
{
    private static RasterizerState _scissorRasterizer;
    private static string _cachedVersionLabel;
    private static int _hoveredTooltipItemType;
    private static Item _hoveredTooltipItem;

    private static RasterizerState GetScissorRasterizer() =>
        _scissorRasterizer ??= new RasterizerState { ScissorTestEnable = true };

    public static void UnloadStatic()
    {
        RasterizerState scissor = _scissorRasterizer;
        _scissorRasterizer = null;
        if (scissor != null && !Main.dedServ)
        {
            try { Main.QueueMainThreadAction(() => { try { scissor.Dispose(); } catch { } }); }
            catch { }
        }
        _cachedVersionLabel = null;
        _hoveredTooltipItemType = 0;
        _hoveredTooltipItem = null;
    }

    private PlannerTab _activeTab = PlannerTab.Obtainable;
    private StageScopeMode _scopeMode = StageScopeMode.UnlockedNow;
    private OwnershipFilterMode _ownFilter = OwnershipFilterMode.All;
    private StageKindFilter _stageKindFilter = StageKindFilter.All;
    private ItemSortMode _sortMode = ItemSortMode.Tier;
    private SourceFilterMode _sourceFilter = SourceFilterMode.All;
    private PlannerCategory _catFilter = PlannerCategory.Weapons;
    private string _subFilter = "All";
    private int _classFilterIdx = 0;
    private int _modFilterIdx = 0;
    private bool _hideVanity = true;
    private bool _includeUniversalForClass = true;

    private string _searchQuery = "";
    private bool _searchFocused = false;
    public bool IsSearchFocused => _searchFocused;
    private int _selectedItemType = 0;
    private bool _autoCenterStageOnOpen = false;
    private readonly Stack<int> _itemHistory = new();

    // In-game build editing
    private PlannerBuildDoc _activeEditBuild;
    private string _pendingDeleteBuildId = "";
    private int _pendingDeleteTicks = 0;

    // Window dragging
    private Vector2 _windowOffset = Vector2.Zero;
    private bool _isDragging = false;
    private Vector2 _dragStartMouse = Vector2.Zero;
    private Vector2 _dragStartOffset = Vector2.Zero;
    private int _lastHeaderClickTick = -100;

    // Floating entry button dragging (right-click hold to move).
    private bool _isDraggingEntryBtn = false;
    private Vector2 _entryDragOffset = Vector2.Zero;
    private bool _prevBtnLeftDown = false;

    // Scroll offsets, cached bounds, and content heights (pre-clamped so scroll never overshoots or snaps)
    private float _stageScroll = 0f;
    private float _centerScroll = 0f;
    private float _detailScroll = 0f;
    private float _stageContentHeight = 0f;
    private float _centerContentHeight = 0f;
    private float _detailContentHeight = 0f;
    private float _stageMaxScroll = 0f;
    private float _centerMaxScroll = 0f;
    private float _detailMaxScroll = 0f;
    private bool _stateLoadedForWorld = false;

    // Cached filtered item list & per-frame UI caches
    private readonly List<ItemNode> _filteredItems = new();
    private readonly List<StageEntry> _cachedFilteredStages = new();
    private StageKindFilter _cachedStageFilter = (StageKindFilter)(-1);
    private int _cachedStageSourceCount = -1;
    private readonly Dictionary<string, int> _stageBuildCounts = new(StringComparer.OrdinalIgnoreCase);
    private string[] _cachedClassOpts;
    private string[] _cachedModOpts;
    private string[] _cachedExportClassOpts;
    private int _lastSavedStateHash;
    private bool _hasSavedStateHash;
    private bool _dirty = true;
    private int _lastScrollValue = 0;
    private bool _prevLeftDown = false;
    private bool _prevRightDown = false;
    private string _toastText = "";
    private int _toastTicks = 0;

    private int _lastCancelTick = -100;

    public void OnOpened()
    {
        _dirty = true;
        _isDragging = false;
        _isDraggingEntryBtn = false;
        _autoCenterStageOnOpen = true;
        MouseState ms = Mouse.GetState();
        _lastScrollValue = ms.ScrollWheelValue;
        _prevLeftDown = ms.LeftButton == ButtonState.Pressed;
        _prevRightDown = ms.RightButton == ButtonState.Pressed;
        PlannerPlayer mp = Main.LocalPlayer?.GetModPlayer<PlannerPlayer>();
        if (mp != null)
        {
            if (!_stateLoadedForWorld)
                LoadStateFromPlayer(mp);
            if (string.IsNullOrEmpty(mp.SelectedStageKey))
                mp.SelectedStageKey = BossDiscovery.GetLatestDownedStage()?.Key ?? "start";
        }
    }

    public void OnClosed()
    {
        MouseState ms = Mouse.GetState();
        _prevBtnLeftDown = ms.LeftButton == ButtonState.Pressed;
        _prevLeftDown = ms.LeftButton == ButtonState.Pressed;
        _prevRightDown = ms.RightButton == ButtonState.Pressed;
        _isDraggingEntryBtn = false;
    }

    public void LoadStateFromPlayer(PlannerPlayer mp)
    {
        if (mp == null) return;
        _stateLoadedForWorld = true;

        if (Enum.TryParse(mp.SavedTab, true, out PlannerTab tab)) _activeTab = tab;
        if (Enum.TryParse(mp.SavedScope, true, out StageScopeMode sc)) _scopeMode = sc;
        if (Enum.TryParse(mp.SavedOwnFilter, true, out OwnershipFilterMode own)) _ownFilter = own;
        if (Enum.TryParse(mp.SavedStageKind, true, out StageKindFilter sk)) _stageKindFilter = sk;
        if (Enum.TryParse(mp.SavedCategory, true, out PlannerCategory cat)) _catFilter = cat;
        else if (mp.SavedCategory.Equals("Consumables", StringComparison.OrdinalIgnoreCase)) _catFilter = PlannerCategory.Potions;
        if (Enum.TryParse(mp.SavedSort, true, out ItemSortMode sm)) _sortMode = sm;
        if (Enum.TryParse(mp.SavedSource, true, out SourceFilterMode sf)) _sourceFilter = sf;
        if (Enum.TryParse(mp.SavedGrindView, true, out GrindViewMode gv)) _grindView = gv;
        _subFilter = string.IsNullOrWhiteSpace(mp.SavedSubFilter) ? "All" : mp.SavedSubFilter;

        _hideVanity = mp.SavedHideVanity;
        _includeUniversalForClass = mp.SavedIncludeUniversal;
        _windowOffset = new Vector2(mp.WindowOffsetX, mp.WindowOffsetY);

        int clsIdx = ProgressionGraph.AvailableClasses.FindIndex(c => c.Equals(mp.SavedClass, StringComparison.OrdinalIgnoreCase));
        _classFilterIdx = clsIdx >= 0 ? clsIdx : 0;
        EnsureValidSubFilter();

        int modIdx = ProgressionGraph.AvailableMods.FindIndex(m => m.Equals(mp.SavedMod, StringComparison.OrdinalIgnoreCase));
        _modFilterIdx = modIdx >= 0 ? modIdx : 0;

        _selectedItemType = !string.IsNullOrEmpty(mp.SavedSelectedItemId)
            ? ProgressionGraph.ResolveFullId(mp.SavedSelectedItemId)
            : 0;

        _centerScroll = 0f;
        _detailScroll = 0f;
        _centerMaxScroll = 0f;
        _detailMaxScroll = 0f;
        _dirty = true;
    }

    private int ComputeUiStateHash()
    {
        unchecked
        {
            int h = 17;
            h = h * 31 + (int)_activeTab;
            h = h * 31 + (int)_scopeMode;
            h = h * 31 + (int)_ownFilter;
            h = h * 31 + (int)_stageKindFilter;
            h = h * 31 + (int)_catFilter;
            h = h * 31 + (int)_sortMode;
            h = h * 31 + (int)_sourceFilter;
            h = h * 31 + (int)_grindView;
            h = h * 31 + (_hideVanity ? 1 : 0);
            h = h * 31 + (_includeUniversalForClass ? 1 : 0);
            h = h * 31 + _classFilterIdx;
            h = h * 31 + _modFilterIdx;
            h = h * 31 + (_subFilter?.GetHashCode(StringComparison.OrdinalIgnoreCase) ?? 0);
            h = h * 31 + (int)_windowOffset.X;
            h = h * 31 + (int)_windowOffset.Y;
            return h;
        }
    }

    private void SaveStateToPlayerIfChanged(PlannerPlayer mp)
    {
        if (mp == null) return;
        int hash = ComputeUiStateHash();
        if (_hasSavedStateHash && hash == _lastSavedStateHash)
            return;
        _lastSavedStateHash = hash;
        _hasSavedStateHash = true;

        mp.SavedTab = _activeTab.ToString();
        mp.SavedScope = _scopeMode.ToString();
        mp.SavedOwnFilter = _ownFilter.ToString();
        mp.SavedStageKind = _stageKindFilter.ToString();
        mp.SavedCategory = _catFilter.ToString();
        mp.SavedSort = _sortMode.ToString();
        mp.SavedSource = _sourceFilter.ToString();
        mp.SavedSubFilter = _subFilter ?? "All";
        mp.SavedGrindView = _grindView.ToString();
        mp.SavedHideVanity = _hideVanity;
        mp.SavedIncludeUniversal = _includeUniversalForClass;
        mp.WindowOffsetX = _windowOffset.X;
        mp.WindowOffsetY = _windowOffset.Y;

        mp.SavedClass = (_classFilterIdx >= 0 && _classFilterIdx < ProgressionGraph.AvailableClasses.Count)
            ? ProgressionGraph.AvailableClasses[_classFilterIdx] : "All";
        mp.SavedMod = (_modFilterIdx >= 0 && _modFilterIdx < ProgressionGraph.AvailableMods.Count)
            ? ProgressionGraph.AvailableMods[_modFilterIdx] : "All";
    }

    public void MarkDirty() => _dirty = true;

    public void OnOwnershipChanged()
    {
        _dirty = true;
        _graphDirty = true;
        InvalidateGrindCache();
        _cachedCompass = null;
    }

    public void OnWorldProgressChanged()
    {
        _dirty = true;
        _graphDirty = true;
        InvalidateGrindCache();
        _cachedCompass = null;
    }

    public void OnWorldUnloaded()
    {
        ClearTextFocus();
        _activeEditBuild = null;
        _pendingDeleteBuildId = "";
        _pendingDeleteTicks = 0;
        _itemHistory.Clear();
        _selectedItemType = 0;
        _searchQuery = "";
        _stageScroll = 0f;
        _centerScroll = 0f;
        _detailScroll = 0f;
        _stageMaxScroll = 0f;
        _centerMaxScroll = 0f;
        _detailMaxScroll = 0f;
        _toastText = "";
        _toastTicks = 0;
        _isDraggingEntryBtn = false;
        _exportClassIdx = 0;
        _stateLoadedForWorld = false;
        _hasSavedStateHash = false;
        _cachedStageSourceCount = -1;
        _cachedFilteredStages.Clear();
        _stageBuildCounts.Clear();
        _cachedClassOpts = null;
        _cachedModOpts = null;
        _cachedExportClassOpts = null;
        _hoveredTooltipItemType = 0;
        _hoveredTooltipItem = null;
        _cachedCompass = null;
        InvalidateGrindCache();
        _filteredItems.Clear();
        _dirty = true;
    }

    public void ClearTextFocus()
    {
        _searchFocused = false;
        _isDragging = false;
        CloseDropdown();
        CloseGraphModalSilent();
    }

    /// <summary>
    /// Unified Escape / Inventory-key cancel handler (deduplicated per game tick):
    /// Search Focus -> Dropdown -> Graph Modal -> Main UI.
    /// </summary>
    public void HandleCancelOrInventoryKey()
    {
        int now = PlannerSystem.UiTick;
        if (now == _lastCancelTick) return;
        _lastCancelTick = now;

        if (_searchFocused)
        {
            _searchFocused = false;
            return;
        }
        if (HasOpenDropdown)
        {
            CloseDropdown();
            return;
        }
        if (IsGraphModalOpen)
        {
            CloseGraphModal();
            return;
        }
        SoundEngine.PlaySound(SoundID.MenuClose);
        PlannerSystem.Instance?.CloseUI(restoreInventory: true);
    }

    private void ShowToast(string msg)
    {
        _toastText = msg;
        _toastTicks = 240;
    }

    private void SelectItem(int itemType, bool pushHistory = false)
    {
        if (itemType <= 0 || itemType == _selectedItemType) return;
        if (pushHistory && _selectedItemType > 0)
            _itemHistory.Push(_selectedItemType);
        else if (!pushHistory)
            _itemHistory.Clear();

        _selectedItemType = itemType;
        _detailScroll = 0f;
        _detailMaxScroll = 0f;
        PlannerPlayer mp = Main.LocalPlayer?.GetModPlayer<PlannerPlayer>();
        if (mp != null) mp.SavedSelectedItemId = ProgressionGraph.GetFullId(itemType);
    }

    /// <summary>
    /// Animated Boss-Checklist-style floating book button (visible when inventory is open):
    /// Left-click to open, hold right-click to drag anywhere on screen.
    /// Position is edge-anchored in PlannerConfig so it stays responsive across resolution changes.
    /// </summary>
    public void DrawInventoryButton(SpriteBatch sb)
    {
        Player player = Main.LocalPlayer;
        if (player == null || !player.active) return;

        const int frameW = PlannerLayoutMath.BookFrameWidth;
        const int frameH = PlannerLayoutMath.BookFrameHeight;
        int offX = PlannerConfig.Instance?.BookButtonOffsetX ?? PlannerLayoutMath.DefaultBookOffsetX;
        int offY = PlannerConfig.Instance?.BookButtonOffsetY ?? PlannerLayoutMath.DefaultBookOffsetY;
        var (ix, iy) = PlannerLayoutMath.ResolveBookPosition(offX, offY, Main.screenWidth, Main.screenHeight, frameW, frameH);

        MouseState ms = Mouse.GetState();
        bool leftDown = ms.LeftButton == ButtonState.Pressed;
        bool rightDown = ms.RightButton == ButtonState.Pressed;
        bool leftClick = leftDown && !_prevBtnLeftDown && !(PlannerSystem.Instance?.IsSuppressingMouse ?? false);
        _prevBtnLeftDown = leftDown;

        Point mouse = new(Main.mouseX, Main.mouseY);

        if (_isDraggingEntryBtn)
        {
            player.mouseInterface = true;
            Main.mouseRight = false;
            Main.mouseRightRelease = false;
            if (rightDown)
            {
                int rawX = (int)(mouse.X - _entryDragOffset.X);
                int rawY = (int)(mouse.Y - _entryDragOffset.Y);
                var (newOffX, newOffY) = PlannerLayoutMath.EncodeBookOffset(rawX, rawY, Main.screenWidth, Main.screenHeight, frameW, frameH);
                if (PlannerConfig.Instance != null)
                {
                    PlannerConfig.Instance.BookButtonOffsetX = newOffX;
                    PlannerConfig.Instance.BookButtonOffsetY = newOffY;
                }
                (ix, iy) = PlannerLayoutMath.ResolveBookPosition(newOffX, newOffY, Main.screenWidth, Main.screenHeight, frameW, frameH);
            }
            else
            {
                _isDraggingEntryBtn = false;
                PlannerConfig.SaveCurrentConfig();
            }
        }

        Rectangle hitBox = new(ix, iy, frameW, frameH);
        bool hover = hitBox.Contains(mouse) || _isDraggingEntryBtn;

        if (hover)
        {
            player.mouseInterface = true;
            if (!_isDraggingEntryBtn && rightDown && hitBox.Contains(mouse))
            {
                _isDraggingEntryBtn = true;
                _entryDragOffset = new Vector2(mouse.X - hitBox.X, mouse.Y - hitBox.Y);
                Main.mouseRight = false;
                Main.mouseRightRelease = false;
            }
            else if (!_isDraggingEntryBtn && leftClick)
            {
                Main.mouseLeft = false;
                Main.mouseLeftRelease = false;
                SoundEngine.PlaySound(SoundID.MenuOpen);
                PlannerSystem.Instance?.ToggleUI();
                return;
            }
        }

        // Idle bob and 8-frame ribbon loop (frame index runs continuously so hover never snaps).
        float time = Main.GlobalTimeWrappedHourly;
        float bobY = _isDraggingEntryBtn ? 0f : (float)Math.Sin(time * 2.6f) * 2.2f;
        float hoverLift = hover && !_isDraggingEntryBtn ? -2f : 0f;
        float scale = _isDraggingEntryBtn ? 1.12f : (hover ? 1.08f : 1.0f);

        Texture2D bookTex = PlannerAssets.GetLoaded(PlannerAssets.AnimatedBook);
        int frameCount = bookTex != null ? Math.Max(1, bookTex.Width / frameW) : 8;
        int frameIdx = (int)(time * 4.5f) % frameCount;
        if (bookTex != null)
        {
            Rectangle src = new(frameIdx * frameW, 0, frameW, frameH);
            Vector2 origin = new(frameW / 2f, frameH / 2f);
            Vector2 center = new(ix + frameW / 2f, iy + frameH / 2f + bobY + hoverLift);

            // Soft drop shadow beneath the floating book
            sb.Draw(bookTex, center + new Vector2(2f, 4f), src, new Color(0, 0, 0, 110), 0f, origin, scale, SpriteEffects.None, 0f);
            sb.Draw(bookTex, center, src, Color.White, 0f, origin, scale, SpriteEffects.None, 0f);
        }
        else if (PlannerAssets.GetLoaded(PlannerAssets.ModIconSmall) is Texture2D smallIcon)
        {
            sb.Draw(smallIcon, hitBox, Color.White);
        }

        if (hover)
        {
            string keyTxt = ProgressionHelper.GetToggleKeyDisplay();
            string tip = _isDraggingEntryBtn
                ? "Moving Progression Helper book..."
                : $"Progression Helper [{keyTxt}]\nLeft-click: Open | Hold Right-click: Move";
            Main.instance.MouseText(tip);
        }
    }

    public override void Update(GameTime gameTime)
    {
        base.Update(gameTime);
        if (_toastTicks > 0) _toastTicks--;
        if (_pendingDeleteTicks > 0)
        {
            _pendingDeleteTicks--;
            if (_pendingDeleteTicks == 0) _pendingDeleteBuildId = "";
        }

        if (_searchFocused)
        {
            // Keep PlayerInput.WritingText = true in Update so WASD/hotkeys do not move the player while typing;
            // Main.GetInputText() runs in DrawSelf to match Terraria's text input lifecycle.
            // Escape is handled in PlannerSystem.PostUpdateInput so it works cleanly during Auto Pause.
            PlayerInput.WritingText = true;
            if (Main.keyState.IsKeyDown(Keys.Enter))
            {
                _searchFocused = false;
            }
        }
    }

    private StageEntry GetSelectedStage(PlannerPlayer mp)
    {
        StageEntry st = BossDiscovery.ResolveStage(mp?.SelectedStageKey);
        return st ?? BossDiscovery.Stages.FirstOrDefault();
    }

    protected override void DrawSelf(SpriteBatch sb)
    {
        Player player = Main.LocalPlayer;
        if (player == null || !player.active) return;
        PlannerPlayer mp = player.GetModPlayer<PlannerPlayer>();
        StageEntry selectedStage = GetSelectedStage(mp);
        PlannerThemePalette pal = PlannerConfig.GetActivePalette();

        // Terraria's TextInput buffer must be read in DrawSelf (not Update) to capture typed characters.
        if (_searchFocused)
        {
            PlayerInput.WritingText = true;
            Main.instance.HandleIME();
            string updated = Main.GetInputText(_searchQuery);
            if (updated != _searchQuery)
            {
                _searchQuery = updated;
                _centerScroll = 0f;
                _dirty = true;
            }
        }

        if (_dirty)
            RebuildFilteredItems(mp, selectedStage);

        MouseState ms = Mouse.GetState();
        bool leftDown = ms.LeftButton == ButtonState.Pressed;
        bool rightDown = ms.RightButton == ButtonState.Pressed;
        bool leftClick = leftDown && !_prevLeftDown;
        bool rightClick = rightDown && !_prevRightDown;
        int scrollDelta = ms.ScrollWheelValue - _lastScrollValue;
        _lastScrollValue = ms.ScrollWheelValue;
        _prevLeftDown = leftDown;
        _prevRightDown = rightDown;
        _dropdownOpenedThisFrame = false;

        Point mouse = new(Main.mouseX, Main.mouseY);

        // If the Graph Modal or a dropdown popup is open, isolate clicks, hovers, tooltips, and scrolls from panes below
        bool blockUnderlyingForModal = IsGraphModalOpen;
        bool blockUnderlyingForDropdown = HasOpenDropdown && GetDropdownPopupRect().Contains(mouse);
        Point paneMouse = blockUnderlyingForModal ? new Point(-9999, -9999) : mouse;
        bool paneLeftClick = leftClick && !blockUnderlyingForModal && !blockUnderlyingForDropdown;
        bool paneRightClick = rightClick && !blockUnderlyingForModal && !blockUnderlyingForDropdown;
        int paneScrollDelta = (blockUnderlyingForModal || blockUnderlyingForDropdown) ? 0 : scrollDelta;

        int wPct = Math.Clamp(PlannerConfig.Instance?.WindowWidthPercent ?? 86, 65, 95);
        int hPct = Math.Clamp(PlannerConfig.Instance?.WindowHeightPercent ?? 84, 65, 95);
        int winW = Math.Clamp((int)(Main.screenWidth * (wPct / 100f)), 940, Math.Max(940, Main.screenWidth - 36));
        int winH = Math.Clamp((int)(Main.screenHeight * (hPct / 100f)), 600, Math.Max(600, Main.screenHeight - 36));
        int baseX = (Main.screenWidth - winW) / 2;
        int baseY = (Main.screenHeight - winH) / 2;

        if (_isDragging)
        {
            if (leftDown)
                _windowOffset = _dragStartOffset + (new Vector2(mouse.X, mouse.Y) - _dragStartMouse);
            else
                _isDragging = false;
        }

        int winX = Math.Clamp(baseX + (int)_windowOffset.X, 8, Math.Max(8, Main.screenWidth - winW - 8));
        int winY = Math.Clamp(baseY + (int)_windowOffset.Y, 8, Math.Max(8, Main.screenHeight - winH - 8));
        _windowOffset = new Vector2(winX - baseX, winY - baseY);

        Rectangle win = new(winX, winY, winW, winH);

        // Block world clicks, item swings, and hotbar scrolls while the window is open.
        player.mouseInterface = true;
        PlayerInput.LockVanillaMouseScroll("ProgressionHelper/MainUI");
        Main.mouseLeft = false;
        Main.mouseRight = false;

        // Dimmed backdrop in Dedicated Menu Mode.
        if (PlannerConfig.Instance?.DedicatedMenuMode ?? true)
        {
            DrawSolidRect(sb, new Rectangle(0, 0, Main.screenWidth, Main.screenHeight), new Color(4, 6, 12, 165));
        }

        DrawSolidRect(sb, new Rectangle(win.X + 4, win.Y + 4, win.Width, win.Height), new Color(0, 0, 0, 120));

        DrawFramedBox(sb, win, pal.BgDark, pal.Border, useSlotFrame: false);

        Rectangle header = new(win.X + 8, win.Y + 8, win.Width - 16, 44);
        DrawFramedBox(sb, header, pal.PanelBg, pal.Border, useSlotFrame: false);

        Texture2D modIcon = PlannerAssets.GetLoaded(PlannerAssets.ModIconSmall);
        if (modIcon != null)
            sb.Draw(modIcon, new Rectangle(header.X + 10, header.Y + 8, 28, 28), Color.White);

        const string titleText = "PROGRESSION HELPER";
        Vector2 titleSz = FontAssets.MouseText.Value.MeasureString(titleText) * 0.94f;
        DrawTitleText(sb, titleText, new Vector2(header.X + 46, header.Y + 11), pal.Accent, 0.94f);

        _cachedVersionLabel ??= ProgressionHelper.Instance?.Version is Version ver
            ? (ver.Build >= 0 ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : $"v{ver.Major}.{ver.Minor}")
            : "v0.2.2";
        int verX = header.X + 46 + (int)titleSz.X + 8;
        Vector2 verSz = FontAssets.MouseText.Value.MeasureString(_cachedVersionLabel) * 0.76f;
        DrawCleanText(sb, _cachedVersionLabel, new Vector2(verX, header.Y + 15), pal.Muted, 0.76f);

        // Right header controls computed first so tabs never overlap at minimum window width.
        Rectangle closeBtn = new(header.Right - 38, header.Y + 7, 30, 30);
        Rectangle spoilerBtn = new(closeBtn.X - 164, header.Y + 7, 156, 30);

        int tabX = verX + Math.Max(42, (int)verSz.X + 10);
        int tabGap = 6;
        int availTabW = Math.Max(260, spoilerBtn.X - 8 - tabX);
        float tabScale = availTabW < 416 ? (float)(availTabW - tabGap * 3) / 398f : 1f;
        int t1W = Math.Max(78, (int)(114 * tabScale));
        int t2W = Math.Max(60, (int)(88 * tabScale));
        int t3W = Math.Max(76, (int)(112 * tabScale));
        int t4W = Math.Max(58, (int)(84 * tabScale));
        int tabsEndX = tabX + t1W + tabGap + t2W + tabGap + t3W + tabGap + t4W;

        DrawTabButton(sb, new Rectangle(tabX, header.Y + 7, t1W, 30), "Obtainable", PlannerTab.Obtainable, pal, paneMouse, paneLeftClick);
        DrawTabButton(sb, new Rectangle(tabX + t1W + tabGap, header.Y + 7, t2W, 30), "Builds", PlannerTab.Builds, pal, paneMouse, paneLeftClick);
        DrawTabButton(sb, new Rectangle(tabX + t1W + t2W + tabGap * 2, header.Y + 7, t3W, 30), $"Grind ({mp.PinnedGrindIds.Count})", PlannerTab.GrindList, pal, paneMouse, paneLeftClick);
        DrawTabButton(sb, new Rectangle(tabX + t1W + t2W + t3W + tabGap * 3, header.Y + 7, t4W, 30), "Tools", PlannerTab.Tools, pal, paneMouse, paneLeftClick);

        if (DrawButton(sb, closeBtn, "X", pal, pal.Missing, paneMouse, paneLeftClick))
        {
            SoundEngine.PlaySound(SoundID.MenuClose);
            PlannerSystem.Instance?.CloseUI(restoreInventory: true);
            return;
        }

        bool spHover = spoilerBtn.Contains(paneMouse);
        Color spBorder = mp.ProgressionMode ? pal.Owned : pal.Missing;
        Color spBg = spHover ? Blend(pal.CardBg, spBorder, 0.24f) : Blend(pal.CardBg, spBorder, 0.10f);
        DrawFramedBox(sb, spoilerBtn, spBg, spBorder, useSlotFrame: false);
        PlannerAssets.DrawIcon(sb, mp.ProgressionMode ? PlannerIconId.Lock : PlannerIconId.Star,
            new Rectangle(spoilerBtn.X + 8, spoilerBtn.Y + 7, 16, 16), spBorder);
        DrawCleanText(sb, mp.ProgressionMode ? "No Spoilers: ON" : "No Spoilers: OFF",
            new Vector2(spoilerBtn.X + 28, spoilerBtn.Y + 7), spBorder, 0.80f);
        if (spHover && paneLeftClick)
        {
            mp.ProgressionMode = !mp.ProgressionMode;
            _dirty = true;
            _graphDirty = true;
            SoundEngine.PlaySound(SoundID.MenuTick);
            ShowToast(mp.ProgressionMode ? "No Spoilers ON: hiding future bosses and loot" : "No Spoilers OFF: showing full modpack");
        }

        // Draggable header zones
        Rectangle dragZone1 = new(header.X, header.Y, tabX - header.X - 4, header.Height);
        Rectangle dragZone2 = new(tabsEndX + 4, header.Y, Math.Max(0, spoilerBtn.X - (tabsEndX + 4) - 4), header.Height);
        if (paneLeftClick && (dragZone1.Contains(mouse) || (dragZone2.Width > 8 && dragZone2.Contains(mouse))))
        {
            int tick = PlannerSystem.UiTick;
            if (tick - _lastHeaderClickTick <= 20)
            {
                _windowOffset = Vector2.Zero;
                _isDragging = false;
                ShowToast("Window re-centered");
            }
            else
            {
                _isDragging = true;
                _dragStartMouse = new Vector2(mouse.X, mouse.Y);
                _dragStartOffset = _windowOffset;
            }
            _lastHeaderClickTick = tick;
        }

        // 3-Column body layout
        int bodyY = header.Bottom + 8;
        int bodyH = win.Bottom - bodyY - 10;
        int leftW = 258;
        int rightW = 326;
        int centerW = win.Width - leftW - rightW - 32;

        Rectangle leftPane = new(win.X + 8, bodyY, leftW, bodyH);
        Rectangle centerPane = new(leftPane.Right + 8, bodyY, centerW, bodyH);
        Rectangle rightPane = new(centerPane.Right + 8, bodyY, rightW, bodyH);

        if (paneScrollDelta != 0)
        {
            float step = paneScrollDelta > 0 ? -52f : 52f;
            if (leftPane.Contains(mouse)) _stageScroll = Math.Clamp(_stageScroll + step, 0f, _stageMaxScroll);
            else if (centerPane.Contains(mouse)) _centerScroll = Math.Clamp(_centerScroll + step, 0f, _centerMaxScroll);
            else if (rightPane.Contains(mouse)) _detailScroll = Math.Clamp(_detailScroll + step, 0f, _detailMaxScroll);
        }

        DrawBossTimeline(sb, leftPane, mp, selectedStage, pal, paneMouse, paneLeftClick);

        switch (_activeTab)
        {
            case PlannerTab.Obtainable:
                DrawObtainableTab(sb, centerPane, mp, selectedStage, pal, paneMouse, paneLeftClick, paneRightClick);
                break;
            case PlannerTab.Builds:
                DrawBuildsTab(sb, centerPane, player, mp, selectedStage, pal, paneMouse, paneLeftClick, paneRightClick);
                break;
            case PlannerTab.GrindList:
                DrawGrindListTab(sb, centerPane, player, mp, pal, paneMouse, paneLeftClick);
                break;
            case PlannerTab.Tools:
                DrawToolsTab(sb, centerPane, player, mp, pal, paneMouse, paneLeftClick);
                break;
        }

        DrawItemInspector(sb, rightPane, mp, pal, paneMouse, paneLeftClick);

        // Draw active dropdown or Acquisition Graph Modal above all panes.
        if (IsGraphModalOpen)
            DrawGraphModalOverlay(sb, player, mp, pal, mouse, leftDown, leftClick, rightClick, scrollDelta);
        else
            DrawActiveDropdownOverlay(sb, pal, mouse, leftClick, scrollDelta);

        // Persist player UI filters and window offset only when changed
        SaveStateToPlayerIfChanged(mp);

        if (_toastTicks > 0 && !string.IsNullOrEmpty(_toastText))
        {
            Vector2 sz = FontAssets.MouseText.Value.MeasureString(_toastText) * 0.82f;
            int tw = (int)sz.X + 30;
            const int toastH = 30;
            int toastY = IsGraphModalOpen
                ? Math.Max(6, Main.screenHeight - toastH - 10)
                : PlannerLayoutMath.ComputeToastY(win.Y, win.Bottom, Main.screenHeight, toastH);
            Rectangle toast = new((Main.screenWidth - tw) / 2, toastY, tw, toastH);
            DrawFramedBox(sb, toast, Blend(pal.BgDark, pal.Accent, 0.14f), pal.Accent, useSlotFrame: false);
            DrawCleanTextCentered(sb, _toastText, toast, pal.Accent, 0.82f);
        }
    }

    private void DrawBossTimeline(SpriteBatch sb, Rectangle pane, PlannerPlayer mp, StageEntry selected,
        PlannerThemePalette pal, Point mouse, bool leftClick)
    {
        DrawFramedBox(sb, pane, pal.PanelBg, pal.Border, useSlotFrame: false);
        DrawCleanText(sb, "PROGRESSION STAGES", new Vector2(pane.X + 10, pane.Y + 9), pal.Accent, 0.84f);

        int fy = pane.Y + 32;
        int fw = (pane.Width - 28) / 3;
        if (DrawMiniToggle(sb, new Rectangle(pane.X + 8, fy, fw, 24), "All", _stageKindFilter == StageKindFilter.All, pal, mouse, leftClick))
        { _stageKindFilter = StageKindFilter.All; _stageScroll = 0f; }
        if (DrawMiniToggle(sb, new Rectangle(pane.X + 12 + fw, fy, fw, 24), "Boss", _stageKindFilter == StageKindFilter.Bosses, pal, mouse, leftClick))
        { _stageKindFilter = StageKindFilter.Bosses; _stageScroll = 0f; }
        if (DrawMiniToggle(sb, new Rectangle(pane.X + 16 + fw * 2, fy, fw, 24), "Event", _stageKindFilter == StageKindFilter.Events, pal, mouse, leftClick))
        { _stageKindFilter = StageKindFilter.Events; _stageScroll = 0f; }

        Rectangle listRect = new(pane.X + 6, fy + 30, pane.Width - 18, pane.Height - (fy - pane.Y) - 68);
        Rectangle sbTrack = new(listRect.Right + 2, listRect.Y, 6, listRect.Height);

        if (_cachedStageFilter != _stageKindFilter || _cachedStageSourceCount != BossDiscovery.Stages.Count)
        {
            _cachedStageFilter = _stageKindFilter;
            _cachedStageSourceCount = BossDiscovery.Stages.Count;
            _cachedFilteredStages.Clear();
            for (int i = 0; i < BossDiscovery.Stages.Count; i++)
            {
                StageEntry s = BossDiscovery.Stages[i];
                if (_stageKindFilter == StageKindFilter.All ||
                    (_stageKindFilter == StageKindFilter.Bosses && (s.Kind == StageKind.Start || s.Kind == StageKind.Boss || s.Kind == StageKind.Miniboss)) ||
                    (_stageKindFilter == StageKindFilter.Events && (s.Kind == StageKind.Start || s.Kind == StageKind.Event)))
                    _cachedFilteredStages.Add(s);
            }
        }
        List<StageEntry> stages = _cachedFilteredStages;

        _stageBuildCounts.Clear();
        for (int i = 0; i < BuildStore.Builds.Count; i++)
        {
            string sk = BuildStore.Builds[i].ResolvedStageKey;
            if (!string.IsNullOrEmpty(sk))
                _stageBuildCounts[sk] = _stageBuildCounts.TryGetValue(sk, out int c) ? c + 1 : 1;
        }

        int rowH = 42;
        _stageContentHeight = stages.Count * (rowH + 4);
        _stageMaxScroll = Math.Max(0f, _stageContentHeight - listRect.Height);

        if (_autoCenterStageOnOpen && selected != null)
        {
            _autoCenterStageOnOpen = false;
            int selIdx = stages.FindIndex(s => s.Key == selected.Key);
            if (selIdx >= 0)
                _stageScroll = Math.Clamp(selIdx * (rowH + 4) - listRect.Height / 2f + rowH / 2f, 0f, _stageMaxScroll);
        }

        _stageScroll = Math.Clamp(_stageScroll, 0f, _stageMaxScroll);

        WithClip(sb, listRect, () =>
        {
            int y = listRect.Y - (int)_stageScroll;
            foreach (StageEntry st in stages)
            {
                Rectangle row = new(listRect.X + 2, y, listRect.Width - 4, rowH);
                if (row.Bottom >= listRect.Y && row.Y <= listRect.Bottom)
                {
                    bool downed = st.IsDowned();
                    bool hidden = mp.ProgressionMode && !downed && st.Kind != StageKind.Start;
                    bool isSel = selected != null && st.Key == selected.Key;
                    bool hover = row.Contains(mouse) && listRect.Contains(mouse);

                    Color bg = isSel ? Blend(pal.CardBg, pal.Accent, 0.22f)
                        : hover ? Blend(pal.CardBg, pal.Secondary, 0.16f)
                        : (downed ? Blend(pal.CardBg, pal.Owned, 0.06f) : pal.CardBg);
                    Color bdr = isSel ? pal.Accent
                        : (downed ? Blend(pal.Owned, pal.Border, 0.40f) : pal.Border);
                    DrawFramedBox(sb, row, bg, bdr, useSlotFrame: false);

                    Rectangle iconBox = new(row.X + 6, row.Y + 6, 30, 30);
                    if (hidden)
                    {
                        PlannerAssets.DrawIcon(sb, PlannerIconId.Lock, new Rectangle(iconBox.X + 7, iconBox.Y + 7, 16, 16), pal.Muted);
                    }
                    else
                    {
                        Texture2D head = st.TryGetHeadTexture();
                        if (head != null)
                            DrawFittedTexture(sb, head, iconBox, Color.White);
                        else if (st.IconItemFallback > 0)
                            DrawItemIcon(sb, st.IconItemFallback, iconBox);
                        else
                            DrawCleanTextCentered(sb, "*", iconBox, pal.Accent, 0.90f);
                    }

                    string label = hidden ? "???" : Truncate(st.DisplayName, 17);
                    Color txtCol = hidden ? pal.Muted : (isSel ? pal.Accent : (downed ? pal.Owned : Color.White));
                    DrawCleanText(sb, label, new Vector2(iconBox.Right + 7, row.Y + 5), txtCol, 0.80f);

                    string sub = hidden ? "Undefeated" : $"{st.ModSource} | {st.Kind}";
                    DrawCleanText(sb, Truncate(sub, 20), new Vector2(iconBox.Right + 7, row.Y + 23), pal.Muted, 0.72f);

                    // Build count badge on non-hidden stages that have builds
                    if (!hidden && _stageBuildCounts.TryGetValue(st.Key, out int bCount) && bCount > 0)
                    {
                        Rectangle badge = new(row.Right - 40, row.Y + 12, 18, 18);
                        DrawSolidRect(sb, badge, Blend(pal.BgDark, pal.Accent, 0.25f));
                        DrawBorder(sb, badge, pal.Accent);
                        DrawCleanTextCentered(sb, bCount.ToString(), badge, pal.Accent, 0.72f);
                    }

                    if (downed && st.Kind != StageKind.Start)
                        PlannerAssets.DrawIcon(sb, PlannerIconId.Check, new Rectangle(row.Right - 19, row.Y + 14, 14, 14), pal.Owned);

                    if (hover && leftClick)
                    {
                        mp.SelectedStageKey = st.Key;
                        _dirty = true;
                        _centerScroll = 0f;
                        SoundEngine.PlaySound(SoundID.MenuTick);
                    }
                }
                y += rowH + 4;
            }
        });

        DrawScrollbar(sb, sbTrack, _stageScroll, _stageContentHeight, listRect.Height, pal);

        int totalTrackable = 0;
        int downedCount = 0;
        for (int i = 0; i < BossDiscovery.Stages.Count; i++)
        {
            StageEntry s = BossDiscovery.Stages[i];
            if (s.Kind == StageKind.Start) continue;
            totalTrackable++;
            if (s.IsDowned()) downedCount++;
        }
        float pct = totalTrackable > 0 ? (float)downedCount / totalTrackable : 0f;

        Rectangle progBar = new(pane.X + 8, pane.Bottom - 28, pane.Width - 16, 20);
        DrawSolidRect(sb, progBar, pal.BgDark);
        if (pct > 0f)
            DrawSolidRect(sb, new Rectangle(progBar.X + 1, progBar.Y + 1, Math.Max(2, (int)((progBar.Width - 2) * pct)), progBar.Height - 2), Blend(pal.Owned, pal.BgDark, 0.35f));
        DrawBorder(sb, progBar, pal.Border);
        string srcTag = BossDiscovery.UsedBossChecklist ? "BossChecklist" : "Vanilla";
        DrawCleanTextCentered(sb, $"{downedCount}/{totalTrackable} Downed ({srcTag})", progBar, Color.White, 0.74f);
    }

    // Shared drawing helpers

    private void DrawItemSlot(SpriteBatch sb, Rectangle slot, int itemType, OwnershipInfo own,
        bool isSelected, bool hover, PlannerThemePalette pal, bool directClassHighlight = false)
    {
        Color bdr = isSelected ? pal.Accent
            : own.TotalOwnedNow > 0 ? pal.Owned
            : own.EverAcquired ? pal.Acquired
            : hover ? pal.Secondary
            : directClassHighlight ? Blend(pal.Accent, pal.Border, 0.35f) : pal.Border;

        Color fill = own.TotalOwnedNow > 0 ? Blend(pal.CardBg, pal.Owned, 0.14f)
            : hover ? Blend(pal.CardBg, Color.White, 0.10f)
            : pal.CardBg;

        DrawFramedBox(sb, slot, fill, bdr, useSlotFrame: true);
        DrawItemIcon(sb, itemType, new Rectangle(slot.X + 4, slot.Y + 4, slot.Width - 8, slot.Height - 8));

        if (own.TotalOwnedNow > 0)
            PlannerAssets.DrawIcon(sb, PlannerIconId.Check, new Rectangle(slot.X + 3, slot.Y + 3, 12, 12), pal.Owned);
        else if (own.EverAcquired)
            DrawSolidRect(sb, new Rectangle(slot.X + 5, slot.Y + 5, 6, 6), pal.Acquired);

        if (own.IsPinned)
            PlannerAssets.DrawIcon(sb, PlannerIconId.Star, new Rectangle(slot.Right - 15, slot.Y + 3, 12, 12), pal.Accent);

        if (directClassHighlight)
            DrawSolidRect(sb, new Rectangle(slot.Right - 8, slot.Bottom - 8, 5, 5), pal.Accent);
    }

    private void DrawTabButton(SpriteBatch sb, Rectangle rect, string label, PlannerTab tab,
        PlannerThemePalette pal, Point mouse, bool leftClick)
    {
        bool active = _activeTab == tab;
        bool hover = rect.Contains(mouse);
        Color bg = active ? Blend(pal.CardBg, pal.Accent, 0.22f)
            : hover ? Blend(pal.CardBg, pal.Secondary, 0.16f) : pal.CardBg;
        Color bdr = active ? pal.Accent : (hover ? pal.Secondary : pal.Border);
        DrawFramedBox(sb, rect, bg, bdr, useSlotFrame: false);
        DrawCleanTextCentered(sb, label, rect, active ? pal.Accent : Color.White, 0.82f);

        if (hover && leftClick)
        {
            CloseDropdown();
            _activeTab = tab;
            _centerScroll = 0f;
            _centerMaxScroll = 0f;
            SoundEngine.PlaySound(SoundID.MenuTick);
        }
    }

    private static bool DrawButton(SpriteBatch sb, Rectangle rect, string label, PlannerThemePalette pal,
        Color accent, Point mouse, bool leftClick)
    {
        bool hover = rect.Contains(mouse);
        Color bg = hover ? Blend(pal.CardBg, accent, 0.22f) : pal.CardBg;
        DrawFramedBox(sb, rect, bg, hover ? accent : pal.Border, useSlotFrame: false);
        DrawCleanTextCentered(sb, label, rect, hover ? Color.White : accent, 0.78f);
        if (hover && leftClick)
        {
            SoundEngine.PlaySound(SoundID.MenuTick);
            return true;
        }
        return false;
    }

    private static bool DrawIconButton(SpriteBatch sb, Rectangle rect, PlannerIconId icon, string label,
        PlannerThemePalette pal, Color accent, Point mouse, bool leftClick)
    {
        bool hover = rect.Contains(mouse);
        Color bg = hover ? Blend(pal.CardBg, accent, 0.22f) : pal.CardBg;
        DrawFramedBox(sb, rect, bg, hover ? accent : pal.Border, useSlotFrame: false);
        PlannerAssets.DrawIcon(sb, icon, new Rectangle(rect.X + 8, rect.Y + (rect.Height - 14) / 2, 14, 14), accent);
        Rectangle txtRect = new(rect.X + 24, rect.Y, rect.Width - 28, rect.Height);
        DrawCleanTextCentered(sb, label, txtRect, hover ? Color.White : accent, 0.78f);
        if (hover && leftClick)
        {
            SoundEngine.PlaySound(SoundID.MenuTick);
            return true;
        }
        return false;
    }

    private static bool DrawIconOnlyButton(SpriteBatch sb, Rectangle rect, PlannerIconId icon,
        PlannerThemePalette pal, Color tint, Point mouse, bool leftClick)
    {
        bool hover = rect.Contains(mouse);
        Color bg = hover ? Blend(pal.CardBg, tint, 0.22f) : pal.CardBg;
        DrawFramedBox(sb, rect, bg, hover ? tint : pal.Border, useSlotFrame: false);
        PlannerAssets.DrawIcon(sb, icon, new Rectangle(rect.X + (rect.Width - 14) / 2, rect.Y + (rect.Height - 14) / 2, 14, 14), tint);
        if (hover && leftClick)
        {
            SoundEngine.PlaySound(SoundID.MenuTick);
            return true;
        }
        return false;
    }

    private static bool DrawMiniToggle(SpriteBatch sb, Rectangle rect, string label, bool active,
        PlannerThemePalette pal, Point mouse, bool leftClick)
    {
        bool hover = rect.Contains(mouse);
        Color bg = active ? Blend(pal.CardBg, pal.Secondary, 0.26f)
            : hover ? Blend(pal.CardBg, Color.White, 0.08f) : pal.CardBg;
        Color bdr = active ? pal.Secondary : (hover ? pal.Accent : pal.Border);
        DrawFramedBox(sb, rect, bg, bdr, useSlotFrame: false);
        DrawCleanTextCentered(sb, label, rect, active ? Color.White : pal.Muted, 0.76f);
        if (hover && leftClick)
        {
            SoundEngine.PlaySound(SoundID.MenuTick);
            return true;
        }
        return false;
    }

    private static void DrawScrollbar(SpriteBatch sb, Rectangle track, float scroll, float contentH, float viewH, PlannerThemePalette pal)
    {
        if (contentH <= viewH + 1f || track.Height < 16) return;
        DrawSolidRect(sb, track, new Color(8, 10, 16, 180));
        float ratio = Math.Clamp(viewH / contentH, 0.08f, 1f);
        int thumbH = Math.Max(18, (int)(track.Height * ratio));
        float maxScroll = Math.Max(1f, contentH - viewH);
        int thumbY = track.Y + (int)((track.Height - thumbH) * Math.Clamp(scroll / maxScroll, 0f, 1f));
        DrawSolidRect(sb, new Rectangle(track.X + 1, thumbY, track.Width - 2, thumbH), pal.Border);
    }

    private static void DrawFramedBox(SpriteBatch sb, Rectangle rect, Color fill, Color border, bool useSlotFrame)
    {
        Texture2D tex = PlannerAssets.GetLoaded(useSlotFrame ? PlannerAssets.SlotFrame : PlannerAssets.PanelFrame);
        if (tex != null)
        {
            DrawSolidRect(sb, new Rectangle(rect.X + 2, rect.Y + 2, Math.Max(0, rect.Width - 4), Math.Max(0, rect.Height - 4)), fill);
            PlannerAssets.DrawNineSlice(sb, tex, rect, 6, new Color(border.R, border.G, border.B, (byte)240));
        }
        else
        {
            DrawSolidRect(sb, rect, fill);
            DrawBorder(sb, rect, border);
        }
    }

    private static void DrawSolidRect(SpriteBatch sb, Rectangle rect, Color color)
    {
        if (rect.Width > 0 && rect.Height > 0)
            sb.Draw(TextureAssets.MagicPixel.Value, rect, color);
    }

    private static void DrawBorder(SpriteBatch sb, Rectangle r, Color c)
    {
        Texture2D px = TextureAssets.MagicPixel.Value;
        sb.Draw(px, new Rectangle(r.X, r.Y, r.Width, 1), c);
        sb.Draw(px, new Rectangle(r.X, r.Bottom - 1, r.Width, 1), c);
        sb.Draw(px, new Rectangle(r.X, r.Y, 1, r.Height), c);
        sb.Draw(px, new Rectangle(r.Right - 1, r.Y, 1, r.Height), c);
    }

    private static Color Blend(Color a, Color b, float t) =>
        new((int)MathHelper.Lerp(a.R, b.R, t),
            (int)MathHelper.Lerp(a.G, b.G, t),
            (int)MathHelper.Lerp(a.B, b.B, t),
            a.A);

    private static void DrawItemIcon(SpriteBatch sb, int itemType, Rectangle dest)
    {
        if (itemType <= 0 || itemType >= ItemLoader.ItemCount) return;
        try
        {
            Item sample = ContentSamples.ItemsByType != null && ContentSamples.ItemsByType.TryGetValue(itemType, out Item cs)
                ? cs : new Item(itemType);
            if (sample == null || sample.IsAir) return;

            Main.instance.LoadItem(itemType);
            Vector2 center = new(dest.X + dest.Width / 2f, dest.Y + dest.Height / 2f);
            float sizeLimit = Math.Max(14f, Math.Min(dest.Width, dest.Height));

            // Normalize Main.inventoryScale so ItemSlot.DrawItemIcon renders consistent sizes
            float prevScale = Main.inventoryScale;
            Main.inventoryScale = 1f;
            try
            {
                ItemSlot.DrawItemIcon(sample, ItemSlot.Context.InventoryItem, sb, center, 1f, sizeLimit, Color.White);
            }
            finally
            {
                Main.inventoryScale = prevScale;
            }
            return;
        }
        catch { }

        try
        {
            Texture2D tex = TextureAssets.Item[itemType]?.Value;
            if (tex == null) return;
            Rectangle src = Main.itemAnimations[itemType] != null
                ? Main.itemAnimations[itemType].GetFrame(tex)
                : tex.Frame();
            DrawFittedTexture(sb, tex, dest, Color.White, src);
        }
        catch { }
    }

    private static void DrawFittedTexture(SpriteBatch sb, Texture2D tex, Rectangle dest, Color tint, Rectangle? srcOpt = null)
    {
        Rectangle src = srcOpt ?? new Rectangle(0, 0, tex.Width, tex.Height);
        if (src.Width <= 0 || src.Height <= 0) return;
        float scale = Math.Min((float)dest.Width / src.Width, (float)dest.Height / src.Height);
        scale = Math.Min(scale, 1.5f);
        int dw = Math.Max(1, (int)(src.Width * scale));
        int dh = Math.Max(1, (int)(src.Height * scale));
        Rectangle target = new(dest.X + (dest.Width - dw) / 2, dest.Y + (dest.Height - dh) / 2, dw, dh);
        sb.Draw(tex, target, src, tint);
    }

    private static void SetVanillaItemTooltip(int itemType)
    {
        if (itemType <= 0 || itemType >= ItemLoader.ItemCount) return;
        try
        {
            if (_hoveredTooltipItemType != itemType || _hoveredTooltipItem == null || _hoveredTooltipItem.type != itemType)
            {
                _hoveredTooltipItem = ContentSamples.ItemsByType != null && ContentSamples.ItemsByType.TryGetValue(itemType, out Item cs)
                    ? cs.Clone() : new Item(itemType);
                _hoveredTooltipItemType = itemType;
            }
            Main.HoverItem = _hoveredTooltipItem;
            Main.hoverItemName = _hoveredTooltipItem.Name;
        }
        catch { }
    }

    private static void WithClip(SpriteBatch sb, Rectangle clipUI, Action drawAction)
    {
        Matrix uiMatrix = Main.UIScaleMatrix;
        Vector2 tl = Vector2.Transform(new Vector2(clipUI.X, clipUI.Y), uiMatrix);
        Vector2 br = Vector2.Transform(new Vector2(clipUI.Right, clipUI.Bottom), uiMatrix);
        int vpW = sb.GraphicsDevice.Viewport.Width;
        int vpH = sb.GraphicsDevice.Viewport.Height;
        int x0 = Math.Clamp((int)tl.X, 0, vpW);
        int y0 = Math.Clamp((int)tl.Y, 0, vpH);
        int x1 = Math.Clamp((int)br.X, 0, vpW);
        int y1 = Math.Clamp((int)br.Y, 0, vpH);
        if (x1 <= x0 || y1 <= y0)
            return;
        Rectangle scissor = new(x0, y0, x1 - x0, y1 - y0);

        sb.End();
        Rectangle prev = sb.GraphicsDevice.ScissorRectangle;
        sb.GraphicsDevice.ScissorRectangle = scissor;
        // LinearClamp preserves smooth scaled typography (PointClamp drops strokes on bitmap fonts).
        sb.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp, DepthStencilState.None, GetScissorRasterizer(), null, uiMatrix);

        try { drawAction(); }
        finally
        {
            sb.End();
            sb.GraphicsDevice.ScissorRectangle = prev;
            sb.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullCounterClockwise, null, uiMatrix);
        }
    }

    // 1px shadow text for readability at scaled UI resolutions.
    private static void DrawCleanText(SpriteBatch sb, string text, Vector2 pos, Color color, float scale)
    {
        if (string.IsNullOrEmpty(text)) return;
        DynamicSpriteFont font = FontAssets.MouseText.Value;
        Vector2 p = new((float)Math.Floor(pos.X), (float)Math.Floor(pos.Y));
        sb.DrawString(font, text, p + new Vector2(1f, 1f), new Color(0, 0, 0, 210), 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        sb.DrawString(font, text, p, color, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
    }

    private static void DrawTitleText(SpriteBatch sb, string text, Vector2 pos, Color color, float scale)
    {
        if (string.IsNullOrEmpty(text)) return;
        Utils.DrawBorderString(sb, text, new Vector2((float)Math.Floor(pos.X), (float)Math.Floor(pos.Y)), color, scale);
    }

    private static void DrawCleanTextCentered(SpriteBatch sb, string text, Rectangle rect, Color color, float scale)
    {
        if (string.IsNullOrEmpty(text)) return;
        DynamicSpriteFont font = FontAssets.MouseText.Value;
        string[] lines = text.Split('\n');
        float lineH = 22f * scale;
        float totalH = lines.Length * lineH;
        float startY = rect.Y + (rect.Height - totalH) / 2f + 2f;

        for (int i = 0; i < lines.Length; i++)
        {
            Vector2 sz = font.MeasureString(lines[i]) * scale;
            Vector2 pos = new(rect.X + (rect.Width - sz.X) / 2f, startY + i * lineH);
            DrawCleanText(sb, lines[i], pos, color, scale);
        }
    }

    private static int DrawWrappedText(SpriteBatch sb, string text, Vector2 pos, int maxWidth, Color color, float scale, int maxLines)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        DynamicSpriteFont font = FontAssets.MouseText.Value;
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string line = "";
        int lineIdx = 0;
        int lineH = (int)(20 * scale) + 2;

        foreach (string w in words)
        {
            string test = line.Length == 0 ? w : $"{line} {w}";
            if (font.MeasureString(test).X * scale > maxWidth && line.Length > 0)
            {
                DrawCleanText(sb, line, new Vector2(pos.X, pos.Y + lineIdx * lineH), color, scale);
                lineIdx++;
                if (lineIdx >= maxLines) return lineIdx * lineH;
                line = w;
            }
            else
            {
                line = test;
            }
        }
        if (line.Length > 0 && lineIdx < maxLines)
        {
            DrawCleanText(sb, line, new Vector2(pos.X, pos.Y + lineIdx * lineH), color, scale);
            lineIdx++;
        }
        return lineIdx * lineH;
    }

    private static string Truncate(string s, int maxLen)
    {
        if (string.IsNullOrEmpty(s) || s.Length <= maxLen) return s ?? "";
        return maxLen > 3 ? s[..(maxLen - 3)] + "..." : s[..maxLen];
    }
}
