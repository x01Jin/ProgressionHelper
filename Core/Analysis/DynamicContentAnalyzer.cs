using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using static ProgressionHelper.Core.IlCfgEngine;

namespace ProgressionHelper.Core;

public enum DynamicSourceKind
{
    TravelShop,
    Fishing,
    AnglerReward,
    TreeShake
}

public sealed class DynamicSourceEntry
{
    public int ItemType { get; init; }
    public DynamicSourceKind Kind { get; init; }
    public string SourceLabel { get; init; } = "";
    public List<List<Func<bool>>> RequiredClauses { get; } = new();
    public List<string> GateLabels { get; } = new();
    public float MinEstimatedProgression { get; set; }

    public bool IsLiveMet() => NpcSpawnAnalyzer.EvaluateClauses(RequiredClauses);
}

public static partial class NpcSpawnAnalyzer
{
    private static readonly Dictionary<int, SpawnGateInfo> ItemUseGates = new();
    private static readonly Dictionary<int, List<DynamicSourceEntry>> DynamicSourcesByItem = new();

    public static IReadOnlyDictionary<int, List<DynamicSourceEntry>> AllDynamicSources => DynamicSourcesByItem;

    private static void UnloadDynamicContentGates()
    {
        ItemUseGates.Clear();
        DynamicSourcesByItem.Clear();
    }

    private static void BuildDynamicContentGates(Mod mod)
    {
        ItemUseGates.Clear();
        DynamicSourcesByItem.Clear();

        int itemUseGated = AnalyzeAllModItemCanUseItem();
        int travelCount = AnalyzeVanillaTravelShop();
        int vanillaFishCount = AnalyzeVanillaFishing();
        int modFishCount = AnalyzeModPlayerCatchFish();
        int anglerCount = AnalyzeVanillaAnglerRewards();
        int treeShakeCount = AnalyzeVanillaTreeShakeFruits();

        mod?.Logger.Info(
            $"[ProgressionHelper] DynamicContentAnalyzer ready: {itemUseGated} item CanUseItem gates, " +
            $"{travelCount} TravelShop, {vanillaFishCount} vanilla + {modFishCount} modded Fishing, " +
            $"{anglerCount} Angler rewards, {treeShakeCount} Tree Shake fruits.");
    }

    public static bool CanItemBeUsedLive(int itemType)
    {
        if (!ItemUseGates.TryGetValue(itemType, out SpawnGateInfo info) || info.RequiredClauses.Count == 0)
            return true;
        return EvaluateClauses(info.RequiredClauses);
    }

    public static List<string> GetItemUseGateLabels(int itemType)
    {
        return ItemUseGates.TryGetValue(itemType, out SpawnGateInfo info)
            ? info.GateLabels.ToList()
            : new List<string>();
    }

    public static float GetItemUseMinProgression(int itemType)
    {
        return ItemUseGates.TryGetValue(itemType, out SpawnGateInfo info) ? info.MinEstimatedProgression : 0f;
    }

    internal static bool EvaluateClauses(List<List<Func<bool>>> clauses)
    {
        if (clauses == null || clauses.Count == 0) return true;
        foreach (List<Func<bool>> orClause in clauses)
        {
            bool anyTrue = false;
            foreach (Func<bool> fn in orClause)
            {
                try
                {
                    if (fn()) { anyTrue = true; break; }
                }
                catch
                {
                    anyTrue = true; break;
                }
            }
            if (!anyTrue) return false;
        }
        return true;
    }

    private static void RegisterDynamicSource(DynamicSourceEntry entry)
    {
        if (entry == null || entry.ItemType <= 0 || entry.ItemType >= ItemLoader.ItemCount)
            return;
        if (!DynamicSourcesByItem.TryGetValue(entry.ItemType, out var list))
            DynamicSourcesByItem[entry.ItemType] = list = new List<DynamicSourceEntry>();

        string sig = entry.Kind + "|" + string.Join("&", entry.GateLabels);
        if (list.Any(e => (e.Kind + "|" + string.Join("&", e.GateLabels)) == sig))
            return;
        list.Add(entry);
    }

    // ModItem.CanUseItem progression gate analysis via IlCfgEngine.
    private static int AnalyzeAllModItemCanUseItem()
    {
        int gated = 0;
        for (int itemType = ItemID.Count; itemType < ItemLoader.ItemCount; itemType++)
        {
            ModItem mi = ItemLoader.GetItem(itemType);
            if (mi == null) continue;
            try
            {
                MethodInfo canUse = FindMethodInHierarchy(mi.GetType(), typeof(ModItem), "CanUseItem", new[] { typeof(Player) });
                if (canUse == null) continue;
                SpawnGateInfo info = AnalyzeBoolMethodWithCfg(canUse);
                if (info != null && info.RequiredClauses.Count > 0)
                {
                    ItemUseGates[itemType] = info;
                    gated++;
                }
            }
            catch { }
        }
        return gated;
    }

