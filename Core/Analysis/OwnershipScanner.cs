using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace ProgressionHelper.Core;

public enum OwnershipState
{
    Missing,
    PreviouslyAcquired,
    OwnedNow
}

public sealed class OwnershipInfo
{
    public int ItemType { get; init; }
    public int Equipped { get; set; }
    public int Inventory { get; set; }
    public int PiggyBank { get; set; }
    public int Safe { get; set; }
    public int DefendersForge { get; set; }
    public int VoidVault { get; set; }
    public int MagicStorage { get; set; }
    public int WorldChests { get; set; }
    public bool EverAcquired { get; set; }
    public bool IsPinned { get; set; }

    public int TotalOwnedNow => Equipped + Inventory + PiggyBank + Safe + DefendersForge + VoidVault + MagicStorage + WorldChests;

    public OwnershipState State =>
        TotalOwnedNow > 0 ? OwnershipState.OwnedNow :
        EverAcquired ? OwnershipState.PreviouslyAcquired :
        OwnershipState.Missing;

    public string FormatLocations()
    {
        var parts = new List<string>();
        if (Equipped > 0) parts.Add($"Equipped x{Equipped}");
        if (Inventory > 0) parts.Add($"Inventory x{Inventory}");
        if (VoidVault > 0) parts.Add($"Void Vault x{VoidVault}");
        if (PiggyBank > 0) parts.Add($"Piggy Bank x{PiggyBank}");
        if (Safe > 0) parts.Add($"Safe x{Safe}");
        if (DefendersForge > 0) parts.Add($"Forge x{DefendersForge}");
        if (MagicStorage > 0) parts.Add($"Magic Storage x{MagicStorage}");
        if (WorldChests > 0) parts.Add($"Base Chest x{WorldChests}");
        if (parts.Count == 0)
            return EverAcquired ? "Previously acquired (not stored)" : "Not owned yet";
        return string.Join(" | ", parts);
    }
}

public static class OwnershipScanner
{
    private static readonly OwnershipInfo EmptyMissing = new();
    private static readonly Dictionary<int, OwnershipInfo> Cache = new();
    private static readonly Dictionary<int, int> HeavyMagicStorage = new();
    private static readonly Dictionary<int, int> HeavyWorldChests = new();

    private static Type _teHeartType;
    private static MethodInfo _getStoredItemsMethod;
    private static FieldInfo _exAccessorySlotField;
    private static bool _reflectionInitialized;

    public static int MagicStorageHeartsFound { get; private set; }
    public static int WorldChestsScanned { get; private set; }
    public static int LastLightScanTick { get; private set; } = -999;
    public static int LastHeavyScanTick { get; private set; } = -999;
    private static int _lastInventoryHash = 0;
    private static int _lastHeavyHash = 0;

    // Player-owned/opened chest tile coordinates for the current world (persisted in SaveWorldData).
    // Prevents scanning unlooted underground, dungeon, sky, ocean, or lab world-gen chests.
    public static HashSet<(int X, int Y)> KnownPlayerChests { get; } = new();

    public static void Reset()
    {
        Cache.Clear();
        HeavyMagicStorage.Clear();
        HeavyWorldChests.Clear();
        MagicStorageHeartsFound = 0;
        WorldChestsScanned = 0;
        LastLightScanTick = -999;
        LastHeavyScanTick = -999;
        _lastInventoryHash = 0;
        _lastHeavyHash = 0;
    }

    public static void ResetWorldChests()
    {
        KnownPlayerChests.Clear();
        LastHeavyScanTick = -999;
        _lastHeavyHash = 0;
    }

    public static void RegisterPlayerChest(int tileX, int tileY)
    {
        if (tileX < 0 || tileY < 0) return;
        if (KnownPlayerChests.Add((tileX, tileY)))
        {
            LastHeavyScanTick = -999;
            _lastHeavyHash = 0;
        }
    }

    public static void MarkDirty()
    {
        LastLightScanTick = -999;
        _lastInventoryHash = 0;
    }

    public static void Unload()
    {
        Reset();
        KnownPlayerChests.Clear();
        _teHeartType = null;
        _getStoredItemsMethod = null;
        _exAccessorySlotField = null;
        _reflectionInitialized = false;
    }

