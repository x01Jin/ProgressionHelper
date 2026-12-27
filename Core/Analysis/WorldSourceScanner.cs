using System;
using System.Collections.Generic;
using System.Reflection;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ObjectData;

namespace ProgressionHelper.Core;

/// <summary>
/// Scans active world tiles and unlocked world-gen chests for obtainability discovery (not ownership).
/// Keeps naturally gatherable world items obtainable even if a mod adds a late-game shop or recipe for them.
/// </summary>
public static class WorldSourceScanner
{
    private delegate void KillTileGetItemDropsDelegate(
        int x, int y, Tile tileCache,
        out int dropItem, out int dropItemStack,
        out int secondaryItem, out int secondaryItemStack,
        bool includeLargeObjectDrops);

    private static KillTileGetItemDropsDelegate _killTileGetItemDrops;
    private static bool _boundDropMethod;

    // itemType -> minimum pickaxe power required to harvest an accessible tile in the current world
    public static Dictionary<int, int> WorldTileItemMinPick { get; } = new();

    // itemType -> estimated total accessible tile/instance count in the current world (distinguishes abundant veins from 5 decorative bars)
    public static Dictionary<int, int> WorldTileItemCounts { get; } = new();

    // itemType -> found ONLY as placed TileID.MetalBars (finite decorative bar stacks, never infinite ore veins)
    public static HashSet<int> WorldMetalBarItems { get; } = new();

    // tileType -> placed somewhere in an accessible (non-progression-locked) region of the current world
    public static HashSet<int> WorldAccessibleTileTypes { get; } = new();

    // itemType -> present in at least one accessible, unlocked, non-player world-gen chest
    public static HashSet<int> WorldChestItems { get; } = new();

    // itemType -> total summed stack count across accessible, unlocked, non-player world-gen chests
    public static Dictionary<int, int> WorldChestItemCounts { get; } = new();

    public static bool HasScannedCurrentWorld { get; private set; }
    private static int _lastScanSignature = -1;

    public static void Unload()
    {
        WorldTileItemMinPick.Clear();
        WorldTileItemCounts.Clear();
        WorldMetalBarItems.Clear();
        WorldAccessibleTileTypes.Clear();
        WorldChestItems.Clear();
        WorldChestItemCounts.Clear();
        HasScannedCurrentWorld = false;
        _lastScanSignature = -1;
        _killTileGetItemDrops = null;
        _boundDropMethod = false;
    }

    public static void ResetWorld()
    {
        WorldTileItemMinPick.Clear();
        WorldTileItemCounts.Clear();
        WorldMetalBarItems.Clear();
        WorldAccessibleTileTypes.Clear();
        WorldChestItems.Clear();
        WorldChestItemCounts.Clear();
        HasScannedCurrentWorld = false;
        _lastScanSignature = -1;
    }

