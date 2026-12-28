using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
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
    private static readonly GameTime DrawGameTime = new();

    private UserInterface _ui;
    private PlannerUIState _state;
    public bool IsOpen { get; private set; }
    private int _openedTick = -100;

    public override void Load()
    {
        Instance = this;
        if (!Main.dedServ)
        {
            _ui = new UserInterface();
            _state = new PlannerUIState();
            _state.Activate();
        }
    }

    public override void Unload()
    {
        PlannerUIState.UnloadStatic();
        _ui = null;
        _state = null;
        Instance = null;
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

        IsOpen = !IsOpen;
        if (IsOpen)
        {
            _openedTick = (int)Main.GameUpdateCount;
            // Close inventory, active chest (syncing chest release in multiplayer), and NPC chat.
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
            OwnershipScanner.ScanIfStale(lp, 0, force: true);
            ProgressionGraph.RefreshLiveAvailability(force: true);
            _state.OnOpened();
            _ui.SetState(_state);
        }
        else
        {
            _state.ClearTextFocus();
            _ui.SetState(null);
        }
    }

    public void CloseUI()
    {
        if (!IsOpen) return;
        IsOpen = false;
        _state?.ClearTextFocus();
        _ui?.SetState(null);
    }

    public void OnWorldEntered(PlannerPlayer mp)
    {
        _state?.LoadStateFromPlayer(mp);
        _state?.MarkDirty();
    }

    public override void OnWorldUnload()
    {
        CloseUI();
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

    public override void UpdateUI(GameTime gameTime)
    {
        if (Main.dedServ) return;

        if (IsOpen)
        {
            // Lock vanilla hotbar scroll & block clicking through to the game world behind the menu
            PlayerInput.LockVanillaMouseScroll("ProgressionHelper/MainUI");
            if (Main.LocalPlayer != null && Main.LocalPlayer.active)
            {
                Main.LocalPlayer.mouseInterface = true;
                bool ownershipChanged = OwnershipScanner.ScanIfStale(Main.LocalPlayer, lightIntervalTicks: 15, force: false);
                if (ProgressionGraph.RefreshLiveAvailability(force: ownershipChanged))
                    _state?.OnWorldProgressChanged();
                if (ownershipChanged)
                    _state?.OnOwnershipChanged();
            }

            // Close Progression Helper if the user opened the settings menu via another hotkey.
            if (Main.ingameOptionsWindow || Main.InGameUI.IsVisible)
            {
                CloseUI();
                return;
            }

            // Inventory key (Esc, I, Tab, or custom bind) steps out: Dropdown -> Graph Modal -> Main UI.
            bool afterOpenFrame = (int)Main.GameUpdateCount > _openedTick;
            bool invJustPressed = PlayerInput.Triggers.JustPressed.Inventory || (Main.playerInventory && afterOpenFrame);
            if (Main.playerInventory)
                Main.playerInventory = false;

            if (invJustPressed && afterOpenFrame && _state != null && !_state.IsSearchFocused)
            {
                _state.HandleCancelOrInventoryKey();
                if (!IsOpen) return;
            }

            _ui?.Update(gameTime);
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