    public static OwnershipInfo Get(int itemType, PlannerPlayer mp = null)
    {
        if (Cache.TryGetValue(itemType, out OwnershipInfo info))
            return info;

        // Once ScanIfStale has populated Cache, every owned, acquired, and pinned item is in Cache.
        if (Cache.Count > 0 || mp == null)
            return EmptyMissing;

        string fullId = ProgressionGraph.GetFullId(itemType);
        if (string.IsNullOrEmpty(fullId))
            return EmptyMissing;

        bool acq = mp.AcquiredItemIds.Contains(fullId);
        bool pin = mp.IsPinned(fullId);
        if (!acq && !pin)
            return EmptyMissing;

        return new OwnershipInfo
        {
            ItemType = itemType,
            EverAcquired = acq,
            IsPinned = pin
        };
    }

    public static int GetMaxOwnedPickPower(Player player, int defaultPower = 35)
    {
        int maxPick = defaultPower;
        if (player != null)
        {
            void CheckArr(Item[] arr)
            {
                if (arr == null) return;
                for (int i = 0; i < arr.Length; i++)
                {
                    Item it = arr[i];
                    if (it != null && !it.IsAir && it.pick > maxPick)
                        maxPick = it.pick;
                }
            }
            CheckArr(player.inventory);
            CheckArr(player.bank?.item);
            CheckArr(player.bank2?.item);
            CheckArr(player.bank3?.item);
            CheckArr(player.bank4?.item);
            if (Main.mouseItem != null && !Main.mouseItem.IsAir && Main.mouseItem.pick > maxPick)
                maxPick = Main.mouseItem.pick;
        }

        foreach (var kv in Cache)
        {
            if (kv.Value.TotalOwnedNow > 0 &&
                ProgressionGraph.ItemsById.TryGetValue(kv.Key, out ItemNode node) &&
                node.PickPower > maxPick)
            {
                maxPick = node.PickPower;
            }
        }
        return maxPick;
    }

