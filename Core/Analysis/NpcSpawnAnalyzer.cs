using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Terraria;
using Terraria.GameContent.Bestiary;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Utilities;
using static ProgressionHelper.Core.IlCfgEngine;

namespace ProgressionHelper.Core;

/// <summary>
/// Reads Terraria.NPC.SpawnNPC, ModNPC.SpawnChance, GlobalNPC.EditSpawnPool, ModBiome.IsBiomeActive,
/// and ModItem.CanUseItem IL once at mod load via the shared IlCfgEngine CFG reachability solver.
/// </summary>
public static partial class NpcSpawnAnalyzer
{
    private sealed class FlagRef
    {
        public string Label { get; init; } = "";
        public Func<bool> Evaluate { get; init; }
        public bool IsProgressionCore { get; init; }
    }

    public sealed class SpawnGateInfo
    {
        // Conjunctive Normal Form (AND of OR-clauses): every clause must have at least one true flag.
        public List<List<Func<bool>>> RequiredClauses { get; } = new();
        public List<string> GateLabels { get; } = new();
        public float MinEstimatedProgression { get; set; }
        public bool IsZeroSpawnOnly { get; set; }
    }

    private static readonly Dictionary<int, SpawnGateInfo> GatesByNpc = new();
    private static readonly HashSet<int> NpcsWithSpawnChance = new();
    private static readonly HashSet<int> EditSpawnPoolNpcs = new();
    private static readonly HashSet<int> VanillaPreBossSpawnNpcs = new();
    private static readonly Dictionary<Type, SpawnGateInfo> ModBiomeGates = new();
    private static readonly Dictionary<MethodBase, List<CfgFlagSpec>> HelperFlagCache = new();

    public static void Unload()
    {
        GatesByNpc.Clear();
        NpcsWithSpawnChance.Clear();
        EditSpawnPoolNpcs.Clear();
        VanillaPreBossSpawnNpcs.Clear();
        ModBiomeGates.Clear();
        HelperFlagCache.Clear();
        UnloadDynamicContentGates();
    }

    public static bool HasSpawnChanceOverride(int npcId) =>
        NpcsWithSpawnChance.Contains(npcId) || EditSpawnPoolNpcs.Contains(npcId);

    /// <summary>
    /// True when Terraria.NPC.SpawnNPC IL proves this vanilla NPC can spawn with all progression flags disabled
    /// (Pre-Hardmode, Pre-Boss), so stat-based Hardmode heuristics should not override it.
    /// </summary>
    public static bool IsVanillaPreBossSpawnNpc(int npcId) => VanillaPreBossSpawnNpcs.Contains(npcId);

    /// <summary>
    /// True when NpcSpawnAnalyzer extracted at least one concrete progression flag gate
    /// (Main.hardMode, NPC.downed*, DownedBossSystem.*, SpawnCondition.*) rather than only `return 0f;`.
    /// Concrete progression gates must never be bypassed by Bestiary kill credits.
    /// </summary>
    public static bool HasExplicitProgressionGate(int npcId)
    {
        return GatesByNpc.TryGetValue(npcId, out SpawnGateInfo info) &&
               info.RequiredClauses.Count > 0 &&
               !info.IsZeroSpawnOnly;
    }

