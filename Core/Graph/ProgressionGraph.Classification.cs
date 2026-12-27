using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Terraria;
using Terraria.GameContent.Bestiary;
using Terraria.GameContent.ItemDropRules;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.UI;

namespace ProgressionHelper.Core;

public static partial class ProgressionGraph
{
    private static void PropagateArmorSetClasses()
    {
        var armorByMod = AllNodes
            .Where(n => n.Category == PlannerCategory.Armor && !n.IsVanity)
            .GroupBy(n => n.ModName, StringComparer.OrdinalIgnoreCase);

        foreach (var modGroup in armorByMod)
        {
            var heads = modGroup.Where(n => n.HeadSlot >= 0 && n.RelevantClasses.Count > 0).ToList();
            var bodies = modGroup.Where(n => n.BodySlot >= 0).ToList();
            var legs = modGroup.Where(n => n.LegSlot >= 0).ToList();
            if (heads.Count == 0 || (bodies.Count == 0 && legs.Count == 0)) continue;

            // Index bodies and legs by normalized set prefix for O(1) matching
            var bodyByPrefix = new Dictionary<string, List<ItemNode>>(StringComparer.OrdinalIgnoreCase);
            var legByPrefix = new Dictionary<string, List<ItemNode>>(StringComparer.OrdinalIgnoreCase);

            foreach (ItemNode b in bodies)
            {
                string p = ExtractArmorSetPrefix(b.DisplayName);
                if (string.IsNullOrEmpty(p)) continue;
                if (!bodyByPrefix.TryGetValue(p, out var bl)) bodyByPrefix[p] = bl = new List<ItemNode>();
                bl.Add(b);
            }
            foreach (ItemNode l in legs)
            {
                string p = ExtractArmorSetPrefix(l.DisplayName);
                if (string.IsNullOrEmpty(p)) continue;
                if (!legByPrefix.TryGetValue(p, out var ll)) legByPrefix[p] = ll = new List<ItemNode>();
                ll.Add(l);
            }

            foreach (ItemNode head in heads)
            {
                string headPrefix = ExtractArmorSetPrefix(head.DisplayName);
                string firstWord = head.DisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                bool matchedViaApi = false;

                // 1. Exact tModLoader ModItem.IsArmorSet check across candidate same-mod pieces
                ModItem headMi = ItemLoader.GetItem(head.ItemType);
                if (headMi != null && ContentSamples.ItemsByType != null &&
                    ContentSamples.ItemsByType.TryGetValue(head.ItemType, out Item headSample))
                {
                    var candBodies = bodies.Where(b =>
                        b.DisplayName.StartsWith(firstWord, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(headPrefix) && ExtractArmorSetPrefix(b.DisplayName).Equals(headPrefix, StringComparison.OrdinalIgnoreCase))).ToList();
                    var candLegs = legs.Where(l =>
                        l.DisplayName.StartsWith(firstWord, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(headPrefix) && ExtractArmorSetPrefix(l.DisplayName).Equals(headPrefix, StringComparison.OrdinalIgnoreCase))).ToList();

                    foreach (ItemNode b in candBodies)
                    {
                        if (!ContentSamples.ItemsByType.TryGetValue(b.ItemType, out Item bodySample)) continue;
                        foreach (ItemNode l in candLegs)
                        {
                            if (!ContentSamples.ItemsByType.TryGetValue(l.ItemType, out Item legSample)) continue;
                            try
                            {
                                if (headMi.IsArmorSet(headSample, bodySample, legSample))
                                {
                                    foreach (string cls in head.RelevantClasses)
                                    {
                                        b.RelevantClasses.Add(cls);
                                        l.RelevantClasses.Add(cls);
                                    }
                                    matchedViaApi = true;
                                }
                            }
                            catch { }
                        }
                    }
                }

                // 2. Fallback prefix matching (handles Vanilla sets like Hallowed, Cobalt, Titanium, etc.)
                if (!matchedViaApi)
                {
                    var prefixesToTry = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (!string.IsNullOrEmpty(headPrefix)) prefixesToTry.Add(headPrefix);
                    if (firstWord.Length >= 4) prefixesToTry.Add(firstWord);

                    foreach (string pref in prefixesToTry)
                    {
                        if (bodyByPrefix.TryGetValue(pref, out var bl))
                            foreach (ItemNode b in bl)
                                if (b.RelevantClasses.Count == 0 || b.RelevantClasses.Overlaps(head.RelevantClasses) || b.IsUniversalBenefit)
                                    foreach (string cls in head.RelevantClasses) b.RelevantClasses.Add(cls);

                        if (legByPrefix.TryGetValue(pref, out var ll))
                            foreach (ItemNode l in ll)
                                if (l.RelevantClasses.Count == 0 || l.RelevantClasses.Overlaps(head.RelevantClasses) || l.IsUniversalBenefit)
                                    foreach (string cls in head.RelevantClasses) l.RelevantClasses.Add(cls);
                    }
                }
            }
        }
    }

    private static readonly string[] ArmorSlotSuffixes =
    {
        "plate mail", "breastplate", "chestplate", "chainmail", "body armor", "scale mail", "scalemail",
        "headgear", "headpiece", "helmet", "helm", "hood", "mask", "hat", "cap", "visor", "crown", "cowl", "wig", "goggles", "horned",
        "greaves", "leggings", "cuisses", "overalls", "trousers", "sabatons", "pants", "boots", "shoes", "treads",
        "coat", "robe", "tunic", "shirt", "jacket", "vest", "suit", "armor", "mail", "plates", "jerkin", "cloak"
    };

    private static string ExtractArmorSetPrefix(string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return "";
        string s = displayName.Trim().ToLowerInvariant();
        foreach (string suf in ArmorSlotSuffixes)
        {
            int idx = s.LastIndexOf(" " + suf, StringComparison.Ordinal);
            if (idx > 0)
            {
                s = s[..idx].Trim();
                break;
            }
        }
        return s;
    }