    private static void EnsureDropDelegateBound()
    {
        if (_boundDropMethod) return;
        _boundDropMethod = true;
        try
        {
            MethodInfo mi = typeof(WorldGen).GetMethod(
                "KillTile_GetItemDrops",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (mi != null)
                _killTileGetItemDrops = (KillTileGetItemDropsDelegate)Delegate.CreateDelegate(typeof(KillTileGetItemDropsDelegate), mi);
        }
        catch { }
    }

    public static void ScanIfNeeded(bool force = false)
    {
        if (Main.gameMenu || Main.tile.Width <= 20 || Main.tile.Height <= 20 || Main.maxTilesX <= 20 || Main.maxTilesY <= 20)
            return;

        int sig = ComputeWorldScanSignature();
        if (!force && HasScannedCurrentWorld && sig == _lastScanSignature)
            return;

        EnsureDropDelegateBound();
        _lastScanSignature = sig;
        ScanWorldInternal();
        HasScannedCurrentWorld = true;
    }

    private static int ComputeWorldScanSignature()
    {
        int h = Main.hardMode ? 1 : 0;
        if (NPC.downedBoss2) h |= 2;
        if (NPC.downedBoss3) h |= 4;
        if (NPC.downedMechBossAny) h |= 8;
        if (NPC.downedPlantBoss) h |= 16;
        if (NPC.downedGolemBoss) h |= 32;
        if (NPC.downedMoonlord) h |= 64;
        h ^= unchecked(Main.worldID * 397);
        return h;
    }

    private static void ScanWorldInternal()
    {
        WorldTileItemMinPick.Clear();
        WorldTileItemCounts.Clear();
        WorldMetalBarItems.Clear();
        WorldAccessibleTileTypes.Clear();
        WorldChestItems.Clear();
        WorldChestItemCounts.Clear();

        bool hardMode = Main.hardMode;
        bool canDungeon = NPC.downedBoss3;
        bool canTemple = NPC.downedGolemBoss;

        // Scan Main.tile once for accessible (tileType, frameBucket) samples and total tile counts.
        var keyCounts = new Dictionary<long, int>(2048);
        var variantCountByTile = new Dictionary<ushort, int>(256);
        var representatives = new List<(int X, int Y, ushort TileType, long Key)>(1024);

        int maxX = Main.maxTilesX - 5;
        int maxY = Main.maxTilesY - 5;

        for (int x = 5; x < maxX; x++)
        {
            for (int y = 5; y < maxY; y++)
            {
                Tile t = Main.tile[x, y];
                if (!t.HasTile) continue;

                ushort type = t.TileType;
                ushort wall = t.WallType;

                if (IsProgressionLockedWall(wall, canDungeon, canTemple, hardMode))
                    continue;

                // Standard solid non-frame-important tiles (dirt, stone, ores, wood) only need 1 sample per tileType.
                // Tree trunks determine their wood type from the soil/grass tile underneath, so key them by (type, groundTileType).
                bool isTree = type < TileID.Sets.IsATreeTrunk.Length && TileID.Sets.IsATreeTrunk[type];
                bool frameImportant = type < Main.tileFrameImportant.Length && Main.tileFrameImportant[type];
                long key;
                if (isTree)
                {
                    Tile below = Main.tile[x, y + 1];
                    ushort belowType = below.HasTile ? below.TileType : (ushort)0;
                    // Only sample the base tile sitting on a non-tree ground tile
                    if (belowType == type) continue;
                    key = ((long)type << 32) | belowType;
                }
                else if (!frameImportant)
                {
                    key = (long)type << 32;
                }
                else
                {
                    int fx = t.TileFrameX / 18;
                    int fy = t.TileFrameY / 18;
                    key = ((long)type << 32) | ((uint)(ushort)fx << 16) | (ushort)fy;
                }

                if (keyCounts.TryGetValue(key, out int existingCnt))
                {
                    if (existingCnt < 100000) keyCounts[key] = existingCnt + 1;
                    continue;
                }

                keyCounts[key] = 1;

                if (frameImportant && !isTree)
                {
                    variantCountByTile.TryGetValue(type, out int vc);
                    if (vc >= 96) continue;
                    variantCountByTile[type] = vc + 1;
                }

                representatives.Add((x, y, type, key));
            }
        }

        // Resolve tile drops via official WorldGen + TileLoader APIs
        var nonMetalBarTileItems = new HashSet<int>();
        foreach (var (x, y, type, key) in representatives)
        {
            if (type == TileID.Meteorite && !NPC.downedBoss2)
                continue;

            int reqPick = ProgressionGraph.GetTileRequiredPickPower(type);
            if (!hardMode && ProgressionGraph.IsHardmodeNaturalTile(type, reqPick))
                continue;

            WorldAccessibleTileTypes.Add(type);

            // Respect ModTile and GlobalTile break locks (such as progression-locked structures)
            if (type >= TileID.Count)
            {
                try
                {
                    bool blockDamaged = false;
                    if (!TileLoader.CanKillTile(x, y, type, ref blockDamaged))
                        continue;
                }
                catch { }
            }

            Tile tileCache = Main.tile[x, y];
            int rawCount = keyCounts.TryGetValue(key, out int kc) ? kc : 1;
            bool isMetalBar = type == TileID.MetalBars;
            var resolvedThisRep = new HashSet<int>();

            void AddDrop(int itemId)
            {
                if (itemId <= 0 || itemId >= ItemLoader.ItemCount) return;
                if (!resolvedThisRep.Add(itemId)) return;
                RecordTileDrop(itemId, reqPick, rawCount, isMetalBar, nonMetalBarTileItems);
            }

            if (_killTileGetItemDrops != null)
            {
                try
                {
                    _killTileGetItemDrops(
                        x, y, tileCache,
                        out int dropItem, out _,
                        out int secondaryItem, out _,
                        includeLargeObjectDrops: true);

                    AddDrop(dropItem);
                    AddDrop(secondaryItem);
                }
                catch { }
            }

            // ModTile pure read-only drop query (never spawns items into the world)
            if (type >= TileID.Count)
            {
                try
                {
                    ModTile mt = TileLoader.GetTile(type);
                    IEnumerable<Item> modDrops = mt?.GetItemDrops(x, y);
                    if (modDrops != null)
                    {
                        foreach (Item it in modDrops)
                        {
                            if (it != null && !it.IsAir && it.type > 0)
                                AddDrop(it.type);
                        }
                    }
                }
                catch { }
            }

            // Fallback via TileLoader.GetItemDropFromTypeAndStyle using the tile's actual placed style
            try
            {
                int style = TileObjectData.GetTileStyle(tileCache);
                if (style >= 0)
                {
                    int simpleDrop = TileLoader.GetItemDropFromTypeAndStyle(type, style);
                    if (simpleDrop > 0)
                        AddDrop(simpleDrop);
                }
            }
            catch { }
        }

        // Items found ONLY as placed TileID.MetalBars are always finite decorative bar stacks
        WorldMetalBarItems.ExceptWith(nonMetalBarTileItems);

        // Scan accessible, unlocked, non-player world-gen chests for obtainability and stack counts.
        if (Main.chest != null)
        {
            int chestLimit = Math.Min(Main.maxChests, Main.chest.Length);
            for (int i = 0; i < chestLimit; i++)
            {
                Chest ch = Main.chest[i];
                if (ch == null || ch.item == null) continue;
                if (ch.x < 1 || ch.x >= Main.maxTilesX - 1 || ch.y < 1 || ch.y >= Main.maxTilesY - 1) continue;
                if (ch.x >= Main.tile.Width || ch.y >= Main.tile.Height) continue;

                // Skip player-placed/opened chests and player-house chests (so cross-world gear in base never pollutes)
                if (OwnershipScanner.KnownPlayerChests.Contains((ch.x, ch.y))) continue;
                if (Chest.IsLocked(ch.x, ch.y)) continue;

                Tile ct = Main.tile[ch.x, ch.y];
                ushort wall = ct.WallType;
                if (wall < Main.wallHouse.Length && Main.wallHouse[wall]) continue;
                if (IsProgressionLockedWall(wall, canDungeon, canTemple, hardMode)) continue;
                if (IsChestInProgressionLockedStructure(ch.x, ch.y, hardMode, canDungeon, canTemple)) continue;

                for (int s = 0; s < ch.item.Length; s++)
                {
                    Item it = ch.item[s];
                    if (it != null && !it.IsAir && it.type > 0)
                    {
                        WorldChestItems.Add(it.type);
                        int add = Math.Max(1, it.stack);
                        WorldChestItemCounts.TryGetValue(it.type, out int prev);
                        WorldChestItemCounts[it.type] = Math.Min(100000, prev + add);
                    }
                }
            }
        }
    }

    private static void RecordTileDrop(int itemType, int reqPick, int count, bool isMetalBar, HashSet<int> nonMetalBarItems)
    {
        if (itemType <= 0 || itemType >= ItemLoader.ItemCount) return;
        if (!WorldTileItemMinPick.TryGetValue(itemType, out int existing) || reqPick < existing)
            WorldTileItemMinPick[itemType] = reqPick;

        WorldTileItemCounts.TryGetValue(itemType, out int prevCnt);
        WorldTileItemCounts[itemType] = Math.Min(100000, prevCnt + Math.Max(1, count));

        if (isMetalBar) WorldMetalBarItems.Add(itemType);
        else nonMetalBarItems.Add(itemType);
    }

    private static bool IsChestInProgressionLockedStructure(int cx, int cy, bool hardMode, bool canDungeon, bool canTemple)
    {
        // Inspect the chest's supporting floor tiles (standard 2x2 chest rests on cy + 2)
        // and nearby enclosing shell tiles so unlocked chests inside modded Hardmode vaults
        // (for example, structures built from 110%+ pickaxe blocks) do not leak early.
        if (IsTileProgressionLockedBlock(cx, cy + 2, hardMode, canDungeon, canTemple) ||
            IsTileProgressionLockedBlock(cx + 1, cy + 2, hardMode, canDungeon, canTemple))
        {
            return true;
        }

        // Also check a tight 4-direction ring around the chest for enclosed vault walls/ceilings.
        int lockedSides = 0;
        if (IsTileProgressionLockedBlock(cx - 2, cy, hardMode, canDungeon, canTemple)) lockedSides++;
        if (IsTileProgressionLockedBlock(cx + 3, cy, hardMode, canDungeon, canTemple)) lockedSides++;
        if (IsTileProgressionLockedBlock(cx, cy - 2, hardMode, canDungeon, canTemple)) lockedSides++;
        if (IsTileProgressionLockedBlock(cx + 1, cy + 3, hardMode, canDungeon, canTemple)) lockedSides++;
        return lockedSides >= 2;
    }

    private static bool IsTileProgressionLockedBlock(int x, int y, bool hardMode, bool canDungeon, bool canTemple)
    {
        if (x < 1 || x >= Main.maxTilesX - 1 || y < 1 || y >= Main.maxTilesY - 1) return false;
        if (x >= Main.tile.Width || y >= Main.tile.Height) return false;

        Tile t = Main.tile[x, y];
        if (!t.HasTile) return false;

        ushort type = t.TileType;
        int reqPick = ProgressionGraph.GetTileRequiredPickPower(type);
        if (!hardMode && (reqPick >= 100 || ProgressionGraph.IsHardmodeNaturalTile(type, reqPick)))
            return true;
        if (!canTemple && reqPick >= 200)
            return true;
        if (!canDungeon && type < Main.tileDungeon.Length && Main.tileDungeon[type])
            return true;

        if (type >= TileID.Count)
        {
            try
            {
                bool blockDamaged = false;
                if (!TileLoader.CanKillTile(x, y, type, ref blockDamaged))
                    return true;
            }
            catch { }
        }

        return false;
    }

    private static bool IsProgressionLockedWall(ushort wallType, bool canDungeon, bool canTemple, bool hardMode)
    {
        if (!canDungeon && wallType < Main.wallDungeon.Length && Main.wallDungeon[wallType])
            return true;
        if (!canTemple && wallType == WallID.LihzahrdBrickUnsafe)
            return true;
        if (wallType < WallID.Count)
            return false;

        ModWall mw = WallLoader.GetWall(wallType);
        if (mw == null) return false;
        string name = mw.Name;
        if (!canDungeon && name.Contains("Abyss", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!hardMode && (name.Contains("Voidstone", StringComparison.OrdinalIgnoreCase) ||
                          name.Contains("Astral", StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }
}
