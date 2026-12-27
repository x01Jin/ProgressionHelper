using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Utilities;

namespace ProgressionHelper.Core;

/// <summary>
/// Reads ModNPC.SpawnChance and Terraria.NPC.SpawnNPC IL once at mod load to extract
/// progression flag gates (Main.hardMode, NPC.downed*, mod DownedBossSystem.*, SpawnCondition.*).
/// </summary>
public static partial class NpcSpawnAnalyzer
{
    private readonly struct Instruction
    {
        public readonly int Offset;
        public readonly int NextOffset;
        public readonly OpCode Op;
        public readonly int IntOperand;
        public readonly float FloatOperand;
        public readonly int[] SwitchTargets;

        public Instruction(int offset, int nextOffset, OpCode op, int intOperand, float floatOperand, int[] switchTargets = null)
        {
            Offset = offset;
            NextOffset = nextOffset;
            Op = op;
            IntOperand = intOperand;
            FloatOperand = floatOperand;
            SwitchTargets = switchTargets;
        }
    }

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

    private static readonly OpCode[] SingleByteOps = new OpCode[256];
    private static readonly OpCode[] MultiByteOps = new OpCode[256];
    private static readonly Dictionary<int, SpawnGateInfo> GatesByNpc = new();
    private static readonly HashSet<int> NpcsWithSpawnChance = new();
    private static readonly HashSet<int> VanillaPreBossSpawnNpcs = new();

    static NpcSpawnAnalyzer()
    {
        foreach (FieldInfo fi in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (fi.GetValue(null) is not OpCode op) continue;
            ushort val = (ushort)op.Value;
            if (val < 0x100)
                SingleByteOps[val] = op;
            else if ((val & 0xFF00) == 0xFE00)
                MultiByteOps[val & 0xFF] = op;
        }
    }

    public static void Unload()
    {
        GatesByNpc.Clear();
        NpcsWithSpawnChance.Clear();
        VanillaPreBossSpawnNpcs.Clear();
        UnloadDynamicContentGates();
    }

    public static bool HasSpawnChanceOverride(int npcId) => NpcsWithSpawnChance.Contains(npcId);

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

        int vanillaGated = AnalyzeVanillaSpawnNpc();
        int moddedGated = 0;

        for (int npcId = NPCID.Count; npcId < NPCLoader.NPCCount; npcId++)
        {
            ModNPC mn = NPCLoader.GetNPC(npcId);
            if (mn == null) continue;

            try
            {
                MethodInfo sc = FindSpawnChanceOverride(mn.GetType());
                SpawnGateInfo info = sc != null ? AnalyzeModNpc(sc) : null;
                if (sc != null && (info == null || !info.GateLabels.Contains("SpawnChance == 0 (Subworld / Special)")))
                    NpcsWithSpawnChance.Add(npcId);

                if (info != null && info.RequiredClauses.Count > 0)
                {
                    GatesByNpc[npcId] = info;
                    moddedGated++;
                }
            }
            catch { }
        }

        mod?.Logger.Info($"[ProgressionHelper] NpcSpawnAnalyzer extracted dynamic spawn gates for {vanillaGated} vanilla + {moddedGated} modded NPCs.");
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

    public static List<string> GetGateLabels(int npcId)
    {
        return GatesByNpc.TryGetValue(npcId, out SpawnGateInfo info)
            ? info.GateLabels.ToList()
            : new List<string>();
    }