    public static void Build(Mod mod)
    {
        GatesByNpc.Clear();
        NpcsWithSpawnChance.Clear();
        EditSpawnPoolNpcs.Clear();
        VanillaPreBossSpawnNpcs.Clear();
        ModBiomeGates.Clear();
        HelperFlagCache.Clear();

        int biomeGated = AnalyzeAllModBiomes();
        int vanillaGated = AnalyzeVanillaSpawnNpc();
        int editPoolGated = AnalyzeAllGlobalEditSpawnPools();
        int moddedGated = 0;

        for (int npcId = NPCID.Count; npcId < NPCLoader.NPCCount; npcId++)
        {
            ModNPC mn = NPCLoader.GetNPC(npcId);
            if (mn == null) continue;

            try
            {
                MethodInfo sc = FindSpawnChanceOverride(mn.GetType());
                if (sc != null)
                {
                    SpawnGateInfo info = AnalyzeModNpcSpawnChance(sc);
                    bool isZeroOnly = info != null && info.IsZeroSpawnOnly;
                    if (!isZeroOnly)
                        NpcsWithSpawnChance.Add(npcId);

                    if (info != null && info.RequiredClauses.Count > 0)
                    {
                        // If EditSpawnPool can also spawn this NPC with fewer gates, keep EditSpawnPool's gate
                        // instead of forcing SpawnChance == 0 to override a real EditSpawnPool spawner.
                        if (isZeroOnly && EditSpawnPoolNpcs.Contains(npcId))
                            continue;

                        MergeNpcGateInfo(npcId, info);
                        moddedGated++;
                    }
                }
                else if (!EditSpawnPoolNpcs.Contains(npcId) && ShouldGateNonOverridingModNpc(npcId))
                {
                    // Base ModNPC.SpawnChance returns 0f. Hostile non-boss ModNPCs with no SpawnChance override,
                    // no EditSpawnPool registration, and no Pre-Boss biome Bestiary entry are scripted, subworld,
                    // or unlisted miniboss spawns and stay locked until killed in-world.
                    var zeroInfo = new SpawnGateInfo { MinEstimatedProgression = 7f, IsZeroSpawnOnly = true };
                    zeroInfo.GateLabels.Add("SpawnChance == 0 (Scripted / Special)");
                    zeroInfo.RequiredClauses.Add(new List<Func<bool>> { () => false });
                    GatesByNpc[npcId] = zeroInfo;
                    moddedGated++;
                }
            }
            catch { }
        }

        mod?.Logger.Info(
            $"[ProgressionHelper] NpcSpawnAnalyzer extracted dynamic spawn gates for " +
            $"{vanillaGated} vanilla + {moddedGated} modded NPCs ({editPoolGated} EditSpawnPool, {biomeGated} ModBiomes).");
        BuildDynamicContentGates(mod);
    }

    public static bool CanNpcSpawnLive(int npcId)
    {
        if (!GatesByNpc.TryGetValue(npcId, out SpawnGateInfo info) || info.RequiredClauses.Count == 0)
            return true;
        return EvaluateClauses(info.RequiredClauses);
    }

    public static float GetEstimatedMinProgression(int npcId)
    {
        return GatesByNpc.TryGetValue(npcId, out SpawnGateInfo info) ? info.MinEstimatedProgression : 0f;
    }

    private static bool ShouldGateNonOverridingModNpc(int npcId)
    {
        if (ContentSamples.NpcsByNetId == null || !ContentSamples.NpcsByNetId.TryGetValue(npcId, out NPC sample))
            return false;
        if (sample.townNPC || sample.friendly || sample.CountsAsACritter || sample.boss)
            return false;
        if (npcId >= 0 && npcId < NPCID.Sets.ShouldBeCountedAsBoss.Length && NPCID.Sets.ShouldBeCountedAsBoss[npcId])
            return false;

        // If the NPC is hidden in the Bestiary or has Hardmode/miniboss stats, require an in-world kill
        // rather than letting an unspawnable scripted/subworld NPC leak Pre-Boss loot.
        bool hiddenInBestiary = NPCID.Sets.NPCBestiaryDrawOffset.TryGetValue(npcId, out var mods) && mods.Hide;
        if (hiddenInBestiary) return true;
        if (sample.lifeMax >= 260 || sample.defense >= 22) return true;

        bool hasBestiaryBiome = false;
        try
        {
            BestiaryEntry entry = Main.BestiaryDB?.FindEntryByNPCID(npcId);
            if (entry?.Info != null)
                hasBestiaryBiome = entry.Info.Any(el => el is FilterProviderInfoElement);
        }
        catch { }

        return !hasBestiaryBiome;
    }

    private static void MergeNpcGateInfo(int npcId, SpawnGateInfo incoming)
    {
        if (incoming == null || incoming.RequiredClauses.Count == 0) return;
        if (!GatesByNpc.TryGetValue(npcId, out SpawnGateInfo existing))
        {
            GatesByNpc[npcId] = incoming;
            return;
        }

        if (existing.IsZeroSpawnOnly && !incoming.IsZeroSpawnOnly)
        {
            GatesByNpc[npcId] = incoming;
            return;
        }

        for (int i = 0; i < incoming.GateLabels.Count && i < incoming.RequiredClauses.Count; i++)
        {
            if (!existing.GateLabels.Contains(incoming.GateLabels[i]))
            {
                existing.GateLabels.Add(incoming.GateLabels[i]);
                existing.RequiredClauses.Add(incoming.RequiredClauses[i]);
            }
        }
        if (incoming.MinEstimatedProgression > existing.MinEstimatedProgression)
            existing.MinEstimatedProgression = incoming.MinEstimatedProgression;
        existing.IsZeroSpawnOnly = existing.IsZeroSpawnOnly && incoming.IsZeroSpawnOnly;
    }