    private static string ExtractNpcBestiaryBiomeLabel(int npcId)
    {
        var labels = new List<string>();
        try
        {
            BestiaryEntry entry = Main.BestiaryDB?.FindEntryByNPCID(npcId);
            if (entry?.Info != null)
            {
                foreach (IBestiaryInfoElement el in entry.Info)
                {
                    if (el is FilterProviderInfoElement fpe)
                    {
                        string key = fpe.GetDisplayNameKey();
                        if (string.IsNullOrWhiteSpace(key)) continue;
                        string val = Language.GetTextValue(key);
                        if (!string.IsNullOrWhiteSpace(val) && val != key && !labels.Contains(val))
                            labels.Add(val);
                    }
                }
            }
        }
        catch { }
        return labels.Count > 0 ? string.Join(", ", labels.Take(2)) : "";
    }


    private static float EstimateNpcBestiaryProgression(int npcId)
    {
        float best = 0f;
        try
        {
            BestiaryEntry entry = Main.BestiaryDB?.FindEntryByNPCID(npcId);
            if (entry?.Info != null)
            {
                foreach (IBestiaryInfoElement el in entry.Info)
                {
                    if (el == null) continue;
                    string key = "";
                    if (el is FilterProviderInfoElement fpe)
                        key = fpe.GetDisplayNameKey() ?? "";
                    string combined = (key + " " + el.GetType().Name).ToLowerInvariant();

                    if (combined.Contains("pillar") || combined.Contains("lunar")) best = Math.Max(best, 16f);
                    else if (combined.Contains("martian")) best = Math.Max(best, 13f);
                    else if (combined.Contains("temple") || combined.Contains("pumpkinmoon") || combined.Contains("frostmoon")) best = Math.Max(best, 12f);
                    else if (combined.Contains("eclipse")) best = Math.Max(best, 9f);
                    else if (combined.Contains("hallow") || combined.Contains("astral") || combined.Contains("pirate") || combined.Contains("frostlegion") || combined.Contains("snowlegion") || combined.Contains("hardmode")) best = Math.Max(best, 7f);
                    else if (combined.Contains("dungeon") || combined.Contains("abyss")) best = Math.Max(best, 5f);
                    else if (combined.Contains("meteor") || combined.Contains("dd2") || combined.Contains("oldone")) best = Math.Max(best, 3f);
                }
            }
        }
        catch { }

        // Dynamic enemy stat-tier heuristic for Hardmode / Post-Plantera / Post-ML mobs in standard biomes.
        // Skip for vanilla NPCs whose Terraria.NPC.SpawnNPC IL already proved Pre-Boss Pre-Hardmode spawning
        // (e.g. Bone Serpent, Demon, Granite Golem, Hoplite).
        if (!NpcSpawnAnalyzer.IsVanillaPreBossSpawnNpc(npcId) &&
            ContentSamples.NpcsByNetId != null && ContentSamples.NpcsByNetId.TryGetValue(npcId, out NPC sample))
        {
            if (!sample.boss && !sample.townNPC && !sample.friendly)
            {
                if (sample.lifeMax >= 4000 && sample.defense >= 55)
                    best = Math.Max(best, 18f);
                else if (sample.lifeMax >= 1200 && sample.defense >= 36)
                    best = Math.Max(best, 12f);
                else if ((sample.lifeMax >= 260 && sample.defense >= 22) || sample.lifeMax >= 900)
                    best = Math.Max(best, 7f);
            }
        }

        return best;
    }

    public static int GetTileRequiredPickPower(int tileType)
    {
        if (tileType < 0) return 0;
        ModTile mt = TileLoader.GetTile(tileType);
        if (mt != null) return Math.Max(0, mt.MinPick);

        return tileType switch
        {
            TileID.Meteorite => 50,
            TileID.Demonite or TileID.Crimtane or TileID.Obsidian => 55,
            TileID.Hellstone => 65,
            TileID.Cobalt or TileID.Palladium => 100,
            TileID.Mythril or TileID.Orichalcum => 110,
            TileID.Adamantite or TileID.Titanium => 150,
            TileID.Chlorophyte => 200,
            TileID.LihzahrdBrick => 210,
            _ => 0
        };
    }

    public static bool IsHardmodeNaturalTile(int tileType, int reqPick)
    {
        if (reqPick >= 100) return true;
        if (tileType < 0) return false;
        if (tileType < TileID.Sets.HallowBiome.Length && TileID.Sets.HallowBiome[tileType] > 0)
            return true;
        return tileType is TileID.Crystals or TileID.Pearlstone or TileID.Pearlsand
            or TileID.HallowedGrass or TileID.HallowedIce or TileID.HallowHardenedSand
            or TileID.HallowSandstone or TileID.Chlorophyte or TileID.LihzahrdBrick;
    }

    private static float EstimatePickPowerProgression(int reqPick) => reqPick switch
    {
        >= 210 => 13f,
        >= 200 => 11f,
        >= 150 => 8f,
        >= 100 => 7f,
        >= 65 => 3.5f,
        >= 50 => 3f,
        _ => 0f
    };

    private static string BuildConditionSignature(List<IItemDropRuleCondition> conds)
    {
        if (conds == null || conds.Count == 0) return "";
        return string.Join("|", conds.Where(c => c != null).Select(c =>
            c.GetType().FullName + ":" + (c.GetConditionDescription() ?? "")));
    }


