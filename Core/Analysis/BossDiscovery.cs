using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;

namespace ProgressionHelper.Core;

public enum StageKind
{
    Start,
    Boss,
    Miniboss,
    Event
}

public sealed class StageEntry
{
    public string Key { get; init; } = "";
    public string Slug { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string ModSource { get; init; } = "Terraria";
    public float Progression { get; init; }
    public StageKind Kind { get; init; }
    public Func<bool> DownedFunc { get; init; } = () => false;
    public List<int> NpcIds { get; init; } = new();
    public List<int> SpawnItems { get; init; } = new();
    public List<int> LootItems { get; init; } = new();
    public List<int> CollectibleItems { get; init; } = new();
    public int TreasureBagId { get; init; }
    public int RelicId { get; init; }
    public int IconItemFallback { get; set; }
    public Func<Texture2D> CustomHeadIconFunc { get; set; }
    private Texture2D _cachedHeadTexture;
    private bool _headTextureResolved;

    public bool IsDowned()
    {
        if (Kind == StageKind.Start)
            return true;
        try { return DownedFunc != null && DownedFunc(); }
        catch { return false; }
    }

    public Texture2D TryGetHeadTexture()
    {
        if (_headTextureResolved)
            return _cachedHeadTexture;

        if (Kind == StageKind.Start)
        {
            int guideHead = NPC.TypeToDefaultHeadIndex(NPCID.Guide);
            if (guideHead > 0 && guideHead < TextureAssets.NpcHead.Length)
            {
                Asset<Texture2D> guideAsset = TextureAssets.NpcHead[guideHead];
                if (guideAsset != null && !guideAsset.IsLoaded)
                    return null;
                if (guideAsset?.Value != null)
                {
                    _cachedHeadTexture = guideAsset.Value;
                    _headTextureResolved = true;
                    return _cachedHeadTexture;
                }
            }
        }

        if (CustomHeadIconFunc != null)
        {
            try
            {
                Texture2D custom = CustomHeadIconFunc();
                if (custom != null)
                {
                    _cachedHeadTexture = custom;
                    _headTextureResolved = true;
                    return _cachedHeadTexture;
                }
            }
            catch { }
        }

        bool anyUnloadedAsset = false;
        foreach (int npcId in NpcIds)
        {
            if (npcId <= 0 || npcId >= NPCLoader.NPCCount)
                continue;

            int bossHead = ContentSamples.NpcsByNetId != null && ContentSamples.NpcsByNetId.TryGetValue(npcId, out NPC sampleNpc)
                ? sampleNpc.GetBossHeadTextureIndex()
                : -1;
            if (bossHead >= 0 && bossHead < TextureAssets.NpcHeadBoss.Length)
            {
                Asset<Texture2D> asset = TextureAssets.NpcHeadBoss[bossHead];
                if (asset != null && !asset.IsLoaded)
                {
                    anyUnloadedAsset = true;
                    continue;
                }
                if (asset?.Value != null)
                {
                    _cachedHeadTexture = asset.Value;
                    _headTextureResolved = true;
                    return _cachedHeadTexture;
                }
            }
        }

        if (!anyUnloadedAsset)
            _headTextureResolved = true;

        return null;
    }
}

public static class BossDiscovery
{
    public static List<StageEntry> Stages { get; } = new();
    public static Dictionary<string, StageEntry> ByKey { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static Dictionary<string, StageEntry> BySlug { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static bool UsedBossChecklist { get; private set; }

    public static void Unload()
    {
        Stages.Clear();
        ByKey.Clear();
        BySlug.Clear();
        UsedBossChecklist = false;
    }

    // Called during PostAddRecipes after every mod has finished PostSetupContent and BossChecklist
    // has finalized SortedEntries in AddRecipes, so mods sorting after ProgressionHelper (such as ThoriumMod) are included.
    public static void FinalizeDiscovery(Mod mod)
    {
        Stages.Clear();
        ByKey.Clear();
        BySlug.Clear();
        UsedBossChecklist = false;

        AddStage(new StageEntry
        {
            Key = "start",
            Slug = "start",
            DisplayName = "Start / Pre-Boss",
            ModSource = "Terraria",
            Progression = 0f,
            Kind = StageKind.Start,
            DownedFunc = () => true,
            IconItemFallback = ItemID.Wood
        });

        Dictionary<string, Dictionary<string, object>> bossDict = null;
        if (ModLoader.TryGetMod("BossChecklist", out Mod bossChecklist))
        {
            try
            {
                if (bossChecklist.Call("GetBossInfoDictionary", mod, "1.6") is Dictionary<string, Dictionary<string, object>> dict)
                    bossDict = dict;
            }
            catch (Exception ex)
            {
                mod.Logger.Warn($"[ProgressionHelper] BossChecklist query failed: {ex.Message}");
            }
        }

        var customHeads = TryReadBossChecklistHeadIcons(mod);

        if (bossDict != null && bossDict.Count > 0)
        {
            UsedBossChecklist = true;
            foreach (var kv in bossDict)
            {
                string key = kv.Key;
                var info = kv.Value;
                if (info == null) continue;

                string displayName = ExtractText(info, "displayName", key);
                string modSource = ExtractText(info, "modSource", "Terraria");
                float prog = ExtractFloat(info, "progression", 1f);
                bool isBoss = ExtractBool(info, "isBoss");
                bool isMiniboss = ExtractBool(info, "isMiniboss");
                bool isEvent = ExtractBool(info, "isEvent");
                Func<bool> downed = info.TryGetValue("downed", out object dObj) && dObj is Func<bool> fn
                    ? fn : () => false;

                StageKind kind = isBoss ? StageKind.Boss
                    : isMiniboss ? StageKind.Miniboss
                    : isEvent ? StageKind.Event
                    : StageKind.Boss;

                int bagId = ExtractInt(info, "treasureBag");
                int relicId = ExtractInt(info, "relic");
                List<int> spawns = ExtractIntList(info, "spawnItems");
                if (spawns.Count == 0) spawns = ExtractIntList(info, "spawnItem");
                List<int> loot = ExtractIntList(info, "loot");
                List<int> collectibles = ExtractIntList(info, "collectibles");

                if (bagId > 0 && !loot.Contains(bagId)) loot.Add(bagId);
                if (relicId > 0 && !collectibles.Contains(relicId)) collectibles.Add(relicId);

                var entry = new StageEntry
                {
                    Key = key,
                    Slug = NormalizeSlug(displayName),
                    DisplayName = displayName,
                    ModSource = modSource,
                    Progression = prog,
                    Kind = kind,
                    DownedFunc = downed,
                    NpcIds = ExtractIntList(info, "npcIDs"),
                    SpawnItems = spawns,
                    LootItems = loot,
                    CollectibleItems = collectibles,
                    TreasureBagId = bagId,
                    RelicId = relicId,
                    CustomHeadIconFunc = customHeads.TryGetValue(key, out var headFn) ? headFn : null
                };
                AddStage(entry);
            }
        }
        else
        {
            LoadVanillaFallback();
        }

        Stages.Sort((a, b) =>
        {
            int cmp = a.Progression.CompareTo(b.Progression);
            if (cmp != 0) return cmp;
            return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
        });

        foreach (StageEntry s in Stages)
        {
            if (s.IconItemFallback <= 0)
            {
                s.IconItemFallback = s.TreasureBagId > 0 ? s.TreasureBagId
                    : s.RelicId > 0 ? s.RelicId
                    : s.SpawnItems.FirstOrDefault(id => id > 0) is int sp && sp > 0 ? sp
                    : s.LootItems.FirstOrDefault(id => id > 0);
            }
        }
    }

    private static Dictionary<string, Func<Texture2D>> TryReadBossChecklistHeadIcons(Mod mod)
    {
        var map = new Dictionary<string, Func<Texture2D>>(StringComparer.OrdinalIgnoreCase);
        if (!ModLoader.TryGetMod("BossChecklist", out Mod bc)) return map;

        try
        {
            Type bcType = bc.GetType();
            FieldInfo trackerField = bcType.GetField("bossTracker", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            object tracker = trackerField?.GetValue(null);
            if (tracker == null) return map;

            FieldInfo sortedField = tracker.GetType().GetField("SortedEntries", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (sortedField?.GetValue(tracker) is not IEnumerable entries) return map;

            foreach (object e in entries)
            {
                if (e == null) continue;
                Type et = e.GetType();
                string key = et.GetProperty("Key", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(e) as string;
                if (string.IsNullOrWhiteSpace(key)) continue;

                FieldInfo headsField = et.GetField("headIconTextures", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (headsField?.GetValue(e) is Func<List<Asset<Texture2D>>> headListFn)
                {
                    map[key] = () =>
                    {
                        var list = headListFn();
                        return list?.FirstOrDefault(a => a?.Value != null)?.Value;
                    };
                }
            }
        }
        catch (Exception ex)
        {
            mod.Logger.Debug($"[ProgressionHelper] BossChecklist head icon reflection skipped: {ex.Message}");
        }

        return map;
    }

    private static void LoadVanillaFallback()
    {
        void AddV(string key, string name, float prog, StageKind kind, Func<bool> downed, int bagId, params int[] npcIds)
        {
            var loot = new List<int>();
            if (bagId > 0) loot.Add(bagId);
            AddStage(new StageEntry
            {
                Key = key,
                Slug = NormalizeSlug(name),
                DisplayName = name,
                ModSource = "Terraria",
                Progression = prog,
                Kind = kind,
                DownedFunc = downed,
                TreasureBagId = bagId,
                LootItems = loot,
                NpcIds = npcIds != null ? npcIds.Where(id => id > 0).ToList() : new List<int>()
            });
        }

        AddV("Terraria KingSlime", "King Slime", 1f, StageKind.Boss, () => NPC.downedSlimeKing, ItemID.KingSlimeBossBag,
            NPCID.KingSlime);
        AddV("Terraria EyeofCthulhu", "Eye of Cthulhu", 2f, StageKind.Boss, () => NPC.downedBoss1, ItemID.EyeOfCthulhuBossBag,
            NPCID.EyeofCthulhu, NPCID.ServantofCthulhu);
        AddV("Terraria EaterofWorlds", "Eater of Worlds", 3f, StageKind.Boss, () => NPC.downedBoss2, ItemID.EaterOfWorldsBossBag,
            NPCID.EaterofWorldsHead, NPCID.EaterofWorldsBody, NPCID.EaterofWorldsTail);
        AddV("Terraria BrainofCthulhu", "Brain of Cthulhu", 3f, StageKind.Boss, () => NPC.downedBoss2, ItemID.BrainOfCthulhuBossBag,
            NPCID.BrainofCthulhu, NPCID.Creeper);
        AddV("Terraria GoblinArmy", "Goblin Army", 3.33f, StageKind.Event, () => NPC.downedGoblins, 0,
            NPCID.GoblinPeon, NPCID.GoblinThief, NPCID.GoblinWarrior, NPCID.GoblinSorcerer, NPCID.GoblinArcher, NPCID.GoblinSummoner);
        AddV("Terraria OldOnesArmy", "Old One's Army", 3.66f, StageKind.Event, () => Terraria.GameContent.Events.DD2Event.DownedInvasionAnyDifficulty, 0,
            NPCID.DD2GoblinT1, NPCID.DD2GoblinT2, NPCID.DD2GoblinT3, NPCID.DD2GoblinBomberT1, NPCID.DD2GoblinBomberT2, NPCID.DD2GoblinBomberT3,
            NPCID.DD2JavelinstT1, NPCID.DD2JavelinstT2, NPCID.DD2JavelinstT3, NPCID.DD2WyvernT1, NPCID.DD2WyvernT2, NPCID.DD2WyvernT3,
            NPCID.DD2SkeletonT1, NPCID.DD2SkeletonT3, NPCID.DD2DarkMageT1, NPCID.DD2DarkMageT3, NPCID.DD2WitherBeastT2, NPCID.DD2WitherBeastT3,
            NPCID.DD2KoboldWalkerT2, NPCID.DD2KoboldWalkerT3, NPCID.DD2KoboldFlyerT2, NPCID.DD2KoboldFlyerT3, NPCID.DD2DrakinT2, NPCID.DD2DrakinT3,
            NPCID.DD2LightningBugT3, NPCID.DD2OgreT2, NPCID.DD2OgreT3, NPCID.DD2Betsy);
        AddV("Terraria QueenBee", "Queen Bee", 4f, StageKind.Boss, () => NPC.downedQueenBee, ItemID.QueenBeeBossBag,
            NPCID.QueenBee);
        AddV("Terraria Skeletron", "Skeletron", 5f, StageKind.Boss, () => NPC.downedBoss3, ItemID.SkeletronBossBag,
            NPCID.SkeletronHead, NPCID.SkeletronHand);
        AddV("Terraria Deerclops", "Deerclops", 6f, StageKind.Boss, () => NPC.downedDeerclops, ItemID.DeerclopsBossBag,
            NPCID.Deerclops);
        AddV("Terraria WallofFlesh", "Wall of Flesh", 7f, StageKind.Boss, () => Main.hardMode, ItemID.WallOfFleshBossBag,
            NPCID.WallofFlesh, NPCID.WallofFleshEye, NPCID.TheHungry, NPCID.TheHungryII, NPCID.LeechHead);
        AddV("Terraria FrostLegion", "Frost Legion", 7.33f, StageKind.Event, () => NPC.downedFrost, 0,
            NPCID.MisterStabby, NPCID.SnowmanGangsta, NPCID.SnowBalla);
        AddV("Terraria PirateInvasion", "Pirate Invasion", 7.66f, StageKind.Event, () => NPC.downedPirates, 0,
            NPCID.PirateDeckhand, NPCID.PirateCorsair, NPCID.PirateDeadeye, NPCID.PirateCrossbower, NPCID.PirateCaptain, NPCID.Parrot, NPCID.PirateShip);
        AddV("Terraria QueenSlime", "Queen Slime", 8f, StageKind.Boss, () => NPC.downedQueenSlime, ItemID.QueenSlimeBossBag,
            NPCID.QueenSlimeBoss);
        AddV("Terraria TheTwins", "The Twins", 9f, StageKind.Boss, () => NPC.downedMechBoss2, ItemID.TwinsBossBag,
            NPCID.Retinazer, NPCID.Spazmatism);
        AddV("Terraria TheDestroyer", "The Destroyer", 10f, StageKind.Boss, () => NPC.downedMechBoss1, ItemID.DestroyerBossBag,
            NPCID.TheDestroyer, NPCID.TheDestroyerBody, NPCID.TheDestroyerTail, NPCID.Probe);
        AddV("Terraria SkeletronPrime", "Skeletron Prime", 11f, StageKind.Boss, () => NPC.downedMechBoss3, ItemID.SkeletronPrimeBossBag,
            NPCID.SkeletronPrime, NPCID.PrimeCannon, NPCID.PrimeSaw, NPCID.PrimeVice, NPCID.PrimeLaser);
        AddV("Terraria Plantera", "Plantera", 12f, StageKind.Boss, () => NPC.downedPlantBoss, ItemID.PlanteraBossBag,
            NPCID.Plantera, NPCID.PlanterasHook, NPCID.PlanterasTentacle);
        AddV("Terraria Golem", "Golem", 13f, StageKind.Boss, () => NPC.downedGolemBoss, ItemID.GolemBossBag,
            NPCID.Golem, NPCID.GolemHead, NPCID.GolemHeadFree, NPCID.GolemFistLeft, NPCID.GolemFistRight);
        AddV("Terraria PumpkinMoon", "Pumpkin Moon", 13.25f, StageKind.Event, () => NPC.downedHalloweenKing || NPC.downedHalloweenTree, 0,
            NPCID.Scarecrow1, NPCID.Scarecrow2, NPCID.Scarecrow3, NPCID.Scarecrow4, NPCID.Scarecrow5,
            NPCID.Scarecrow6, NPCID.Scarecrow7, NPCID.Scarecrow8, NPCID.Scarecrow9, NPCID.Scarecrow10,
            NPCID.Splinterling, NPCID.Hellhound, NPCID.Poltergeist, NPCID.HeadlessHorseman, NPCID.MourningWood, NPCID.Pumpking);
        AddV("Terraria FrostMoon", "Frost Moon", 13.5f, StageKind.Event, () => NPC.downedChristmasIceQueen || NPC.downedChristmasTree, 0,
            NPCID.PresentMimic, NPCID.Flocko, NPCID.GingerbreadMan, NPCID.ZombieElf, NPCID.ZombieElfBeard, NPCID.ZombieElfGirl,
            NPCID.ElfArcher, NPCID.Nutcracker, NPCID.NutcrackerSpinning, NPCID.Yeti, NPCID.ElfCopter, NPCID.Krampus,
            NPCID.Everscream, NPCID.SantaNK1, NPCID.IceQueen);
        AddV("Terraria MartianMadness", "Martian Madness", 13.75f, StageKind.Event, () => NPC.downedMartians, 0,
            NPCID.BrainScrambler, NPCID.RayGunner, NPCID.MartianOfficer, NPCID.ForceBubble, NPCID.GrayGrunt,
            NPCID.MartianEngineer, NPCID.MartianTurret, NPCID.MartianDrone, NPCID.GigaZapper, NPCID.ScutlixRider, NPCID.Scutlix, NPCID.MartianSaucerCore);
        AddV("Terraria DukeFishron", "Duke Fishron", 14f, StageKind.Boss, () => NPC.downedFishron, ItemID.FishronBossBag,
            NPCID.DukeFishron, NPCID.Sharkron, NPCID.Sharkron2);
        AddV("Terraria EmpressOfLight", "Empress of Light", 15f, StageKind.Boss, () => NPC.downedEmpressOfLight, ItemID.FairyQueenBossBag,
            NPCID.HallowBoss);
        AddV("Terraria LunaticCultist", "Lunatic Cultist", 16f, StageKind.Boss, () => NPC.downedAncientCultist, ItemID.CultistBossBag,
            NPCID.CultistBoss);
        AddV("Terraria MoonLord", "Moon Lord", 18f, StageKind.Boss, () => NPC.downedMoonlord, ItemID.MoonLordBossBag,
            NPCID.MoonLordCore, NPCID.MoonLordHand, NPCID.MoonLordHead, NPCID.MoonLordFreeEye);
    }

    private static void AddStage(StageEntry entry)
    {
        Stages.Add(entry);
        ByKey[entry.Key] = entry;
        if (!string.IsNullOrEmpty(entry.Slug) && !BySlug.ContainsKey(entry.Slug))
            BySlug[entry.Slug] = entry;

        int sp = entry.Key.IndexOf(' ');
        if (sp > 0 && sp + 1 < entry.Key.Length)
        {
            string suffixSlug = NormalizeSlug(entry.Key[(sp + 1)..]);
            if (!string.IsNullOrEmpty(suffixSlug) && !BySlug.ContainsKey(suffixSlug))
                BySlug[suffixSlug] = entry;
        }
    }

    public static StageEntry ResolveStage(string keyOrSlug)
    {
        if (string.IsNullOrWhiteSpace(keyOrSlug))
            return Stages.FirstOrDefault();

        if (ByKey.TryGetValue(keyOrSlug, out StageEntry exact))
            return exact;

        string slug = NormalizeSlug(keyOrSlug);
        if (string.IsNullOrEmpty(slug))
            return null;

        if (BySlug.TryGetValue(slug, out StageEntry bySlug))
            return bySlug;

        if (slug.Equals("world-evil", StringComparison.OrdinalIgnoreCase) &&
            (BySlug.TryGetValue("eater-of-worlds", out StageEntry evilEow) || BySlug.TryGetValue("brain-of-cthulhu", out evilEow)))
            return evilEow;

        // Match slugs that omit a leading "the-" article (for example "destroyer" -> "the-destroyer").
        string stripped = slug.StartsWith("the-", StringComparison.OrdinalIgnoreCase) ? slug[4..] : slug;
        if (!string.IsNullOrEmpty(stripped))
        {
            if (BySlug.TryGetValue("the-" + stripped, out StageEntry withArticle))
                return withArticle;
            if (BySlug.TryGetValue(stripped, out StageEntry withoutArticle))
                return withoutArticle;

            foreach (StageEntry s in Stages)
            {
                if (!string.IsNullOrEmpty(s.Slug) &&
                    (s.Slug.Contains(stripped, StringComparison.OrdinalIgnoreCase) ||
                     stripped.Contains(s.Slug, StringComparison.OrdinalIgnoreCase)))
                    return s;
            }
        }

        return null;
    }

    public static float GetCurrentWorldProgression()
    {
        // Only main bosses advance the world progression tier; optional events (Goblin Army, Blood Moon, etc.)
        // should never push world progression past undefeated main bosses.
        float max = 0f;
        foreach (StageEntry s in Stages)
            if ((s.Kind == StageKind.Boss || s.Kind == StageKind.Start) && s.IsDowned() && s.Progression > max)
                max = s.Progression;
        return max;
    }

    public static StageEntry GetLatestDownedStage()
    {
        StageEntry latest = Stages.FirstOrDefault();
        foreach (StageEntry s in Stages)
            if ((s.Kind == StageKind.Boss || s.Kind == StageKind.Start) && s.IsDowned() &&
                (latest == null || s.Progression >= latest.Progression))
                latest = s;
        return latest;
    }

    public static string NormalizeSlug(string text) => ProgressionRules.NormalizeSlug(text);

    private static string ExtractText(Dictionary<string, object> info, string key, string fallback)
    {
        if (!info.TryGetValue(key, out object val) || val == null) return fallback;
        if (val is LocalizedText lt) return lt.Value;
        return val.ToString() ?? fallback;
    }

    private static float ExtractFloat(Dictionary<string, object> info, string key, float fallback)
    {
        if (!info.TryGetValue(key, out object val) || val == null) return fallback;
        try { return Convert.ToSingle(val); } catch { return fallback; }
    }

    private static int ExtractInt(Dictionary<string, object> info, string key)
    {
        if (!info.TryGetValue(key, out object val) || val == null) return 0;
        try { return Convert.ToInt32(val); } catch { return 0; }
    }

    private static bool ExtractBool(Dictionary<string, object> info, string key) =>
        info.TryGetValue(key, out object val) && val is bool b && b;

    private static List<int> ExtractIntList(Dictionary<string, object> info, string key)
    {
        var list = new List<int>();
        if (!info.TryGetValue(key, out object val) || val == null) return list;
        if (val is int single && single > 0) { list.Add(single); return list; }
        if (val is IEnumerable<int> en)
            foreach (int id in en) if (id > 0) list.Add(id);
        return list;
    }
}
