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

    // ModItem.CanUseItem progression gate analysis (catches items obtainable early
    // that refuse to activate until a boss or Hardmode flag is set).
    private static int AnalyzeAllModItemCanUseItem()
    {
        int gated = 0;
        for (int itemType = ItemID.Count; itemType < ItemLoader.ItemCount; itemType++)
        {
            ModItem mi = ItemLoader.GetItem(itemType);
            if (mi == null) continue;
            try
            {
                MethodInfo canUse = FindCanUseItemOverride(mi.GetType());
                if (canUse == null) continue;
                SpawnGateInfo info = AnalyzeBoolReturnGate(canUse);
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

    private static MethodInfo FindCanUseItemOverride(Type t)
    {
        while (t != null && t != typeof(ModItem) && t != typeof(object))
        {
            MethodInfo mi = t.GetMethod(
                "CanUseItem",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly,
                null,
                new[] { typeof(Player) },
                null);
            if (mi != null) return mi;
            t = t.BaseType;
        }
        return null;
    }

    private static SpawnGateInfo AnalyzeBoolReturnGate(MethodInfo mi)
    {
        byte[] il = mi.GetMethodBody()?.GetILAsByteArray();
        if (il == null || il.Length < 6) return null;

        List<Instruction> insns = DecodeInstructions(il);
        if (insns.Count < 3) return null;

        var offsetToIndex = new Dictionary<int, int>(insns.Count);
        for (int i = 0; i < insns.Count; i++)
            offsetToIndex[insns[i].Offset] = i;

        Module module = mi.Module;
        Type[] typeArgs = mi.DeclaringType?.IsGenericType == true ? mi.DeclaringType.GetGenericArguments() : Type.EmptyTypes;
        Type[] methodArgs = mi.IsGenericMethod ? mi.GetGenericArguments() : Type.EmptyTypes;

        // Only inspect leading guard clauses before any side-effecting call or altFunctionUse branch,
        // so right-click-only progression guards do not wrongly lock primary-attack items.
        var info = new SpawnGateInfo();
        var pendingOr = new List<(FlagRef Flag, int TargetOffset, bool IsKnown)>();

        for (int i = 0; i < insns.Count; i++)
        {
            Instruction cur = insns[i];
            if (pendingOr.Count > 0)
                pendingOr.RemoveAll(p => p.TargetOffset < cur.Offset);

            // Stop scanning if the method branches on Player.altFunctionUse (right-click mode only)
            if (cur.Op == OpCodes.Ldfld)
            {
                try
                {
                    FieldInfo fi = module.ResolveField(cur.IntOperand, typeArgs, methodArgs);
                    if (fi != null && fi.Name == "altFunctionUse")
                        break;
                }
                catch { }
            }

            bool isBrFalse = cur.Op == OpCodes.Brfalse || cur.Op == OpCodes.Brfalse_S;
            bool isBrTrue = cur.Op == OpCodes.Brtrue || cur.Op == OpCodes.Brtrue_S;
            if (!isBrFalse && !isBrTrue) continue;

            int branchTarget = cur.NextOffset + cur.IntOperand;
            FlagRef flag = i > 0 ? TryResolveFlagProducerAt(insns, i - 1, module, typeArgs, methodArgs) : null;

            if (isBrFalse)
            {
                if (IsFalseReturnAt(insns, offsetToIndex, branchTarget))
                {
                    var matchingOr = pendingOr.Where(p => p.TargetOffset == cur.NextOffset).ToList();
                    pendingOr.RemoveAll(p => p.TargetOffset == cur.NextOffset);

                    if (flag != null && matchingOr.All(m => m.IsKnown))
                    {
                        var clauseFlags = new List<FlagRef>();
                        foreach (var m in matchingOr) clauseFlags.Add(m.Flag);
                        clauseFlags.Add(flag);

                        if (clauseFlags.Any(f => f.IsProgressionCore))
                            AddClause(info, clauseFlags);
                    }
                }
            }
            else
            {
                if (IsFalseReturnAt(insns, offsetToIndex, cur.NextOffset))
                {
                    var matchingOr = pendingOr.Where(p => p.TargetOffset == branchTarget).ToList();
                    pendingOr.RemoveAll(p => p.TargetOffset == branchTarget);

                    if (flag != null && matchingOr.All(m => m.IsKnown))
                    {
                        var clauseFlags = new List<FlagRef>();
                        foreach (var m in matchingOr) clauseFlags.Add(m.Flag);
                        clauseFlags.Add(flag);

                        if (clauseFlags.Any(f => f.IsProgressionCore))
                            AddClause(info, clauseFlags);
                    }
                }
                else if (branchTarget > cur.NextOffset)
                {
                    pendingOr.Add((flag, branchTarget, flag != null));
                }
            }
        }

        return info.RequiredClauses.Count > 0 ? info : null;
    }

    private static bool IsFalseReturnAt(List<Instruction> insns, Dictionary<int, int> offsetToIndex, int offset)
    {
        if (!offsetToIndex.TryGetValue(offset, out int idx)) return false;
        Instruction cur = insns[idx];
        if (cur.Op != OpCodes.Ldc_I4_0) return false;
        if (idx + 1 >= insns.Count) return false;
        OpCode next = insns[idx + 1].Op;
        if (next == OpCodes.Ret) return true;

        if (next == OpCodes.Stloc || next == OpCodes.Stloc_S ||
            next == OpCodes.Stloc_0 || next == OpCodes.Stloc_1 || next == OpCodes.Stloc_2 || next == OpCodes.Stloc_3)
        {
            if (idx + 2 < insns.Count && (insns[idx + 2].Op == OpCodes.Br || insns[idx + 2].Op == OpCodes.Br_S))
                return true;
        }
        return false;
    }

    // Shared CFG reachability engine for item-producing methods. Supports static bool
    // fields, static bool getters, static bool[] arrays, and Player/ModPlayer Zone getters.
    private sealed class CfgFlagSpec
    {
        public HashSet<int> Tokens { get; } = new();
        public string Label { get; init; } = "";
        public float EstProg { get; init; }
        public Func<bool> Evaluate { get; init; }
    }

    private static List<DynamicSourceEntry> AnalyzeItemProducingMethod(
        MethodInfo method,
        DynamicSourceKind kind,
        string sourceLabel,
        Func<List<Instruction>, Dictionary<int, int>, Module, Type[], Type[], Dictionary<int, List<int>>> extractItemEmitMap,
        bool includeZoneGetters,
        bool testAnyEarlyBossGroup)
    {
        var results = new List<DynamicSourceEntry>();
        if (method == null) return results;

        byte[] il = method.GetMethodBody()?.GetILAsByteArray();
        if (il == null || il.Length < 12) return results;

        List<Instruction> insns = DecodeInstructions(il);
        if (insns.Count == 0) return results;

        var offsetToIdx = new Dictionary<int, int>(insns.Count);
        for (int i = 0; i < insns.Count; i++)
            offsetToIdx[insns[i].Offset] = i;

        Module module = method.Module;
        Type[] typeArgs = method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : Type.EmptyTypes;
        Type[] methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : Type.EmptyTypes;

        Dictionary<int, List<int>> itemsAtIdx = extractItemEmitMap(insns, offsetToIdx, module, typeArgs, methodArgs);
        if (itemsAtIdx.Count == 0) return results;

        // Discover every progression flag & gated biome getter actually referenced in this method's IL
        List<CfgFlagSpec> flagSpecs = DiscoverMethodFlagSpecs(insns, module, typeArgs, methodArgs, includeZoneGetters);

        // Map local variable slots that unambiguously cache a discovered flag (e.g. `bool corrupt = player.ZoneCorrupt;`)
        Dictionary<int, int> localToFlagToken = DiscoverFlagCachedLocals(insns, flagSpecs);

        // Also detect inline conditional-add calls: `list.AddWithCondition(ItemType<T>(), flag)`
        Dictionary<int, int> inlineFlagTokenByIdx = DiscoverInlineFlagGuards(insns, flagSpecs);

        // Baseline BFS with all flags enabled
        HashSet<int> allItems = RunFlagGatedCfgBfs(insns, offsetToIdx, itemsAtIdx, disabledTokens: null, localToFlagToken, inlineFlagTokenByIdx);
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

        // Disable each discovered flag one by one to find items gated by that flag.
        foreach (CfgFlagSpec spec in flagSpecs)
        {
            HashSet<int> withoutFlag = RunFlagGatedCfgBfs(insns, offsetToIdx, itemsAtIdx, spec.Tokens, localToFlagToken, inlineFlagTokenByIdx);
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

        // Optional OR-group test (e.g. Travelling Merchant items unlocked after any early boss: EoC || Evil || Skeletron || Queen Bee || HM)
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
                HashSet<int> withoutAnyEarly = RunFlagGatedCfgBfs(insns, offsetToIdx, itemsAtIdx, earlyTokens, localToFlagToken, inlineFlagTokenByIdx);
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
        List<Instruction> insns,
        Module module,
        Type[] typeArgs,
        Type[] methodArgs,
        bool includeZoneGetters)
    {
        var byLabel = new Dictionary<string, CfgFlagSpec>(StringComparer.OrdinalIgnoreCase);

        void AddSpec(int token, string label, float estProg, Func<bool> eval)
        {
            if (token == 0 || eval == null) return;
            if (!byLabel.TryGetValue(label, out CfgFlagSpec spec))
            {
                spec = new CfgFlagSpec { Label = label, EstProg = estProg, Evaluate = eval };
                byLabel[label] = spec;
            }
            spec.Tokens.Add(token);
        }

        void TryAddZoneFlag(int token, string zoneName)
        {
            FlagRef zFlag = TryBuildZoneFlagRef(zoneName);
            if (zFlag != null)
                AddSpec(token, zFlag.Label, EstimateFlagProgression(zFlag.Label), zFlag.Evaluate);
        }

        foreach (Instruction ins in insns)
        {
            if (ins.Op == OpCodes.Ldsfld)
            {
                try
                {
                    FieldInfo fi = module.ResolveField(ins.IntOperand, typeArgs, methodArgs);
                    if (fi == null || !fi.IsStatic || fi.FieldType != typeof(bool)) continue;
                    ClassifyStaticFlag(fi.DeclaringType?.Name, fi.Name, out bool accepted, out bool isCore);
                    bool isWorldSeedOrMode = !accepted && IsWorldSeedOrModeFlag(fi.DeclaringType?.Name, fi.Name);
                    if (!accepted && !isWorldSeedOrMode) continue;

                    string lbl = $"{fi.DeclaringType?.Name}.{fi.Name}";
                    float est = isCore ? EstimateFlagProgression(lbl) : 0f;
                    AddSpec(ins.IntOperand, lbl, est, () => (bool)fi.GetValue(null));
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

                    if (mi.IsStatic && mi.GetParameters().Length == 0)
                    {
                        ClassifyStaticFlag(mi.DeclaringType?.Name, mi.Name, out bool accepted, out bool isCore);
                        bool isWorldSeedOrMode = !accepted && IsWorldSeedOrModeFlag(mi.DeclaringType?.Name, mi.Name);
                        if (!accepted && !isWorldSeedOrMode) continue;
                        string lbl = $"{mi.DeclaringType?.Name}.{mi.Name}";
                        float est = isCore ? EstimateFlagProgression(lbl) : 0f;
                        AddSpec(ins.IntOperand, lbl, est, () => (bool)mi.Invoke(null, null));
                    }
                    else if (includeZoneGetters && !mi.IsStatic && mi.GetParameters().Length == 0 &&
                             mi.Name.StartsWith("get_Zone", StringComparison.Ordinal))
                    {
                        TryAddZoneFlag(ins.IntOperand, mi.Name[4..]);
                    }
                }
                catch { }
            }
        }

        return byLabel.Values.ToList();
    }

    private static bool IsWorldSeedOrModeFlag(string declaringType, string memberName)
    {
        if (string.IsNullOrWhiteSpace(memberName)) return false;
        string m = memberName.ToLowerInvariant();
        if (m.StartsWith("get_")) m = m[4..];
        return m is "remixworld" or "drunkworld" or "notthebeesworld" or "getgoodworld"
            or "tenthanniversaryworld" or "dontstarveworld" or "notrapsworld" or "zenithworld"
            or "crimson" or "xmas" or "halloween";
    }

    private static bool TryGetStlocIndex(Instruction ins, out int localIdx)
    {
        if (ins.Op == OpCodes.Stloc_0) { localIdx = 0; return true; }
        if (ins.Op == OpCodes.Stloc_1) { localIdx = 1; return true; }
        if (ins.Op == OpCodes.Stloc_2) { localIdx = 2; return true; }
        if (ins.Op == OpCodes.Stloc_3) { localIdx = 3; return true; }
        if (ins.Op == OpCodes.Stloc_S || ins.Op == OpCodes.Stloc) { localIdx = ins.IntOperand; return true; }
        localIdx = -1;
        return false;
    }

    private static bool TryGetLdlocIndex(Instruction ins, out int localIdx)
    {
        if (ins.Op == OpCodes.Ldloc_0) { localIdx = 0; return true; }
        if (ins.Op == OpCodes.Ldloc_1) { localIdx = 1; return true; }
        if (ins.Op == OpCodes.Ldloc_2) { localIdx = 2; return true; }
        if (ins.Op == OpCodes.Ldloc_3) { localIdx = 3; return true; }
        if (ins.Op == OpCodes.Ldloc_S || ins.Op == OpCodes.Ldloc) { localIdx = ins.IntOperand; return true; }
        localIdx = -1;
        return false;
    }

    private static Dictionary<int, int> DiscoverFlagCachedLocals(List<Instruction> insns, List<CfgFlagSpec> flagSpecs)
    {
        var allFlagTokens = new HashSet<int>();
        foreach (CfgFlagSpec s in flagSpecs)
            foreach (int tk in s.Tokens) allFlagTokens.Add(tk);

        // Track locals initialized from a discovered flag whose only other writes (if any) are false (ldc.i4.0).
        // Whenever the source flag is false, those locals are always false throughout the method
        // (for example, FishingCheck_RollItemDrop caches ZoneCorrupt/ZoneCrimson in locals and clears them with ldc.i4.0).
        var nonZeroNonFlagWrite = new HashSet<int>();
        var flagWriteCount = new Dictionary<int, int>();
        var candidate = new Dictionary<int, int>();
        for (int i = 0; i < insns.Count; i++)
        {
            if (!TryGetStlocIndex(insns[i], out int locIdx)) continue;

            if (i > 0 &&
                (insns[i - 1].Op == OpCodes.Ldsfld || insns[i - 1].Op == OpCodes.Ldfld ||
                 insns[i - 1].Op == OpCodes.Call || insns[i - 1].Op == OpCodes.Callvirt) &&
                allFlagTokens.Contains(insns[i - 1].IntOperand))
            {
                flagWriteCount.TryGetValue(locIdx, out int fCnt);
                flagWriteCount[locIdx] = fCnt + 1;
                candidate[locIdx] = insns[i - 1].IntOperand;
            }
            else if (i > 0 && insns[i - 1].Op == OpCodes.Ldc_I4_0)
            {
                // Clearing a flag local to false preserves the "flag == false => local == false" invariant
            }
            else
            {
                nonZeroNonFlagWrite.Add(locIdx);
            }
        }

        var result = new Dictionary<int, int>();
        foreach (var (locIdx, flagTok) in candidate)
            if (!nonZeroNonFlagWrite.Contains(locIdx) && flagWriteCount.TryGetValue(locIdx, out int fCnt) && fCnt == 1)
                result[locIdx] = flagTok;
        return result;
    }

    private static Dictionary<int, int> DiscoverInlineFlagGuards(List<Instruction> insns, List<CfgFlagSpec> flagSpecs)
    {
        var allFlagTokens = new HashSet<int>();
        foreach (CfgFlagSpec s in flagSpecs)
            foreach (int tk in s.Tokens) allFlagTokens.Add(tk);

        var result = new Dictionary<int, int>();
        for (int i = 0; i + 2 < insns.Count; i++)
        {
            // Pattern: <itemProducer>; <flagProducer>; call AddWithCondition(...)
            if ((insns[i + 1].Op == OpCodes.Ldsfld || insns[i + 1].Op == OpCodes.Call || insns[i + 1].Op == OpCodes.Callvirt) &&
                allFlagTokens.Contains(insns[i + 1].IntOperand) &&
                (insns[i + 2].Op == OpCodes.Call || insns[i + 2].Op == OpCodes.Callvirt))
            {
                result[i] = insns[i + 1].IntOperand;
            }
        }
        return result;
    }

    private static int FollowSingleUnconditionalBr(List<Instruction> insns, Dictionary<int, int> offsetToIdx, int idx)
    {
        if (idx >= 0 && idx < insns.Count && (insns[idx].Op == OpCodes.Br || insns[idx].Op == OpCodes.Br_S))
        {
            int target = ResolveTargetIdx(offsetToIdx, insns[idx].NextOffset + insns[idx].IntOperand, insns.Count);
            if (target >= 0) return target;
        }
        return idx;
    }

    private static HashSet<int> RunFlagGatedCfgBfs(
        List<Instruction> insns,
        Dictionary<int, int> offsetToIdx,
        Dictionary<int, List<int>> emitsAtIdx,
        HashSet<int> disabledTokens,
        Dictionary<int, int> localToFlagToken,
        Dictionary<int, int> inlineFlagTokenByIdx)
    {
        var visited = new bool[insns.Count];
        var queue = new Queue<int>(1024);
        var found = new HashSet<int>();

        visited[0] = true;
        queue.Enqueue(0);

        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            Instruction cur = insns[i];

            if (emitsAtIdx.TryGetValue(i, out List<int> emitted))
            {
                bool blockedInline = disabledTokens != null &&
                    inlineFlagTokenByIdx != null &&
                    inlineFlagTokenByIdx.TryGetValue(i, out int inlineTok) &&
                    disabledTokens.Contains(inlineTok);
                if (!blockedInline)
                    foreach (int id in emitted) found.Add(id);
            }

            bool isDisabledFlagPush = cur.Op == OpCodes.Ldc_I4_0;
            if (!isDisabledFlagPush && disabledTokens != null)
            {
                if ((cur.Op == OpCodes.Ldsfld || cur.Op == OpCodes.Ldfld || cur.Op == OpCodes.Call || cur.Op == OpCodes.Callvirt) &&
                    disabledTokens.Contains(cur.IntOperand))
                {
                    isDisabledFlagPush = true;
                }
                else if (localToFlagToken != null &&
                         TryGetLdlocIndex(cur, out int locIdx) &&
                         localToFlagToken.TryGetValue(locIdx, out int cachedTok) &&
                         disabledTokens.Contains(cachedTok))
                {
                    isDisabledFlagPush = true;
                }
            }

            if (isDisabledFlagPush)
            {
                // Follow an optional single unconditional `br.s` (C# compiles `(cond && Main.hardMode) & other`
                // as `ldsfld Main.hardMode; br.s T; ldc.i4.0; T: ldloc other; and; brfalse`).
                int c = FollowSingleUnconditionalBr(insns, offsetToIdx, i + 1);
                if (c >= 0 && c < insns.Count)
                {
                    if (TryGetCondBranch(insns[c], out bool isBrFalse, out int brTarget))
                    {
                        int next = isBrFalse ? ResolveTargetIdx(offsetToIdx, brTarget, insns.Count) : c + 1;
                        EnqueueIfUnvisited(next, visited, queue);
                        continue;
                    }
                    if (c + 2 < insns.Count && IsSimpleSinglePush(insns[c].Op) && insns[c + 1].Op == OpCodes.And &&
                        TryGetCondBranch(insns[c + 2], out bool isAndBrFalse, out int andBrTarget))
                    {
                        int next = isAndBrFalse ? ResolveTargetIdx(offsetToIdx, andBrTarget, insns.Count) : c + 3;
                        EnqueueIfUnvisited(next, visited, queue);
                        continue;
                    }
                    if (c + 1 < insns.Count && insns[c].Op == OpCodes.And &&
                        TryGetCondBranch(insns[c + 1], out bool isPostAndBrFalse, out int postAndTarget))
                    {
                        int next = isPostAndBrFalse ? ResolveTargetIdx(offsetToIdx, postAndTarget, insns.Count) : c + 2;
                        EnqueueIfUnvisited(next, visited, queue);
                        continue;
                    }
                    // Handle negated flag patterns (`!flag`, `(!flag | other)`, `(other | !flag)`),
                    // such as `ldsfld Main.hardMode; ldc.i4.0; ceq; ldloc other; or; brtrue -> skip`.
                    if (cur.Op != OpCodes.Ldc_I4_0 &&
                        c + 2 < insns.Count && insns[c].Op == OpCodes.Ldc_I4_0 && insns[c + 1].Op == OpCodes.Ceq)
                    {
                        if (TryGetCondBranch(insns[c + 2], out bool isNegBrFalse, out int negTarget))
                        {
                            int next = isNegBrFalse ? c + 3 : ResolveTargetIdx(offsetToIdx, negTarget, insns.Count);
                            EnqueueIfUnvisited(next, visited, queue);
                            continue;
                        }
                        if (c + 4 < insns.Count && IsSimpleSinglePush(insns[c + 2].Op) && insns[c + 3].Op == OpCodes.Or &&
                            TryGetCondBranch(insns[c + 4], out bool isOrBrFalse, out int orTarget))
                        {
                            int next = isOrBrFalse ? c + 5 : ResolveTargetIdx(offsetToIdx, orTarget, insns.Count);
                            EnqueueIfUnvisited(next, visited, queue);
                            continue;
                        }
                        if (c + 3 < insns.Count && insns[c + 2].Op == OpCodes.Or &&
                            TryGetCondBranch(insns[c + 3], out bool isPostOrBrFalse, out int postOrTarget))
                        {
                            int next = isPostOrBrFalse ? c + 4 : ResolveTargetIdx(offsetToIdx, postOrTarget, insns.Count);
                            EnqueueIfUnvisited(next, visited, queue);
                            continue;
                        }
                    }
                }
            }

            if (cur.Op == OpCodes.Ret || cur.Op == OpCodes.Throw)
                continue;

            if (cur.Op == OpCodes.Br || cur.Op == OpCodes.Br_S)
            {
                EnqueueIfUnvisited(ResolveTargetIdx(offsetToIdx, cur.NextOffset + cur.IntOperand, insns.Count), visited, queue);
                continue;
            }

            if (cur.Op == OpCodes.Switch && cur.SwitchTargets != null)
            {
                foreach (int rel in cur.SwitchTargets)
                    EnqueueIfUnvisited(ResolveTargetIdx(offsetToIdx, cur.NextOffset + rel, insns.Count), visited, queue);
                EnqueueIfUnvisited(i + 1, visited, queue);
                continue;
            }

            if (cur.Op.OperandType == OperandType.InlineBrTarget || cur.Op.OperandType == OperandType.ShortInlineBrTarget)
                EnqueueIfUnvisited(ResolveTargetIdx(offsetToIdx, cur.NextOffset + cur.IntOperand, insns.Count), visited, queue);

            EnqueueIfUnvisited(i + 1, visited, queue);
        }

        return found;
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

            List<Instruction> insns = DecodeInstructions(il);
            Module module = shake.Module;

            // Find the local variable that stores `WorldGen.GetTreeType(...)`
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

            // Track active TreeTypes value (`Terraria.Enums.TreeTypes`: Corrupt=4, Crimson=5, Hallowed=7)
            // across each fruit section in WorldGen.ShakeTree
            int currentTreeType = -1;
            var seen = new HashSet<int>();
            for (int i = 0; i < insns.Count; i++)
            {
                if (treeTypeLocal >= 0 && TryGetLdlocIndex(insns[i], out int loc) && loc == treeTypeLocal &&
                    i + 2 < insns.Count && TryGetConstInt(insns[i + 1], out int tv) &&
                    (insns[i + 2].Op == OpCodes.Bne_Un || insns[i + 2].Op == OpCodes.Bne_Un_S ||
                     insns[i + 2].Op == OpCodes.Beq || insns[i + 2].Op == OpCodes.Beq_S))
                {
                    currentTreeType = tv;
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

    // Item-emission extractors map each produced item to its exact producer IL index
    // so branch-specific ternary writes stay attached to their own branch.
    private static void AddEmit(Dictionary<int, List<int>> map, int idx, int itemId)
    {
        if (itemId <= 0 || itemId >= ItemLoader.ItemCount) return;
        if (!map.TryGetValue(idx, out List<int> list))
            map[idx] = list = new List<int>(2);
        if (!list.Contains(itemId))
            list.Add(itemId);
    }

    private static bool TryResolveItemProducerAt(
        List<Instruction> insns,
        int idx,
        Module module,
        Type[] typeArgs,
        Type[] methodArgs,
        out int itemId)
    {
        itemId = 0;
        if (idx < 0 || idx >= insns.Count) return false;
        Instruction ins = insns[idx];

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
        List<Instruction> insns,
        Dictionary<int, int> offsetToIdx,
        int sinkIdx,
        Module module,
        Type[] typeArgs,
        Type[] methodArgs,
        Dictionary<int, List<int>> map)
    {
        if (sinkIdx <= 0) return;

        // Direct producer right before sink
        if (TryResolveItemProducerAt(insns, sinkIdx - 1, module, typeArgs, methodArgs, out int directId))
            AddEmit(map, sinkIdx - 1, directId);

        // Ternary arm jumping directly to sink (ldc.i4 X; br.s <sink>)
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

        // Inline array pool passed to Utils.NextFromList<short/int>
        if (sinkIdx >= 4 && insns[sinkIdx - 1].Op == OpCodes.Call)
        {
            try
            {
                MethodBase mb = module.ResolveMethod(insns[sinkIdx - 1].IntOperand, typeArgs, methodArgs);
                if (mb is MethodInfo mi && mi.Name == "NextFromList" && mi.IsGenericMethod)
                {
                    Type elemType = mi.GetGenericArguments()[0];
                    if (elemType == typeof(short) || elemType == typeof(int))
                    {
                        ExtractArrayInitializerItems(insns, sinkIdx - 1, elemType, module, typeArgs, methodArgs, map);
                    }
                }
            }
            catch { }
        }
    }

    private static void ExtractArrayInitializerItems(
        List<Instruction> insns,
        int callIdx,
        Type elemType,
        Module module,
        Type[] typeArgs,
        Type[] methodArgs,
        Dictionary<int, List<int>> map)
    {
        // Static blob initialization via RuntimeHelpers.InitializeArray(new T[N], ldtoken field).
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

        // Pattern B: Inline stelem.i2 / stelem.i4 element stores right before NextFromList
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

    private static bool IsStindTargetingArg(List<Instruction> insns, int stindIdx, int expectedArgIdx)
    {
        // Walk back a short window before stind.i4 to confirm which ref/out parameter address was pushed
        // (e.g. CatchFish has arg.2 = ref int itemDrop and arg.3 = ref int npcSpawn; never confuse them).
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
        List<Instruction> insns, Dictionary<int, int> offsetToIdx, Module module, Type[] typeArgs, Type[] methodArgs)
    {
        var map = new Dictionary<int, List<int>>();
        for (int i = 1; i < insns.Count; i++)
        {
            // SetupTravelShop_GetItem / SetupTravelShop_GetPainting write to `out int it` (arg.2)
            if (insns[i].Op == OpCodes.Stind_I4 && IsStindTargetingArg(insns, i, expectedArgIdx: 2))
                CollectProducersFeedingSink(insns, offsetToIdx, i, module, typeArgs, methodArgs, map);
        }
        return map;
    }

    private static Dictionary<int, List<int>> ExtractFishingRollItemMap(
        List<Instruction> insns, Dictionary<int, int> offsetToIdx, Module module, Type[] typeArgs, Type[] methodArgs)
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
        List<Instruction> insns, Dictionary<int, int> offsetToIdx, Module module, Type[] typeArgs, Type[] methodArgs)
    {
        var map = new Dictionary<int, List<int>>();
        for (int i = 0; i < insns.Count; i++)
        {
            // Capture every ModContent.ItemType<T>() call inside CatchFish (excluding bait/pole comparisons and HasItem checks)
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
                // Only capture writes to `ref int itemDrop` (arg.2), never `ref int npcSpawn` (arg.3)
                CollectProducersFeedingSink(insns, offsetToIdx, i, module, typeArgs, methodArgs, map);
            }
        }
        return map;
    }

    private static Dictionary<int, List<int>> ExtractAnglerRewardItemMap(
        List<Instruction> insns, Dictionary<int, int> offsetToIdx, Module module, Type[] typeArgs, Type[] methodArgs)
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