    /// <summary>
    /// Pre-analyzes every loaded ModBiome.IsBiomeActive(Player) method so progression-gated
    /// modded biomes automatically propagate their flags to InModBiome&lt;T&gt;() callers.
    /// </summary>
    private static int AnalyzeAllModBiomes()
    {
        int gated = 0;
        foreach (Mod mod in ModLoader.Mods)
        {
            if (mod == null) continue;
            IEnumerable<ModBiome> biomes;
            try { biomes = mod.GetContent<ModBiome>(); }
            catch { continue; }

            foreach (ModBiome biome in biomes)
            {
                if (biome == null) continue;
                try
                {
                    MethodInfo iba = FindMethodInHierarchy(biome.GetType(), typeof(ModBiome), "IsBiomeActive", new[] { typeof(Player) });
                    if (iba == null) continue;

                    SpawnGateInfo info = AnalyzeBoolMethodWithCfg(iba);
                    if (info != null && info.RequiredClauses.Count > 0)
                    {
                        ModBiomeGates[biome.GetType()] = info;
                        gated++;
                    }
                }
                catch { }
            }
        }
        return gated;
    }

    /// <summary>
    /// CFG reachability analysis for ModNPC.SpawnChance(NPCSpawnInfo).
    /// Handles early returns (`if (!hm) return 0f;`), positive guards (`if (hm) return 0.1f; return 0f;`),
    /// ternaries (`hm ? 0.1f : 0f`), local-cached flags, static bool[] arrays, ModBiome gates,
    /// 1-hop mod helper methods, and SpawnCondition.* fields.
    /// </summary>
    private static SpawnGateInfo AnalyzeModNpcSpawnChance(MethodInfo mi)
    {
        if (mi == null) return null;

        byte[] il = mi.GetMethodBody()?.GetILAsByteArray();
        if (il == null || il.Length < 2) return null;

        List<IlInstruction> insns = DecodeInstructions(il);
        if (insns.Count == 0) return null;

        if (IsAlwaysZeroFloatReturn(insns))
        {
            var zeroInfo = new SpawnGateInfo { MinEstimatedProgression = 7f, IsZeroSpawnOnly = true };
            zeroInfo.GateLabels.Add("SpawnChance == 0 (Subworld / Special)");
            zeroInfo.RequiredClauses.Add(new List<Func<bool>> { () => false });
            return zeroInfo;
        }

        if (il.Length < 6) return null;

        Dictionary<int, int> offsetToIdx = BuildOffsetMap(insns);
        Module module = mi.Module;
        Type[] typeArgs = mi.DeclaringType?.IsGenericType == true ? mi.DeclaringType.GetGenericArguments() : Type.EmptyTypes;
        Type[] methodArgs = mi.IsGenericMethod ? mi.GetGenericArguments() : Type.EmptyTypes;

        var info = new SpawnGateInfo();

        // Collect all non-zero float return sites as the CFG reachability target.
        Dictionary<int, List<int>> nonZeroEmits = BuildNonZeroFloatReturnEmits(insns, offsetToIdx);
        if (nonZeroEmits.Count > 0)
        {
            List<CfgFlagSpec> flagSpecs = DiscoverMethodFlagSpecs(
                insns, module, typeArgs, methodArgs,
                includeZoneGetters: true,
                includeHelpers: true,
                ownerAssembly: mi.DeclaringType?.Assembly);

            Dictionary<int, int> localToFlagToken = DiscoverFlagCachedLocals(insns, flagSpecs);
            HashSet<int> baseline = RunFlagGatedCfgBfs(insns, offsetToIdx, nonZeroEmits, null, localToFlagToken, null, null);

            if (baseline.Count > 0)
            {
                var coreSpecs = new List<CfgFlagSpec>();
                foreach (CfgFlagSpec spec in flagSpecs)
                {
                    if (!spec.IsProgressionCore) continue;
                    coreSpecs.Add(spec);

                    HashSet<int> withoutFlag = RunFlagGatedCfgBfs(
                        insns, offsetToIdx, nonZeroEmits,
                        spec.Tokens.Count > 0 ? spec.Tokens : null,
                        localToFlagToken,
                        inlineFlagTokenByIdx: null,
                        spec.ArrayAccesses.Count > 0 ? spec.ArrayAccesses : null);

                    if (withoutFlag.Count == 0)
                    {
                        AddSingleClause(info, spec.Label, spec.Evaluate, spec.EstProg);
                    }
                }

                // Pairwise OR check for methods requiring (flagA || flagB) when neither alone blocks spawning
                // (e.g. `Main.hardMode || Main.remixWorld` or `downedBossA || downedBossB`).
                if (info.RequiredClauses.Count == 0 && coreSpecs.Count >= 1)
                {
                    List<CfgFlagSpec> pairCandidates = flagSpecs.Take(8).ToList();
                    for (int a = 0; a < pairCandidates.Count; a++)
                    {
                        for (int b = a + 1; b < pairCandidates.Count; b++)
                        {
                            CfgFlagSpec sa = pairCandidates[a];
                            CfgFlagSpec sb = pairCandidates[b];
                            if (!sa.IsProgressionCore && !sb.IsProgressionCore) continue;

                            var mergedToks = new HashSet<int>(sa.Tokens);
                            foreach (int tk in sb.Tokens) mergedToks.Add(tk);
                            var mergedArr = new HashSet<(int, int)>(sa.ArrayAccesses);
                            foreach (var acc in sb.ArrayAccesses) mergedArr.Add(acc);

                            HashSet<int> withoutPair = RunFlagGatedCfgBfs(
                                insns, offsetToIdx, nonZeroEmits,
                                mergedToks.Count > 0 ? mergedToks : null,
                                localToFlagToken,
                                inlineFlagTokenByIdx: null,
                                mergedArr.Count > 0 ? mergedArr : null);

                            if (withoutPair.Count == 0)
                            {
                                string lbl = $"{sa.Label} | {sb.Label}";
                                if (!info.GateLabels.Contains(lbl))
                                {
                                    info.GateLabels.Add(lbl);
                                    info.RequiredClauses.Add(new List<Func<bool>> { sa.Evaluate, sb.Evaluate });
                                    float pairMin = Math.Min(sa.EstProg, sb.EstProg);
                                    if (pairMin > info.MinEstimatedProgression)
                                        info.MinEstimatedProgression = pairMin;
                                }
                            }
                        }
                    }
                }
            }
        }

        // Also infer SpawnCondition.* tier when EVERY SpawnCondition referenced in SpawnChance is progression-gated.
        var spawnConditions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (IlInstruction ins in insns)
        {
            if (ins.Op != OpCodes.Ldsfld) continue;
            try
            {
                FieldInfo fi = module.ResolveField(ins.IntOperand, typeArgs, methodArgs);
                if (fi != null && fi.DeclaringType == typeof(SpawnCondition))
                    spawnConditions.Add(fi.Name);
            }
            catch { }
        }
        ApplySpawnConditionGates(info, spawnConditions);

        return info.RequiredClauses.Count > 0 ? info : null;
    }