    /// <summary>
    /// Shared CFG reachability analyzer for bool-returning progression methods
    /// (ModItem.CanUseItem, ModBiome.IsBiomeActive, and 1-hop same-mod helper methods).
    /// Because CFG BFS explores both sides of unknown branches (such as Player.altFunctionUse),
    /// right-click-only guards never falsely lock a weapon's primary attack, while leading
    /// unconditional progression guards still apply.
    /// </summary>
    private static SpawnGateInfo AnalyzeBoolMethodWithCfg(MethodInfo mi)
    {
        byte[] il = mi?.GetMethodBody()?.GetILAsByteArray();
        if (il == null || il.Length < 4) return null;

        List<IlInstruction> insns = DecodeInstructions(il);
        if (insns.Count < 2) return null;

        Module module = mi.Module;
        Type[] typeArgs = mi.DeclaringType?.IsGenericType == true ? mi.DeclaringType.GetGenericArguments() : Type.EmptyTypes;
        Type[] methodArgs = mi.IsGenericMethod ? mi.GetGenericArguments() : Type.EmptyTypes;

        Dictionary<int, int> offsetToIdx = BuildOffsetMap(insns);
        Dictionary<int, List<int>> nonFalseEmits = BuildNonFalseBoolReturnEmits(insns, offsetToIdx);
        if (nonFalseEmits.Count == 0) return null;

        List<CfgFlagSpec> flagSpecs = DiscoverMethodFlagSpecs(
            insns, module, typeArgs, methodArgs,
            includeZoneGetters: true,
            includeHelpers: false,
            ownerAssembly: mi.DeclaringType?.Assembly);
        if (flagSpecs.Count == 0) return null;

        Dictionary<int, int> localToFlagToken = DiscoverFlagCachedLocals(insns, flagSpecs);
        HashSet<int> baseline = RunFlagGatedCfgBfs(insns, offsetToIdx, nonFalseEmits, null, localToFlagToken, null, null);
        if (baseline.Count == 0) return null;

        var info = new SpawnGateInfo();
        foreach (CfgFlagSpec spec in flagSpecs)
        {
            if (!spec.IsProgressionCore) continue;
            HashSet<int> withoutFlag = RunFlagGatedCfgBfs(
                insns, offsetToIdx, nonFalseEmits,
                spec.Tokens.Count > 0 ? spec.Tokens : null,
                localToFlagToken,
                inlineFlagTokenByIdx: null,
                spec.ArrayAccesses.Count > 0 ? spec.ArrayAccesses : null);

            if (withoutFlag.Count == 0)
                AddSingleClause(info, spec.Label, spec.Evaluate, spec.EstProg);
        }

        return info.RequiredClauses.Count > 0 ? info : null;
    }

    private static List<DynamicSourceEntry> AnalyzeItemProducingMethod(
        MethodInfo method,
        DynamicSourceKind kind,
        string sourceLabel,
        Func<List<IlInstruction>, Dictionary<int, int>, Module, Type[], Type[], Dictionary<int, List<int>>> extractItemEmitMap,
        bool includeZoneGetters,
        bool testAnyEarlyBossGroup)
    {
        var results = new List<DynamicSourceEntry>();
        if (method == null) return results;

        byte[] il = method.GetMethodBody()?.GetILAsByteArray();
        if (il == null || il.Length < 12) return results;

        List<IlInstruction> insns = DecodeInstructions(il);
        if (insns.Count == 0) return results;

        Dictionary<int, int> offsetToIdx = BuildOffsetMap(insns);
        Module module = method.Module;
        Type[] typeArgs = method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : Type.EmptyTypes;
        Type[] methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : Type.EmptyTypes;

        Dictionary<int, List<int>> itemsAtIdx = extractItemEmitMap(insns, offsetToIdx, module, typeArgs, methodArgs);
        if (itemsAtIdx.Count == 0) return results;

        List<CfgFlagSpec> flagSpecs = DiscoverMethodFlagSpecs(
            insns, module, typeArgs, methodArgs,
            includeZoneGetters,
            includeHelpers: method.DeclaringType?.Assembly != typeof(Main).Assembly,
            ownerAssembly: method.DeclaringType?.Assembly);

        Dictionary<int, int> localToFlagToken = DiscoverFlagCachedLocals(insns, flagSpecs);
        Dictionary<int, int> inlineFlagTokenByIdx = DiscoverInlineFlagGuards(insns, flagSpecs);

        HashSet<int> allItems = RunFlagGatedCfgBfs(insns, offsetToIdx, itemsAtIdx, null, localToFlagToken, inlineFlagTokenByIdx, null);
        if (allItems.Count == 0) return results;

        var entryByItem = new Dictionary<int, DynamicSourceEntry>(allItems.Count);
        foreach (int itemId in allItems)
        {
            if (itemId <= 0 || itemId >= ItemLoader.ItemCount) continue;
            entryByItem[itemId] = new DynamicSourceEntry
            {
                ItemType = itemId,
                Kind = kind,
                SourceLabel = sourceLabel
            };
        }

        foreach (CfgFlagSpec spec in flagSpecs)
        {
            HashSet<int> withoutFlag = RunFlagGatedCfgBfs(
                insns, offsetToIdx, itemsAtIdx,
                spec.Tokens.Count > 0 ? spec.Tokens : null,
                localToFlagToken,
                inlineFlagTokenByIdx,
                spec.ArrayAccesses.Count > 0 ? spec.ArrayAccesses : null);

            foreach (var (itemId, entry) in entryByItem)
            {
                if (withoutFlag.Contains(itemId)) continue;
                if (!entry.GateLabels.Contains(spec.Label))
                {
                    entry.GateLabels.Add(spec.Label);
                    entry.RequiredClauses.Add(new List<Func<bool>> { spec.Evaluate });
                }
                if (spec.EstProg > entry.MinEstimatedProgression)
                    entry.MinEstimatedProgression = spec.EstProg;
            }
        }

        if (testAnyEarlyBossGroup)
        {
            var earlyTokens = new HashSet<int>();
            foreach (CfgFlagSpec spec in flagSpecs)
            {
                string low = spec.Label.ToLowerInvariant();
                if (low.Contains("downedboss1") || low.Contains("downedboss2") || low.Contains("downedboss3") ||
                    low.Contains("downedqueenbee") || low.Contains("hardmode"))
                {
                    foreach (int tk in spec.Tokens) earlyTokens.Add(tk);
                }
            }
            if (earlyTokens.Count >= 2)
            {
                HashSet<int> withoutAnyEarly = RunFlagGatedCfgBfs(insns, offsetToIdx, itemsAtIdx, earlyTokens, localToFlagToken, inlineFlagTokenByIdx, null);
                foreach (var (itemId, entry) in entryByItem)
                {
                    if (withoutAnyEarly.Contains(itemId) || entry.RequiredClauses.Count > 0) continue;
                    entry.GateLabels.Add("AnyEarlyBoss");
                    entry.RequiredClauses.Add(new List<Func<bool>>
                    {
                        () => NPC.downedBoss1 || NPC.downedBoss2 || NPC.downedBoss3 || NPC.downedQueenBee || Main.hardMode
                    });
                    if (entry.MinEstimatedProgression < 2f)
                        entry.MinEstimatedProgression = 2f;
                }
            }
        }

        foreach (DynamicSourceEntry entry in entryByItem.Values)
            results.Add(entry);

        return results;
    }