    public static bool ScanIfStale(Player player, int lightIntervalTicks = 15, bool force = false)
    {
        if (player == null || !player.active || player.whoAmI != Main.myPlayer) return false;
        EnsureReflection();

        int now = (int)Main.GameUpdateCount;
        int heavyTicks = Math.Max(60, (PlannerConfig.Instance?.HeavyScanIntervalSeconds ?? 2) * 60);
        bool doHeavy = force || (now - LastHeavyScanTick >= heavyTicks);
        bool doLight = force || doHeavy || (now - LastLightScanTick >= lightIntervalTicks);
        if (!doLight) return false;

        LastLightScanTick = now;

        // Fast O(N) hash check on player inventory/equipment/banks to skip rebuild when nothing changed
        int invHash = ComputePlayerInventoryHash(player);
        bool heavyChanged = false;

        if (doHeavy)
        {
            LastHeavyScanTick = now;
            HeavyMagicStorage.Clear();
            HeavyWorldChests.Clear();
            MagicStorageHeartsFound = 0;
            WorldChestsScanned = 0;

            if (PlannerConfig.Instance?.ScanMagicStorage ?? true)
                ScanMagicStorage();
            if (PlannerConfig.Instance?.ScanWorldChests ?? true)
                ScanWorldChests();

            int heavyHash = ComputeDictionaryHash(HeavyMagicStorage) ^ (ComputeDictionaryHash(HeavyWorldChests) * 397);
            if (heavyHash != _lastHeavyHash)
            {
                _lastHeavyHash = heavyHash;
                heavyChanged = true;
            }
        }

        if (!force && !heavyChanged && invHash == _lastInventoryHash && Cache.Count > 0)
            return false;

        _lastInventoryHash = invHash;

        Cache.Clear();
        PlannerPlayer mp = player.GetModPlayer<PlannerPlayer>();

        OwnershipInfo GetOrCreate(int type)
        {
            if (!Cache.TryGetValue(type, out OwnershipInfo o))
            {
                o = new OwnershipInfo { ItemType = type };
                Cache[type] = o;
            }
            return o;
        }

        void AddItems(Item[] items, Action<OwnershipInfo, int> adder)
        {
            if (items == null) return;
            for (int i = 0; i < items.Length; i++)
            {
                Item it = items[i];
                if (it == null || it.IsAir || it.type <= ItemID.None) continue;
                adder(GetOrCreate(it.type), Math.Max(1, it.stack));
            }
        }

        // Equipped gear, loadouts, and extra modded accessory slots
        AddItems(player.armor, (o, s) => o.Equipped += s);
        AddItems(player.miscEquips, (o, s) => o.Equipped += s);
        if (player.Loadouts != null)
        {
            for (int l = 0; l < player.Loadouts.Length; l++)
            {
                if (l == player.CurrentLoadoutIndex) continue;
                AddItems(player.Loadouts[l]?.Armor, (o, s) => o.Equipped += s);
            }
        }
        try
        {
            var modSlotPlayer = player.GetModPlayer<Terraria.ModLoader.Default.ModAccessorySlotPlayer>();
            if (modSlotPlayer != null && _exAccessorySlotField?.GetValue(modSlotPlayer) is Item[] extraSlots)
                AddItems(extraSlots, (o, s) => o.Equipped += s);
        }
        catch { }

        // Inventory and item currently held on cursor
        AddItems(player.inventory, (o, s) => o.Inventory += s);
        if (Main.mouseItem != null && !Main.mouseItem.IsAir && Main.mouseItem.type > ItemID.None)
            GetOrCreate(Main.mouseItem.type).Inventory += Math.Max(1, Main.mouseItem.stack);

        // Personal banks (piggy bank, safe, defender's forge, void vault)
        AddItems(player.bank?.item, (o, s) => o.PiggyBank += s);
        AddItems(player.bank2?.item, (o, s) => o.Safe += s);
        AddItems(player.bank3?.item, (o, s) => o.DefendersForge += s);
        AddItems(player.bank4?.item, (o, s) => o.VoidVault += s);

        // Cached Magic Storage and player chest counts
        foreach (var kv in HeavyMagicStorage)
            GetOrCreate(kv.Key).MagicStorage += kv.Value;
        foreach (var kv in HeavyWorldChests)
            GetOrCreate(kv.Key).WorldChests += kv.Value;

        // Update ever-acquired history and pinned status
        if (mp != null)
        {
            var pinnedSet = new HashSet<string>(mp.PinnedGrindIds, StringComparer.OrdinalIgnoreCase);

            foreach (var kv in Cache)
            {
                string fullId = ProgressionGraph.GetFullId(kv.Key);
                if (string.IsNullOrEmpty(fullId)) continue;
                if (kv.Value.TotalOwnedNow > 0)
                    mp.AcquiredItemIds.Add(fullId);
                kv.Value.EverAcquired = mp.AcquiredItemIds.Contains(fullId);
                kv.Value.IsPinned = pinnedSet.Contains(fullId);
            }

            foreach (string fid in mp.AcquiredItemIds)
            {
                int t = ProgressionGraph.ResolveFullId(fid);
                if (t > 0 && !Cache.ContainsKey(t))
                {
                    Cache[t] = new OwnershipInfo
                    {
                        ItemType = t,
                        EverAcquired = true,
                        IsPinned = pinnedSet.Contains(fid)
                    };
                }
            }

            foreach (string fid in mp.PinnedGrindIds)
            {
                int t = ProgressionGraph.ResolveFullId(fid);
                if (t > 0) GetOrCreate(t).IsPinned = true;
            }
        }

        return true;
    }

    public static Item[] GetEquippedModAccessorySlots(Player player)
    {
        if (player == null) return Array.Empty<Item>();
        EnsureReflection();
        try
        {
            var modSlotPlayer = player.GetModPlayer<Terraria.ModLoader.Default.ModAccessorySlotPlayer>();
            if (modSlotPlayer != null && _exAccessorySlotField?.GetValue(modSlotPlayer) is Item[] extraSlots)
                return extraSlots;
        }
        catch { }
        return Array.Empty<Item>();
    }

    private static int ComputePlayerInventoryHash(Player p)
    {
        unchecked
        {
            int h = 17;
            void Mix(Item[] arr)
            {
                if (arr == null) return;
                for (int i = 0; i < arr.Length; i++)
                {
                    Item it = arr[i];
                    if (it != null && !it.IsAir && it.type > ItemID.None)
                        h = h * 31 + it.type * 13 + it.stack;
                }
            }
            Mix(p.inventory);
            Mix(p.armor);
            Mix(p.miscEquips);
            Mix(GetEquippedModAccessorySlots(p));
            Mix(p.bank?.item);
            Mix(p.bank2?.item);
            Mix(p.bank3?.item);
            Mix(p.bank4?.item);
            if (Main.mouseItem != null && !Main.mouseItem.IsAir)
                h = h * 31 + Main.mouseItem.type * 13 + Main.mouseItem.stack;
            return h;
        }
    }

