using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using Terraria.UI;
using ProgressionHelper.Core;

namespace ProgressionHelper.UI;

public sealed class PlannerChestTracker : GlobalTile
{
    public override void PlaceInWorld(int i, int j, int type, Item item)
    {
        if (Main.netMode == NetmodeID.Server) return;
        if (TileID.Sets.BasicChest[type] || TileID.Sets.BasicChestFake[type])
        {
            int chestIdx = Chest.FindChest(i, j);
            if (chestIdx < 0) chestIdx = Chest.FindChest(i - 1, j);
            if (chestIdx < 0) chestIdx = Chest.FindChest(i, j - 1);
            if (chestIdx < 0) chestIdx = Chest.FindChest(i - 1, j - 1);
            if (chestIdx >= 0 && Main.chest != null && chestIdx < Main.chest.Length && Main.chest[chestIdx] != null)
                OwnershipScanner.RegisterPlayerChest(Main.chest[chestIdx].x, Main.chest[chestIdx].y);
            else
                OwnershipScanner.RegisterPlayerChest(i, j);
        }
    }
}

public sealed class PlannerSystem : ModSystem
{
    public static PlannerSystem Instance { get; private set; }
    public static int UiTick { get; private set; }
    private static readonly GameTime DrawGameTime = new();

    private UserInterface _ui;
    private PlannerUIState _state;
    public bool IsOpen { get; private set; }
    public bool IsSuppressingMouse => _suppressMouseUntilRelease;
    private int _openedTick = -100;
    private bool _wasInventoryOpenOnOpen;
    private bool _suppressMouseUntilRelease;
    private bool _suppressInventoryUntilRelease;
    private bool _prevEscDown;

    public override void Load()
    {
        Instance = this;
        if (!Main.dedServ)
        {
            _ui = new UserInterface();
            _state = new PlannerUIState();
            _state.Activate();
            On_Main.CanPauseGame += HookCanPauseGame;
        }
    }

    public override void Unload()
    {
        if (!Main.dedServ)
            On_Main.CanPauseGame -= HookCanPauseGame;
        PlannerUIState.UnloadStatic();
        _ui = null;
        _state = null;
        Instance = null;
    }

    private static bool HookCanPauseGame(On_Main.orig_CanPauseGame orig)
    {
        if (orig())
            return true;

        return Main.netMode == NetmodeID.SinglePlayer &&
               Main.autoPause &&
               !Main.gameMenu &&
               Instance != null &&
               Instance.IsOpen;
    }

    // Read finalized BossChecklist entries, recipes, and shops across all loaded mods.
    public override void PostAddRecipes()
    {
        if (Main.dedServ) return;
        BossDiscovery.FinalizeDiscovery(Mod);
        BuildStore.ReloadAll(Mod);
        ProgressionGraph.Build(Mod);
    }

    public void ToggleUI()
    {
        if (Main.dedServ || Main.gameMenu || _ui == null || Main.LocalPlayer == null || !Main.LocalPlayer.active) return;
        if (IsOpen && _state != null && _state.IsSearchFocused) return;

        if (!IsOpen)
        {
            _wasInventoryOpenOnOpen = Main.playerInventory;
            IsOpen = true;
            _openedTick = UiTick;

            // Hide vanilla inventory while Progression Helper is open (restored on close if it was open),
            // and close any active chest (syncing chest release in multiplayer) or NPC chat.
            Player lp = Main.LocalPlayer;
            Main.playerInventory = false;
            if (lp.chest != -1)
            {
                lp.chest = -1;
                Recipe.FindRecipes();
                if (Main.netMode == NetmodeID.MultiplayerClient)
                    NetMessage.SendData(MessageID.SyncPlayerChest, -1, -1, null, -1);
            }
            lp.SetTalkNPC(-1);
            Main.npcChatText = "";
            SuppressMouseState(lp);
            ArmMouseSuppressionIfPressed();

            OwnershipScanner.ScanIfStale(lp, 0, force: true);
            ProgressionGraph.RefreshLiveAvailability(force: true);
            _state.OnOpened();
            _ui.SetState(_state);
        }
        else
        {
            CloseUI(restoreInventory: true);
        }
    }

    public void CloseUI(bool restoreInventory = true)
    {
        if (!IsOpen) return;
        IsOpen = false;

        bool shouldRestoreInv = restoreInventory &&
                                _wasInventoryOpenOnOpen &&
                                !Main.ingameOptionsWindow &&
                                !Main.InGameUI.IsVisible;
        _wasInventoryOpenOnOpen = false;

        _state?.ClearTextFocus();
        _state?.OnClosed();
        _ui?.SetState(null);

        Player lp = Main.LocalPlayer;
        SuppressMouseState(lp);
        _suppressMouseUntilRelease = false;
        ArmMouseSuppressionIfPressed();

        if (shouldRestoreInv)
        {
            Main.playerInventory = true;
            if (lp != null && lp.active)
                lp.releaseInventory = false;
            _suppressInventoryUntilRelease = true;
        }
    }