    private static List<CfgFlagSpec> DiscoverMethodFlagSpecs(
        List<IlInstruction> insns,
        Module module,
        Type[] typeArgs,
        Type[] methodArgs,
        bool includeZoneGetters,
        bool includeHelpers,
        Assembly ownerAssembly)
    {
        var byLabel = new Dictionary<string, CfgFlagSpec>(StringComparer.OrdinalIgnoreCase);

        void AddSpec(int token, string label, float estProg, Func<bool> eval, bool isCore)
        {
            if (token == 0 || eval == null) return;
            if (!byLabel.TryGetValue(label, out CfgFlagSpec spec))
            {
                spec = new CfgFlagSpec { Label = label, EstProg = estProg, Evaluate = eval, IsProgressionCore = isCore };
                byLabel[label] = spec;
            }
            spec.Tokens.Add(token);
        }

        void AddArraySpec(int arrToken, int idx, string label, float estProg, Func<bool> eval)
        {
            if (arrToken == 0 || eval == null) return;
            if (!byLabel.TryGetValue(label, out CfgFlagSpec spec))
            {
                spec = new CfgFlagSpec { Label = label, EstProg = estProg, Evaluate = eval, IsProgressionCore = true };
                byLabel[label] = spec;
            }
            spec.ArrayAccesses.Add((arrToken, idx));
        }

        void TryAddZoneFlag(int token, string zoneName)
        {
            FlagRef zFlag = TryBuildZoneFlagRef(zoneName);
            if (zFlag != null)
                AddSpec(token, zFlag.Label, EstimateFlagProgression(zFlag.Label), zFlag.Evaluate, zFlag.IsProgressionCore);
        }

        for (int i = 0; i < insns.Count; i++)
        {
            IlInstruction ins = insns[i];

            // Static bool[] array element access: `ldsfld/call static bool[]; ldc.i4 <idx>; ldelem.u1/i1`
            // (e.g. Fargo's Souls `WorldSavingSystem.DownedBoss[(int)boss]`).
            if ((ins.Op == OpCodes.Ldsfld || ins.Op == OpCodes.Call) &&
                i + 2 < insns.Count &&
                TryGetConstInt(insns[i + 1], out int elemIdx) && elemIdx >= 0 &&
                (insns[i + 2].Op == OpCodes.Ldelem_U1 || insns[i + 2].Op == OpCodes.Ldelem_I1))
            {
                try
                {
                    if (ins.Op == OpCodes.Ldsfld)
                    {
                        FieldInfo fi = module.ResolveField(ins.IntOperand, typeArgs, methodArgs);
                        if (fi != null && fi.IsStatic && fi.FieldType == typeof(bool[]) &&
                            fi.Name.Contains("downed", StringComparison.OrdinalIgnoreCase))
                        {
                            int capturedIdx = elemIdx;
                            string lbl = $"{fi.DeclaringType?.Name}.{fi.Name}[{capturedIdx}]";
                            AddArraySpec(ins.IntOperand, capturedIdx, lbl, 0f,
                                () => fi.GetValue(null) is bool[] arr && capturedIdx < arr.Length && arr[capturedIdx]);
                            continue;
                        }
                    }
                    else
                    {
                        MethodBase mb = module.ResolveMethod(ins.IntOperand, typeArgs, methodArgs);
                        if (mb is MethodInfo mi && mi.IsStatic && mi.ReturnType == typeof(bool[]) && mi.GetParameters().Length == 0 &&
                            mi.Name.Contains("downed", StringComparison.OrdinalIgnoreCase))
                        {
                            int capturedIdx = elemIdx;
                            string lbl = $"{mi.DeclaringType?.Name}.{mi.Name}[{capturedIdx}]";
                            AddArraySpec(ins.IntOperand, capturedIdx, lbl, 0f,
                                () => mi.Invoke(null, null) is bool[] arr && capturedIdx < arr.Length && arr[capturedIdx]);
                            continue;
                        }
                    }
                }
                catch { }
            }

            if (ins.Op == OpCodes.Ldsfld)
            {
                try
                {
                    FieldInfo fi = module.ResolveField(ins.IntOperand, typeArgs, methodArgs);
                    if (fi == null || !fi.IsStatic || fi.FieldType != typeof(bool)) continue;
                    ProgressionRules.ClassifyStaticFlag(fi.DeclaringType?.Name, fi.Name, out bool accepted, out bool isCore);
                    bool isWorldSeedOrMode = !accepted && ProgressionRules.IsWorldSeedOrModeFlag(fi.Name);
                    if (!accepted && !isWorldSeedOrMode) continue;

                    string lbl = $"{fi.DeclaringType?.Name}.{fi.Name}";
                    float est = isCore ? EstimateFlagProgression(lbl) : 0f;
                    AddSpec(ins.IntOperand, lbl, est, () => (bool)fi.GetValue(null), isCore);
                }
                catch { }
            }
            else if (includeZoneGetters && ins.Op == OpCodes.Ldfld)
            {
                try
                {
                    FieldInfo fi = module.ResolveField(ins.IntOperand, typeArgs, methodArgs);
                    if (fi != null && !fi.IsStatic && fi.FieldType == typeof(bool) &&
                        fi.Name.StartsWith("Zone", StringComparison.Ordinal))
                    {
                        TryAddZoneFlag(ins.IntOperand, fi.Name);
                    }
                }
                catch { }
            }
            else if (ins.Op == OpCodes.Call || ins.Op == OpCodes.Callvirt)
            {
                try
                {
                    MethodBase mb = module.ResolveMethod(ins.IntOperand, typeArgs, methodArgs);
                    if (mb is not MethodInfo mi || mi.ReturnType != typeof(bool)) continue;

                    // Generic `Player.InModBiome<TBiome>()` -> inherit any progression gates extracted from TBiome.IsBiomeActive.
                    if (includeZoneGetters && mi.Name == "InModBiome" && mi.IsGenericMethod)
                    {
                        Type biomeType = mi.GetGenericArguments().FirstOrDefault();
                        if (biomeType != null)
                        {
                            if (ModBiomeGates.TryGetValue(biomeType, out SpawnGateInfo bg) && bg.RequiredClauses.Count > 0)
                            {
                                AddSpec(ins.IntOperand, $"Biome.{biomeType.Name}", bg.MinEstimatedProgression,
                                    () => EvaluateClauses(bg.RequiredClauses), isCore: true);
                            }
                            else
                            {
                                TryAddZoneFlag(ins.IntOperand, biomeType.Name);
                            }
                        }
                        continue;
                    }

                    if (mi.IsStatic && mi.GetParameters().Length == 0)
                    {
                        ProgressionRules.ClassifyStaticFlag(mi.DeclaringType?.Name, mi.Name, out bool accepted, out bool isCore);
                        bool isWorldSeedOrMode = !accepted && ProgressionRules.IsWorldSeedOrModeFlag(mi.Name);
                        if (accepted || isWorldSeedOrMode)
                        {
                            string lbl = $"{mi.DeclaringType?.Name}.{mi.Name}";
                            float est = isCore ? EstimateFlagProgression(lbl) : 0f;
                            AddSpec(ins.IntOperand, lbl, est, () => (bool)mi.Invoke(null, null), isCore);
                            continue;
                        }
                    }

                    // Zone/biome getters and helpers (e.g. Player.get_ZoneHallow, CalamityPlayer.get_ZoneAbyssLayer3,
                    // CalamityUtils.InAstral, CalamityUtils.PillarZone).
                    if (includeZoneGetters)
                    {
                        FlagRef zFlag = TryBuildZoneFlagRef(mi.Name);
                        if (zFlag != null)
                        {
                            AddSpec(ins.IntOperand, zFlag.Label, EstimateFlagProgression(zFlag.Label), zFlag.Evaluate, zFlag.IsProgressionCore);
                            continue;
                        }
                    }

                    // 1-hop same-mod helper method resolution (catches mod-specific helper methods that wrap
                    // Main.hardMode / downed* / ZoneHallow checks without requiring hardcoded method names).
                    if (includeHelpers && ownerAssembly != null && mi.DeclaringType?.Assembly == ownerAssembly)
                    {
                        List<CfgFlagSpec> helperGates = ResolveHelperMethodGates(mi);
                        foreach (CfgFlagSpec hg in helperGates)
                            AddSpec(ins.IntOperand, hg.Label, hg.EstProg, hg.Evaluate, hg.IsProgressionCore);
                    }
                }
                catch { }
            }
        }

        return byLabel.Values.ToList();
    }