    private static int ComputeDictionaryHash(Dictionary<int, int> dict)
    {
        unchecked
        {
            int h = 23;
            foreach (var kv in dict)
                h ^= kv.Key * 73856093 ^ kv.Value * 19349663;
            return h;
        }
    }

    private static void EnsureReflection()
    {
        if (_reflectionInitialized) return;
        _reflectionInitialized = true;

        _exAccessorySlotField = typeof(Terraria.ModLoader.Default.ModAccessorySlotPlayer)
            .GetField("exAccessorySlot", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        if (ModLoader.TryGetMod("MagicStorage", out Mod ms))
        {
            _teHeartType = ms.Code?.GetType("MagicStorage.Components.TEStorageHeart");
            _getStoredItemsMethod = _teHeartType?.GetMethod("GetStoredItems", BindingFlags.Instance | BindingFlags.Public);
        }
    }

    private static void ScanMagicStorage()
    {
        if (_teHeartType == null || _getStoredItemsMethod == null) return;
        try
        {
            foreach (TileEntity te in TileEntity.ByID.Values)
            {
                if (te == null || !_teHeartType.IsInstanceOfType(te)) continue;
                MagicStorageHeartsFound++;
                if (_getStoredItemsMethod.Invoke(te, null) is IEnumerable<Item> stored)
                {
                    foreach (Item it in stored)
                    {
                        if (it == null || it.IsAir || it.type <= ItemID.None) continue;
                        HeavyMagicStorage[it.type] = HeavyMagicStorage.TryGetValue(it.type, out int prev)
                            ? prev + Math.Max(1, it.stack) : Math.Max(1, it.stack);
                    }
                }
            }
        }
        catch { }
    }

    private static void ScanWorldChests()
    {
        if (Main.chest == null) return;

        // Collect player base anchor points (moved-in Town NPC homes + Magic Storage Hearts)
        // so chests sitting inside the player's town/base are recognized without ever touching unlooted world-gen chests.
        var baseAnchors = new List<(int X, int Y)>();
        if (Main.npc != null)
        {
            for (int n = 0; n < Main.maxNPCs; n++)
            {
                NPC npc = Main.npc[n];
                if (npc != null && npc.active && npc.townNPC && !npc.homeless && npc.homeTileX > 0 && npc.homeTileY > 0)
                    baseAnchors.Add((npc.homeTileX, npc.homeTileY));
            }
        }
        if (_teHeartType != null)
        {
            try
            {
                foreach (TileEntity te in TileEntity.ByID.Values)
                {
                    if (te != null && _teHeartType.IsInstanceOfType(te))
                        baseAnchors.Add((te.Position.X, te.Position.Y));
                }
            }
            catch { }
        }

        for (int c = 0; c < Main.chest.Length; c++)
        {
            Chest ch = Main.chest[c];
            if (ch?.item == null) continue;
            if (ch.x < 0 || ch.y < 0 || ch.x >= Main.maxTilesX || ch.y >= Main.maxTilesY) continue;
            if (ch.x >= Main.tile.Width || ch.y >= Main.tile.Height) continue;

            // Never scan locked dungeon/biome/shadow chests
            if (Chest.IsLocked(ch.x, ch.y)) continue;

            bool isKnownPlayerChest = KnownPlayerChests.Contains((ch.x, ch.y));
            if (!isKnownPlayerChest)
            {
                // Otherwise only accept unlocked chests on player-placed house walls within 70 tiles of a Town NPC home or Magic Storage Heart
                Tile tile = Main.tile[ch.x, ch.y];
                bool hasHouseWall = tile.WallType > WallID.None && tile.WallType < Main.wallHouse.Length && Main.wallHouse[tile.WallType];
                if (!hasHouseWall) continue;

                bool nearBase = false;
                foreach (var (ax, ay) in baseAnchors)
                {
                    if (Math.Abs(ch.x - ax) <= 70 && Math.Abs(ch.y - ay) <= 50)
                    {
                        nearBase = true;
                        break;
                    }
                }
                if (!nearBase) continue;
            }

            WorldChestsScanned++;
            for (int i = 0; i < ch.item.Length; i++)
            {
                Item it = ch.item[i];
                if (it == null || it.IsAir || it.type <= ItemID.None) continue;
                HeavyWorldChests[it.type] = HeavyWorldChests.TryGetValue(it.type, out int prev)
                    ? prev + Math.Max(1, it.stack) : Math.Max(1, it.stack);
            }
        }
    }

    public static IReadOnlyDictionary<int, OwnershipInfo> GetAllCached() => Cache;
}