    private static SpawnGateInfo AnalyzeModNpc(MethodInfo mi)
    {
        if (mi == null) return null;

        MethodBody body = mi.GetMethodBody();
        byte[] il = body?.GetILAsByteArray();
        if (il == null || il.Length < 2) return null;

        List<Instruction> insns = DecodeInstructions(il);
        if (insns.Count == 0) return null;

        // Detect constant-zero SpawnChance overrides (e.g. `return 0f;` on subworld-only or scripted enemies).
        // HasKilledNpc(npcId) in ProgressionGraph still overrides this once the player kills the mob in-world.
        if (IsAlwaysZeroReturn(insns))
        {
            var zeroInfo = new SpawnGateInfo { MinEstimatedProgression = 7f, IsZeroSpawnOnly = true };
            zeroInfo.GateLabels.Add("SpawnChance == 0 (Subworld / Special)");
            zeroInfo.RequiredClauses.Add(new List<Func<bool>> { () => false });
            return zeroInfo;
        }

        if (il.Length < 6) return null;

        var offsetToIndex = new Dictionary<int, int>(insns.Count);
        for (int i = 0; i < insns.Count; i++)
            offsetToIndex[insns[i].Offset] = i;

        Module module = mi.Module;
        Type[] typeArgs = mi.DeclaringType?.IsGenericType == true ? mi.DeclaringType.GetGenericArguments() : Type.EmptyTypes;
        Type[] methodArgs = mi.IsGenericMethod ? mi.GetGenericArguments() : Type.EmptyTypes;

        var info = new SpawnGateInfo();
        var pendingOr = new List<(FlagRef Flag, int TargetOffset, bool IsKnown)>();
        var spawnConditions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < insns.Count; i++)
        {
            Instruction cur = insns[i];

            // Prune OR-branches whose skip target has already been passed
            if (pendingOr.Count > 0)
                pendingOr.RemoveAll(p => p.TargetOffset < cur.Offset);

            // Track SpawnCondition.* fields referenced by SpawnChance
            if (cur.Op == OpCodes.Ldsfld)
            {
                try
                {
                    FieldInfo fi = module.ResolveField(cur.IntOperand, typeArgs, methodArgs);
                    if (fi != null && fi.DeclaringType == typeof(SpawnCondition))
                        spawnConditions.Add(fi.Name);
                }
                catch { }
            }

            // Look for conditional branches following a stack value
            bool isBrFalse = cur.Op == OpCodes.Brfalse || cur.Op == OpCodes.Brfalse_S;
            bool isBrTrue = cur.Op == OpCodes.Brtrue || cur.Op == OpCodes.Brtrue_S;
            if (!isBrFalse && !isBrTrue) continue;

            int branchTarget = cur.NextOffset + cur.IntOperand;
            FlagRef flag = i > 0 ? TryResolveFlagProducerAt(insns, i - 1, module, typeArgs, methodArgs) : null;

            if (isBrFalse)
            {
                if (IsZeroReturnAt(insns, offsetToIndex, branchTarget))
                {
                    // Collect any preceding OR-branches that jumped right over this check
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
            else // isBrTrue
            {
                if (IsZeroReturnAt(insns, offsetToIndex, cur.NextOffset))
                {
                    // Fallthrough returns 0f: this branch + all pending OR-branches jumping to same target form an OR-clause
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
                else if (branchTarget > cur.NextOffset && !IsZeroReturnAt(insns, offsetToIndex, branchTarget))
                {
                    // Potential leading arm of an OR-group (`!a && !b => return 0f`), never an exclusion (`if (inDungeon) return 0f;`)
                    pendingOr.Add((flag, branchTarget, flag != null));
                }
            }
        }

        // Also infer SpawnCondition.* tier when EVERY SpawnCondition used by this NPC is progression-gated
        ApplySpawnConditionGates(info, spawnConditions);

        return info.RequiredClauses.Count > 0 ? info : null;
    }

    private static void AddClause(SpawnGateInfo info, List<FlagRef> clauseFlags)
    {
        string label = string.Join(" | ", clauseFlags.Select(f => f.Label));
        if (info.GateLabels.Contains(label)) return;
        info.GateLabels.Add(label);
        info.RequiredClauses.Add(clauseFlags.Select(f => f.Evaluate).ToList());

        // Conservative minimum progression estimate for an OR-clause is the minimum of its branches
        float clauseMin = float.MaxValue;
        foreach (FlagRef f in clauseFlags)
        {
            float est = EstimateFlagProgression(f.Label);
            if (est < clauseMin) clauseMin = est;
        }
        if (clauseMin < float.MaxValue / 2f && clauseMin > info.MinEstimatedProgression)
            info.MinEstimatedProgression = clauseMin;
    }

    private static void ApplySpawnConditionGates(SpawnGateInfo info, HashSet<string> conds)
    {
        if (conds.Count == 0) return;

        // Every referenced SpawnCondition must require at least this tier (prevents false locks on dual-tier mobs)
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
                // Contains a Pre-Boss / general biome condition: do not gate via SpawnCondition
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
        {
            if (!info.GateLabels.Contains(gateLabel))
            {
                info.GateLabels.Add(gateLabel);
                info.RequiredClauses.Add(new List<Func<bool>> { gateFn });
            }
            if (minTier > info.MinEstimatedProgression)
                info.MinEstimatedProgression = minTier;
        }
    }

    private static MethodInfo FindSpawnChanceOverride(Type t)
    {
        while (t != null && t != typeof(ModNPC) && t != typeof(object))
        {
            MethodInfo mi = t.GetMethod(
                "SpawnChance",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly,
                null,
                new[] { typeof(NPCSpawnInfo) },
                null);
            if (mi != null) return mi;
            t = t.BaseType;
        }
        return null;
    }

    private static FlagRef TryResolveFlagProducerAt(List<Instruction> insns, int idx, Module module, Type[] typeArgs, Type[] methodArgs)
    {
        if (idx < 0 || idx >= insns.Count) return null;
        Instruction insn = insns[idx];

        // Support static bool[] array indexing (e.g. Fargo's Souls `WorldSavingSystem.DownedBoss[(int)boss]`):
        // Pattern: ldsfld/call static bool[]; ldc.i4 <constIdx>; ldelem.u1/ldelem.i1
        if ((insn.Op == OpCodes.Ldelem_U1 || insn.Op == OpCodes.Ldelem_I1) &&
            idx >= 2 && TryGetConstInt(insns[idx - 1], out int elemIdx) && elemIdx >= 0)
        {
            Instruction arrInsn = insns[idx - 2];
            try
            {
                if (arrInsn.Op == OpCodes.Ldsfld)
                {
                    FieldInfo fi = module.ResolveField(arrInsn.IntOperand, typeArgs, methodArgs);
                    if (fi != null && fi.IsStatic && fi.FieldType == typeof(bool[]) &&
                        fi.Name.Contains("downed", StringComparison.OrdinalIgnoreCase))
                    {
                        int capturedIdx = elemIdx;
                        return new FlagRef
                        {
                            Label = $"{fi.DeclaringType?.Name}.{fi.Name}[{capturedIdx}]",
                            Evaluate = () => fi.GetValue(null) is bool[] arr && capturedIdx < arr.Length && arr[capturedIdx],
                            IsProgressionCore = true
                        };
                    }
                }
                else if (arrInsn.Op == OpCodes.Call)
                {
                    MethodBase mb = module.ResolveMethod(arrInsn.IntOperand, typeArgs, methodArgs);
                    if (mb is MethodInfo mi && mi.IsStatic && mi.ReturnType == typeof(bool[]) && mi.GetParameters().Length == 0 &&
                        mi.Name.Contains("downed", StringComparison.OrdinalIgnoreCase))
                    {
                        int capturedIdx = elemIdx;
                        return new FlagRef
                        {
                            Label = $"{mi.DeclaringType?.Name}.{mi.Name}[{capturedIdx}]",
                            Evaluate = () => mi.Invoke(null, null) is bool[] arr && capturedIdx < arr.Length && arr[capturedIdx],
                            IsProgressionCore = true
                        };
                    }
                }
            }
            catch { }
        }

        return TryResolveFlagProducer(insn, module, typeArgs, methodArgs);
    }

    private static FlagRef TryResolveFlagProducer(Instruction insn, Module module, Type[] typeArgs, Type[] methodArgs)
    {
        if (insn.Op == OpCodes.Ldsfld)
        {
            try
            {
                FieldInfo fi = module.ResolveField(insn.IntOperand, typeArgs, methodArgs);
                if (fi == null || !fi.IsStatic || fi.FieldType != typeof(bool))
                    return null;

                ClassifyStaticFlag(fi.DeclaringType?.Name, fi.Name, out bool accepted, out bool isCore);
                if (!accepted) return null;

                return new FlagRef
                {
                    Label = $"{fi.DeclaringType?.Name}.{fi.Name}",
                    Evaluate = () => (bool)fi.GetValue(null),
                    IsProgressionCore = isCore
                };
            }
            catch { return null; }
        }

        if (insn.Op == OpCodes.Ldfld)
        {
            try
            {
                FieldInfo fi = module.ResolveField(insn.IntOperand, typeArgs, methodArgs);
                if (fi != null && !fi.IsStatic && fi.FieldType == typeof(bool) &&
                    fi.Name.StartsWith("Zone", StringComparison.Ordinal))
                {
                    return TryBuildZoneFlagRef(fi.Name);
                }
            }
            catch { return null; }
            return null;
        }

        if (insn.Op == OpCodes.Call || insn.Op == OpCodes.Callvirt)
        {
            try
            {
                MethodBase mb = module.ResolveMethod(insn.IntOperand, typeArgs, methodArgs);
                if (mb is not MethodInfo mi || mi.ReturnType != typeof(bool) || mi.GetParameters().Length != 0)
                    return null;

                if (mi.IsStatic)
                {
                    ClassifyStaticFlag(mi.DeclaringType?.Name, mi.Name, out bool accepted, out bool isCore);
                    if (!accepted) return null;

                    return new FlagRef
                    {
                        Label = $"{mi.DeclaringType?.Name}.{mi.Name}",
                        Evaluate = () => (bool)mi.Invoke(null, null),
                        IsProgressionCore = isCore
                    };
                }

                if (mi.Name.StartsWith("get_Zone", StringComparison.Ordinal))
                    return TryBuildZoneFlagRef(mi.Name[4..]);
            }
            catch { return null; }
        }

        return null;
    }

    private static FlagRef TryBuildZoneFlagRef(string zoneName)
    {
        if (string.IsNullOrWhiteSpace(zoneName)) return null;
        string zLow = zoneName.ToLowerInvariant();

        if (zLow.Contains("hallow") || zLow.Contains("astral"))
            return new FlagRef { Label = zoneName, Evaluate = () => Main.hardMode, IsProgressionCore = true };
        if (zLow.Contains("dungeon") || zLow.Contains("abyss"))
            return new FlagRef { Label = zoneName, Evaluate = () => NPC.downedBoss3, IsProgressionCore = true };
        if (zLow.Contains("lihzhard") || zLow.Contains("temple"))
            return new FlagRef { Label = zoneName, Evaluate = () => NPC.downedGolemBoss, IsProgressionCore = true };
        if (zLow.Contains("meteor"))
            return new FlagRef { Label = zoneName, Evaluate = () => NPC.downedBoss2, IsProgressionCore = true };
        if (zLow.Contains("tower"))
            return new FlagRef { Label = zoneName, Evaluate = () => NPC.downedAncientCultist, IsProgressionCore = true };
        if (zLow.Contains("corrupt"))
            return new FlagRef { Label = zoneName, Evaluate = () => !WorldGen.crimson || Main.hardMode || Main.drunkWorld, IsProgressionCore = true };
        if (zLow.Contains("crimson"))
            return new FlagRef { Label = zoneName, Evaluate = () => WorldGen.crimson || Main.hardMode || Main.drunkWorld, IsProgressionCore = true };

        return null;
    }

    private static void ClassifyStaticFlag(string declaringType, string memberName, out bool accepted, out bool isProgressionCore)
    {
        accepted = false;
        isProgressionCore = false;
        if (string.IsNullOrWhiteSpace(memberName)) return;

        string m = memberName.ToLowerInvariant();
        if (m.StartsWith("get_")) m = m[4..];
        string t = (declaringType ?? "").ToLowerInvariant();

        // Core permanent world-progression flags (vanilla + any mod's DownedBossSystem / World flags)
        if (m == "hardmode" || m.StartsWith("downed") || m.Contains("downed") ||
            (t == "npc" && m.StartsWith("saved")))
        {
            accepted = true;
            isProgressionCore = true;
            return;
        }

        // Difficulty / world mode flags (only kept when OR-paired with a progression flag, e.g. revenge || downedMoonlord)
        if (m == "expertmode" || m == "mastermode" || m == "revenge" || m == "death" ||
            m == "eternitymode" || m == "masochistmode" ||
            m == "getfixedboi" || m == "fortheworthy" || m == "zenithworld")
        {
            accepted = true;
            isProgressionCore = false;
        }
    }

    private static bool IsZeroReturnAt(List<Instruction> insns, Dictionary<int, int> offsetToIndex, int offset)
    {
        if (!offsetToIndex.TryGetValue(offset, out int idx)) return false;
        Instruction cur = insns[idx];
        if (cur.Op != OpCodes.Ldc_R4 || Math.Abs(cur.FloatOperand) > 0.00001f)
            return false;

        if (idx + 1 >= insns.Count) return false;
        OpCode next = insns[idx + 1].Op;
        if (next == OpCodes.Ret) return true;

        // Debug/non-optimized IL pattern: ldc.r4 0.0; stloc.X; br.s <ldloc.X; ret>
        if (next == OpCodes.Stloc || next == OpCodes.Stloc_S ||
            next == OpCodes.Stloc_0 || next == OpCodes.Stloc_1 || next == OpCodes.Stloc_2 || next == OpCodes.Stloc_3)
        {
            if (idx + 2 < insns.Count && (insns[idx + 2].Op == OpCodes.Br || insns[idx + 2].Op == OpCodes.Br_S))
                return true;
        }

        return false;
    }

    private static bool IsAlwaysZeroReturn(List<Instruction> insns)
    {
        bool sawZeroFloat = false;
        foreach (Instruction ins in insns)
        {
            OpCode op = ins.Op;
            if (op == OpCodes.Nop || op == OpCodes.Ret || op == OpCodes.Br || op == OpCodes.Br_S ||
                op == OpCodes.Stloc || op == OpCodes.Stloc_S || op == OpCodes.Stloc_0 || op == OpCodes.Stloc_1 || op == OpCodes.Stloc_2 || op == OpCodes.Stloc_3 ||
                op == OpCodes.Ldloc || op == OpCodes.Ldloc_S || op == OpCodes.Ldloc_0 || op == OpCodes.Ldloc_1 || op == OpCodes.Ldloc_2 || op == OpCodes.Ldloc_3)
                continue;

            if (op == OpCodes.Ldc_R4 && Math.Abs(ins.FloatOperand) <= 0.00001f)
            {
                sawZeroFloat = true;
                continue;
            }

            return false;
        }
        return sawZeroFloat;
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

            List<Instruction> insns = DecodeInstructions(il);
            if (insns.Count == 0) return 0;

            var offsetToIdx = new Dictionary<int, int>(insns.Count);
            for (int i = 0; i < insns.Count; i++)
                offsetToIdx[insns[i].Offset] = i;

            Module module = spawnMethod.Module;

            // Pre-identify every `call NPC.NewNPC(...)` AND `callvirt List<int>.Add(npcId)` (used by Underground Desert).
            // When NewNPC passes a local variable as its Type argument (e.g. SandShark variants selected by biome),
            // map each recent `ldc.i4 <npcId>; stloc <local>` assignment at its own CFG site.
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

            // Discover all progression & gated biome flag tokens referenced in Terraria.NPC.SpawnNPC
            List<CfgFlagSpec> flagSpecs = DiscoverMethodFlagSpecs(insns, module, Type.EmptyTypes, Type.EmptyTypes, includeZoneGetters: true);
            Dictionary<int, int> localToFlagToken = DiscoverFlagCachedLocals(insns, flagSpecs);

            // Baseline BFS with all flags enabled
            HashSet<int> allReachable = RunFlagGatedCfgBfs(insns, offsetToIdx, npcIdsAtIdx, disabledTokens: null, localToFlagToken, inlineFlagTokenByIdx: null);

            void AddNpcGate(int npcId, string label, float estProg, Func<bool> eval)
            {
                if (!GatesByNpc.TryGetValue(npcId, out SpawnGateInfo info))
                {
                    GatesByNpc[npcId] = info = new SpawnGateInfo();
                    gatedCount++;
                }
                if (!info.GateLabels.Contains(label))
                {
                    info.GateLabels.Add(label);
                    info.RequiredClauses.Add(new List<Func<bool>> { eval });
                }
                if (estProg > info.MinEstimatedProgression)
                    info.MinEstimatedProgression = estProg;
            }

            // Test each individual progression / biome flag
            HashSet<int> hardModeTokens = null;
            HashSet<int> remixTokens = null;
            foreach (CfgFlagSpec spec in flagSpecs)
            {
                string low = spec.Label.ToLowerInvariant();
                if (low.EndsWith(".hardmode")) hardModeTokens = spec.Tokens;
                else if (low.EndsWith(".remixworld")) remixTokens = spec.Tokens;

                // Skip non-progression world seeds unless paired below; evil exclusivity is handled by Bestiary biomes.
                if (spec.EstProg <= 0f) continue;

                HashSet<int> withoutFlag = RunFlagGatedCfgBfs(insns, offsetToIdx, npcIdsAtIdx, spec.Tokens, localToFlagToken, inlineFlagTokenByIdx: null);
                foreach (int npcId in allReachable)
                {
                    if (!withoutFlag.Contains(npcId))
                        AddNpcGate(npcId, spec.Label, spec.EstProg, spec.Evaluate);
                }
            }

            // Combined Hardmode || RemixWorld test: catches enemies like Mimic and Ice Mimic that spawn
            // in Hardmode on normal worlds and in Pre-Hardmode only on Remix/Zenith seeds.
            if (hardModeTokens != null && remixTokens != null)
            {
                var combined = new HashSet<int>(hardModeTokens);
                foreach (int tk in remixTokens) combined.Add(tk);

                HashSet<int> withoutBoth = RunFlagGatedCfgBfs(insns, offsetToIdx, npcIdsAtIdx, combined, localToFlagToken, inlineFlagTokenByIdx: null);
                foreach (int npcId in allReachable)
                {
                    if (!withoutBoth.Contains(npcId) && !GatesByNpc.ContainsKey(npcId))
                        AddNpcGate(npcId, "Main.hardMode | Main.remixWorld", 7f, () => Main.hardMode || Main.remixWorld);
                }
            }

            // Record every vanilla NPC reachable in NPC.SpawnNPC with zero progression gates
            foreach (int npcId in allReachable)
            {
                if (!GatesByNpc.ContainsKey(npcId))
                    VanillaPreBossSpawnNpcs.Add(npcId);
            }
        }
        catch { }

        return gatedCount;
    }

    private static bool TryGetCondBranch(Instruction ins, out bool isBrFalse, out int targetOffset)
    {
        if (ins.Op == OpCodes.Brfalse || ins.Op == OpCodes.Brfalse_S)
        {
            isBrFalse = true;
            targetOffset = ins.NextOffset + ins.IntOperand;
            return true;
        }
        if (ins.Op == OpCodes.Brtrue || ins.Op == OpCodes.Brtrue_S)
        {
            isBrFalse = false;
            targetOffset = ins.NextOffset + ins.IntOperand;
            return true;
        }
        isBrFalse = false;
        targetOffset = -1;
        return false;
    }

    private static bool IsSimpleSinglePush(OpCode op) =>
        op == OpCodes.Ldloc || op == OpCodes.Ldloc_S ||
        op == OpCodes.Ldloc_0 || op == OpCodes.Ldloc_1 || op == OpCodes.Ldloc_2 || op == OpCodes.Ldloc_3 ||
        op == OpCodes.Ldarg || op == OpCodes.Ldarg_S ||
        op == OpCodes.Ldarg_0 || op == OpCodes.Ldarg_1 || op == OpCodes.Ldarg_2 || op == OpCodes.Ldarg_3 ||
        op == OpCodes.Ldsfld;

    private static int ResolveTargetIdx(Dictionary<int, int> offsetToIdx, int targetOffset, int maxCount)
    {
        return offsetToIdx.TryGetValue(targetOffset, out int idx) && idx >= 0 && idx < maxCount ? idx : -1;
    }

    private static void EnqueueIfUnvisited(int idx, bool[] visited, Queue<int> queue)
    {
        if (idx >= 0 && idx < visited.Length && !visited[idx])
        {
            visited[idx] = true;
            queue.Enqueue(idx);
        }
    }

    private static int ExtractConstantNpcTypeBeforeNewNpc(List<Instruction> insns, int callIdx)
    {
        // NPC.NewNPC(source, X, Y, Type, Start=0, ai0=0f, ai1=0f, ai2=0f, ai3=0f, Target=255)
        // Walk back past trailing default arguments to find the constant Type integer.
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

    private static bool TryGetConstInt(Instruction ins, out int value)
    {
        OpCode op = ins.Op;
        if (op == OpCodes.Ldc_I4 || op == OpCodes.Ldc_I4_S) { value = ins.IntOperand; return true; }
        if (op == OpCodes.Ldc_I4_M1) { value = -1; return true; }
        if (op == OpCodes.Ldc_I4_0) { value = 0; return true; }
        if (op == OpCodes.Ldc_I4_1) { value = 1; return true; }
        if (op == OpCodes.Ldc_I4_2) { value = 2; return true; }
        if (op == OpCodes.Ldc_I4_3) { value = 3; return true; }
        if (op == OpCodes.Ldc_I4_4) { value = 4; return true; }
        if (op == OpCodes.Ldc_I4_5) { value = 5; return true; }
        if (op == OpCodes.Ldc_I4_6) { value = 6; return true; }
        if (op == OpCodes.Ldc_I4_7) { value = 7; return true; }
        if (op == OpCodes.Ldc_I4_8) { value = 8; return true; }
        value = 0;
        return false;
    }

    private static float EstimateFlagProgression(string label)
    {
        if (string.IsNullOrWhiteSpace(label)) return 0f;
        string s = label.ToLowerInvariant();

        // Match BossDiscovery stages first so modded downed* flags map to their BossChecklist tier.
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
        if (s.Contains("cultist") || s.Contains("tower")) return 16f;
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

    private static List<Instruction> DecodeInstructions(byte[] il)
    {
        var list = new List<Instruction>(il.Length / 2);
        int i = 0;

        while (i < il.Length)
        {
            int start = i;
            byte b = il[i++];
            OpCode op;
            if (b == 0xFE)
            {
                if (i >= il.Length) break;
                op = MultiByteOps[il[i++]];
            }
            else
            {
                op = SingleByteOps[b];
            }

            if (op.Size == 0 && b != 0x00)
                break;

            int intOp = 0;
            float floatOp = 0f;
            int[] switchTargets = null;

            switch (op.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                    if (i >= il.Length) return list;
                    intOp = (sbyte)il[i++];
                    break;
                case OperandType.ShortInlineVar:
                    if (i >= il.Length) return list;
                    intOp = il[i++];
                    break;
                case OperandType.InlineVar:
                    if (i + 2 > il.Length) return list;
                    intOp = BitConverter.ToInt16(il, i);
                    i += 2;
                    break;
                case OperandType.InlineBrTarget:
                case OperandType.InlineI:
                case OperandType.InlineField:
                case OperandType.InlineMethod:
                case OperandType.InlineSig:
                case OperandType.InlineString:
                case OperandType.InlineTok:
                case OperandType.InlineType:
                    if (i + 4 > il.Length) return list;
                    intOp = BitConverter.ToInt32(il, i);
                    i += 4;
                    break;
                case OperandType.ShortInlineR:
                    if (i + 4 > il.Length) return list;
                    floatOp = BitConverter.ToSingle(il, i);
                    i += 4;
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    if (i + 8 > il.Length) return list;
                    i += 8;
                    break;
                case OperandType.InlineSwitch:
                    if (i + 4 > il.Length) return list;
                    int count = BitConverter.ToInt32(il, i);
                    i += 4;
                    if (count < 0 || i + count * 4 > il.Length) return list;
                    switchTargets = new int[count];
                    for (int s = 0; s < count; s++)
                    {
                        switchTargets[s] = BitConverter.ToInt32(il, i);
                        i += 4;
                    }
                    break;
                default:
                    return list;
            }

            list.Add(new Instruction(start, i, op, intOp, floatOp, switchTargets));
        }

        return list;
    }
}