    private static List<CfgFlagSpec> ResolveHelperMethodGates(MethodInfo helper)
    {
        if (helper == null) return new List<CfgFlagSpec>();
        if (HelperFlagCache.TryGetValue(helper, out List<CfgFlagSpec> cached))
            return cached;

        // Pre-seed empty list to guard against recursive helpers.
        var empty = new List<CfgFlagSpec>();
        HelperFlagCache[helper] = empty;

        try
        {
            byte[] il = helper.GetMethodBody()?.GetILAsByteArray();
            if (il == null || il.Length < 4 || il.Length > 256)
                return empty;

            SpawnGateInfo info = AnalyzeBoolMethodWithCfg(helper);
            if (info == null || info.RequiredClauses.Count == 0)
                return empty;

            var list = new List<CfgFlagSpec>(info.RequiredClauses.Count);
            for (int i = 0; i < info.RequiredClauses.Count && i < info.GateLabels.Count; i++)
            {
                List<Func<bool>> clause = info.RequiredClauses[i];
                list.Add(new CfgFlagSpec
                {
                    Label = info.GateLabels[i],
                    EstProg = EstimateFlagProgression(info.GateLabels[i]),
                    Evaluate = () => EvaluateClauses(new List<List<Func<bool>>> { clause }),
                    IsProgressionCore = true
                });
            }
            HelperFlagCache[helper] = list;
            return list;
        }
        catch
        {
            return empty;
        }
    }