    /// <summary>
    /// Scans all loaded GlobalNPC.EditSpawnPool(IDictionary&lt;int, float&gt; pool, NPCSpawnInfo spawnInfo)
    /// overrides via CFG reachability to discover which modded NPCs are injected into the spawn pool
    /// and what progression flags gate them.
    /// </summary>
    private static int AnalyzeAllGlobalEditSpawnPools()
    {
        int gated = 0;
        foreach (Mod mod in ModLoader.Mods)
        {
            if (mod == null) continue;
            IEnumerable<GlobalNPC> globals;
            try { globals = mod.GetContent<GlobalNPC>(); }
            catch { continue; }

            foreach (GlobalNPC gn in globals)
            {
                if (gn == null) continue;
                try
                {
                    MethodInfo esp = FindMethodInHierarchy(
                        gn.GetType(), typeof(GlobalNPC), "EditSpawnPool",
                        new[] { typeof(IDictionary<int, float>), typeof(NPCSpawnInfo) });
                    if (esp == null) continue;

                    byte[] il = esp.GetMethodBody()?.GetILAsByteArray();
                    if (il == null || il.Length < 12) continue;

                    List<IlInstruction> insns = DecodeInstructions(il);
                    if (insns.Count == 0) continue;

                    Dictionary<int, int> offsetToIdx = BuildOffsetMap(insns);
                    Module module = esp.Module;
                    Type[] typeArgs = esp.DeclaringType?.IsGenericType == true ? esp.DeclaringType.GetGenericArguments() : Type.EmptyTypes;
                    Type[] methodArgs = esp.IsGenericMethod ? esp.GetGenericArguments() : Type.EmptyTypes;

                    Dictionary<int, List<int>> npcEmits = ExtractEditSpawnPoolNpcMap(insns, module, typeArgs, methodArgs);
                    if (npcEmits.Count == 0) continue;

                    List<CfgFlagSpec> flagSpecs = DiscoverMethodFlagSpecs(
                        insns, module, typeArgs, methodArgs,
                        includeZoneGetters: true,
                        includeHelpers: true,
                        ownerAssembly: esp.DeclaringType?.Assembly);
                    Dictionary<int, int> localToFlagToken = DiscoverFlagCachedLocals(insns, flagSpecs);

                    HashSet<int> allNpcs = RunFlagGatedCfgBfs(insns, offsetToIdx, npcEmits, null, localToFlagToken, null, null);
                    foreach (int npcId in allNpcs)
                        EditSpawnPoolNpcs.Add(npcId);

                    foreach (CfgFlagSpec spec in flagSpecs)
                    {
                        if (!spec.IsProgressionCore) continue;
                        HashSet<int> withoutFlag = RunFlagGatedCfgBfs(
                            insns, offsetToIdx, npcEmits,
                            spec.Tokens.Count > 0 ? spec.Tokens : null,
                            localToFlagToken,
                            inlineFlagTokenByIdx: null,
                            spec.ArrayAccesses.Count > 0 ? spec.ArrayAccesses : null);

                        foreach (int npcId in allNpcs)
                        {
                            if (npcId < NPCID.Count || withoutFlag.Contains(npcId)) continue;
                            if (!GatesByNpc.TryGetValue(npcId, out SpawnGateInfo info))
                            {
                                GatesByNpc[npcId] = info = new SpawnGateInfo();
                                gated++;
                            }
                            AddSingleClause(info, spec.Label, spec.Evaluate, spec.EstProg);
                        }
                    }
                }
                catch { }
            }
        }
        return gated;
    }

