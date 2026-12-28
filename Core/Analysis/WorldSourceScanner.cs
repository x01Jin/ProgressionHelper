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

    private sealed class TileRepresentative
    {
        public int X;
        public int Y;
        public ushort TileType;
        public long Key;
        public int CellsPerObject;
        public bool HasObjectData;
        public bool IsTopLeft;
    }

    private static KillTileGetItemDropsDelegate _killTileGetItemDrops;
    private static FieldInfo _hookCanDropField;
    private static readonly Dictionary<Type, bool> _modTileDropSafetyCache = new();
    private static bool _boundDropMethod;

    // Vanilla tiles that either have world-mutating side effects inside WorldGen.KillTile_GetItemDrops
    // (such as spawning NPCs or killing tile entities) or intentionally drop nothing when mined.
    private static readonly HashSet<ushort> VanillaKillTileSideEffectTiles = new()
    {
        TileID.Hive,
        TileID.Larva,
        TileID.BeeHive,
        TileID.AntlionLarva,
        TileID.ChristmasTree,
        TileID.WeightedPressurePlate,
        TileID.LogicSensor
    };

    private static readonly HashSet<ushort> VanillaNonSelfDroppingTiles = new()
    {
        TileID.Hive,
        TileID.Larva,
        TileID.BeeHive,
        TileID.AntlionLarva,
        TileID.Pots,
        TileID.ShadowOrbs,
        TileID.DemonAltar,
        TileID.PlanteraBulb,
        TileID.Boulder,
        TileID.BouncyBoulder,
        TileID.LifeCrystalBoulder,
        TileID.RollingCactus,
        TileID.BreakableIce,
        TileID.CrackedBlueDungeonBrick,
        TileID.CrackedGreenDungeonBrick,
        TileID.CrackedPinkDungeonBrick,
        TileID.SmallPiles,
        TileID.LargePiles,
        TileID.LargePiles2,
        TileID.Stalactite
    };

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
        _hookCanDropField = null;
        _modTileDropSafetyCache.Clear();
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

        try
        {
            _hookCanDropField = typeof(TileLoader).GetField(
                "HookCanDrop",
                BindingFlags.Static | BindingFlags.NonPublic);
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
        for (int i = 0; i < BossDiscovery.Stages.Count; i++)
        {
            if (BossDiscovery.Stages[i].IsDowned())
                h = unchecked(h * 31 + i + 7);
        }
        h ^= unchecked(Main.worldID * 397);
        return h;
    }

    private static bool IsWorldMutatingTileDropCall(MethodBase target)
    {
        string typeName = target.DeclaringType?.Name;
        string name = target.Name;
        if (string.IsNullOrEmpty(typeName) || string.IsNullOrEmpty(name))
            return false;

        return (typeName == "Projectile" && (name == "NewProjectile" || name == "NewProjectileDirect")) ||
               (typeName == "NPC" && (name == "NewNPC" || name == "NewNPCDirect")) ||
               (typeName == "Gore" && (name == "NewGore" || name == "NewGoreDirect" || name == "NewGorePerfect")) ||
               (typeName == "Item" && name == "NewItem") ||
               (typeName == "WorldGen" && (name == "KillTile" || name == "PlaceTile" || name == "KillWall")) ||
               (typeName == "SoundEngine" && name == "PlaySound");
    }

    private static bool IsModTileGetItemDropsSafeToInvoke(ModTile mt)
    {
        if (mt == null) return false;
        Type tileType = mt.GetType();
        if (_modTileDropSafetyCache.TryGetValue(tileType, out bool safe))
            return safe;

        try
        {
            MethodInfo mi = tileType.GetMethod("GetItemDrops", BindingFlags.Instance | BindingFlags.Public);
            safe = mi == null || mi.DeclaringType == typeof(ModTile) ||
                   !IlCfgEngine.MethodInvokesAny(mi, IsWorldMutatingTileDropCall, inspectIteratorStateMachine: true);
        }
        catch
        {
            safe = false;
        }

        _modTileDropSafetyCache[tileType] = safe;
        return safe;
    }

    private static bool TryGetTileObjectInfo(
        ushort type,
        Tile t,
        Dictionary<ushort, TileObjectData> baseObjectDataByTile,
        out int style,
        out int cellsPerObject,
        out bool isTopLeft)
    {
        style = 0;
        cellsPerObject = 1;
        isTopLeft = true;

        try
        {
            if (!baseObjectDataByTile.TryGetValue(type, out TileObjectData baseData))
            {
                baseData = TileObjectData.GetTileData(type, 0);
                baseObjectDataByTile[type] = baseData;
            }

            if (baseData == null)
                return false;

            int rawStyle = 0;
            int rawAlternate = 0;
            TileObjectData.GetTileInfo(t, ref rawStyle, ref rawAlternate);
            style = Math.Max(0, rawStyle);
            int alternate = Math.Max(0, rawAlternate);
            TileObjectData styleData = (style > 0 || alternate > 0)
                ? (TileObjectData.GetTileData(type, style, alternate) ?? baseData)
                : baseData;

            cellsPerObject = Math.Max(1, styleData.Width * styleData.Height);
            int fullW = styleData.CoordinateFullWidth;
            int fullH = styleData.CoordinateFullHeight;
            if (fullW > 0 && fullH > 0)
                isTopLeft = (t.TileFrameX % fullW) == 0 && (t.TileFrameY % fullH) == 0;
            return true;
        }
        catch
        {
            baseObjectDataByTile[type] = null;
            return false;
        }
    }

    private static bool CanTileDropReadOnly(int x, int y, ushort type)
    {
        if (type >= TileID.Count)
        {
            try
            {
                ModTile mt = TileLoader.GetTile(type);
                if (mt != null && !mt.CanDrop(x, y))
                    return false;
            }
            catch { }
        }

        if (_hookCanDropField != null)
        {
            try
            {
                if (_hookCanDropField.GetValue(null) is Func<int, int, int, bool>[] hooks)
                {
                    for (int i = 0; i < hooks.Length; i++)
                    {
                        if (hooks[i] != null && !hooks[i](x, y, type))
                            return false;
                    }
                }
            }
            catch { }
        }

        return true;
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

        // Scan Main.tile once for accessible (tileType, style/frameBucket) samples and cell counts.
        var keyCounts = new Dictionary<long, int>(2048);
        var variantCountByTile = new Dictionary<ushort, int>(256);
        var baseObjectDataByTile = new Dictionary<ushort, TileObjectData>(256);
        var repByKey = new Dictionary<long, TileRepresentative>(1024);
        var representatives = new List<TileRepresentative>(1024);

        int maxX = Math.Min(Main.maxTilesX, Main.tile.Width) - 5;
        int maxY = Math.Min(Main.maxTilesY, Main.tile.Height) - 5;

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

                // Skip locked world chests (Shadow Chests, Dungeon/Biome Chests) so their chest item
                // does not leak as a harvestable world tile before they can be unlocked.
                if (type < TileID.Sets.BasicChest.Length && TileID.Sets.BasicChest[type])
                {
                    try
                    {
                        if (Chest.IsLocked(x, y))
                            continue;
                    }
                    catch { }
                }

                // Standard solid non-frame-important tiles (dirt, stone, ores, wood) only need 1 sample per tileType.
                // Tree trunks determine their wood type from the soil/grass tile underneath, so key them by (type, groundTileType).
                // TileObjectData tiles (multi-tiles, furniture, bars, banners, modded machines) are keyed by (type, style)
                // so multi-tile cells collapse into accurate object counts instead of multiplying by Width * Height.
                bool isTree = type < TileID.Sets.IsATreeTrunk.Length && TileID.Sets.IsATreeTrunk[type];
                bool frameImportant = type < Main.tileFrameImportant.Length && Main.tileFrameImportant[type];
                long key;
                int cellsPerObject = 1;
                bool hasObjectData = false;
                bool isTopLeft = true;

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
                    if (TryGetTileObjectInfo(type, t, baseObjectDataByTile, out int style, out cellsPerObject, out isTopLeft))
                    {
                        hasObjectData = true;
                        key = ((long)type << 32) | 0x8000_0000L | (uint)(style & 0x7FFF_FFFF);
                    }
                    else
                    {
                        int fx = t.TileFrameX / 18;
                        int fy = t.TileFrameY / 18;
                        key = ((long)type << 32) | ((uint)(ushort)fx << 16) | (ushort)fy;
                    }
                }

                if (keyCounts.TryGetValue(key, out int existingCnt))
                {
                    if (existingCnt < 100000) keyCounts[key] = existingCnt + 1;
                    // Prefer the multi-tile top-left origin cell as the drop/CanDrop query coordinate.
                    if (isTopLeft && repByKey.TryGetValue(key, out TileRepresentative existingRep) && !existingRep.IsTopLeft)
                    {
                        existingRep.X = x;
                        existingRep.Y = y;
                        existingRep.IsTopLeft = true;
                    }
                    continue;
                }

                keyCounts[key] = 1;

                if (frameImportant && !isTree)
                {
                    variantCountByTile.TryGetValue(type, out int vc);
                    int variantCap = hasObjectData ? 512 : 96;
                    if (vc >= variantCap) continue;
                    variantCountByTile[type] = vc + 1;
                }

                var rep = new TileRepresentative
                {
                    X = x,
                    Y = y,
                    TileType = type,
                    Key = key,
                    CellsPerObject = cellsPerObject,
                    HasObjectData = hasObjectData,
                    IsTopLeft = isTopLeft
                };
                repByKey[key] = rep;
                representatives.Add(rep);
            }
        }

        // Resolve tile drops via official WorldGen + TileLoader APIs
        var nonMetalBarTileItems = new HashSet<int>();
        var dropStacksPerObject = new Dictionary<int, int>(4);

        foreach (TileRepresentative rep in representatives)
        {
            int x = rep.X;
            int y = rep.Y;
            ushort type = rep.TileType;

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

            // Respect ModTile.CanDrop and GlobalTile.CanDrop without triggering GlobalTile.Drop side effects.
            if (!CanTileDropReadOnly(x, y, type))
                continue;

            Tile tileCache = Main.tile[x, y];
            int rawCellCount = keyCounts.TryGetValue(rep.Key, out int kc) ? kc : 1;
            int objectCount = ProgressionRules.ComputeMultiTileObjectCount(rawCellCount, rep.CellsPerObject);
            bool isMetalBar = type == TileID.MetalBars;
            dropStacksPerObject.Clear();

            void AddDropStack(int itemId, int stack)
            {
                if (itemId <= 0 || itemId >= ItemLoader.ItemCount) return;
                int add = Math.Max(1, stack);
                dropStacksPerObject.TryGetValue(itemId, out int prev);
                dropStacksPerObject[itemId] = Math.Min(100000, prev + add);
            }

            if (type >= TileID.Count)
            {
                // ModTile.GetItemDrops is tModLoader's authoritative drop API for modded tiles:
                // un-overridden ModTiles automatically delegate to TileLoader.GetItemDropFromTypeAndStyle,
                // while ModTiles that override GetItemDrops (e.g. Calamity Hostile Turrets dropping scrap
                // instead of the turret item, or ambient tiles yielding nothing) must never be bypassed.
                try
                {
                    ModTile mt = TileLoader.GetTile(type);
                    if (IsModTileGetItemDropsSafeToInvoke(mt))
                    {
                        IEnumerable<Item> modDrops = mt.GetItemDrops(x, y);
                        if (modDrops != null)
                        {
                            foreach (Item it in modDrops)
                            {
                                if (it != null && !it.IsAir && it.type > ItemID.None)
                                    AddDropStack(it.type, it.stack);
                            }
                        }
                    }
                }
                catch { }
            }
            else
            {
                if (_killTileGetItemDrops != null && !VanillaKillTileSideEffectTiles.Contains(type))
                {
                    try
                    {
                        _killTileGetItemDrops(
                            x, y, tileCache,
                            out int dropItem, out int dropItemStack,
                            out int secondaryItem, out int secondaryItemStack,
                            includeLargeObjectDrops: true);

                        if (dropItem > 0) AddDropStack(dropItem, dropItemStack);
                        if (secondaryItem > 0) AddDropStack(secondaryItem, secondaryItemStack);
                    }
                    catch { }
                }

                // Vanilla TileObjectData objects handled by WorldGen.Check* instead of KillTile_GetItemDrops
                // (such as MetalBars, Paintings, Banners, and side-effect-skipped switches/trees) fall back
                // to TileLoader.GetItemDropFromTypeAndStyle ONLY when KillTile_GetItemDrops yielded nothing
                // and the tile is not a vanilla non-self-dropping hazard or rubble object.
                if (dropStacksPerObject.Count == 0 && rep.HasObjectData && !VanillaNonSelfDroppingTiles.Contains(type))
                {
                    try
                    {
                        int style = Math.Max(0, TileObjectData.GetTileStyle(tileCache));
                        int simpleDrop = TileLoader.GetItemDropFromTypeAndStyle(type, style);
                        if (simpleDrop > 0)
                            AddDropStack(simpleDrop, 1);
                    }
                    catch { }
                }
            }

            foreach (var kv in dropStacksPerObject)
            {
                int totalItems = (int)Math.Min(100000L, (long)objectCount * kv.Value);
                RecordTileDrop(kv.Key, reqPick, totalItems, isMetalBar, nonMetalBarTileItems);
            }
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
                    if (it != null && !it.IsAir && it.type > ItemID.None)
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