    // Vanilla Traveling Merchant (SetupTravelShop_GetItem and SetupTravelShop_GetPainting)
    private static int AnalyzeVanillaTravelShop()
    {
        int count = 0;
        try
        {
            var methods = new[]
            {
                typeof(Chest).GetMethod("SetupTravelShop_GetItem", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic),
                typeof(Chest).GetMethod("SetupTravelShop_GetPainting", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            };

            foreach (MethodInfo mi in methods)
            {
                if (mi == null) continue;
                var entries = AnalyzeItemProducingMethod(
                    mi,
                    DynamicSourceKind.TravelShop,
                    "Shop: Traveling Merchant",
                    ExtractStindI4ItemMap,
                    includeZoneGetters: false,
                    testAnyEarlyBossGroup: true);
                foreach (var e in entries)
                {
                    RegisterDynamicSource(e);
                    count++;
                }
            }
        }
        catch { }
        return count;
    }

    // Vanilla fishing (Projectile.FishingCheck_RollItemDrop)
    private static int AnalyzeVanillaFishing()
    {
        int count = 0;
        try
        {
            MethodInfo mi = typeof(Projectile).GetMethod(
                "FishingCheck_RollItemDrop",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (mi == null) return 0;

            var entries = AnalyzeItemProducingMethod(
                mi,
                DynamicSourceKind.Fishing,
                "Fishing",
                ExtractFishingRollItemMap,
                includeZoneGetters: true,
                testAnyEarlyBossGroup: false);
            foreach (var e in entries)
            {
                RegisterDynamicSource(e);
                count++;
            }
        }
        catch { }
        return count;
    }

    // Modded fishing across all loaded ModPlayer.CatchFish overrides
    private static int AnalyzeModPlayerCatchFish()
    {
        int count = 0;
        try
        {
            foreach (Mod mod in ModLoader.Mods)
            {
                if (mod == null) continue;
                IEnumerable<ModPlayer> modPlayers;
                try { modPlayers = mod.GetContent<ModPlayer>(); }
                catch { continue; }

                foreach (ModPlayer mp in modPlayers)
                {
                    if (mp == null) continue;
                    MethodInfo cf = FindCatchFishOverride(mp.GetType());
                    if (cf == null) continue;

                    var entries = AnalyzeItemProducingMethod(
                        cf,
                        DynamicSourceKind.Fishing,
                        "Fishing",
                        ExtractModCatchFishItemMap,
                        includeZoneGetters: true,
                        testAnyEarlyBossGroup: false);
                    foreach (var e in entries)
                    {
                        RegisterDynamicSource(e);
                        count++;
                    }
                }
            }
        }
        catch { }
        return count;
    }

    private static MethodInfo FindCatchFishOverride(Type t)
    {
        while (t != null && t != typeof(ModPlayer) && t != typeof(object))
        {
            MethodInfo mi = t.GetMethod("CatchFish", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            if (mi != null) return mi;
            t = t.BaseType;
        }
        return null;
    }

    // Vanilla Angler quest rewards (MainReward, Decoration, Bait)
    private static int AnalyzeVanillaAnglerRewards()
    {
        int count = 0;
        try
        {
            var methods = new[]
            {
                typeof(Player).GetMethod("GetAnglerReward_MainReward", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
                typeof(Player).GetMethod("GetAnglerReward_Decoration", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
                typeof(Player).GetMethod("GetAnglerReward_Bait", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            };

            foreach (MethodInfo mi in methods)
            {
                if (mi == null) continue;
                var entries = AnalyzeItemProducingMethod(
                    mi,
                    DynamicSourceKind.AnglerReward,
                    "Angler Quest Reward",
                    ExtractAnglerRewardItemMap,
                    includeZoneGetters: false,
                    testAnyEarlyBossGroup: false);
                foreach (var e in entries)
                {
                    RegisterDynamicSource(e);
                    count++;
                }
            }
        }
        catch { }
        return count;
    }

    // Vanilla tree-shaking fruits (WorldGen.ShakeTree), gated by TreeTypes biome.
    private static int AnalyzeVanillaTreeShakeFruits()
    {
        int count = 0;
        try
        {
            MethodInfo shake = typeof(WorldGen).GetMethod(
                "ShakeTree",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            byte[] il = shake?.GetMethodBody()?.GetILAsByteArray();
            if (il == null || il.Length < 32) return 0;

            List<IlInstruction> insns = DecodeInstructions(il);
            Module module = shake.Module;

            int treeTypeLocal = -1;
            for (int i = 0; i + 1 < insns.Count; i++)
            {
                if (insns[i].Op == OpCodes.Call)
                {
                    try
                    {
                        MethodBase mb = module.ResolveMethod(insns[i].IntOperand);
                        if (mb?.Name == "GetTreeType" && TryGetStlocIndex(insns[i + 1], out int loc))
                        {
                            treeTypeLocal = loc;
                            break;
                        }
                    }
                    catch { }
                }
            }

            int currentTreeType = -1;
            int currentTreeEndOffset = -1;
            var seen = new HashSet<int>();
            for (int i = 0; i < insns.Count; i++)
            {
                if (currentTreeType >= 0 && currentTreeEndOffset >= 0 && insns[i].Offset >= currentTreeEndOffset)
                {
                    currentTreeType = -1;
                    currentTreeEndOffset = -1;
                }

                if (treeTypeLocal >= 0 && TryGetLdlocIndex(insns[i], out int loc) && loc == treeTypeLocal &&
                    i + 2 < insns.Count && TryGetConstInt(insns[i + 1], out int tv) &&
                    (insns[i + 2].Op == OpCodes.Bne_Un || insns[i + 2].Op == OpCodes.Bne_Un_S))
                {
                    int targetOffset = insns[i + 2].NextOffset + insns[i + 2].IntOperand;
                    if (targetOffset > insns[i + 2].NextOffset)
                    {
                        currentTreeType = tv;
                        currentTreeEndOffset = targetOffset;
                    }
                }

                if (!TryGetConstInt(insns[i], out int itemId)) continue;
                if (itemId <= 0 || itemId >= ItemID.Sets.IsFood.Length || !ItemID.Sets.IsFood[itemId]) continue;
                if (!seen.Add(itemId)) continue;

                var entry = new DynamicSourceEntry
                {
                    ItemType = itemId,
                    Kind = DynamicSourceKind.TreeShake,
                    SourceLabel = "Tree Shaking"
                };

                if (currentTreeType == (int)Terraria.Enums.TreeTypes.Corrupt ||
                    currentTreeType == (int)Terraria.Enums.TreeTypes.PalmCorrupt)
                {
                    entry.GateLabels.Add("TreeTypes.Corrupt");
                    entry.RequiredClauses.Add(new List<Func<bool>> { () => !WorldGen.crimson || Main.hardMode || Main.drunkWorld });
                }
                else if (currentTreeType == (int)Terraria.Enums.TreeTypes.Crimson ||
                         currentTreeType == (int)Terraria.Enums.TreeTypes.PalmCrimson)
                {
                    entry.GateLabels.Add("TreeTypes.Crimson");
                    entry.RequiredClauses.Add(new List<Func<bool>> { () => WorldGen.crimson || Main.hardMode || Main.drunkWorld });
                }
                else if (currentTreeType == (int)Terraria.Enums.TreeTypes.Hallowed ||
                         currentTreeType == (int)Terraria.Enums.TreeTypes.PalmHallowed)
                {
                    entry.GateLabels.Add("TreeTypes.Hallowed");
                    entry.RequiredClauses.Add(new List<Func<bool>> { () => Main.hardMode });
                    entry.MinEstimatedProgression = 7f;
                }

                RegisterDynamicSource(entry);
                count++;
            }
        }
        catch { }
        return count;
    }

    private static void AddEmit(Dictionary<int, List<int>> map, int idx, int itemId)
    {
        if (itemId <= 0 || itemId >= ItemLoader.ItemCount) return;
        if (!map.TryGetValue(idx, out List<int> list))
            map[idx] = list = new List<int>(2);
        if (!list.Contains(itemId))
            list.Add(itemId);
    }

    private static bool TryResolveItemProducerAt(
        List<IlInstruction> insns,
        int idx,
        Module module,
        Type[] typeArgs,
        Type[] methodArgs,
        out int itemId)
    {
        itemId = 0;
        if (idx < 0 || idx >= insns.Count) return false;
        IlInstruction ins = insns[idx];

        if (TryGetConstInt(ins, out int val) && val > 0 && val < ItemID.Count)
        {
            itemId = val;
            return true;
        }

        if (ins.Op == OpCodes.Call)
        {
            try
            {
                MethodBase mb = module.ResolveMethod(ins.IntOperand, typeArgs, methodArgs);
                if (mb is MethodInfo mi && mi.DeclaringType == typeof(ModContent) &&
                    mi.Name == "ItemType" && mi.IsGenericMethod && mi.GetParameters().Length == 0)
                {
                    object res = mi.Invoke(null, null);
                    if (res is int modItemId && modItemId > 0 && modItemId < ItemLoader.ItemCount)
                    {
                        itemId = modItemId;
                        return true;
                    }
                }
            }
            catch { }
        }

        return false;
    }

    private static void CollectProducersFeedingSink(
        List<IlInstruction> insns,
        Dictionary<int, int> offsetToIdx,
        int sinkIdx,
        Module module,
        Type[] typeArgs,
        Type[] methodArgs,
        Dictionary<int, List<int>> map)
    {
        if (sinkIdx <= 0) return;

        if (TryResolveItemProducerAt(insns, sinkIdx - 1, module, typeArgs, methodArgs, out int directId))
            AddEmit(map, sinkIdx - 1, directId);

        int sinkOffset = insns[sinkIdx].Offset;
        int lookbackStart = Math.Max(1, sinkIdx - 12);
        for (int k = lookbackStart; k < sinkIdx; k++)
        {
            if ((insns[k].Op == OpCodes.Br || insns[k].Op == OpCodes.Br_S) &&
                insns[k].NextOffset + insns[k].IntOperand == sinkOffset)
            {
                if (TryResolveItemProducerAt(insns, k - 1, module, typeArgs, methodArgs, out int branchId))
                    AddEmit(map, k - 1, branchId);
            }
        }

        if (sinkIdx >= 4 && insns[sinkIdx - 1].Op == OpCodes.Call)
        {
            try
            {
                MethodBase mb = module.ResolveMethod(insns[sinkIdx - 1].IntOperand, typeArgs, methodArgs);
                if (mb is MethodInfo mi && mi.Name == "NextFromList" && mi.IsGenericMethod)
                {
                    Type elemType = mi.GetGenericArguments()[0];
                    if (elemType == typeof(short) || elemType == typeof(int))
                        ExtractArrayInitializerItems(insns, sinkIdx - 1, elemType, module, typeArgs, methodArgs, map);
                }
            }
            catch { }
        }
    }

    private static void ExtractArrayInitializerItems(
        List<IlInstruction> insns,
        int callIdx,
        Type elemType,
        Module module,
        Type[] typeArgs,
        Type[] methodArgs,
        Dictionary<int, List<int>> map)
    {
        for (int k = callIdx - 1; k >= Math.Max(2, callIdx - 8); k--)
        {
            if (insns[k].Op == OpCodes.Call)
            {
                try
                {
                    MethodBase mb = module.ResolveMethod(insns[k].IntOperand, typeArgs, methodArgs);
                    if (mb?.Name == "InitializeArray" && insns[k - 1].Op == OpCodes.Ldtoken)
                    {
                        FieldInfo fi = module.ResolveField(insns[k - 1].IntOperand, typeArgs, methodArgs);
                        int len = 0;
                        for (int j = k - 2; j >= Math.Max(0, k - 6); j--)
                        {
                            if (insns[j].Op == OpCodes.Newarr && j > 0 && TryGetConstInt(insns[j - 1], out int arrLen))
                            {
                                len = arrLen;
                                break;
                            }
                        }
                        if (fi != null && len > 0 && len <= 64)
                        {
                            Array arr = Array.CreateInstance(elemType, len);
                            RuntimeHelpers.InitializeArray(arr, fi.FieldHandle);
                            foreach (object v in arr)
                                AddEmit(map, callIdx, Convert.ToInt32(v));
                            return;
                        }
                    }
                }
                catch { }
            }
        }

        for (int k = callIdx - 1; k >= Math.Max(1, callIdx - 32); k--)
        {
            if (insns[k].Op == OpCodes.Newarr) break;
            if ((insns[k].Op == OpCodes.Stelem_I2 || insns[k].Op == OpCodes.Stelem_I4) &&
                TryResolveItemProducerAt(insns, k - 1, module, typeArgs, methodArgs, out int elemId))
            {
                AddEmit(map, k - 1, elemId);
            }
        }
    }

    private static bool IsStindTargetingArg(List<IlInstruction> insns, int stindIdx, int expectedArgIdx)
    {
        int start = Math.Max(0, stindIdx - 14);
        for (int k = stindIdx - 1; k >= start; k--)
        {
            OpCode op = insns[k].Op;
            if (op == OpCodes.Stind_I4 || op == OpCodes.Stind_Ref || op == OpCodes.Ret)
                break;
            int argIdx = -1;
            if (op == OpCodes.Ldarg_0) argIdx = 0;
            else if (op == OpCodes.Ldarg_1) argIdx = 1;
            else if (op == OpCodes.Ldarg_2) argIdx = 2;
            else if (op == OpCodes.Ldarg_3) argIdx = 3;
            else if (op == OpCodes.Ldarg_S || op == OpCodes.Ldarg) argIdx = insns[k].IntOperand;

            if (argIdx >= 2)
                return argIdx == expectedArgIdx;
        }
        return false;
    }

    private static Dictionary<int, List<int>> ExtractStindI4ItemMap(
        List<IlInstruction> insns, Dictionary<int, int> offsetToIdx, Module module, Type[] typeArgs, Type[] methodArgs)
    {
        var map = new Dictionary<int, List<int>>();
        for (int i = 1; i < insns.Count; i++)
        {
            if (insns[i].Op == OpCodes.Stind_I4 && IsStindTargetingArg(insns, i, expectedArgIdx: 2))
                CollectProducersFeedingSink(insns, offsetToIdx, i, module, typeArgs, methodArgs, map);
        }
        return map;
    }

    private static Dictionary<int, List<int>> ExtractFishingRollItemMap(
        List<IlInstruction> insns, Dictionary<int, int> offsetToIdx, Module module, Type[] typeArgs, Type[] methodArgs)
    {
        var map = new Dictionary<int, List<int>>();
        FieldInfo rolledField = typeof(FishingAttempt).GetField("rolledItemDrop", BindingFlags.Instance | BindingFlags.Public);
        int rolledToken = rolledField?.MetadataToken ?? 0;

        for (int i = 1; i < insns.Count; i++)
        {
            if (insns[i].Op == OpCodes.Stfld && insns[i].IntOperand == rolledToken)
                CollectProducersFeedingSink(insns, offsetToIdx, i, module, typeArgs, methodArgs, map);
        }
        return map;
    }

    private static Dictionary<int, List<int>> ExtractModCatchFishItemMap(
        List<IlInstruction> insns, Dictionary<int, int> offsetToIdx, Module module, Type[] typeArgs, Type[] methodArgs)
    {
        var map = new Dictionary<int, List<int>>();
        for (int i = 0; i < insns.Count; i++)
        {
            if (insns[i].Op == OpCodes.Call)
            {
                if (i + 1 < insns.Count)
                {
                    OpCode nextOp = insns[i + 1].Op;
                    if (nextOp == OpCodes.Beq || nextOp == OpCodes.Beq_S ||
                        nextOp == OpCodes.Bne_Un || nextOp == OpCodes.Bne_Un_S ||
                        nextOp == OpCodes.Ceq)
                    {
                        continue;
                    }
                    if (nextOp == OpCodes.Call || nextOp == OpCodes.Callvirt)
                    {
                        try
                        {
                            MethodBase nextMb = module.ResolveMethod(insns[i + 1].IntOperand, typeArgs, methodArgs);
                            if (nextMb != null && nextMb.Name.Contains("HasItem", StringComparison.OrdinalIgnoreCase))
                                continue;
                        }
                        catch { }
                    }
                }
                if (TryResolveItemProducerAt(insns, i, module, typeArgs, methodArgs, out int modItemId))
                    AddEmit(map, i, modItemId);
            }
            else if (insns[i].Op == OpCodes.Stind_I4 && IsStindTargetingArg(insns, i, expectedArgIdx: 2))
            {
                CollectProducersFeedingSink(insns, offsetToIdx, i, module, typeArgs, methodArgs, map);
            }
        }
        return map;
    }

    private static Dictionary<int, List<int>> ExtractAnglerRewardItemMap(
        List<IlInstruction> insns, Dictionary<int, int> offsetToIdx, Module module, Type[] typeArgs, Type[] methodArgs)
    {
        var map = new Dictionary<int, List<int>>();
        for (int i = 1; i < insns.Count; i++)
        {
            if (insns[i].Op != OpCodes.Call && insns[i].Op != OpCodes.Callvirt) continue;
            try
            {
                MethodBase mb = module.ResolveMethod(insns[i].IntOperand, typeArgs, methodArgs);
                if (mb == null) continue;
                if ((mb.DeclaringType == typeof(Item) && mb.Name == "SetDefaults") ||
                    (mb.DeclaringType == typeof(List<int>) && mb.Name == "Add"))
                {
                    CollectProducersFeedingSink(insns, offsetToIdx, i, module, typeArgs, methodArgs, map);
                }
            }
            catch { }
        }
        return map;
    }
}