    private static Dictionary<int, List<int>> ExtractEditSpawnPoolNpcMap(
        List<IlInstruction> insns, Module module, Type[] typeArgs, Type[] methodArgs)
    {
        var map = new Dictionary<int, List<int>>();
        for (int i = 0; i < insns.Count; i++)
        {
            if (insns[i].Op != OpCodes.Call) continue;
            try
            {
                MethodBase mb = module.ResolveMethod(insns[i].IntOperand, typeArgs, methodArgs);
                if (mb is not MethodInfo mi || mi.DeclaringType != typeof(ModContent) ||
                    mi.Name != "NPCType" || !mi.IsGenericMethod || mi.GetParameters().Length != 0)
                    continue;

                // Ignore Remove / ContainsKey / TryGetValue checks and explicit zero-weight suppression
                // (`pool[npc] = 0f`) so removing or suppressing an NPC never registers as spawning it.
                bool isRemovalOrQuery = false;
                for (int k = i + 1; k < Math.Min(insns.Count, i + 8); k++)
                {
                    if (insns[k].Op == OpCodes.Call || insns[k].Op == OpCodes.Callvirt)
                    {
                        try
                        {
                            MethodBase nextMb = module.ResolveMethod(insns[k].IntOperand, typeArgs, methodArgs);
                            if (nextMb != null)
                            {
                                string nm = nextMb.Name;
                                if (nm == "Remove" || nm == "ContainsKey" || nm == "TryGetValue" || nm == "AnyNPCs")
                                    isRemovalOrQuery = true;
                                if (nm == "Add" || nm == "set_Item" || nm == "TryAdd")
                                {
                                    if (k > i + 1 && insns[k - 1].Op == OpCodes.Ldc_R4 && insns[k - 1].FloatOperand <= 0f)
                                        isRemovalOrQuery = true;
                                    break;
                                }
                            }
                        }
                        catch { }
                    }
                }
                if (isRemovalOrQuery) continue;

                object res = mi.Invoke(null, null);
                if (res is int npcId && npcId >= NPCID.Count && npcId < NPCLoader.NPCCount)
                {
                    if (!map.TryGetValue(i, out List<int> list))
                        map[i] = list = new List<int>(1);
                    if (!list.Contains(npcId))
                        list.Add(npcId);
                }
            }
            catch { }
        }
        return map;
    }