    private static Dictionary<string, List<string>> BuildDynamicClassKeywords()
    {
        return new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Summon"] = new() { "summon", "summoner", "minion", "minions", "sentry", "sentries", "whip", "whips", "turret", "turrets", "tag damage" },
            ["Melee"] = new() { "melee", "true melee", "sword", "swords", "yoyo", "yoyos", "boomerang", "flail", "gauntlet", "spear", "autoswing" },
            ["Ranged"] = new() { "ranged", "ranger", "arrow", "arrows", "bullet", "bullets", "ammo", "ammunition", "bow", "bows", "gun", "guns", "rocket", "rockets", "dart", "darts", "quiver", "sniper" },
            ["Magic"] = new() { "magic", "mage", "mana", "spell", "spells", "wand", "wands", "magic weapon" }
        };
    }

    private static void EnsureClassKeywords(Dictionary<string, List<string>> map, string className, string displayName = null)
    {
        if (string.IsNullOrWhiteSpace(className) || className == "Other") return;
        if (!map.TryGetValue(className, out List<string> list))
        {
            list = new List<string>();
            map[className] = list;
        }

        string low = className.ToLowerInvariant();
        if (!list.Contains(low)) list.Add(low);
        if (low.Contains("rogue"))
        {
            if (!list.Contains("stealth")) list.Add("stealth");
            if (!list.Contains("stealth strike")) list.Add("stealth strike");
        }
        if (low.Contains("bard") || low.Contains("symphonic"))
        {
            if (!list.Contains("symphonic")) list.Add("symphonic");
            if (!list.Contains("inspiration")) list.Add("inspiration");
            if (!list.Contains("empowerment")) list.Add("empowerment");
            if (!list.Contains("instrument")) list.Add("instrument");
        }
        if (low.Contains("healer") || low.Contains("radiant"))
        {
            if (!list.Contains("radiant")) list.Add("radiant");
            if (!list.Contains("healing")) list.Add("healing");
        }
        if (low.Contains("throw"))
        {
            if (!list.Contains("throwing")) list.Add("throwing");
            if (!list.Contains("thrown")) list.Add("thrown");
        }
        if (!string.IsNullOrWhiteSpace(displayName))
        {
            string dLow = displayName.ToLowerInvariant().Replace("damage", "").Trim();
            if (dLow.Length >= 3 && !list.Contains(dLow))
                list.Add(dLow);
        }
    }

    private static string CleanDamageClassName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Other";
        string s = raw
            .Replace("DamageClass", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Damage", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
        return string.IsNullOrWhiteSpace(s) ? "Other" : s;
    }

    private static string ExtractItemTooltipText(int itemType, Item sample, ModItem mi, out string previewText)
    {
        var semanticLines = new List<string>();
        var previewLines = new List<string>();

        try
        {
            ItemTooltip tt = Lang.GetTooltip(itemType);
            if (tt != null && tt.Lines > 0)
            {
                for (int i = 0; i < tt.Lines; i++)
                {
                    string ln = StripTerrariaTags(tt.GetLine(i));
                    if (string.IsNullOrWhiteSpace(ln)) continue;
                    if (previewLines.Count < 4) previewLines.Add(ln);

                    // Skip single-quoted flavor quotes ('You'd be a great helper minion!') during class-keyword analysis
                    bool isFlavorQuote = ln.Length >= 2 &&
                        ((ln[0] == '\'' && ln[^1] == '\'') || (ln[0] == '"' && ln[^1] == '"'));
                    if (!isFlavorQuote)
                        semanticLines.Add(ln);
                }
            }
        }
        catch { }

        if (mi != null)
        {
            try
            {
                string setKey = mi.GetLocalizationKey("SetBonus");
                if (Language.Exists(setKey))
                {
                    string sbVal = StripTerrariaTags(Language.GetTextValue(setKey));
                    if (!string.IsNullOrWhiteSpace(sbVal))
                    {
                        semanticLines.Add(sbVal);
                        if (previewLines.Count < 5) previewLines.Add("Set: " + sbVal);
                    }
                }
            }
            catch { }
        }

        if (sample.buffType > 0)
        {
            try
            {
                string bDesc = StripTerrariaTags(Lang.GetBuffDescription(sample.buffType));
                if (!string.IsNullOrWhiteSpace(bDesc))
                {
                    semanticLines.Add(bDesc);
                    if (previewLines.Count == 0) previewLines.Add(bDesc);
                }
            }
            catch { }
        }

        previewText = string.Join(" ", previewLines);
        return string.Join(" ", semanticLines).ToLowerInvariant();
    }

    private static string StripTerrariaTags(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        string cleaned = TagStripRegex.Replace(s, m => m.Groups[1].Success ? m.Groups[1].Value : "");
        return cleaned.Replace('\n', ' ').Replace('\r', ' ').Trim();
    }

    private static bool DetectVanityItem(Item sample, string lowerTooltip)
    {
        if (sample.vanity) return true;
        if (sample.dye > 0 || sample.hairDye >= 0) return true;
        if (sample.buffType > 0 && sample.buffType < Main.vanityPet.Length && Main.vanityPet[sample.buffType])
            return true;
        if (lowerTooltip.Contains("vanity item"))
            return true;

        bool isArmorSlot = (sample.headSlot >= 0 || sample.bodySlot >= 0 || sample.legSlot >= 0) && !sample.accessory;
        if (isArmorSlot && sample.defense <= 0 && !HasAnyStatSignal(lowerTooltip))
            return true;

        if (sample.accessory && sample.defense <= 0 && sample.wingSlot <= 0 && sample.damage <= 0)
        {
            foreach (string hint in CosmeticOnlyHints)
            {
                if (lowerTooltip.Contains(hint) && !HasAnyStatSignal(lowerTooltip))
                    return true;
            }
        }

        return false;
    }

    private static bool HasAnyStatSignal(string lowerTooltip)
    {
        if (string.IsNullOrWhiteSpace(lowerTooltip)) return false;
        if (lowerTooltip.Contains('%') || lowerTooltip.Contains('+')) return true;
        foreach (string w in UniversalBenefitWords)
            if (ContainsWord(lowerTooltip, w)) return true;
        return ContainsWord(lowerTooltip, "minion") || ContainsWord(lowerTooltip, "sentry") ||
               ContainsWord(lowerTooltip, "summon") || ContainsWord(lowerTooltip, "melee") ||
               ContainsWord(lowerTooltip, "ranged") || ContainsWord(lowerTooltip, "magic") ||
               ContainsWord(lowerTooltip, "mana") || ContainsWord(lowerTooltip, "whip") ||
               ContainsWord(lowerTooltip, "stealth") || ContainsWord(lowerTooltip, "fishing") ||
               ContainsWord(lowerTooltip, "mining") || ContainsWord(lowerTooltip, "set bonus");
    }

    private static void AnalyzeItemClassRelevance(
        ItemNode node,
        Item sample,
        string lowerTooltip,
        Dictionary<string, List<string>> classKeywords,
        List<string> matchedWeaponClasses,
        bool isClasslessWeapon)
    {
        if (node.IsVanity || node.IsCatchableNpc)
        {
            node.IsUniversalBenefit = false;
            return;
        }

        // 1. Utility tools (pickaxes, axes, hammers, fishing poles, hooks, mounts, light pets) benefit all classes.
        if (node.Category == PlannerCategory.Tools && node.IsTool)
        {
            node.IsUniversalBenefit = true;
            return;
        }

        // 2. Weapons use exact tModLoader DamageClass inheritance (supports hybrids and classless weapons)
        if (node.Category == PlannerCategory.Weapons)
        {
            if (isClasslessWeapon || matchedWeaponClasses == null || matchedWeaponClasses.Count == 0)
            {
                node.IsUniversalBenefit = true;
            }
            else
            {
                foreach (string cls in matchedWeaponClasses)
                    node.RelevantClasses.Add(cls);
            }
            return;
        }

        // 3. Ammo with damage is class-specific (usually Ranged)
        if (sample.ammo > 0 && sample.damage > 0)
        {
            string ammoCls = node.ClassName != "Other" ? node.ClassName : "Ranged";
            node.RelevantClasses.Add(ammoCls);
            return;
        }

        // 4. Mana restoration potions are Magic-specific
        if (sample.healMana > 0 && sample.healLife <= 0)
            node.RelevantClasses.Add("Magic");

        // 5. Dynamic tooltip + buff + SetBonus word-boundary analysis across ALL loaded classes
        if (!string.IsNullOrWhiteSpace(lowerTooltip))
        {
            foreach (var kv in classKeywords)
            {
                foreach (string kw in kv.Value)
                {
                    if (ContainsWord(lowerTooltip, kw))
                    {
                        node.RelevantClasses.Add(kv.Key);
                        break;
                    }
                }
            }
        }

        // 6. Universal combat/mobility/survival benefit
        if (node.RelevantClasses.Count == 0)
        {
            bool universal =
                node.IsWing ||
                node.IsFood ||
                sample.healLife > 0 ||
                (node.Category == PlannerCategory.Armor && sample.defense > 0);

            if (!universal && !string.IsNullOrWhiteSpace(lowerTooltip))
            {
                foreach (string uw in UniversalBenefitWords)
                {
                    if (ContainsWord(lowerTooltip, uw))
                    {
                        universal = true;
                        break;
                    }
                }
            }

            node.IsUniversalBenefit = universal;
        }
    }

    private static bool ContainsWord(string text, string word)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(word)) return false;
        int idx = 0;
        while ((idx = text.IndexOf(word, idx, StringComparison.Ordinal)) >= 0)
        {
            bool startOk = idx == 0 || !char.IsLetterOrDigit(text[idx - 1]);
            int end = idx + word.Length;
            bool endOk = end >= text.Length || !char.IsLetterOrDigit(text[end]);
            if (startOk && endOk) return true;
            idx += word.Length;
        }
        return false;
    }

    private static PlannerCategory ClassifyCategory(Item item, bool isPotion, bool isFood, bool isTool)
    {
        if (item.accessory) return PlannerCategory.Accessories;
        if (item.headSlot >= 0 || item.bodySlot >= 0 || item.legSlot >= 0) return PlannerCategory.Armor;
        if (isTool) return PlannerCategory.Tools;
        if (item.damage > 0 && !item.accessory && item.ammo <= 0) return PlannerCategory.Weapons;
        if (isPotion || isFood) return PlannerCategory.Potions;
        return PlannerCategory.Materials;
    }

    private static void ResolveWeaponClasses(
        Item item,
        HashSet<int> weaponUsedDamageClassIds,
        out string primaryClass,
        out List<string> matchedClasses,
        out bool isClassless)
    {
        matchedClasses = new List<string>();
        isClassless = false;

        if (item.damage <= 0 || item.DamageType == null ||
            item.DamageType == DamageClass.Generic || item.DamageType == DamageClass.Default)
        {
            primaryClass = item.damage > 0 ? "Classless" : "Other";
            isClassless = item.damage > 0;
            return;
        }

        DamageClass dc = item.DamageType;

        // 1. Check direct CountsAsClass against the 4 core Terraria combat classes
        var coreMatches = new List<string>(4);
        if (dc.CountsAsClass(DamageClass.Summon)) coreMatches.Add("Summon");
        if (dc.CountsAsClass(DamageClass.Melee)) coreMatches.Add("Melee");
        if (dc.CountsAsClass(DamageClass.Ranged)) coreMatches.Add("Ranged");
        if (dc.CountsAsClass(DamageClass.Magic)) coreMatches.Add("Magic");

        // 2. If CountsAsClass matched none, check modifier inheritance (catches all-class / average / multi-scaling classes)
        if (coreMatches.Count == 0)
        {
            bool inhSummon = SafeInheritsModifier(dc, DamageClass.Summon);
            bool inhMelee = SafeInheritsModifier(dc, DamageClass.Melee);
            bool inhRanged = SafeInheritsModifier(dc, DamageClass.Ranged);
            bool inhMagic = SafeInheritsModifier(dc, DamageClass.Magic);
            if (inhSummon) coreMatches.Add("Summon");
            if (inhMelee) coreMatches.Add("Melee");
            if (inhRanged) coreMatches.Add("Ranged");
            if (inhMagic) coreMatches.Add("Magic");
        }

        if (coreMatches.Count >= 3)
        {
            primaryClass = "Classless";
            isClassless = true;
            return;
        }

        if (coreMatches.Count == 2)
        {
            matchedClasses.AddRange(coreMatches);
            primaryClass = $"{coreMatches[0]}/{coreMatches[1]}";
            return;
        }

        if (coreMatches.Count == 1)
        {
            matchedClasses.Add(coreMatches[0]);
            primaryClass = coreMatches[0];
            return;
        }

        // 3. Independent modded class (e.g. Rogue, Bard, Healer, Clicker): collapse sub-classes (e.g. Stealth -> Rogue)
        DamageClass root = dc;
        try
        {
            for (int i = 0; i < DamageClassLoader.DamageClassCount; i++)
            {
                DamageClass candidate = DamageClassLoader.GetDamageClass(i);
                if (candidate == null || candidate == root ||
                    candidate == DamageClass.Generic || candidate == DamageClass.Default ||
                    candidate == DamageClass.Throwing)
                    continue;
                if (weaponUsedDamageClassIds != null && !weaponUsedDamageClassIds.Contains(candidate.Type))
                    continue;
                if (root.CountsAsClass(candidate) && !candidate.CountsAsClass(root))
                    root = candidate;
            }
        }
        catch { }

        string clean = CleanDamageClassName(root.Name);
        if (string.IsNullOrWhiteSpace(clean) || clean == "Other")
        {
            primaryClass = "Classless";
            isClassless = true;
            return;
        }

        primaryClass = clean;
        matchedClasses.Add(clean);
    }

    private static bool SafeInheritsModifier(DamageClass dc, DamageClass target)
    {
        try
        {
            StatInheritanceData data = dc.GetModifierInheritance(target);
            return data.damageInheritance > 0f || data.critChanceInheritance > 0f ||
                   data.attackSpeedInheritance > 0f || data.armorPenInheritance > 0f ||
                   data.knockbackInheritance > 0f;
        }
        catch { return false; }
    }

    private static void ClassifyWeaponSubTypes(
        ItemNode node,
        Item sample,
        Projectile proj,
        List<string> matchedClasses)
    {
        int type = sample.type;
        bool isSummon = matchedClasses.Contains("Summon");
        bool isMelee = matchedClasses.Contains("Melee");
        bool isRanged = matchedClasses.Contains("Ranged");
        bool isMagic = matchedClasses.Contains("Magic");
        bool isCustomClass = !isSummon && !isMelee && !isRanged && !isMagic;

        void AddSub(string tag, bool setPrimary = false)
        {
            node.WeaponSubTypes.Add(tag);
            if (setPrimary || string.IsNullOrEmpty(node.PrimaryWeaponType))
                node.PrimaryWeaponType = tag;
        }

        if (isSummon)
        {
            if (node.IsWhip)
                AddSub("Whip", setPrimary: true);
            else if (node.IsSentry)
                AddSub("Sentry", setPrimary: true);
            else if (node.IsMinion)
                AddSub("Minion", setPrimary: true);
            else
                AddSub("Active Summon", setPrimary: true);
        }

        if (isMelee)
        {
            bool isYoyo = (type < ItemID.Sets.Yoyo.Length && ItemID.Sets.Yoyo[type]) ||
                          (proj != null && proj.aiStyle == ProjAIStyleID.Yoyo);
            bool isSpear = (type < ItemID.Sets.Spears.Length && ItemID.Sets.Spears[type]) ||
                           (proj != null && proj.aiStyle == ProjAIStyleID.Spear);
            bool isBoomerang = proj != null && proj.aiStyle == ProjAIStyleID.Boomerang;
            bool isFlail = proj != null && (proj.aiStyle == ProjAIStyleID.Flail ||
                                            proj.aiStyle == ProjAIStyleID.Flairon ||
                                            proj.aiStyle == ProjAIStyleID.Harpoon);
            bool isShortsword = sample.useStyle == ItemUseStyleID.Rapier ||
                                sample.useStyle == ItemUseStyleID.Thrust ||
                                (proj != null && proj.aiStyle == ProjAIStyleID.ShortSword);
            bool isTrueMeleeClass = sample.DamageType != null &&
                                    sample.DamageType.Name.Contains("TrueMelee", StringComparison.OrdinalIgnoreCase);
            bool isPureContactSwing = !sample.noMelee && sample.shoot == ProjectileID.None;
            bool isPureShortsword = isShortsword && (proj == null || proj.aiStyle == ProjAIStyleID.ShortSword);
            bool isTrueMelee = isTrueMeleeClass || isPureContactSwing || isPureShortsword;

            if (isTrueMelee) AddSub("True Melee", setPrimary: isTrueMeleeClass && !isSpear && !isShortsword);
            if (isYoyo) AddSub("Yoyos", setPrimary: true);
            else if (isSpear) AddSub("Spears", setPrimary: true);
            else if (isBoomerang) AddSub("Boomerangs", setPrimary: true);
            else if (isFlail) AddSub("Flails", setPrimary: true);
            else if (isShortsword) AddSub("Shortswords", setPrimary: true);
            else if (sample.useStyle == ItemUseStyleID.Swing || !sample.noMelee)
                AddSub("Swords", setPrimary: !isTrueMelee);

            if (sample.shoot > 0 && !isTrueMelee && !isYoyo && !isBoomerang && !isFlail && !isShortsword)
                AddSub("Projectile Melee", setPrimary: string.IsNullOrEmpty(node.PrimaryWeaponType));

            if (node.WeaponSubTypes.Count == 0)
                AddSub("Other Melee", setPrimary: true);
        }

        if (isRanged)
        {
            if (sample.useAmmo == AmmoID.Arrow || sample.useAmmo == AmmoID.Stake)
                AddSub("Bows", setPrimary: true);
            else if (sample.useAmmo == AmmoID.Bullet || sample.useAmmo == AmmoID.CandyCorn || sample.useAmmo == AmmoID.NailFriendly)
                AddSub("Guns", setPrimary: true);
            else if (sample.useAmmo == AmmoID.Rocket || sample.useAmmo == AmmoID.JackOLantern || sample.useAmmo == AmmoID.StyngerBolt)
                AddSub("Launchers", setPrimary: true);
            else if (sample.useAmmo == AmmoID.Gel || (proj != null && proj.aiStyle == ProjAIStyleID.Flamethrower))
                AddSub("Flamethrowers", setPrimary: true);
            else if (sample.useAmmo == AmmoID.Dart)
                AddSub("Darts", setPrimary: true);
            else if (sample.consumable && sample.useAmmo == AmmoID.None)
                AddSub("Thrown", setPrimary: true);
            else
                AddSub("Specialist", setPrimary: true);
        }

        if (isMagic)
        {
            bool isStaff = type < Item.staff.Length && Item.staff[type];
            if (isStaff) AddSub("Staves", setPrimary: true);
            if (sample.channel) AddSub("Channel", setPrimary: !isStaff);
            if (sample.mana <= 0) AddSub("No-Mana");
            if (!isStaff && !sample.channel)
                AddSub("Other Magic", setPrimary: true);
        }

        if (isCustomClass)
        {
            bool isBoomerang = proj != null && proj.aiStyle == ProjAIStyleID.Boomerang;
            bool isExplosive = (type < ItemID.Sets.ItemsThatCountAsBombsForDemolitionistToSpawn.Length &&
                                ItemID.Sets.ItemsThatCountAsBombsForDemolitionistToSpawn[type]) ||
                               (proj != null && proj.type < ProjectileID.Sets.Explosive.Length &&
                                ProjectileID.Sets.Explosive[proj.type]);
            if (isBoomerang) AddSub("Boomerangs", setPrimary: true);
            if (isExplosive) AddSub("Explosives", setPrimary: !isBoomerang);
            if (sample.channel) AddSub("Channel");
            if (sample.consumable) AddSub("Consumable", setPrimary: string.IsNullOrEmpty(node.PrimaryWeaponType));
            else AddSub("Non-Consumable", setPrimary: string.IsNullOrEmpty(node.PrimaryWeaponType));
            if (sample.mana > 0) AddSub("Uses Mana");
        }

        if (sample.autoReuse)
            node.WeaponSubTypes.Add("Auto-Use");
    }

    private static readonly string[] CanonicalWeaponSubTypeOrder =
    {
        // Summon
        "Minion", "Whip", "Sentry", "Active Summon",
        // Melee
        "True Melee", "Swords", "Shortswords", "Spears", "Yoyos", "Boomerangs", "Flails", "Projectile Melee", "Other Melee",
        // Ranged
        "Bows", "Guns", "Launchers", "Flamethrowers", "Darts", "Thrown", "Specialist",
        // Magic
        "Staves", "Channel", "No-Mana", "Other Magic",
        // Custom classes (Rogue, Bard, etc.)
        "Non-Consumable", "Consumable", "Explosives", "Uses Mana",
        // Universal trait
        "Auto-Use"
    };

    private static void BuildWeaponSubTypeRegistry()
    {
        WeaponSubTypesByClass.Clear();
        var perClass = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var perClassHybridFallback = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var allSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (ItemNode node in AllNodes)
        {
            if (node.Category != PlannerCategory.Weapons || node.IsVanity || node.WeaponSubTypes.Count == 0)
                continue;

            foreach (string st in node.WeaponSubTypes)
                allSet.Add(st);

            // Populate each class's dropdown strictly from single-class weapons so hybrid weapons
            // (e.g. Melee/Ranged) never leak another class's sub-types into the dropdown.
            var targetMap = node.RelevantClasses.Count == 1 ? perClass : perClassHybridFallback;
            foreach (string cls in node.RelevantClasses)
            {
                if (!targetMap.TryGetValue(cls, out HashSet<string> set))
                    targetMap[cls] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string st in node.WeaponSubTypes)
                    set.Add(st);
            }
        }

        string[] OrderSubTypes(HashSet<string> set)
        {
            var ordered = new List<string> { "All" };
            foreach (string key in CanonicalWeaponSubTypeOrder)
                if (set.Contains(key))
                    ordered.Add(key);
            foreach (string extra in set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                if (!ordered.Contains(extra, StringComparer.OrdinalIgnoreCase))
                    ordered.Add(extra);
            return ordered.ToArray();
        }

        WeaponSubTypesByClass["All"] = OrderSubTypes(allSet);
        foreach (string cls in AvailableClasses)
        {
            if (cls.Equals("All", StringComparison.OrdinalIgnoreCase)) continue;
            if (perClass.TryGetValue(cls, out HashSet<string> set) && set.Count > 0)
                WeaponSubTypesByClass[cls] = OrderSubTypes(set);
            else if (perClassHybridFallback.TryGetValue(cls, out HashSet<string> fb) && fb.Count > 0)
                WeaponSubTypesByClass[cls] = OrderSubTypes(fb);
            else
                WeaponSubTypesByClass[cls] = new[] { "All" };
        }
    }

    public static string[] GetWeaponSubTypesForClass(string className)
    {
        string key = string.IsNullOrWhiteSpace(className) ? "All" : className;
        if (WeaponSubTypesByClass.TryGetValue(key, out string[] list) && list.Length > 0)
            return list;
        if (WeaponSubTypesByClass.TryGetValue("All", out string[] allList) && allList.Length > 0)
            return allList;
        return new[] { "All" };
    }

    private static float EstimateTownNpcUnlockProgression(int npcType) => npcType switch
    {
        NPCID.GoblinTinkerer or NPCID.Dryad => 2f,
        NPCID.WitchDoctor => 4f,
        NPCID.Clothier or NPCID.Mechanic => 5f,
        NPCID.Wizard or NPCID.TaxCollector or NPCID.Pirate or NPCID.Truffle => 7f,
        NPCID.Steampunker => 9f,
        NPCID.Cyborg or NPCID.Princess => 12f,
        _ => 0f
    };

    private static float EstimateSingleTileProgression(int t) => t switch
    {
        TileID.ImbuingStation => 4f,
        TileID.AlchemyTable => 5f,
        TileID.MythrilAnvil or TileID.AdamantiteForge => 7f,
        TileID.Autohammer or TileID.Blendomatic => 12f,
        TileID.LihzahrdFurnace => 13f,
        TileID.LunarCraftingStation => 16f,
        _ => 0f
    };

    private static float EstimateTilesProgression(List<int> tiles)
    {
        float p = 0f;
        foreach (int t in tiles)
        {
            float tp = EstimateSingleTileProgression(t);
            if (tp > p) p = tp;
        }
        return p;
    }

    private static float EstimateConditionsProgression(List<Condition> conds)
    {
        float p = 0f;
        foreach (Condition c in conds)
        {
            if (c == null) continue;
            string txt = (c.Description?.Value ?? "") + " " + (c.Description?.Key ?? "");
            float cp = MatchConditionText(txt);
            if (cp > p) p = cp;
        }
        return p;
    }

    private static float EstimateDropConditionsProgression(List<IItemDropRuleCondition> conds, int rare)
    {
        float p = 0f;
        if (conds != null)
        {
            foreach (var c in conds)
            {
                if (c == null) continue;
                string txt = (c.GetConditionDescription() ?? "") + " " + c.GetType().Name;
                float cp = MatchConditionText(txt);
                if (cp > p) p = cp;
            }
        }
        return p;
    }

    private static float MatchConditionText(string txt)
    {
        if (string.IsNullOrWhiteSpace(txt)) return 0f;
        string s = txt.ToLowerInvariant();
        float best = 0f;

        foreach (StageEntry st in BossDiscovery.Stages)
        {
            if (st.Kind == StageKind.Start || st.DisplayName.Length < 4) continue;
            if (s.Contains(st.DisplayName.ToLowerInvariant()))
                if (st.Progression > best) best = st.Progression;
        }
        if (best > 0f) return best;

        if (s.Contains("moon lord") || s.Contains("moonlord")) return 18f;
        if (s.Contains("cultist")) return 16f;
        if (s.Contains("empress")) return 15f;
        if (s.Contains("fishron")) return 14f;
        if (s.Contains("golem")) return 13f;
        if (s.Contains("plantera")) return 12f;
        if (s.Contains("all mech") || s.Contains("three mech") || s.Contains("mechbossall")) return 11f;
        if (s.Contains("mech")) return 9f;
        if (s.Contains("hardmode") && !s.Contains("nothardmode") && !s.Contains("pre-hardmode")) return 7f;
        if (s.Contains("skeletron")) return 5f;
        if (s.Contains("queen bee") || s.Contains("queenbee")) return 4f;
        if (s.Contains("eater") || s.Contains("brain") || s.Contains("eow") || s.Contains("boc") || s.Contains("evil boss")) return 3f;
        if (s.Contains("eye of cthulhu") || s.Contains("eyeofcthulhu")) return 2f;
        if (s.Contains("king slime") || s.Contains("slimeking")) return 1f;
        return 0f;
    }

    private static float EstimateRarityProgression(int rare) => rare switch
    {
        <= ItemRarityID.Orange or >= ItemRarityID.Count => 0f,
        ItemRarityID.LightRed => 7f,
        ItemRarityID.Pink => 9f,
        ItemRarityID.LightPurple => 11f,
        ItemRarityID.Lime => 12f,
        ItemRarityID.Yellow => 13f,
        ItemRarityID.Cyan => 16f,
        ItemRarityID.Red => 17f,
        ItemRarityID.Purple => 18f
    };

    private static readonly string[] RewardClausePrefixes =
    {
        "obtained after ", "obtained from ", "obtained on ", "obtained through ",
        "unlocked after ", "rewarded after ", "given after "
    };

    private static readonly string[] AnytimeRewardBiomes =
    {
        "graveyard", "ocean", "beach", "underworld", "jungle", "snow", "desert", "cavern", "underground", "surface", "forest"
    };

    private static void ResolveScriptedRewardsFromTooltips()
    {
        // Pre-sort BossDiscovery stages by normalized name length descending so longer names
        // (e.g. "Skeletron Prime", "Queen Slime") always match before shorter substrings ("Skeletron", "Slime").
        var sortedStages = BossDiscovery.Stages
            .Where(s => s.Kind != StageKind.Start && !string.IsNullOrWhiteSpace(s.DisplayName) && s.DisplayName.Length >= 4)
            .Select(s => (Stage: s, Norm: NormalizeStageName(s.DisplayName)))
            .Where(x => x.Norm.Length >= 4)
            .OrderByDescending(x => x.Norm.Length)
            .ToList();

        // Pre-index item display names by normalized token signature so phrases like "Tier 2 Stellaglyph"
        // match "Stellaglyph (Tier 2)" dynamically across any mod.
        var itemsByTokenSig = new Dictionary<string, List<ItemNode>>(StringComparer.OrdinalIgnoreCase);
        foreach (ItemNode n in AllNodes)
        {
            string sig = BuildTokenSignature(n.DisplayName);
            if (sig.Length < 4) continue;
            if (!itemsByTokenSig.TryGetValue(sig, out var list))
                itemsByTokenSig[sig] = list = new List<ItemNode>();
            list.Add(n);
        }

        foreach (ItemNode node in AllNodes)
        {
            if (node.Drops.Count > 0 || node.Shops.Count > 0 || node.Recipes.Count > 0 || node.FromBags.Count > 0)
                continue;

            string clause = ExtractRewardClause(node.ItemType);
            if (string.IsNullOrWhiteSpace(clause))
                continue;

            ScriptedRewardInfo reward = ParseScriptedRewardClause(clause, node.ModName, sortedStages, itemsByTokenSig);
            node.ScriptedReward = reward;

            if (reward.IsRecognized)
            {
                float estProg = EstimateScriptedRewardProgression(reward);
                StageEntry mapped = reward.RequiredStageKeys.Count == 1 && BossDiscovery.ByKey.TryGetValue(reward.RequiredStageKeys[0], out StageEntry st)
                    ? st
                    : FindStageAtOrBelow(estProg);
                AssignMin(node, estProg, mapped?.Key ?? "start");
            }
        }
    }

    private static string ExtractRewardClause(int itemType)
    {
        try
        {
            ItemTooltip tt = Lang.GetTooltip(itemType);
            if (tt == null || tt.Lines <= 0) return "";
            for (int i = 0; i < tt.Lines; i++)
            {
                string ln = StripTerrariaTags(tt.GetLine(i));
                if (string.IsNullOrWhiteSpace(ln)) continue;
                string low = ln.ToLowerInvariant();
                foreach (string pref in RewardClausePrefixes)
                {
                    if (low.StartsWith(pref, StringComparison.Ordinal))
                        return ln;
                }
            }
        }
        catch { }
        return "";
    }

    private static ScriptedRewardInfo ParseScriptedRewardClause(
        string clause,
        string itemModName,
        List<(StageEntry Stage, string Norm)> sortedStages,
        Dictionary<string, List<ItemNode>> itemsByTokenSig)
    {
        var info = new ScriptedRewardInfo { SourceClause = clause };
        string low = clause.ToLowerInvariant();
        string residual = low;

        if (low.Contains("hardcore"))
            info.RequiresHardcore = true;
        if (low.Contains("hallow") || low.Contains("astral") || (low.Contains("hardmode") && !low.Contains("pre-hardmode")))
            info.RequiresHardmode = true;

        // 1. Match BossDiscovery stages (longest normalized name first, masking matched spans to avoid partial overlaps)
        foreach (var (stage, norm) in sortedStages)
        {
            int idx = IndexOfWholePhrase(residual, norm);
            if (idx < 0) continue;
            if (!info.RequiredStageKeys.Contains(stage.Key))
                info.RequiredStageKeys.Add(stage.Key);
            residual = residual.Remove(idx, norm.Length).Insert(idx, new string(' ', norm.Length));
        }

        // If residual connects matched stages with " or " and not " and ", allow either stage
        if (info.RequiredStageKeys.Count >= 2 && residual.Contains(" or ") && !residual.Contains(" and "))
            info.RequireAllStages = false;

        // 2. Match standard vanilla progression milestones / events in remaining text
        if (residual.Contains("all vanilla bosses") || residual.Contains("moon lord") || residual.Contains("moonlord"))
            info.RequiredVanillaTier = Math.Max(info.RequiredVanillaTier, 18f);
        if (residual.Contains("all mechanical") || residual.Contains("three mechanical"))
            info.RequiredVanillaTier = Math.Max(info.RequiredVanillaTier, 11f);
        else if (residual.Contains("any mechanical") || residual.Contains("a mechanical boss"))
            info.RequiredVanillaTier = Math.Max(info.RequiredVanillaTier, 9f);
        if (residual.Contains("world evil boss") || residual.Contains("evil boss"))
            info.RequiredVanillaTier = Math.Max(info.RequiredVanillaTier, 3f);
        if (residual.Contains("wall of flesh"))
            info.RequiresHardmode = true;
        if (residual.Contains("pirate invasion"))
            info.RequiresPirates = true;
        if (residual.Contains("martian madness"))
            info.RequiresMartians = true;
        if (residual.Contains("pumpking"))
            info.RequiresPumpking = true;
        if (residual.Contains("ice queen"))
            info.RequiresIceQueen = true;

        // 3. Match item-based triggers ("Obtained after placing a <Item>" / "finding a <Item>")
        if (info.RequiredStageKeys.Count == 0 && info.RequiredVanillaTier <= 0f)
        {
            string itemPhrase = ExtractReferencedItemPhrase(low);
            if (!string.IsNullOrWhiteSpace(itemPhrase))
            {
                string sig = BuildTokenSignature(itemPhrase);
                if (itemsByTokenSig.TryGetValue(sig, out var candidates) && candidates.Count > 0)
                {
                    ItemNode pick = candidates.FirstOrDefault(c => c.ModName.Equals(itemModName, StringComparison.OrdinalIgnoreCase))
                        ?? candidates[0];
                    info.RequiredItemType = pick.ItemType;
                }
            }
        }

        // 4. Match anytime Pre-Hardmode biome visits (e.g. "Obtained after visiting a Graveyard")
        if (!info.IsRecognized && low.Contains("visiting"))
        {
            foreach (string bio in AnytimeRewardBiomes)
            {
                if (ContainsWord(low, bio))
                {
                    info.IsAnytimeBiome = true;
                    break;
                }
            }
        }

        return info;
    }

    private static bool IsScriptedRewardLiveMet(ScriptedRewardInfo reward, HashSet<string> downedKeys, Player player, bool hardMode)
    {
        if (reward == null || !reward.IsRecognized)
            return false;

        if (reward.RequiresHardmode && !hardMode) return false;
        if (reward.RequiresHardcore && (player == null || player.difficulty != PlayerDifficultyID.Hardcore)) return false;
        if (reward.RequiresPirates && (!hardMode || !NPC.downedPirates)) return false;
        if (reward.RequiresMartians && (!hardMode || !NPC.downedMartians)) return false;
        if (reward.RequiresPumpking && (!hardMode || !NPC.downedHalloweenKing)) return false;
        if (reward.RequiresIceQueen && (!hardMode || !NPC.downedChristmasIceQueen)) return false;
        if (reward.RequiredVanillaTier > 0f && !IsTierGateMet(reward.RequiredVanillaTier)) return false;

        if (reward.RequiredStageKeys.Count > 0)
        {
            bool stagesOk = reward.RequireAllStages
                ? reward.RequiredStageKeys.All(k => downedKeys.Contains(k))
                : reward.RequiredStageKeys.Any(k => downedKeys.Contains(k));
            if (!stagesOk) return false;
        }

        if (reward.RequiredItemType > 0)
        {
            if (!ItemsById.TryGetValue(reward.RequiredItemType, out ItemNode reqNode) || !reqNode.IsLiveObtainable)
                return false;
        }

        return true;
    }

    private static float EstimateScriptedRewardProgression(ScriptedRewardInfo reward)
    {
        float prog = reward.RequiredVanillaTier;
        if (reward.RequiresHardmode && prog < 7f) prog = 7f;
        if (reward.RequiresPirates && prog < 7.5f) prog = 7.5f;
        if ((reward.RequiresPumpking || reward.RequiresIceQueen) && prog < 12.5f) prog = 12.5f;
        if (reward.RequiresMartians && prog < 13.5f) prog = 13.5f;
        foreach (string key in reward.RequiredStageKeys)
        {
            if (BossDiscovery.ByKey.TryGetValue(key, out StageEntry st) && st.Progression > prog)
                prog = st.Progression;
        }
        return prog;
    }

    private static string NormalizeStageName(string name)
    {
        string s = name.Trim().ToLowerInvariant();
        if (s.StartsWith("the ", StringComparison.Ordinal))
            s = s[4..].Trim();
        return s;
    }

    private static int IndexOfWholePhrase(string text, string phrase)
    {
        int idx = 0;
        while ((idx = text.IndexOf(phrase, idx, StringComparison.Ordinal)) >= 0)
        {
            bool startOk = idx == 0 || !char.IsLetterOrDigit(text[idx - 1]);
            int end = idx + phrase.Length;
            bool endOk = end >= text.Length || !char.IsLetterOrDigit(text[end]);
            if (startOk && endOk) return idx;
            idx += phrase.Length;
        }
        return -1;
    }

    private static string ExtractReferencedItemPhrase(string lowerClause)
    {
        string[] triggers = { "placing a ", "placing an ", "placing ", "finding a ", "finding an ", "finding ", "crafting a ", "crafting an ", "crafting " };
        foreach (string trig in triggers)
        {
            int idx = lowerClause.IndexOf(trig, StringComparison.Ordinal);
            if (idx < 0) continue;
            string rest = lowerClause[(idx + trig.Length)..].Trim();
            int stop = rest.IndexOf(" on a ", StringComparison.Ordinal);
            if (stop > 0) rest = rest[..stop];
            stop = rest.IndexOf(" in ", StringComparison.Ordinal);
            if (stop > 0) rest = rest[..stop];
            return rest.Trim('.', ',', '!', ' ');
        }
        return "";
    }

    private static string BuildTokenSignature(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var tokens = new List<string>();
        int start = -1;
        for (int i = 0; i <= text.Length; i++)
        {
            bool isAlnum = i < text.Length && char.IsLetterOrDigit(text[i]);
            if (isAlnum && start < 0) start = i;
            else if (!isAlnum && start >= 0)
            {
                string tok = text[start..i].ToLowerInvariant();
                if (tok != "a" && tok != "an" && tok != "the")
                    tokens.Add(tok);
                start = -1;
            }
        }
        tokens.Sort(StringComparer.Ordinal);
        return string.Join(" ", tokens);
    }
}