    private void ArmMouseSuppressionIfPressed()
    {
        MouseState ms = Mouse.GetState();
        if (ms.LeftButton == ButtonState.Pressed ||
            ms.RightButton == ButtonState.Pressed ||
            ms.MiddleButton == ButtonState.Pressed)
        {
            _suppressMouseUntilRelease = true;
        }
    }

    private static void SuppressMouseState(Player lp)
    {
        Main.mouseLeft = false;
        Main.mouseLeftRelease = false;
        Main.mouseRight = false;
        Main.mouseRightRelease = false;
        Main.mouseMiddle = false;
        Main.mouseMiddleRelease = false;

        TriggersSet cur = PlayerInput.Triggers.Current;
        TriggersSet jp = PlayerInput.Triggers.JustPressed;
        TriggersSet jr = PlayerInput.Triggers.JustReleased;
        cur.MouseLeft = false;
        cur.MouseRight = false;
        cur.MouseMiddle = false;
        jp.MouseLeft = false;
        jp.MouseRight = false;
        jp.MouseMiddle = false;
        jr.MouseLeft = false;
        jr.MouseRight = false;
        jr.MouseMiddle = false;

        if (lp != null && lp.active)
            lp.mouseInterface = true;
    }

    private static void SuppressInventoryTrigger(Player lp)
    {
        PlayerInput.Triggers.Current.Inventory = false;
        PlayerInput.Triggers.JustPressed.Inventory = false;
        PlayerInput.Triggers.JustReleased.Inventory = false;
        if (lp != null && lp.active)
            lp.releaseInventory = false;
    }

    public void OnWorldEntered(PlannerPlayer mp)
    {
        _state?.LoadStateFromPlayer(mp);
        _state?.MarkDirty();
    }

    public override void OnWorldUnload()
    {
        _wasInventoryOpenOnOpen = false;
        _suppressMouseUntilRelease = false;
        _suppressInventoryUntilRelease = false;
        _prevEscDown = false;
        CloseUI(restoreInventory: false);
        _state?.OnWorldUnloaded();
        ProgressionGraph.ClearDynamicShopEntries();
        WorldSourceScanner.ResetWorld();
        OwnershipScanner.ResetWorldChests();
        OwnershipScanner.Reset();
    }

    public override void SaveWorldData(TagCompound tag)
    {
        if (OwnershipScanner.KnownPlayerChests.Count > 0)
        {
            tag["PlayerChestX"] = OwnershipScanner.KnownPlayerChests.Select(c => c.X).ToList();
            tag["PlayerChestY"] = OwnershipScanner.KnownPlayerChests.Select(c => c.Y).ToList();
        }
    }

    public override void LoadWorldData(TagCompound tag)
    {
        OwnershipScanner.ResetWorldChests();
        if (tag.ContainsKey("PlayerChestX") && tag.ContainsKey("PlayerChestY"))
        {
            IList<int> xs = tag.GetList<int>("PlayerChestX");
            IList<int> ys = tag.GetList<int>("PlayerChestY");
            int n = Math.Min(xs.Count, ys.Count);
            for (int i = 0; i < n; i++)
                OwnershipScanner.KnownPlayerChests.Add((xs[i], ys[i]));
        }
    }

    public override void PostUpdatePlayers()
    {
        if (Main.dedServ || Main.gameMenu || Main.chest == null) return;
        Player p = Main.LocalPlayer;
        if (p != null && p.active && p.chest >= 0 && p.chest < Main.chest.Length)
        {
            Chest ch = Main.chest[p.chest];
            if (ch != null)
                OwnershipScanner.RegisterPlayerChest(ch.x, ch.y);
        }
    }

    public override void PostUpdateInput()
    {
        if (Main.dedServ) return;

        bool escDown = Keyboard.GetState().IsKeyDown(Keys.Escape);
        bool escJustPressed = escDown && !_prevEscDown;
        _prevEscDown = escDown;

        Player lp = Main.LocalPlayer;

        // Handle toggle keybind in PostUpdateInput (runs even while single-player Auto Pause is active).
        if (!Main.gameMenu &&
            lp != null && lp.active &&
            !Main.drawingPlayerChat && !Main.editSign && !Main.editChest &&
            !Main.ingameOptionsWindow && !Main.InGameUI.IsVisible &&
            !PlayerInput.WritingText &&
            !(_state?.IsSearchFocused ?? false) &&
            ProgressionHelper.ToggleKeybind != null &&
            ProgressionHelper.ToggleKeybind.JustPressed)
        {
            ToggleUI();
        }

        if (IsOpen)
        {
            bool afterOpenFrame = UiTick > _openedTick;
            bool invJustPressed = PlayerInput.Triggers.JustPressed.Inventory;
            bool cancelPressed = (_state?.IsSearchFocused ?? false)
                ? escJustPressed
                : (invJustPressed || escJustPressed);

            // Consume inventory trigger and all vanilla/SilkyUI mouse button states while our UI is active
            // so underlying widgets (e.g. Point Shop / SilkyUI) and vanilla inventory never trigger behind us.
            SuppressInventoryTrigger(lp);
            SuppressMouseState(lp);

            if (cancelPressed && afterOpenFrame && _state != null)
                _state.HandleCancelOrInventoryKey();

            return;
        }

        if (_suppressMouseUntilRelease)
        {
            SuppressMouseState(lp);
            MouseState ms = Mouse.GetState();
            if (ms.LeftButton == ButtonState.Released &&
                ms.RightButton == ButtonState.Released &&
                ms.MiddleButton == ButtonState.Released)
            {
                _suppressMouseUntilRelease = false;
            }
        }

        if (_suppressInventoryUntilRelease)
        {
            bool invHeld = PlayerInput.Triggers.Current.Inventory || escDown;
            SuppressInventoryTrigger(lp);
            if (!invHeld)
                _suppressInventoryUntilRelease = false;
        }
    }