    private static void AddSingleClause(SpawnGateInfo info, string label, Func<bool> eval, float estProg)
    {
        if (info == null || eval == null || string.IsNullOrWhiteSpace(label)) return;
        if (!info.GateLabels.Contains(label))
        {
            info.GateLabels.Add(label);
            info.RequiredClauses.Add(new List<Func<bool>> { eval });
        }
        if (estProg > info.MinEstimatedProgression)
            info.MinEstimatedProgression = estProg;
    }

    private static void ApplySpawnConditionGates(SpawnGateInfo info, HashSet<string> conds)
    {
        if (conds.Count == 0) return;

        float minTier = float.MaxValue;
        Func<bool> gateFn = null;
        string gateLabel = "";

        foreach (string name in conds)
        {
            string s = name.ToLowerInvariant();
            float tier;
            Func<bool> fn;
            string lbl;

            if (s.Contains("martian"))
            {
                tier = 13f; fn = () => NPC.downedGolemBoss; lbl = "SpawnCondition.Martian";
            }
            else if (s.Contains("pumpkinmoon") || s.Contains("frostmoon"))
            {
                tier = 12f; fn = () => NPC.downedPlantBoss; lbl = "SpawnCondition.MoonEvent";
            }
            else if (s.Contains("solareclipse"))
            {
                tier = 9f; fn = () => Main.hardMode && NPC.downedMechBossAny; lbl = "SpawnCondition.SolarEclipse";
            }
            else if (s.Contains("hardmode") || s.Contains("hallow") || s.Contains("pirate") || s.Contains("frostlegion"))
            {
                tier = 7f; fn = () => Main.hardMode; lbl = "SpawnCondition.Hardmode";
            }
            else if (s.Contains("dungeon"))
            {
                tier = 5f; fn = () => NPC.downedBoss3; lbl = "SpawnCondition.Dungeon";
            }
            else
            {
                return;
            }

            if (tier < minTier)
            {
                minTier = tier;
                gateFn = fn;
                gateLabel = lbl;
            }
        }

        if (gateFn != null && minTier < float.MaxValue / 2f)
            AddSingleClause(info, gateLabel, gateFn, minTier);
    }

    private static MethodInfo FindSpawnChanceOverride(Type t) =>
        FindMethodInHierarchy(t, typeof(ModNPC), "SpawnChance", new[] { typeof(NPCSpawnInfo) });

    private static MethodInfo FindMethodInHierarchy(Type t, Type stopType, string methodName, Type[] paramTypes)
    {
        while (t != null && t != stopType && t != typeof(object))
        {
            MethodInfo mi = t.GetMethod(
                methodName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly,
                null,
                paramTypes,
                null);
            if (mi != null) return mi;
            t = t.BaseType;
        }
        return null;
    }

    private static FlagRef TryBuildZoneFlagRef(string zoneOrHelperName)
    {
        string tag = ProgressionRules.ClassifyGatedZoneTag(zoneOrHelperName);
        if (tag == null) return null;

        return tag switch
        {
            "hardmode" => new FlagRef { Label = zoneOrHelperName, Evaluate = () => Main.hardMode, IsProgressionCore = true },
            "skeletron" => new FlagRef { Label = zoneOrHelperName, Evaluate = () => NPC.downedBoss3, IsProgressionCore = true },
            "golem" => new FlagRef { Label = zoneOrHelperName, Evaluate = () => NPC.downedGolemBoss, IsProgressionCore = true },
            "evilboss" => new FlagRef { Label = zoneOrHelperName, Evaluate = () => NPC.downedBoss2, IsProgressionCore = true },
            "cultist" => new FlagRef { Label = zoneOrHelperName, Evaluate = () => NPC.downedAncientCultist, IsProgressionCore = true },
            "corrupt" => new FlagRef { Label = zoneOrHelperName, Evaluate = () => !WorldGen.crimson || Main.hardMode || Main.drunkWorld, IsProgressionCore = true },
            "crimson" => new FlagRef { Label = zoneOrHelperName, Evaluate = () => WorldGen.crimson || Main.hardMode || Main.drunkWorld, IsProgressionCore = true },
            _ => null
        };
    }

