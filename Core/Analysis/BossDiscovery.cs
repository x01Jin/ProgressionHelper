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

    public bool IsDowned()
    {
        if (Kind == StageKind.Start)
            return true;
        try { return DownedFunc != null && DownedFunc(); }
        catch { return false; }
    }

    public Texture2D TryGetHeadTexture()
    {
        if (Kind == StageKind.Start)
        {
            int guideHead = NPC.TypeToDefaultHeadIndex(NPCID.Guide);
            if (guideHead > 0 && guideHead < TextureAssets.NpcHead.Length)
                return TextureAssets.NpcHead[guideHead].Value;
        }

        if (CustomHeadIconFunc != null)
        {
            try
            {
                Texture2D custom = CustomHeadIconFunc();
                if (custom != null) return custom;
            }
            catch { }
        }

        foreach (int npcId in NpcIds)
        {
            if (npcId <= 0 || npcId >= NPCLoader.NPCCount)
                continue;

            int bossHead = ContentSamples.NpcsByNetId != null && ContentSamples.NpcsByNetId.TryGetValue(npcId, out NPC sampleNpc)
                ? sampleNpc.GetBossHeadTextureIndex()
                : -1;
            if (bossHead > 0 && bossHead < TextureAssets.NpcHeadBoss.Length)
            {
                Asset<Texture2D> asset = TextureAssets.NpcHeadBoss[bossHead];
                if (asset?.Value != null)
                    return asset.Value;
            }
        }

        return null;
    }
}