    public override void UpdateUI(GameTime gameTime)
    {
        if (Main.dedServ) return;
        UiTick++;

        if (IsOpen)
        {
            // Lock vanilla hotbar scroll & block clicking through to the game world behind the menu
            PlayerInput.LockVanillaMouseScroll("ProgressionHelper/MainUI");
            Player lp = Main.LocalPlayer;
            SuppressMouseState(lp);

            if (lp != null && lp.active)
            {
                bool ownershipChanged = OwnershipScanner.ScanIfStale(lp, lightIntervalTicks: 15, force: false);
                if (ProgressionGraph.RefreshLiveAvailability(force: ownershipChanged))
                    _state?.OnWorldProgressChanged();
                if (ownershipChanged)
                    _state?.OnOwnershipChanged();
            }

            // Close Progression Helper if the user opened the settings menu via another hotkey.
            if (Main.ingameOptionsWindow || Main.InGameUI.IsVisible)
            {
                CloseUI(restoreInventory: false);
                return;
            }

            if (Main.playerInventory)
                Main.playerInventory = false;

            _ui?.Update(gameTime);
        }
        else if (_suppressMouseUntilRelease)
        {
            SuppressMouseState(Main.LocalPlayer);
        }
    }

    public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
    {
        bool dedicatedMenu = IsOpen && (PlannerConfig.Instance?.DedicatedMenuMode ?? true);

        // In Dedicated Menu Mode, hide gameplay HUD & other mod overlays while Progression Helper is open
        // (keeping Interface Logic, Mouse Text tooltips, Mouse Over, Player Chat, and Cursor active).
        if (dedicatedMenu)
        {
            foreach (GameInterfaceLayer layer in layers)
            {
                string name = layer.Name ?? "";
                bool keep =
                    name.StartsWith("Vanilla: Interface Logic") ||
                    name.Equals("Vanilla: Mouse Text") ||
                    name.Equals("Vanilla: Mouse Over") ||
                    name.Equals("Vanilla: Cursor") ||
                    name.Equals("Vanilla: Player Chat") ||
                    name.Equals("Vanilla: Death Text");

                if (!keep)
                    layer.Active = false;
            }
        }

        // Insert right before Vanilla: Mouse Text so both the floating Entry Button and the Main Menu
        // always render ABOVE other HUD widgets, while item tooltips and the cursor render on top.
        int insertIndex = layers.FindIndex(l => l.Name.Equals("Vanilla: Mouse Text"));
        if (insertIndex < 0)
            insertIndex = layers.FindIndex(l => l.Name.Equals("Vanilla: Cursor"));
        if (insertIndex < 0)
            insertIndex = layers.Count;

        layers.Insert(insertIndex, new LegacyGameInterfaceLayer(
            "ProgressionHelper: EntryButton",
            () =>
            {
                bool showBtn = PlannerConfig.Instance?.ShowInventoryButton ?? true;
                bool alwaysShow = PlannerConfig.Instance?.AlwaysShowButton ?? false;
                if (showBtn && !IsOpen && !Main.ingameOptionsWindow && !Main.InGameUI.IsVisible && (Main.playerInventory || alwaysShow))
                    _state?.DrawInventoryButton(Main.spriteBatch);
                return true;
            },
            InterfaceScaleType.UI));

        layers.Insert(insertIndex + 1, new LegacyGameInterfaceLayer(
            "ProgressionHelper: MainUI",
            () =>
            {
                if (IsOpen && _ui?.CurrentState != null)
                {
                    PlayerInput.LockVanillaMouseScroll("ProgressionHelper/MainUI");
                    if (Main.LocalPlayer != null && Main.LocalPlayer.active)
                        Main.LocalPlayer.mouseInterface = true;
                    _ui.Draw(Main.spriteBatch, DrawGameTime);
                }
                return true;
            },
            InterfaceScaleType.UI));
    }
}