    /// <summary>
    /// Extracts live spawn gates from Terraria.NPC.SpawnNPC IL (Main.hardMode, RemixWorld pairs,
    /// NPC.downed*, and gated biomes like Hallow, Dungeon, Temple, and Meteor).
    /// </summary>
    private static int AnalyzeVanillaSpawnNpc()
    {
        int gatedCount = 0;
        try
        {
            MethodInfo spawnMethod = typeof(NPC).GetMethod(
                "SpawnNPC",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (spawnMethod == null) return 0;

            byte[] il = spawnMethod.GetMethodBody()?.GetILAsByteArray();
            if (il == null || il.Length < 64) return 0;

            List<IlInstruction> insns = DecodeInstructions(il);
            if (insns.Count == 0) return 0;

            Dictionary<int, int> offsetToIdx = BuildOffsetMap(insns);
            Module module = spawnMethod.Module;

            var npcIdsAtIdx = new Dictionary<int, List<int>>(512);
            void AddEmitNpc(int idx, int id)
            {
                if (id == 0 || id < NPCID.NegativeIDCount || id >= NPCID.Count) return;
                if (!npcIdsAtIdx.TryGetValue(idx, out List<int> list))
                    npcIdsAtIdx[idx] = list = new List<int>(1);
                if (!list.Contains(id))
                    list.Add(id);
            }

            for (int i = 0; i < insns.Count; i++)
            {
                if (insns[i].Op != OpCodes.Call && insns[i].Op != OpCodes.Callvirt) continue;
                try
                {
                    MethodBase mb = module.ResolveMethod(insns[i].IntOperand);
                    if (mb == null) continue;

                    if (mb.DeclaringType == typeof(NPC) && mb.Name == "NewNPC")
                    {
                        // Check local-variable Type arg at i-7 BEFORE walking backward for constants,
                        // otherwise the tile-coord multiplier `ldc.i4.s 16` (y * 16) gets misread as an NPC ID.
                        if (i >= 7 && TryGetLdlocIndex(insns[i - 7], out int typeLoc))
                        {
                            int lookStart = Math.Max(1, i - 64);
                            for (int k = i - 8; k >= lookStart; k--)
                            {
                                if (TryGetStlocIndex(insns[k], out int stLoc) && stLoc == typeLoc &&
                                    TryGetConstInt(insns[k - 1], out int assignedId))
                                {
                                    AddEmitNpc(k, assignedId);
                                }
                            }
                        }
                        else
                        {
                            int npcType = ExtractConstantNpcTypeBeforeNewNpc(insns, i);
                            if (npcType != 0)
                                AddEmitNpc(i, npcType);
                        }
                    }
                    else if (mb.Name == "Add" && mb.DeclaringType == typeof(List<int>) && i > 0 &&
                             TryGetConstInt(insns[i - 1], out int listVal))
                    {
                        AddEmitNpc(i, listVal);
                    }
                }
                catch { }
            }

            if (npcIdsAtIdx.Count == 0) return 0;

            List<CfgFlagSpec> flagSpecs = DiscoverMethodFlagSpecs(
                insns, module, Type.EmptyTypes, Type.EmptyTypes,
                includeZoneGetters: true, includeHelpers: false, ownerAssembly: null);
            Dictionary<int, int> localToFlagToken = DiscoverFlagCachedLocals(insns, flagSpecs);

            HashSet<int> allReachable = RunFlagGatedCfgBfs(insns, offsetToIdx, npcIdsAtIdx, null, localToFlagToken, null, null);

            void AddNpcGate(int npcId, string label, float estProg, Func<bool> eval)
            {
                if (!GatesByNpc.TryGetValue(npcId, out SpawnGateInfo info))
                {
                    GatesByNpc[npcId] = info = new SpawnGateInfo();
                    gatedCount++;
                }
                AddSingleClause(info, label, eval, estProg);
            }

            HashSet<int> hardModeTokens = null;
            HashSet<int> remixTokens = null;
            foreach (CfgFlagSpec spec in flagSpecs)
            {
                string low = spec.Label.ToLowerInvariant();
                if (low.EndsWith(".hardmode")) hardModeTokens = spec.Tokens;
                else if (low.EndsWith(".remixworld")) remixTokens = spec.Tokens;

                if (spec.EstProg <= 0f) continue;

                HashSet<int> withoutFlag = RunFlagGatedCfgBfs(insns, offsetToIdx, npcIdsAtIdx, spec.Tokens, localToFlagToken, null, null);
                foreach (int npcId in allReachable)
                {
                    if (!withoutFlag.Contains(npcId))
                        AddNpcGate(npcId, spec.Label, spec.EstProg, spec.Evaluate);
                }
            }

            // Combined Hardmode || RemixWorld test: catches Mimic and Ice Mimic.
            if (hardModeTokens != null && remixTokens != null)
            {
                var combined = new HashSet<int>(hardModeTokens);
                foreach (int tk in remixTokens) combined.Add(tk);

                HashSet<int> withoutBoth = RunFlagGatedCfgBfs(insns, offsetToIdx, npcIdsAtIdx, combined, localToFlagToken, null, null);
                foreach (int npcId in allReachable)
                {
                    if (!withoutBoth.Contains(npcId) && !GatesByNpc.ContainsKey(npcId))
                        AddNpcGate(npcId, "Main.hardMode | Main.remixWorld", 7f, () => Main.hardMode || Main.remixWorld);
                }
            }

            foreach (int npcId in allReachable)
            {
                if (!GatesByNpc.ContainsKey(npcId))
                    VanillaPreBossSpawnNpcs.Add(npcId);
            }
        }
        catch { }

        return gatedCount;
    }

    private static int ExtractConstantNpcTypeBeforeNewNpc(List<IlInstruction> insns, int callIdx)
    {
        int start = Math.Max(0, callIdx - 14);
        for (int k = callIdx - 1; k >= start; k--)
        {
            if (!TryGetConstInt(insns[k], out int val)) continue;
            if (val == 0 || val == 255 || val < NPCID.NegativeIDCount || val >= NPCID.Count) continue;
            if (k + 1 < insns.Count && insns[k + 1].Op == OpCodes.Conv_R4) continue;
            return val;
        }
        return 0;
    }

    private static float EstimateFlagProgression(string label)
    {
        if (string.IsNullOrWhiteSpace(label)) return 0f;
        string s = label.ToLowerInvariant();

        string cleaned = s;
        int dot = cleaned.LastIndexOf('.');
        if (dot >= 0 && dot + 1 < cleaned.Length) cleaned = cleaned[(dot + 1)..];
        if (cleaned.StartsWith("get_")) cleaned = cleaned[4..];
        if (cleaned.StartsWith("downed")) cleaned = cleaned[6..];

        if (cleaned.Length >= 4)
        {
            foreach (StageEntry st in BossDiscovery.Stages)
            {
                if (st.Kind == StageKind.Start || string.IsNullOrWhiteSpace(st.Slug)) continue;
                string slugCompact = st.Slug.Replace("-", "");
                if (slugCompact.Length >= 4 && (cleaned.Contains(slugCompact) || slugCompact.Contains(cleaned)))
                    return st.Progression;
            }
        }

        if (s.Contains("moonlord")) return 18f;
        if (s.Contains("cultist") || s.Contains("tower") || s.Contains("pillar")) return 16f;
        if (s.Contains("golem") || s.Contains("temple") || s.Contains("lihzhard")) return 13f;
        if (s.Contains("plant")) return 12f;
        if (s.Contains("mech")) return 9f;
        if (s.Contains("hardmode") || s.Contains("hallow") || s.Contains("astral")) return 7f;
        if (s.Contains("boss3") || s.Contains("skeletron") || s.Contains("dungeon") || s.Contains("abyss")) return 5f;
        if (s.Contains("queenbee")) return 4f;
        if (s.Contains("boss2") || s.Contains("meteor")) return 3f;
        if (s.Contains("boss1")) return 2f;
        if (s.Contains("slimeking")) return 1f;
        return 0f;
    }
}