public static class BossDiscovery
{
    public static List<StageEntry> Stages { get; } = new();
    public static Dictionary<string, StageEntry> ByKey { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static Dictionary<string, StageEntry> BySlug { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static bool UsedBossChecklist { get; private set; }

    private static Dictionary<string, Dictionary<string, object>> _bossChecklistDict;

    public static void Unload()
    {
        Stages.Clear();
        ByKey.Clear();
        BySlug.Clear();
        _bossChecklistDict = null;
        UsedBossChecklist = false;
    }

    /// <summary>
    /// Phase 1 (PostSetupContent): Register with BossChecklist BEFORE AddRecipes so BossChecklist populates the dictionary for us.
    /// </summary>
    public static void RegisterWithBossChecklist(Mod mod)
    {
        _bossChecklistDict = null;
        if (!ModLoader.TryGetMod("BossChecklist", out Mod bossChecklist))
            return;

        try
        {
            object raw = bossChecklist.Call("GetBossInfoDictionary", mod, new Version(1, 6));
            if (raw is Dictionary<string, Dictionary<string, object>> dict)
                _bossChecklistDict = dict;
        }
        catch (Exception ex)
        {
            mod.Logger.Warn($"[ProgressionHelper] BossChecklist registration failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Phase 2 (PostAddRecipes): Read the now-populated BossChecklist dictionary + custom head icons.
    /// </summary>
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

        var customHeads = TryReadBossChecklistHeadIcons(mod);

        if (_bossChecklistDict != null && _bossChecklistDict.Count > 0)
        {
            UsedBossChecklist = true;
            foreach (var kv in _bossChecklistDict)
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
        void AddV(string key, string name, float prog, StageKind kind, Func<bool> downed, int npcId)
        {
            AddStage(new StageEntry
            {
                Key = key,
                Slug = NormalizeSlug(name),
                DisplayName = name,
                ModSource = "Terraria",
                Progression = prog,
                Kind = kind,
                DownedFunc = downed,
                NpcIds = npcId > 0 ? new List<int> { npcId } : new List<int>()
            });
        }

        AddV("Terraria KingSlime", "King Slime", 1f, StageKind.Boss, () => NPC.downedSlimeKing, NPCID.KingSlime);
        AddV("Terraria EyeofCthulhu", "Eye of Cthulhu", 2f, StageKind.Boss, () => NPC.downedBoss1, NPCID.EyeofCthulhu);
        AddV("Terraria EaterOfWorlds", "Eater of Worlds / Brain of Cthulhu", 3f, StageKind.Boss, () => NPC.downedBoss2, NPCID.EaterofWorldsHead);
        AddV("Terraria QueenBee", "Queen Bee", 4f, StageKind.Boss, () => NPC.downedQueenBee, NPCID.QueenBee);
        AddV("Terraria Skeletron", "Skeletron", 5f, StageKind.Boss, () => NPC.downedBoss3, NPCID.SkeletronHead);
        AddV("Terraria Deerclops", "Deerclops", 6f, StageKind.Boss, () => NPC.downedDeerclops, NPCID.Deerclops);
        AddV("Terraria WallOfFlesh", "Wall of Flesh", 7f, StageKind.Boss, () => Main.hardMode, NPCID.WallofFlesh);
        AddV("Terraria QueenSlime", "Queen Slime", 8f, StageKind.Boss, () => NPC.downedQueenSlime, NPCID.QueenSlimeBoss);
        AddV("Terraria TheTwins", "The Twins", 9f, StageKind.Boss, () => NPC.downedMechBoss2, NPCID.Retinazer);
        AddV("Terraria TheDestroyer", "The Destroyer", 10f, StageKind.Boss, () => NPC.downedMechBoss1, NPCID.TheDestroyer);
        AddV("Terraria SkeletronPrime", "Skeletron Prime", 11f, StageKind.Boss, () => NPC.downedMechBoss3, NPCID.SkeletronPrime);
        AddV("Terraria Plantera", "Plantera", 12f, StageKind.Boss, () => NPC.downedPlantBoss, NPCID.Plantera);
        AddV("Terraria Golem", "Golem", 13f, StageKind.Boss, () => NPC.downedGolemBoss, NPCID.Golem);
        AddV("Terraria DukeFishron", "Duke Fishron", 14f, StageKind.Boss, () => NPC.downedFishron, NPCID.DukeFishron);
        AddV("Terraria EmpressOfLight", "Empress of Light", 15f, StageKind.Boss, () => NPC.downedEmpressOfLight, NPCID.HallowBoss);
        AddV("Terraria LunaticCultist", "Lunatic Cultist", 16f, StageKind.Boss, () => NPC.downedAncientCultist, NPCID.CultistBoss);
        AddV("Terraria MoonLord", "Moon Lord", 18f, StageKind.Boss, () => NPC.downedMoonlord, NPCID.MoonLordCore);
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
        if (BySlug.TryGetValue(slug, out StageEntry bySlug))
            return bySlug;

        string alias = slug switch
        {
            "world-evil" => "eater-of-worlds",
            "hive-mind-perforators" => "the-hive-mind",
            "slime-god" => "the-slime-god",
            "destroyer" => "the-destroyer",
            "twins" => "the-twins",
            "leviathan-anahita" => "anahita-and-leviathan",
            "plaguebringer-goliath" => "the-plaguebringer-goliath",
            "dragonfolly" => "the-dragonfolly",
            "providence" => "providence-the-profaned-goddess",
            "old-duke" => "the-old-duke",
            "devourer-of-gods" => "the-devourer-of-gods",
            "yharon" => "yharon-dragon-of-rebirth",
            "supreme-calamitas" => "supreme-witch-calamitas",
            _ => ""
        };
        if (!string.IsNullOrEmpty(alias) && BySlug.TryGetValue(alias, out StageEntry aliased))
            return aliased;

        foreach (StageEntry s in Stages)
        {
            if (s.Slug.Contains(slug, StringComparison.OrdinalIgnoreCase) ||
                slug.Contains(s.Slug, StringComparison.OrdinalIgnoreCase))
                return s;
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

    public static string NormalizeSlug(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder();
        bool prevDash = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsLetterOrDigit(c))
            {
                if (i > 0 && char.IsUpper(c) && char.IsLower(text[i - 1]) && !prevDash)
                    sb.Append('-');
                sb.Append(char.ToLowerInvariant(c));
                prevDash = false;
            }
            else if (!prevDash && sb.Length > 0)
            {
                sb.Append('-');
                prevDash = true;
            }
        }
        return sb.ToString().Trim('-');
    }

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
