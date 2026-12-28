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
    public static Dictionary<int, ItemNode> ItemsById { get; } = new();
    public static Dictionary<string, int> FullIdToType { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static List<ItemNode> AllNodes { get; } = new();
    public static List<string> AvailableMods { get; } = new();
    public static List<string> AvailableClasses { get; } = new();
    public static Dictionary<string, string[]> WeaponSubTypesByClass { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static Dictionary<int, string> TileStationNames { get; } = new();
    public static Dictionary<int, List<int>> TileToPlacingItems { get; } = new();
    public static Dictionary<int, bool> LiveTownNpcAvailable { get; } = new();
    private static readonly HashSet<(int NpcType, int ItemType)> LiveShopRemovedByModifyActiveShop = new();
    private static readonly HashSet<int> CachedModTravelItems = new();
    private static int _lastTravelShopProbeSignature = -1;
    private static readonly Dictionary<int, StageEntry> NpcToStageCache = new();
    private static readonly Dictionary<int, (float BestiaryProg, bool IsCorruptOnly, bool IsCrimsonOnly)> NpcMetaCache = new();
    public static bool IsBuilt { get; private set; }
    public static int LastLiveRefreshTick { get; private set; } = -999;
    private static int _lastDownedSignature = -1;

    private static readonly string[] UniversalBenefitWords =
    {
        "damage", "critical", "crit", "defense", "life", "health", "regen", "regeneration",
        "movement", "speed", "flight", "wing", "wings", "jump", "dash", "immune", "immunity",
        "knockback", "reduction", "endurance", "dodge", "shield", "armor penetration",
        "penetration", "thorns", "aggro", "luck", "heart", "healing", "gravitation",
        "featherfall", "warmth", "inferno", "wrath", "rage", "lifeforce", "obsidian skin",
        "water walking", "flipper", "gills", "hunter", "spelunker", "danger", "dangersense",
        "night owl", "shine", "calming", "battle", "well fed", "exquisitely stuffed",
        "plenty satisfied", "adrenaline", "flight time", "debuff", "potion sickness"
    };

    private static readonly string[] CosmeticOnlyHints =
    {
        "vanity item", "music box", "plays ", "hair dye", "dyes your hair", "cosmetic"
    };

    // Anytime positional environment conditions (progression-gated biomes like Hallow,
    // Dungeon, Meteor, Eclipse, and opposite Evil are evaluated in AreRecipeProgressConditionsMet).
    private static readonly string[] EnvironmentConditionHints =
    {
        "near water", "near lava", "near honey", "near shimmer", "near campfire", "campfire", "graveyard", "ecto mist",
        "snow", "desert", "jungle", "underworld", "space", "surface", "underground", "cavern",
        "ocean", "beach", "rain", "windy", "day", "night", "blood moon",
        "marble", "granite", "glowing mushroom"
    };

    public static void Unload()
    {
        NpcSpawnAnalyzer.Unload();
        ItemsById.Clear();
        FullIdToType.Clear();
        AllNodes.Clear();
        AvailableMods.Clear();
        AvailableClasses.Clear();
        WeaponSubTypesByClass.Clear();
        TileStationNames.Clear();
        TileToPlacingItems.Clear();
        LiveTownNpcAvailable.Clear();
        LiveShopRemovedByModifyActiveShop.Clear();
        CachedModTravelItems.Clear();
        _lastTravelShopProbeSignature = -1;
        NpcToStageCache.Clear();
        NpcMetaCache.Clear();
        IsBuilt = false;
        LastLiveRefreshTick = -999;
        _lastDownedSignature = -1;
    }

    public static string GetFullId(int itemType)
    {
        if (itemType <= 0 || itemType >= ItemLoader.ItemCount) return "";
        ModItem mi = ItemLoader.GetItem(itemType);
        if (mi != null) return $"{mi.Mod.Name}/{mi.Name}";
        if (ItemID.Search.TryGetName(itemType, out string vName)) return $"Terraria/{vName}";
        return $"Terraria/{itemType}";
    }

    public static int ResolveFullId(string fullId)
    {
        if (string.IsNullOrWhiteSpace(fullId)) return 0;
        if (FullIdToType.TryGetValue(fullId.Trim(), out int cached)) return cached;

        int slash = fullId.IndexOf('/');
        if (slash <= 0)
        {
            if (int.TryParse(fullId, out int num) && num > 0 && num < ItemLoader.ItemCount) return num;
            if (ItemID.Search.TryGetId(fullId.Trim(), out int vid)) return vid;
            return 0;
        }

        string mod = fullId[..slash].Trim();
        string name = fullId[(slash + 1)..].Trim();
        if (mod.Equals("Terraria", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(name, out int num) && num > 0 && num < ItemLoader.ItemCount) return num;
            if (ItemID.Search.TryGetId(name, out int vid)) return vid;
            return 0;
        }

        return ModContent.TryFind<ModItem>(mod, name, out ModItem mi) ? mi.Type : 0;
    }

    public static string GetStationName(int tileType)
    {
        if (TileStationNames.TryGetValue(tileType, out string name))
            return name;
        try
        {
            string mapName = Lang.GetMapObjectName(Terraria.Map.MapHelper.TileToLookup(tileType, 0));
            if (!string.IsNullOrWhiteSpace(mapName)) return mapName;
        }
        catch { }
        ModTile mt = TileLoader.GetTile(tileType);
        return mt != null ? mt.Name : $"Station #{tileType}";
    }

    public const int InfiniteSupply = ProgressionRules.InfiniteSupply;

    public static bool IsCustomModRarity(int rare) => ProgressionRules.IsCustomModRarity(rare, ItemRarityID.Count);

    public static void Build(Mod mod)
    {
        Unload();
        NpcSpawnAnalyzer.Build(mod);

        var modNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Terraria" };
        var classNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Summon", "Melee", "Ranged", "Magic" };
        var classKeywords = BuildDynamicClassKeywords();
        var npcToStage = new Dictionary<int, StageEntry>();

        foreach (StageEntry stage in BossDiscovery.Stages)
            foreach (int npcId in stage.NpcIds)
            {
                if (!npcToStage.ContainsKey(npcId))
                    npcToStage[npcId] = stage;
                if (stage.Kind != StageKind.Start && !NpcToStageCache.ContainsKey(npcId))
                    NpcToStageCache[npcId] = stage;
            }

        // Pre-scan which DamageClass types are used by weapons so sub-classes
        // (e.g. Stealth -> Rogue) collapse into weapon-owning parents rather than empty classes.
        var weaponUsedDamageClassIds = new HashSet<int>();
        for (int type = 1; type < ItemLoader.ItemCount; type++)
        {
            Item pre = ContentSamples.ItemsByType != null && ContentSamples.ItemsByType.TryGetValue(type, out Item csPre) ? csPre : null;
            if (pre != null && !pre.IsAir && pre.damage > 0 && !pre.accessory && pre.ammo <= 0 &&
                pre.pick <= 0 && pre.axe <= 0 && pre.hammer <= 0 && pre.DamageType != null)
            {
                weaponUsedDamageClassIds.Add(pre.DamageType.Type);
            }
        }

        // Index loaded items, station tiles, tooltips, vanity flags, and class relevance.
        for (int type = 1; type < ItemLoader.ItemCount; type++)
        {
            Item sample;
            try
            {
                sample = ContentSamples.ItemsByType != null && ContentSamples.ItemsByType.TryGetValue(type, out Item cs)
                    ? cs : new Item(type);
            }
            catch { continue; }

            if (sample == null || sample.IsAir || string.IsNullOrWhiteSpace(sample.Name))
                continue;

            if (sample.createTile != -1)
            {
                if (!TileStationNames.ContainsKey(sample.createTile))
                    TileStationNames[sample.createTile] = sample.Name;
                if (!TileToPlacingItems.TryGetValue(sample.createTile, out var tileItems))
                    TileToPlacingItems[sample.createTile] = tileItems = new List<int>();
                if (!tileItems.Contains(type))
                    tileItems.Add(type);
            }

            ModItem mi = ItemLoader.GetItem(type);
            string modName = mi?.Mod?.Name ?? "Terraria";
            string internalName = mi?.Name ?? (ItemID.Search.TryGetName(type, out string vn) ? vn : type.ToString());
            string fullId = $"{modName}/{internalName}";

            modNames.Add(modName);
            FullIdToType[fullId] = type;

            bool isCatchableNpc = sample.makeNPC > 0;
            bool isFood = !isCatchableNpc && (ItemID.Sets.IsFood[type] ||
                sample.buffType == BuffID.WellFed || sample.buffType == BuffID.WellFed2 || sample.buffType == BuffID.WellFed3);
            bool isPotion = !isCatchableNpc && !isFood && sample.consumable &&
                (sample.buffType > 0 || sample.healLife > 0 || sample.healMana > 0 || sample.useStyle == ItemUseStyleID.DrinkLiquid) &&
                !(sample.buffType > 0 && sample.buffType < Main.vanityPet.Length && Main.vanityPet[sample.buffType]) &&
                !(sample.buffType > 0 && sample.buffType < Main.lightPet.Length && Main.lightPet[sample.buffType]);
            Projectile shootProj = (sample.shoot > ProjectileID.None && ContentSamples.ProjectilesByType != null &&
                ContentSamples.ProjectilesByType.TryGetValue(sample.shoot, out Projectile sp)) ? sp : null;

            bool isWing = sample.wingSlot > 0;
            bool isWhip = (sample.shoot > ProjectileID.None && sample.shoot < ProjectileID.Sets.IsAWhip.Length && ProjectileID.Sets.IsAWhip[sample.shoot]) ||
                          (shootProj != null && shootProj.aiStyle == ProjAIStyleID.Whip);
            bool isSentry = !isWhip && (sample.sentry || (shootProj != null &&
                (shootProj.sentry ||
                 (sample.shoot < ProjectileID.Sets.IsADD2Turret.Length && ProjectileID.Sets.IsADD2Turret[sample.shoot]) ||
                 (sample.shoot < ProjectileID.Sets.TurretFeature.Length && ProjectileID.Sets.TurretFeature[sample.shoot]))));
            // Note: ItemID.Sets.StaffMinionSlotsRequired defaults to 1f for ALL items in tModLoader,
            // whereas Projectile.minion defaults to false and Projectile.minionSlots defaults to 0f.
            // A true minion weapon spawns a minion projectile that actually consumes minion slots (> 0f).
            float projMinionSlots = (shootProj != null && shootProj.minion && shootProj.minionSlots > 0f) ? shootProj.minionSlots : 0f;
            bool isMinion = !isWhip && !isSentry && projMinionSlots > 0f;
            float minionSlots = isMinion ? projMinionSlots : 0f;
            bool isHook = sample.shoot > ProjectileID.None && sample.shoot < Main.projHook.Length && Main.projHook[sample.shoot];
            bool isLightPet = sample.buffType > 0 && sample.buffType < Main.lightPet.Length && Main.lightPet[sample.buffType];
            bool isTool = sample.pick > 0 || sample.axe > 0 || sample.hammer > 0 || sample.fishingPole > 0 ||
                          sample.mountType != MountID.None || isHook || isLightPet;

            PlannerCategory cat = ClassifyCategory(sample, isPotion, isFood, isTool);
            ResolveWeaponClasses(sample, weaponUsedDamageClassIds, out string clsName, out List<string> matchedWeaponClasses, out bool isClasslessWeapon);

            string semanticTooltip = ExtractItemTooltipText(type, sample, mi, out string previewText);
            bool isVanity = DetectVanityItem(sample, semanticTooltip);

            if (cat == PlannerCategory.Weapons && !isVanity && !isClasslessWeapon)
            {
                foreach (string mc in matchedWeaponClasses)
                {
                    if (!string.IsNullOrWhiteSpace(mc) && mc != "Other" && mc != "Classless")
                    {
                        classNames.Add(mc);
                        EnsureClassKeywords(classKeywords, mc, sample.DamageType?.DisplayName?.Value);
                    }
                }
            }

            int reqPick = GetTileRequiredPickPower(sample.createTile);
            bool hmTile = IsHardmodeNaturalTile(sample.createTile, reqPick);
            bool isFlask = isPotion && sample.buffType > 0 && sample.Name.Contains("Flask", StringComparison.OrdinalIgnoreCase);
            bool isHealPot = isPotion && sample.healLife > 0;
            bool isManaPot = isPotion && sample.healMana > 0;
            bool isOreOrBar = (sample.createTile != -1 && sample.createTile < TileID.Sets.Ore.Length && TileID.Sets.Ore[sample.createTile]) ||
                              sample.Name.EndsWith(" Bar", StringComparison.OrdinalIgnoreCase) ||
                              sample.Name.EndsWith(" Ore", StringComparison.OrdinalIgnoreCase);
            float estDps = sample.damage > 0 ? sample.damage * (60f / Math.Max(4, sample.useTime > 0 ? sample.useTime : 20)) : 0f;

            bool isBossBagSet = type < ItemID.Sets.BossBag.Length && ItemID.Sets.BossBag[type];
            bool isHmCrate = type < ItemID.Sets.IsFishingCrateHardmode.Length && ItemID.Sets.IsFishingCrateHardmode[type];
            bool isFishingCrate = isHmCrate || (type < ItemID.Sets.IsFishingCrate.Length && ItemID.Sets.IsFishingCrate[type]);
            float crateStageReq = EstimateCrateOrLockboxStage(sample.Name, isFishingCrate, isHmCrate);

            var node = new ItemNode
            {
                ItemType = type,
                FullId = fullId,
                ModName = modName,
                InternalName = internalName,
                DisplayName = sample.Name,
                Category = cat,
                ClassName = clsName,
                IsVanity = isVanity,
                IsBossLockedBag = isBossBagSet,
                IsBagOrCrate = isBossBagSet || isFishingCrate,
                IsFishingCrate = isFishingCrate,
                IsHardmodeCrate = isHmCrate,
                CrateStageRequirement = crateStageReq,
                IsTool = isTool,
                IsCatchableNpc = isCatchableNpc,
                TooltipPreview = previewText,
                IsWhip = isWhip,
                IsMinion = isMinion,
                IsSentry = isSentry,
                MinionSlots = minionSlots,
                IsWing = isWing,
                IsPotion = isPotion,
                IsFood = isFood,
                IsFlask = isFlask,
                IsHealingPotion = isHealPot,
                IsManaPotion = isManaPot,
                IsHook = isHook,
                IsMount = sample.mountType != MountID.None,
                IsLightPet = isLightPet,
                IsAutoReuse = sample.autoReuse,
                IsOreOrBar = isOreOrBar,
                Damage = sample.damage,
                EstimatedDps = estDps,
                Crit = sample.crit,
                Defense = sample.defense,
                Rare = sample.rare,
                Value = sample.value,
                CreateTile = sample.createTile,
                HeadSlot = sample.headSlot,
                BodySlot = sample.bodySlot,
                LegSlot = sample.legSlot,
                PickPower = sample.pick,
                AxePower = sample.axe * 5,
                HammerPower = sample.hammer,
                FishingPower = sample.fishingPole,
                RequiredPickPower = reqPick,
                RequiresHardmodeTile = hmTile
            };

            if (cat == PlannerCategory.Accessories)
            {
                node.IsMobilityAcc = isWing || ContainsWord(semanticTooltip, "speed") || ContainsWord(semanticTooltip, "dash") ||
                                     ContainsWord(semanticTooltip, "jump") || ContainsWord(semanticTooltip, "flight") ||
                                     ContainsWord(semanticTooltip, "movement");
                node.IsDamageAcc = ContainsWord(semanticTooltip, "damage") || ContainsWord(semanticTooltip, "crit") ||
                                   ContainsWord(semanticTooltip, "minion") || ContainsWord(semanticTooltip, "sentry") ||
                                   ContainsWord(semanticTooltip, "attack") || ContainsWord(semanticTooltip, "penetration");
                node.IsDefenseAcc = sample.defense > 0 || ContainsWord(semanticTooltip, "defense") || ContainsWord(semanticTooltip, "reduction") ||
                                    ContainsWord(semanticTooltip, "regen") || ContainsWord(semanticTooltip, "life") ||
                                    ContainsWord(semanticTooltip, "immune") || ContainsWord(semanticTooltip, "dodge") ||
                                    ContainsWord(semanticTooltip, "knockback");
            }

            if (cat == PlannerCategory.Weapons)
                ClassifyWeaponSubTypes(node, sample, shootProj, matchedWeaponClasses);

            AnalyzeItemClassRelevance(node, sample, semanticTooltip, classKeywords, matchedWeaponClasses, isClasslessWeapon);

            ItemsById[type] = node;
            AllNodes.Add(node);
        }

        // Propagate helmet class tags to matching armor set pieces.
        PropagateArmorSetClasses();

        // BossChecklist loot, collectibles, treasure bags, and relics.
        foreach (StageEntry stage in BossDiscovery.Stages)
        {
            if (stage.Kind == StageKind.Start) continue;

            if (stage.TreasureBagId > 0 && ItemsById.TryGetValue(stage.TreasureBagId, out ItemNode bagNode))
            {
                bagNode.IsBossLockedBag = true;
                bagNode.IsBagOrCrate = true;
            }
            foreach (int spId in stage.SpawnItems)
                if (ItemsById.TryGetValue(spId, out ItemNode spNode))
                    spNode.IsBossSummon = true;

            bool isEventStage = stage.Kind == StageKind.Event;
            foreach (int itemId in stage.LootItems.Concat(stage.CollectibleItems))
            {
                if (!ItemsById.TryGetValue(itemId, out ItemNode node)) continue;
                float effProg = isEventStage
                    ? Math.Max(stage.Progression, EstimateRarityProgression(node.Rare))
                    : stage.Progression;
                if (!node.Drops.Any(d => d.StageKey == stage.Key && (d.IsBoss || d.IsEvent)))
                {
                    node.Drops.Add(new DropSourceInfo
                    {
                        NpcType = stage.NpcIds.FirstOrDefault(),
                        NpcName = stage.DisplayName,
                        StageKey = stage.Key,
                        StageProgression = effProg,
                        DropRate = 0f,
                        IsBoss = !isEventStage,
                        IsEvent = isEventStage
                    });
                }
                AssignMin(node, effProg, stage.Key);
            }
        }

        // ItemDropsDB entries across boss and non-boss NPCs (including negative netIDs like Pinky = -4).
        for (int npcId = NPCID.NegativeIDCount; npcId < NPCLoader.NPCCount; npcId++)
        {
            if (npcId == 0) continue;
            List<IItemDropRule> rules;
            try { rules = Main.ItemDropsDB.GetRulesForNPCID(npcId, false); }
            catch { continue; }
            if (rules == null || rules.Count == 0) continue;

            var rates = new List<DropRateInfo>();
            var feed = new DropRateInfoChainFeed(1f);
            foreach (IItemDropRule rule in rules)
            {
                try { rule.ReportDroprates(rates, feed); } catch { }
            }

            bool isBossNpc = npcToStage.TryGetValue(npcId, out StageEntry bossStage);
            string npcName = isBossNpc ? bossStage.DisplayName : Lang.GetNPCNameValue(npcId);
            if (string.IsNullOrWhiteSpace(npcName)) continue;

            // Detect unlisted boss parts/segments/minions (e.g. PerforatorHeadSmall, Creeper, EoW segments, SkeletronHand)
            bool isUnmatchedBossPart = false;
            if (!isBossNpc && IsLikelyBossPartOrSegment(npcId))
            {
                StageEntry inferredParent = TryMatchBossPartToStage(npcId, npcName);
                if (inferredParent != null)
                {
                    isBossNpc = true;
                    bossStage = inferredParent;
                }
                else
                {
                    isUnmatchedBossPart = true;
                }
            }

            float npcBestiaryProg = isBossNpc
                ? bossStage.Progression
                : Math.Max(EstimateNpcBestiaryProgression(npcId), NpcSpawnAnalyzer.GetEstimatedMinProgression(npcId));
            string npcBiomes = ExtractNpcBestiaryBiomeLabel(npcId);
            DetectNpcEvilExclusivity(npcId, out bool isCorruptOnly, out bool isCrimsonOnly);

            foreach (DropRateInfo dri in rates)
            {
                if (!ItemsById.TryGetValue(dri.itemId, out ItemNode node)) continue;
                bool isEventNpc = isBossNpc && bossStage.Kind == StageKind.Event;
                float dropCondProg = EstimateDropConditionsProgression(dri.conditions);
                float estProg = isBossNpc
                    ? (isEventNpc ? Math.Max(bossStage.Progression, Math.Max(dropCondProg, EstimateRarityProgression(node.Rare))) : bossStage.Progression)
                    : Math.Max(npcBestiaryProg, dropCondProg);
                StageEntry mapped = isBossNpc ? bossStage : FindStageAtOrBelow(estProg);

                var condList = dri.conditions != null ? dri.conditions.ToList() : new List<IItemDropRuleCondition>();
                string condSig = BuildConditionSignature(condList);

                // Upgrade BossChecklist placeholder drop (DropRate == 0, no conditions) with real ItemDropsDB rate & conditions
                DropSourceInfo placeholder = node.Drops.FirstOrDefault(d =>
                    d.NpcName == npcName && d.DropRate <= 0f && (d.Conditions == null || d.Conditions.Count == 0));
                if (placeholder != null)
                {
                    placeholder.DropRate = dri.dropRate;
                    placeholder.Conditions = condList;
                    placeholder.NpcSpawnProgression = npcBestiaryProg;
                    placeholder.DropConditionProgression = dropCondProg;
                    placeholder.StageProgression = Math.Max(placeholder.StageProgression, estProg);
                }
                else
                {
                    bool alreadyHasSameRule = node.Drops.Any(d =>
                        d.NpcName == npcName && BuildConditionSignature(d.Conditions) == condSig);
                    if (!alreadyHasSameRule)
                    {
                        node.Drops.Add(new DropSourceInfo
                        {
                            NpcType = npcId,
                            NpcName = npcName,
                            BestiaryBiomes = npcBiomes,
                            StageKey = mapped?.Key ?? "start",
                            StageProgression = estProg,
                            NpcSpawnProgression = npcBestiaryProg,
                            DropConditionProgression = dropCondProg,
                            DropRate = dri.dropRate,
                            IsBoss = isBossNpc && !isEventNpc,
                            IsEvent = isEventNpc,
                            IsUnmatchedBossPart = isUnmatchedBossPart,
                            IsCorruptionOnlyMob = isCorruptOnly,
                            IsCrimsonOnlyMob = isCrimsonOnly,
                            Conditions = condList
                        });
                    }
                }
                if (!isUnmatchedBossPart)
                    AssignMin(node, estProg, mapped?.Key ?? "start");
            }
        }

        // Global mob loot rules (Main.ItemDropsDB._globalEntries via NPCID 0).
        // Captures Souls, Biome Keys, Hardmode biome yoyos, and GlobalNPC.ModifyGlobalLoot drops.
        try
        {
            List<IItemDropRule> globalRules = Main.ItemDropsDB.GetRulesForNPCID(0, includeGlobalDrops: true);
            if (globalRules != null && globalRules.Count > 0)
            {
                var globalRates = new List<DropRateInfo>();
                var gFeed = new DropRateInfoChainFeed(1f);
                foreach (IItemDropRule gr in globalRules)
                {
                    try { gr.ReportDroprates(globalRates, gFeed); } catch { }
                }
                foreach (DropRateInfo dri in globalRates)
                {
                    if (!ItemsById.TryGetValue(dri.itemId, out ItemNode node)) continue;
                    var condList = dri.conditions != null ? dri.conditions.ToList() : new List<IItemDropRuleCondition>();
                    float dropCondProg = EstimateDropConditionsProgression(condList);
                    StageEntry mapped = FindStageAtOrBelow(dropCondProg);
                    string condSig = BuildConditionSignature(condList);

                    if (!node.Drops.Any(d => d.IsGlobalDrop && BuildConditionSignature(d.Conditions) == condSig))
                    {
                        node.Drops.Add(new DropSourceInfo
                        {
                            NpcType = 0,
                            NpcName = "Biome / Global Mob",
                            BestiaryBiomes = "Global Loot",
                            StageKey = mapped?.Key ?? "start",
                            StageProgression = dropCondProg,
                            NpcSpawnProgression = 0f,
                            DropConditionProgression = dropCondProg,
                            DropRate = dri.dropRate,
                            IsGlobalDrop = true,
                            Conditions = condList
                        });
                    }
                    AssignMin(node, dropCondProg, mapped?.Key ?? "start");
                }
            }
        }
        catch { }

        // Synthesize higher-tier stages for recurring events (Blood Moon, Goblin Army, Acid Rain, Old One's Army)
        // when their loot rules unlock stronger drops in Hardmode or later.
        SynthesizeMultiTierEventStages();

        // Town NPC shops (keep a safety floor so unrecognized modded shop conditions do not drag boss drops to Start).
        foreach (AbstractNPCShop abstractShop in NPCShopDatabase.AllShops)
        {
            if (abstractShop is not NPCShop shop) continue;
            string npcName = Lang.GetNPCNameValue(shop.NpcType);
            float npcUnlockProg = EstimateTownNpcUnlockProgression(shop.NpcType);

            foreach (NPCShop.Entry entry in shop.Entries)
            {
                if (entry?.Item == null || entry.Item.IsAir) continue;
                if (!ItemsById.TryGetValue(entry.Item.type, out ItemNode node)) continue;

                var conds = entry.Conditions?.ToList() ?? new List<Condition>();
                float parsedCondProg = EstimateConditionsProgression(conds);
                float estShopProg = Math.Max(npcUnlockProg, parsedCondProg);

                // Safety floor: if the shop entry has conditions that could not be text-parsed,
                // never allow it to drop below the item's rarity tier or existing boss drop tier.
                if (conds.Count > 0 && parsedCondProg <= 0.001f)
                {
                    float rarityFloor = EstimateRarityProgression(node.Rare);
                    if (rarityFloor > estShopProg) estShopProg = rarityFloor;
                    if (node.HasVerifiedSource && node.MinProgression < float.MaxValue / 2f && node.MinProgression > estShopProg)
                        estShopProg = node.MinProgression;
                }

                StageEntry mapped = FindStageAtOrBelow(estShopProg);

                int priceCopper = 0;
                try { priceCopper = entry.Item.GetStoreValue(); } catch { priceCopper = entry.Item.value; }

                node.Shops.Add(new ShopSourceInfo
                {
                    NpcType = shop.NpcType,
                    NpcName = string.IsNullOrWhiteSpace(npcName) ? $"NPC #{shop.NpcType}" : npcName,
                    PriceCopper = priceCopper,
                    Conditions = conds,
                    EstimatedProgression = estShopProg
                });
                AssignMin(node, estShopProg, mapped?.Key ?? "start");
            }
        }

        // Shimmer transforms and loot bags / crates (GetRulesForItemID).
        for (int srcType = 1; srcType < ItemID.Sets.ShimmerTransformToItem.Length; srcType++)
        {
            int dstType = ItemID.Sets.ShimmerTransformToItem[srcType];
            if (dstType > 0 && ItemsById.TryGetValue(dstType, out ItemNode dstNode))
                dstNode.ShimmerFrom.Add(srcType);
        }

        for (int bagType = 1; bagType < ItemLoader.ItemCount; bagType++)
        {
            List<IItemDropRule> bagRules;
            try { bagRules = Main.ItemDropsDB.GetRulesForItemID(bagType); }
            catch { continue; }
            if (bagRules == null || bagRules.Count == 0) continue;
            if (ItemsById.TryGetValue(bagType, out ItemNode bagItemNode))
                bagItemNode.IsBagOrCrate = true;

            var rates = new List<DropRateInfo>();
            var feed = new DropRateInfoChainFeed(1f);
            foreach (IItemDropRule rule in bagRules)
            {
                try { rule.ReportDroprates(rates, feed); } catch { }
            }
            foreach (DropRateInfo dri in rates)
            {
                if (ItemsById.TryGetValue(dri.itemId, out ItemNode dstNode) && !dstNode.FromBags.Any(b => b.BagItemType == bagType))
                {
                    dstNode.FromBags.Add(new BagSourceInfo
                    {
                        BagItemType = bagType,
                        DropRate = dri.dropRate,
                        Conditions = dri.conditions != null ? dri.conditions.ToList() : new List<IItemDropRuleCondition>()
                    });
                }
            }
        }

        // Link boss treasure bag contents back to their BossChecklist stage so boss-summoned minions
        // (such as Brain of Cthulhu Creepers dropping Tissue Samples) cannot bypass an undefeated boss.
        LinkBossBagContentsToBossStages();

        // Recipes, reverse "UsedIn" index, and fixed-point progression propagation.
        var allRecipes = new List<(int ResultType, RecipeSourceInfo Info, float CondProg, float TileProg)>();
        var usedInSets = new Dictionary<int, HashSet<int>>();

        for (int i = 0; i < Recipe.numRecipes; i++)
        {
            Recipe r = Main.recipe[i];
            if (r == null || r.Disabled || r.createItem == null || r.createItem.IsAir) continue;
            if (!ItemsById.TryGetValue(r.createItem.type, out ItemNode resNode)) continue;

            var info = new RecipeSourceInfo
            {
                ResultItemType = r.createItem.type,
                ResultStack = Math.Max(1, r.createItem.stack),
                IsVanillaRecipe = r.Mod == null,
                AcceptedGroups = r.acceptedGroups != null ? r.acceptedGroups.ToList() : new List<int>(),
                RequiredTiles = r.requiredTile.Where(t => t >= 0).ToList(),
                Conditions = r.Conditions?.ToList() ?? new List<Condition>()
            };
            foreach (Item ing in r.requiredItem)
            {
                if (ing != null && !ing.IsAir)
                {
                    info.Ingredients.Add((ing.type, ing.stack));
                    if (!usedInSets.TryGetValue(ing.type, out var set))
                    {
                        set = new HashSet<int>();
                        usedInSets[ing.type] = set;
                    }
                    if (set.Add(r.createItem.type) && ItemsById.TryGetValue(ing.type, out ItemNode ingNode))
                        ingNode.UsedInItems.Add(r.createItem.type);
                }
            }
            resNode.Recipes.Add(info);

            float condProg = EstimateConditionsProgression(info.Conditions);
            float tileProg = EstimateTilesProgression(info.RequiredTiles);
            allRecipes.Add((r.createItem.type, info, condProg, tileProg));
        }

        // Bind vanilla and modded banners to their owning NPCs so banners inherit the mob's spawn gate.
        BindBannersToOwningNpcs();

        // Attach IL-analyzed Traveling Merchant, fishing, Angler reward, and tree-shaking sources.
        foreach (var (itemId, dynList) in NpcSpawnAnalyzer.AllDynamicSources)
        {
            if (!ItemsById.TryGetValue(itemId, out ItemNode node) || dynList == null) continue;
            foreach (DynamicSourceEntry entry in dynList)
            {
                node.DynamicSources.Add(entry);
                StageEntry mapped = FindStageAtOrBelow(entry.MinEstimatedProgression);
                AssignMin(node, entry.MinEstimatedProgression, mapped?.Key ?? "start");
            }
        }

        // Parse scripted/dialogue/quest reward tooltips against BossDiscovery stages and loaded items.
        ResolveScriptedRewardsFromTooltips();

        // Seed natural/world items that have no drop, shop, dynamic source, banner, or recipe
        foreach (ItemNode node in AllNodes)
        {
            if (node.HasVerifiedSource) continue;
            if (node.Recipes.Count == 0 && node.Drops.Count == 0 && node.Shops.Count == 0 &&
                node.DynamicSources.Count == 0 && node.BannerNpcIds.Count == 0 && node.ScriptedReward == null)
            {
                float est = EstimateRarityProgression(node.Rare);
                if (node.RequiresHardmodeTile && est < 7f) est = 7f;
                float pickProg = EstimatePickPowerProgression(node.RequiredPickPower);
                if (pickProg > est) est = pickProg;
                float useProg = NpcSpawnAnalyzer.GetItemUseMinProgression(node.ItemType);
                if (useProg > est) est = useProg;
                StageEntry mapped = FindStageAtOrBelow(est);
                node.MinProgression = est;
                node.AssignedStageKey = mapped?.Key ?? "start";
            }
        }

        // 10-pass fixed-point propagation across recipes, Shimmer, and non-boss bags/crates
        for (int pass = 0; pass < 10; pass++)
        {
            bool changed = false;
            foreach (var (resType, info, condProg, tileProg) in allRecipes)
            {
                if (!ItemsById.TryGetValue(resType, out ItemNode resNode)) continue;
                float reqProg = Math.Max(condProg, tileProg);
                bool allResolved = true;

                foreach (var (ingType, _) in info.Ingredients)
                {
                    float bestIngProg = float.MaxValue;
                    if (ItemsById.TryGetValue(ingType, out ItemNode ingNode))
                        bestIngProg = ingNode.MinProgression;

                    if (info.AcceptedGroups != null && info.AcceptedGroups.Count > 0)
                    {
                        foreach (int groupId in info.AcceptedGroups)
                        {
                            if (!RecipeGroup.recipeGroups.TryGetValue(groupId, out RecipeGroup grp) || grp?.ValidItems == null)
                                continue;
                            if (!grp.ValidItems.Contains(ingType))
                                continue;
                            foreach (int validId in grp.ValidItems)
                            {
                                if (ItemsById.TryGetValue(validId, out ItemNode altNode) && altNode.MinProgression < bestIngProg)
                                    bestIngProg = altNode.MinProgression;
                            }
                        }
                    }

                    if (bestIngProg >= float.MaxValue / 2f)
                    {
                        allResolved = false;
                        break;
                    }
                    if (bestIngProg > reqProg)
                        reqProg = bestIngProg;
                }

                if (allResolved && reqProg < resNode.MinProgression - 0.0001f)
                {
                    StageEntry mapped = FindStageAtOrBelow(reqProg);
                    resNode.MinProgression = reqProg;
                    resNode.AssignedStageKey = mapped?.Key ?? "start";
                    resNode.HasVerifiedSource = true;
                    changed = true;
                }
            }

            foreach (ItemNode dst in AllNodes)
            {
                foreach (int srcId in dst.ShimmerFrom)
                {
                    if (ItemsById.TryGetValue(srcId, out ItemNode src) &&
                        src.MinProgression < dst.MinProgression - 0.0001f)
                    {
                        StageEntry mapped = FindStageAtOrBelow(src.MinProgression);
                        dst.MinProgression = src.MinProgression;
                        dst.AssignedStageKey = mapped?.Key ?? "start";
                        dst.HasVerifiedSource = true;
                        changed = true;
                    }
                }

                foreach (BagSourceInfo bagSrc in dst.FromBags)
                {
                    if (ItemsById.TryGetValue(bagSrc.BagItemType, out ItemNode bag) &&
                        !bag.IsBossLockedBag &&
                        bag.MinProgression < float.MaxValue / 2f)
                    {
                        float bagProg = Math.Max(bag.MinProgression, bag.CrateStageRequirement);
                        if (bagProg < dst.MinProgression - 0.0001f)
                        {
                            StageEntry mapped = FindStageAtOrBelow(bagProg);
                            dst.MinProgression = bagProg;
                            dst.AssignedStageKey = mapped?.Key ?? "start";
                            dst.HasVerifiedSource = true;
                            changed = true;
                        }
                    }
                }
            }

            if (!changed) break;
        }

        foreach (ItemNode node in AllNodes)
        {
            if (node.MinProgression >= float.MaxValue / 2f)
            {
                float est = EstimateRarityProgression(node.Rare);
                StageEntry mapped = FindStageAtOrBelow(est);
                node.MinProgression = est;
                node.AssignedStageKey = mapped?.Key ?? "start";
            }
        }

        BuildStore.ApplyItemOverrides();

        AvailableMods.Add("All");
        AvailableMods.Add("Terraria");
        AvailableMods.AddRange(modNames.Where(m => m != "Terraria").OrderBy(m => m, StringComparer.OrdinalIgnoreCase));

        AvailableClasses.Add("All");
        AvailableClasses.Add("Summon");
        AvailableClasses.Add("Melee");
        AvailableClasses.Add("Ranged");
        AvailableClasses.Add("Magic");
        AvailableClasses.AddRange(classNames
            .Where(c => !AvailableClasses.Contains(c, StringComparer.OrdinalIgnoreCase))
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase));

        BuildWeaponSubTypeRegistry();

        IsBuilt = true;
        mod.Logger.Info($"[ProgressionHelper] Graph ready: {AllNodes.Count} items, {BossDiscovery.Stages.Count} stages, {AvailableMods.Count - 1} mods, {AvailableClasses.Count - 1} classes.");
    }



    private static void SynthesizeMultiTierEventStages()
    {
        var baseEvents = BossDiscovery.Stages
            .Where(s => s.Kind == StageKind.Event && s.Progression < 7f)
            .ToList();

        var createdStages = new List<StageEntry>();

        foreach (StageEntry ev in baseEvents)
        {
            // Find all drops associated with this base Pre-Hardmode event that actually belong to higher tiers
            var eventItems = new List<(ItemNode Node, DropSourceInfo Drop, float Tier)>();
            foreach (ItemNode node in AllNodes)
            {
                foreach (DropSourceInfo d in node.Drops)
                {
                    if (!d.IsEvent || !d.StageKey.Equals(ev.Key, StringComparison.OrdinalIgnoreCase))
                        continue;
                    float rProg = EstimateRarityProgression(node.Rare);
                    float eff = Math.Max(d.StageProgression, rProg);
                    if (eff >= 7f)
                        eventItems.Add((node, d, eff));
                }
            }

            if (eventItems.Count == 0) continue;

            // Group into Hardmode (7..12.9), Post-Golem (13..17.9), and Post-Moon Lord (18+) tiers.
            var tiers = new (string Suffix, float Prog, float MinT, float MaxT, Func<bool> Gate)[]
            {
                ("Hardmode", 7.2f, 7f, 12.99f, () => ev.IsDowned() && Main.hardMode),
                ("Post-Golem", 13.2f, 13f, 17.99f, () => ev.IsDowned() && NPC.downedGolemBoss),
                ("Post-Moon Lord", 18.2f, 18f, 999f, () => ev.IsDowned() && NPC.downedMoonlord)
            };

            foreach (var (suffix, stageProg, minT, maxT, gateFn) in tiers)
            {
                var matching = eventItems.Where(x => x.Tier >= minT && x.Tier <= maxT).ToList();
                if (matching.Count == 0) continue;

                string tierKey = $"{ev.Key}_{suffix.Replace(" ", "")}";
                if (BossDiscovery.ByKey.ContainsKey(tierKey)) continue;

                string tierName = $"{ev.DisplayName} ({suffix})";
                var tierStage = new StageEntry
                {
                    Key = tierKey,
                    Slug = BossDiscovery.NormalizeSlug(tierName),
                    DisplayName = tierName,
                    ModSource = ev.ModSource,
                    Progression = stageProg,
                    Kind = StageKind.Event,
                    DownedFunc = gateFn,
                    NpcIds = ev.NpcIds.ToList(),
                    SpawnItems = ev.SpawnItems.ToList(),
                    LootItems = matching.Select(m => m.Node.ItemType).Distinct().ToList(),
                    IconItemFallback = matching[0].Node.ItemType,
                    CustomHeadIconFunc = ev.CustomHeadIconFunc
                };

                createdStages.Add(tierStage);
                BossDiscovery.ByKey[tierStage.Key] = tierStage;
                if (!BossDiscovery.BySlug.ContainsKey(tierStage.Slug))
                    BossDiscovery.BySlug[tierStage.Slug] = tierStage;

                // Re-bind the higher-tier event drops and stage assignments to the synthesized event tier.
                foreach (var (node, drop, _) in matching)
                {
                    drop.StageKey = tierStage.Key;
                    drop.StageProgression = Math.Max(drop.StageProgression, stageProg);
                    if (node.AssignedStageKey.Equals(ev.Key, StringComparison.OrdinalIgnoreCase))
                    {
                        node.AssignedStageKey = tierStage.Key;
                        node.MinProgression = Math.Max(node.MinProgression, stageProg);
                    }
                }
            }
        }

        if (createdStages.Count > 0)
        {
            BossDiscovery.Stages.AddRange(createdStages);
            BossDiscovery.Stages.Sort((a, b) =>
            {
                int cmp = a.Progression.CompareTo(b.Progression);
                if (cmp != 0) return cmp;
                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });
        }
    }

    private static bool IsLikelyBossPartOrSegment(int npcId)
    {
        try
        {
            if (npcId == 0 || npcId >= NPCLoader.NPCCount) return false;
            if (npcId >= 0 && npcId < NPCID.Sets.ShouldBeCountedAsBoss.Length && NPCID.Sets.ShouldBeCountedAsBoss[npcId])
                return true;
            if (ContentSamples.NpcsByNetId != null && ContentSamples.NpcsByNetId.TryGetValue(npcId, out NPC sample) && sample.boss)
                return true;
            if (NPCID.Sets.NPCBestiaryDrawOffset.TryGetValue(npcId, out NPCID.Sets.NPCBestiaryDrawModifiers mods) && mods.Hide)
                return true;
        }
        catch { }
        return false;
    }

    private static StageEntry TryMatchBossPartToStage(int npcId, string npcName)
    {
        ModNPC mn = NPCLoader.GetNPC(npcId);
        string modSrc = mn?.Mod?.Name ?? "Terraria";
        string lowName = (npcName + " " + (mn?.Name ?? "")).ToLowerInvariant();

        foreach (StageEntry st in BossDiscovery.Stages)
        {
            if (st.Kind != StageKind.Boss) continue;
            if (!st.ModSource.Equals(modSrc, StringComparison.OrdinalIgnoreCase)) continue;
            string stLow = st.DisplayName.ToLowerInvariant().Replace("the ", "").Trim();
            string firstToken = stLow.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (firstToken.Length >= 5 && lowName.Contains(firstToken))
                return st;
        }
        return null;
    }

    private static void DetectNpcEvilExclusivity(int npcId, out bool isCorruptOnly, out bool isCrimsonOnly)
    {
        isCorruptOnly = false;
        isCrimsonOnly = false;
        try
        {
            BestiaryEntry entry = Main.BestiaryDB?.FindEntryByNPCID(npcId);
            if (entry?.Info == null) return;
            bool hasCorrupt = false;
            bool hasCrimson = false;
            foreach (IBestiaryInfoElement el in entry.Info)
            {
                if (el is FilterProviderInfoElement fpe)
                {
                    string k = (fpe.GetDisplayNameKey() ?? "").ToLowerInvariant();
                    if (k.Contains("corruption")) hasCorrupt = true;
                    if (k.Contains("crimson")) hasCrimson = true;
                }
            }
            isCorruptOnly = hasCorrupt && !hasCrimson;
            isCrimsonOnly = hasCrimson && !hasCorrupt;
        }
        catch { }
    }

    private static float EstimateCrateOrLockboxStage(string itemName, bool isFishingCrate, bool isHmCrate)
        => ProgressionRules.EstimateCrateOrLockboxStage(itemName, isFishingCrate, isHmCrate);


    private static void LinkBossBagContentsToBossStages()
    {
        var bagToStage = new Dictionary<int, StageEntry>();
        foreach (StageEntry st in BossDiscovery.Stages)
        {
            if (st.Kind == StageKind.Boss && st.TreasureBagId > 0)
                bagToStage[st.TreasureBagId] = st;
        }

        // Also match any ItemID.Sets.BossBag item whose Drops list names a BossChecklist boss stage
        foreach (ItemNode bagNode in AllNodes)
        {
            if (!bagNode.IsBossLockedBag || bagToStage.ContainsKey(bagNode.ItemType))
                continue;
            DropSourceInfo bossDrop = bagNode.Drops.FirstOrDefault(d => d.IsBoss);
            if (bossDrop != null && BossDiscovery.ByKey.TryGetValue(bossDrop.StageKey, out StageEntry st) && st.Kind == StageKind.Boss)
                bagToStage[bagNode.ItemType] = st;
        }

        if (bagToStage.Count == 0) return;

        foreach (ItemNode node in AllNodes)
        {
            foreach (BagSourceInfo bagSrc in node.FromBags)
            {
                if (!bagToStage.TryGetValue(bagSrc.BagItemType, out StageEntry ownerStage))
                    continue;
                if (!node.Drops.Any(d => d.IsBoss && d.StageKey.Equals(ownerStage.Key, StringComparison.OrdinalIgnoreCase)))
                {
                    node.Drops.Add(new DropSourceInfo
                    {
                        NpcType = ownerStage.NpcIds.FirstOrDefault(),
                        NpcName = ownerStage.DisplayName,
                        StageKey = ownerStage.Key,
                        StageProgression = ownerStage.Progression,
                        DropRate = bagSrc.DropRate,
                        IsBoss = true,
                        Conditions = bagSrc.Conditions != null ? bagSrc.Conditions.ToList() : new List<IItemDropRuleCondition>()
                    });
                }
            }
        }

        // Per-NPC boss-minion linking: binds boss-summoned minions/segments (e.g. Creeper -> Brain of Cthulhu,
        // Perforator segments, Hive Blobs) to their owning boss stage without blocking normal biome mobs.
        LinkBossMinionsToBossStages();
    }

    private static void LinkBossMinionsToBossStages()
    {
        // Collect each boss stage's direct loot and treasure bag items.
        var bossStages = BossDiscovery.Stages.Where(s => s.Kind == StageKind.Boss).ToList();
        var bossLootByStage = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (StageEntry st in bossStages)
        {
            var set = new HashSet<int>();
            foreach (int id in st.LootItems) set.Add(id);
            foreach (int id in st.CollectibleItems) set.Add(id);
            bossLootByStage[st.Key] = set;
        }
        foreach (ItemNode node in AllNodes)
        {
            foreach (DropSourceInfo d in node.Drops)
            {
                if (d.IsBoss && bossLootByStage.TryGetValue(d.StageKey, out var set))
                    set.Add(node.ItemType);
            }
        }

        // Group non-boss, non-event, non-global drops by NPC type.
        var dropsByNpc = new Dictionary<int, List<(ItemNode Node, DropSourceInfo Drop)>>();
        foreach (ItemNode node in AllNodes)
        {
            foreach (DropSourceInfo d in node.Drops)
            {
                if (d.IsBoss || d.IsEvent || d.IsGlobalDrop || d.NpcType <= 0) continue;
                if (!dropsByNpc.TryGetValue(d.NpcType, out var list))
                    dropsByNpc[d.NpcType] = list = new List<(ItemNode, DropSourceInfo)>();
                list.Add((node, d));
            }
        }

        var bossPrioritySet = new HashSet<int>(NPCID.Sets.BossBestiaryPriority ?? new List<int>());

        foreach (var (npcId, entries) in dropsByNpc)
        {
            // NPCs with a natural ModNPC.SpawnChance override are real world mobs, never boss-only minions
            if (npcId >= NPCID.Count && NpcSpawnAnalyzer.HasSpawnChanceOverride(npcId))
                continue;

            bool alreadyFlaggedPart = entries.Any(e => e.Drop.IsUnmatchedBossPart);
            bool inBossPriority = bossPrioritySet.Contains(npcId);
            bool hiddenInBestiary = NPCID.Sets.NPCBestiaryDrawOffset.TryGetValue(npcId, out var mods) && mods.Hide;
            bool hasBiomeTag = entries.Any(e => !string.IsNullOrWhiteSpace(e.Drop.BestiaryBiomes));
            bool dropsNoCoins = ContentSamples.NpcsByNetId != null &&
                ContentSamples.NpcsByNetId.TryGetValue(npcId, out NPC sampleNpc) &&
                sampleNpc.value <= 0f;

            // Meaningful non-filler drops of this NPC
            var meaningfulDrops = entries
                .Select(e => e.Node.ItemType)
                .Where(id => id != ItemID.Heart && id != ItemID.Star &&
                             id != ItemID.CopperCoin && id != ItemID.SilverCoin &&
                             id != ItemID.GoldCoin && id != ItemID.PlatinumCoin &&
                             id != ItemID.LesserHealingPotion && id != ItemID.HealingPotion &&
                             id != ItemID.LesserManaPotion && id != ItemID.ManaPotion)
                .Distinct()
                .ToList();

            if (meaningfulDrops.Count == 0 && !alreadyFlaggedPart && !inBossPriority)
                continue;

            // Check if 100% of this NPC's meaningful drops are a subset of a specific boss's loot/bag table
            StageEntry matchedBoss = null;
            string npcMod = NPCLoader.GetNPC(npcId)?.Mod?.Name ?? "Terraria";

            if (meaningfulDrops.Count > 0 && (alreadyFlaggedPart || inBossPriority || hiddenInBestiary || !hasBiomeTag || dropsNoCoins))
            {
                int bestLootSize = int.MaxValue;
                foreach (StageEntry st in bossStages)
                {
                    if (!bossLootByStage.TryGetValue(st.Key, out var bSet) || bSet.Count == 0)
                        continue;
                    if (meaningfulDrops.All(id => bSet.Contains(id)))
                    {
                        // Prefer same-mod boss with tightest loot set
                        int score = bSet.Count + (st.ModSource.Equals(npcMod, StringComparison.OrdinalIgnoreCase) ? 0 : 10000);
                        if (score < bestLootSize)
                        {
                            bestLootSize = score;
                            matchedBoss = st;
                        }
                    }
                }
            }

            if (matchedBoss != null)
            {
                foreach (var (_, d) in entries)
                {
                    d.IsBoss = true;
                    d.IsUnmatchedBossPart = false;
                    d.StageKey = matchedBoss.Key;
                    d.StageProgression = matchedBoss.Progression;
                }
            }
            else if (inBossPriority && !hasBiomeTag)
            {
                foreach (var (_, d) in entries)
                    d.IsUnmatchedBossPart = true;
            }
        }
    }



    private static void BindBannersToOwningNpcs()
    {
        for (int npcId = NPCID.NegativeIDCount; npcId < NPCLoader.NPCCount; npcId++)
        {
            if (npcId == 0) continue;
            int bannerItem = 0;
            try
            {
                if (npcId >= NPCID.Count)
                {
                    ModNPC mn = NPCLoader.GetNPC(npcId);
                    if (mn != null && mn.BannerItem > 0)
                        bannerItem = mn.BannerItem;
                }
                else
                {
                    int bannerId = Item.NPCtoBanner(npcId);
                    if (bannerId > 0)
                        bannerItem = Item.BannerToItem(bannerId);
                }
            }
            catch { continue; }

            if (bannerItem > 0 && ItemsById.TryGetValue(bannerItem, out ItemNode bNode))
            {
                if (!bNode.BannerNpcIds.Contains(npcId))
                    bNode.BannerNpcIds.Add(npcId);
            }
        }
    }

    private static void AssignMin(ItemNode node, float prog, string stageKey)
    {
        node.HasVerifiedSource = true;
        if (prog < node.MinProgression)
        {
            node.MinProgression = prog;
            node.AssignedStageKey = stageKey;
        }
    }

    public static StageEntry FindStageAtOrBelow(float prog)
    {
        StageEntry best = BossDiscovery.Stages.FirstOrDefault();
        foreach (StageEntry s in BossDiscovery.Stages)
        {
            if (s.Progression <= prog + 0.001f) best = s;
            else break;
        }
        return best;
    }

}
