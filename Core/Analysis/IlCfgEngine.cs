using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;

namespace ProgressionHelper.Core;

/// <summary>
/// Pure IL decoder and flag-gated CFG reachability solver shared by spawn, CanUseItem,
/// fishing, Traveling Merchant, and EditSpawnPool analyzers. Has no Terraria runtime dependency
/// so it can be unit-tested directly outside tModLoader.
/// </summary>
public static class IlCfgEngine
{
    public readonly struct IlInstruction
    {
        public readonly int Offset;
        public readonly int NextOffset;
        public readonly OpCode Op;
        public readonly int IntOperand;
        public readonly float FloatOperand;
        public readonly int[] SwitchTargets;

        public IlInstruction(int offset, int nextOffset, OpCode op, int intOperand, float floatOperand, int[] switchTargets = null)
        {
            Offset = offset;
            NextOffset = nextOffset;
            Op = op;
            IntOperand = intOperand;
            FloatOperand = floatOperand;
            SwitchTargets = switchTargets;
        }
    }

    public sealed class CfgFlagSpec
    {
        public HashSet<int> Tokens { get; } = new();
        public HashSet<(int ArrayToken, int Index)> ArrayAccesses { get; } = new();
        public string Label { get; init; } = "";
        public float EstProg { get; init; }
        public Func<bool> Evaluate { get; init; }
        public bool IsProgressionCore { get; init; } = true;
    }

    private static readonly OpCode[] SingleByteOps = new OpCode[256];
    private static readonly OpCode[] MultiByteOps = new OpCode[256];

    static IlCfgEngine()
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

    public static List<IlInstruction> DecodeInstructions(byte[] il)
    {
        var list = new List<IlInstruction>(il != null ? il.Length / 2 : 0);
        if (il == null || il.Length == 0) return list;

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

            list.Add(new IlInstruction(start, i, op, intOp, floatOp, switchTargets));
        }

        return list;
    }

    public static Dictionary<int, int> BuildOffsetMap(List<IlInstruction> insns)
    {
        var map = new Dictionary<int, int>(insns.Count);
        for (int i = 0; i < insns.Count; i++)
            map[insns[i].Offset] = i;
        return map;
    }

    public static bool TryGetConstInt(IlInstruction ins, out int value)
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

    public static bool TryGetStlocIndex(IlInstruction ins, out int localIdx)
    {
        if (ins.Op == OpCodes.Stloc_0) { localIdx = 0; return true; }
        if (ins.Op == OpCodes.Stloc_1) { localIdx = 1; return true; }
        if (ins.Op == OpCodes.Stloc_2) { localIdx = 2; return true; }
        if (ins.Op == OpCodes.Stloc_3) { localIdx = 3; return true; }
        if (ins.Op == OpCodes.Stloc_S || ins.Op == OpCodes.Stloc) { localIdx = ins.IntOperand; return true; }
        localIdx = -1;
        return false;
    }

    public static bool TryGetLdlocIndex(IlInstruction ins, out int localIdx)
    {
        if (ins.Op == OpCodes.Ldloc_0) { localIdx = 0; return true; }
        if (ins.Op == OpCodes.Ldloc_1) { localIdx = 1; return true; }
        if (ins.Op == OpCodes.Ldloc_2) { localIdx = 2; return true; }
        if (ins.Op == OpCodes.Ldloc_3) { localIdx = 3; return true; }
        if (ins.Op == OpCodes.Ldloc_S || ins.Op == OpCodes.Ldloc) { localIdx = ins.IntOperand; return true; }
        localIdx = -1;
        return false;
    }

    public static bool TryGetCondBranch(IlInstruction ins, out bool isBrFalse, out int targetOffset)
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

    public static bool IsSimpleSinglePush(OpCode op) =>
        op == OpCodes.Ldloc || op == OpCodes.Ldloc_S ||
        op == OpCodes.Ldloc_0 || op == OpCodes.Ldloc_1 || op == OpCodes.Ldloc_2 || op == OpCodes.Ldloc_3 ||
        op == OpCodes.Ldarg || op == OpCodes.Ldarg_S ||
        op == OpCodes.Ldarg_0 || op == OpCodes.Ldarg_1 || op == OpCodes.Ldarg_2 || op == OpCodes.Ldarg_3 ||
        op == OpCodes.Ldsfld;

    public static int ResolveTargetIdx(Dictionary<int, int> offsetToIdx, int targetOffset, int maxCount)
    {
        return offsetToIdx.TryGetValue(targetOffset, out int idx) && idx >= 0 && idx < maxCount ? idx : -1;
    }

    public static int FollowSingleUnconditionalBr(List<IlInstruction> insns, Dictionary<int, int> offsetToIdx, int idx)
    {
        if (idx >= 0 && idx < insns.Count && (insns[idx].Op == OpCodes.Br || insns[idx].Op == OpCodes.Br_S))
        {
            int target = ResolveTargetIdx(offsetToIdx, insns[idx].NextOffset + insns[idx].IntOperand, insns.Count);
            if (target >= 0) return target;
        }
        return idx;
    }

    public static bool IsAlwaysZeroFloatReturn(List<IlInstruction> insns)
    {
        bool sawZeroFloat = false;
        foreach (IlInstruction ins in insns)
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

    public static int SkipNopsAndSpills(List<IlInstruction> insns, Dictionary<int, int> offsetToIdx, int idx)
    {
        for (int guard = 0; guard < 8 && idx >= 0 && idx < insns.Count; guard++)
        {
            IlInstruction ins = insns[idx];
            if (ins.Op == OpCodes.Nop)
            {
                idx++;
                continue;
            }
            if (ins.Op == OpCodes.Br || ins.Op == OpCodes.Br_S)
            {
                int target = ResolveTargetIdx(offsetToIdx, ins.NextOffset + ins.IntOperand, insns.Count);
                if (target >= 0 && target != idx)
                {
                    idx = target;
                    continue;
                }
            }
            // Roslyn Debug spills branch conditions to a temp local (`stloc.N; [nop;] ldloc.N; brfalse/brtrue`).
            if (TryGetStlocIndex(ins, out int stLoc))
            {
                int nextIdx = idx + 1;
                while (nextIdx < insns.Count && insns[nextIdx].Op == OpCodes.Nop)
                    nextIdx++;
                if (nextIdx < insns.Count && TryGetLdlocIndex(insns[nextIdx], out int ldLoc) && ldLoc == stLoc)
                {
                    idx = nextIdx + 1;
                    continue;
                }
            }
            break;
        }
        return idx;
    }

    private static HashSet<int> CollectBranchTargets(List<IlInstruction> insns, Dictionary<int, int> offsetToIdx)
    {
        var targets = new HashSet<int>();
        for (int i = 0; i < insns.Count; i++)
        {
            IlInstruction ins = insns[i];
            if (ins.Op == OpCodes.Switch && ins.SwitchTargets != null)
            {
                foreach (int rel in ins.SwitchTargets)
                {
                    int t = ResolveTargetIdx(offsetToIdx, ins.NextOffset + rel, insns.Count);
                    if (t >= 0) targets.Add(t);
                }
            }
            else if (ins.Op.OperandType == OperandType.InlineBrTarget || ins.Op.OperandType == OperandType.ShortInlineBrTarget)
            {
                int t = ResolveTargetIdx(offsetToIdx, ins.NextOffset + ins.IntOperand, insns.Count);
                if (t >= 0) targets.Add(t);
            }
        }
        return targets;
    }

    /// <summary>
    /// Identifies every return-producing instruction in a float-returning method (such as SpawnChance)
    /// that can return a value other than constant 0f. Handles both release (`ldc.r4 X; ret`) and
    /// debug (`ldc.r4 X; stloc.0; br.s END; END: ldloc.0; ret`) IL shapes, including merge-point returns.
    /// </summary>
    public static Dictionary<int, List<int>> BuildNonZeroFloatReturnEmits(List<IlInstruction> insns, Dictionary<int, int> offsetToIdx)
    {
        var map = new Dictionary<int, List<int>>();
        int retLocal = FindDebugReturnLocal(insns);
        HashSet<int> branchTargets = CollectBranchTargets(insns, offsetToIdx);

        for (int i = 0; i < insns.Count; i++)
        {
            IlInstruction cur = insns[i];
            if (cur.Op == OpCodes.Ret)
            {
                if (!branchTargets.Contains(i) && i > 0 && insns[i - 1].Op == OpCodes.Ldc_R4 && Math.Abs(insns[i - 1].FloatOperand) <= 0.00001f)
                    continue;
                if (retLocal >= 0 && i > 0 && TryGetLdlocIndex(insns[i - 1], out int ld) && ld == retLocal)
                    continue;
                map[i] = new List<int> { 1 };
            }
            else if (retLocal >= 0 && TryGetStlocIndex(cur, out int st) && st == retLocal)
            {
                if (!branchTargets.Contains(i) && i > 0 && insns[i - 1].Op == OpCodes.Ldc_R4 && Math.Abs(insns[i - 1].FloatOperand) <= 0.00001f)
                    continue;
                map[i] = new List<int> { 1 };
            }
        }

        return map;
    }

    /// <summary>
    /// Identifies every return-producing instruction in a bool-returning method (such as CanUseItem
    /// or IsBiomeActive) that can return a value other than constant false (0).
    /// </summary>
    public static Dictionary<int, List<int>> BuildNonFalseBoolReturnEmits(List<IlInstruction> insns, Dictionary<int, int> offsetToIdx)
    {
        var map = new Dictionary<int, List<int>>();
        int retLocal = FindDebugReturnLocal(insns);
        HashSet<int> branchTargets = CollectBranchTargets(insns, offsetToIdx);

        for (int i = 0; i < insns.Count; i++)
        {
            IlInstruction cur = insns[i];
            if (cur.Op == OpCodes.Ret)
            {
                if (!branchTargets.Contains(i) && i > 0 && insns[i - 1].Op == OpCodes.Ldc_I4_0)
                    continue;
                if (retLocal >= 0 && i > 0 && TryGetLdlocIndex(insns[i - 1], out int ld) && ld == retLocal)
                    continue;
                map[i] = new List<int> { 1 };
            }
            else if (retLocal >= 0 && TryGetStlocIndex(cur, out int st) && st == retLocal)
            {
                if (!branchTargets.Contains(i) && i > 0 && insns[i - 1].Op == OpCodes.Ldc_I4_0)
                    continue;
                map[i] = new List<int> { 1 };
            }
        }

        return map;
    }

    private static bool IsDebugReturnStore(List<IlInstruction> insns, Dictionary<int, int> offsetToIdx, int idx, int retLocal)
    {
        if (retLocal < 0 || idx < 0 || idx >= insns.Count) return false;
        if (!TryGetStlocIndex(insns[idx], out int st) || st != retLocal) return false;
        int next = FollowSingleUnconditionalBr(insns, offsetToIdx, idx + 1);
        return next >= 0 && next + 1 < insns.Count &&
               TryGetLdlocIndex(insns[next], out int ld) && ld == retLocal &&
               insns[next + 1].Op == OpCodes.Ret;
    }

    private static int FindDebugReturnLocal(List<IlInstruction> insns)
    {
        if (insns.Count < 3) return -1;
        int last = insns.Count - 1;
        if (insns[last].Op != OpCodes.Ret) return -1;
        if (!TryGetLdlocIndex(insns[last - 1], out int loc)) return -1;

        // Confirm at least one `stloc loc; br/br.s <last-1>` exists
        int loadOffset = insns[last - 1].Offset;
        for (int i = 0; i + 1 < last; i++)
        {
            if (TryGetStlocIndex(insns[i], out int st) && st == loc &&
                (insns[i + 1].Op == OpCodes.Br || insns[i + 1].Op == OpCodes.Br_S) &&
                insns[i + 1].NextOffset + insns[i + 1].IntOperand == loadOffset)
            {
                return loc;
            }
        }
        return -1;
    }

    public static Dictionary<int, int> DiscoverFlagCachedLocals(List<IlInstruction> insns, List<CfgFlagSpec> flagSpecs)
    {
        var allFlagTokens = new HashSet<int>();
        foreach (CfgFlagSpec s in flagSpecs)
            foreach (int tk in s.Tokens) allFlagTokens.Add(tk);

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
                // Clearing a flag local to false preserves the "flag == false => local == false" invariant.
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

    public static Dictionary<int, int> DiscoverInlineFlagGuards(List<IlInstruction> insns, List<CfgFlagSpec> flagSpecs)
    {
        var allFlagTokens = new HashSet<int>();
        foreach (CfgFlagSpec s in flagSpecs)
            foreach (int tk in s.Tokens) allFlagTokens.Add(tk);

        var result = new Dictionary<int, int>();
        for (int i = 0; i + 2 < insns.Count; i++)
        {
            if ((insns[i + 1].Op == OpCodes.Ldsfld || insns[i + 1].Op == OpCodes.Call || insns[i + 1].Op == OpCodes.Callvirt) &&
                allFlagTokens.Contains(insns[i + 1].IntOperand) &&
                (insns[i + 2].Op == OpCodes.Call || insns[i + 2].Op == OpCodes.Callvirt))
            {
                result[i] = insns[i + 1].IntOperand;
            }
        }
        return result;
    }

    /// <summary>
    /// Runs a BFS over the decoded IL control-flow graph while forcing every flag in
    /// <paramref name="disabledTokens"/> and <paramref name="disabledArrayAccesses"/> to false.
    /// Returns every emitted value reachable under that assignment.
    /// </summary>
    public static HashSet<int> RunFlagGatedCfgBfs(
        List<IlInstruction> insns,
        Dictionary<int, int> offsetToIdx,
        Dictionary<int, List<int>> emitsAtIdx,
        HashSet<int> disabledTokens,
        Dictionary<int, int> localToFlagToken,
        Dictionary<int, int> inlineFlagTokenByIdx,
        HashSet<(int ArrayToken, int Index)> disabledArrayAccesses = null)
    {
        var found = new HashSet<int>();
        if (insns == null || insns.Count == 0) return found;

        var visited = new bool[insns.Count];
        var queue = new Queue<int>(Math.Min(1024, insns.Count));
        int debugRetLocal = FindDebugReturnLocal(insns);

        visited[0] = true;
        queue.Enqueue(0);

        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            IlInstruction cur = insns[i];

            if (emitsAtIdx.TryGetValue(i, out List<int> emitted))
            {
                bool blockedInline = disabledTokens != null &&
                    inlineFlagTokenByIdx != null &&
                    inlineFlagTokenByIdx.TryGetValue(i, out int inlineTok) &&
                    disabledTokens.Contains(inlineTok);
                if (!blockedInline)
                    foreach (int id in emitted) found.Add(id);
            }

            // Constant 0f flowing directly into a merge-point return (`ldc.r4 0f; [br;] ret / stloc retLocal`)
            // returns zero and must not trigger a non-zero return emit.
            if (cur.Op == OpCodes.Ldc_R4 && Math.Abs(cur.FloatOperand) <= 0.00001f)
            {
                int c0 = FollowSingleUnconditionalBr(insns, offsetToIdx, i + 1);
                if (c0 >= 0 && c0 < insns.Count && emitsAtIdx.ContainsKey(c0) &&
                    (insns[c0].Op == OpCodes.Ret || IsDebugReturnStore(insns, offsetToIdx, c0, debugRetLocal)))
                {
                    continue;
                }
            }

            // Detect disabled static bool[] array load: `ldsfld/call arr; ldc.i4 idx; ldelem.u1/i1`
            // Advance index to the ldelem instruction so the branch logic below evaluates the loaded bool.
            bool isDisabledFlagPush = cur.Op == OpCodes.Ldc_I4_0;
            int branchAnchorIdx = i;

            if (!isDisabledFlagPush && disabledArrayAccesses != null && disabledArrayAccesses.Count > 0 &&
                (cur.Op == OpCodes.Ldsfld || cur.Op == OpCodes.Call) &&
                i + 2 < insns.Count &&
                TryGetConstInt(insns[i + 1], out int elemIdx) &&
                (insns[i + 2].Op == OpCodes.Ldelem_U1 || insns[i + 2].Op == OpCodes.Ldelem_I1) &&
                disabledArrayAccesses.Contains((cur.IntOperand, elemIdx)))
            {
                isDisabledFlagPush = true;
                branchAnchorIdx = i + 2;
            }

            if (!isDisabledFlagPush && disabledTokens != null && disabledTokens.Count > 0)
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
                // First check direct return/debug-return-store before skipping spills (so `stloc retLocal` is caught).
                int cDirect = FollowSingleUnconditionalBr(insns, offsetToIdx, branchAnchorIdx + 1);
                if (cDirect >= 0 && cDirect < insns.Count && emitsAtIdx.ContainsKey(cDirect) &&
                    (insns[cDirect].Op == OpCodes.Ret || IsDebugReturnStore(insns, offsetToIdx, cDirect, debugRetLocal)))
                {
                    continue;
                }

                int c = SkipNopsAndSpills(insns, offsetToIdx, branchAnchorIdx + 1);
                if (c >= 0 && c < insns.Count)
                {
                    // Direct return of a disabled bool flag (`return Main.hardMode;`): returns false -> prune!
                    if (cur.Op != OpCodes.Ldc_I4_0 &&
                        (insns[c].Op == OpCodes.Ret || IsDebugReturnStore(insns, offsetToIdx, c, debugRetLocal)))
                        continue;

                    if (TryGetCondBranch(insns[c], out bool isBrFalse, out int brTarget))
                    {
                        int next = isBrFalse ? ResolveTargetIdx(offsetToIdx, brTarget, insns.Count) : c + 1;
                        EnqueueIfUnvisited(next, visited, queue);
                        continue;
                    }
                    if (c + 2 < insns.Count && IsSimpleSinglePush(insns[c].Op) && insns[c + 1].Op == OpCodes.And)
                    {
                        int afterAnd = SkipNopsAndSpills(insns, offsetToIdx, c + 2);
                        if (afterAnd >= 0 && afterAnd < insns.Count)
                        {
                            if (TryGetCondBranch(insns[afterAnd], out bool isAndBrFalse, out int andBrTarget))
                            {
                                int next = isAndBrFalse ? ResolveTargetIdx(offsetToIdx, andBrTarget, insns.Count) : afterAnd + 1;
                                EnqueueIfUnvisited(next, visited, queue);
                                continue;
                            }
                            if (cur.Op != OpCodes.Ldc_I4_0 &&
                                (insns[afterAnd].Op == OpCodes.Ret || IsDebugReturnStore(insns, offsetToIdx, afterAnd, debugRetLocal)))
                                continue;
                        }
                    }
                    if (c + 1 < insns.Count && insns[c].Op == OpCodes.And)
                    {
                        int afterAnd = SkipNopsAndSpills(insns, offsetToIdx, c + 1);
                        if (afterAnd >= 0 && afterAnd < insns.Count)
                        {
                            if (TryGetCondBranch(insns[afterAnd], out bool isPostAndBrFalse, out int postAndTarget))
                            {
                                int next = isPostAndBrFalse ? ResolveTargetIdx(offsetToIdx, postAndTarget, insns.Count) : afterAnd + 1;
                                EnqueueIfUnvisited(next, visited, queue);
                                continue;
                            }
                            if (cur.Op != OpCodes.Ldc_I4_0 &&
                                (insns[afterAnd].Op == OpCodes.Ret || IsDebugReturnStore(insns, offsetToIdx, afterAnd, debugRetLocal)))
                                continue;
                        }
                    }

                    // Negated flag patterns (`!flag`, `(!flag | other)`, `(other | !flag)`):
                    // `ldsfld flag; ldc.i4.0; ceq; [stloc/ldloc;] [other; or;] brtrue/brfalse`
                    if (cur.Op != OpCodes.Ldc_I4_0 &&
                        c + 2 < insns.Count && insns[c].Op == OpCodes.Ldc_I4_0 && insns[c + 1].Op == OpCodes.Ceq)
                    {
                        int afterCeq = SkipNopsAndSpills(insns, offsetToIdx, c + 2);
                        if (afterCeq >= 0 && afterCeq < insns.Count)
                        {
                            if (TryGetCondBranch(insns[afterCeq], out bool isNegBrFalse, out int negTarget))
                            {
                                int next = isNegBrFalse ? afterCeq + 1 : ResolveTargetIdx(offsetToIdx, negTarget, insns.Count);
                                EnqueueIfUnvisited(next, visited, queue);
                                continue;
                            }
                            if (afterCeq + 2 < insns.Count && IsSimpleSinglePush(insns[afterCeq].Op) && insns[afterCeq + 1].Op == OpCodes.Or)
                            {
                                int afterOr = SkipNopsAndSpills(insns, offsetToIdx, afterCeq + 2);
                                if (afterOr >= 0 && afterOr < insns.Count &&
                                    TryGetCondBranch(insns[afterOr], out bool isOrBrFalse, out int orTarget))
                                {
                                    int next = isOrBrFalse ? afterOr + 1 : ResolveTargetIdx(offsetToIdx, orTarget, insns.Count);
                                    EnqueueIfUnvisited(next, visited, queue);
                                    continue;
                                }
                            }
                            if (afterCeq + 1 < insns.Count && insns[afterCeq].Op == OpCodes.Or)
                            {
                                int afterOr = SkipNopsAndSpills(insns, offsetToIdx, afterCeq + 1);
                                if (afterOr >= 0 && afterOr < insns.Count &&
                                    TryGetCondBranch(insns[afterOr], out bool isPostOrBrFalse, out int postOrTarget))
                                {
                                    int next = isPostOrBrFalse ? afterOr + 1 : ResolveTargetIdx(offsetToIdx, postOrTarget, insns.Count);
                                    EnqueueIfUnvisited(next, visited, queue);
                                    continue;
                                }
                            }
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

    private static void EnqueueIfUnvisited(int idx, bool[] visited, Queue<int> queue)
    {
        if (idx >= 0 && idx < visited.Length && !visited[idx])
        {
            visited[idx] = true;
            queue.Enqueue(idx);
        }
    }

    /// <summary>
    /// Scans a method's IL (and optionally its compiler-generated IEnumerator MoveNext state machine
    /// for yield-return iterators) and returns true if any call/callvirt/newobj target matches the predicate.
    /// Used to avoid invoking side-effecting modded tile drop overrides during read-only world scans.
    /// </summary>
    public static bool MethodInvokesAny(
        MethodBase method,
        Func<MethodBase, bool> targetPredicate,
        bool inspectIteratorStateMachine = true)
    {
        if (method == null || targetPredicate == null)
            return false;

        try
        {
            byte[] il = method.GetMethodBody()?.GetILAsByteArray();
            if (il == null || il.Length == 0)
                return false;

            Module module = method.Module;
            Type[] typeArgs = method.DeclaringType != null && method.DeclaringType.IsGenericType
                ? method.DeclaringType.GetGenericArguments()
                : Type.EmptyTypes;
            Type[] methodArgs = method is MethodInfo mi && mi.IsGenericMethod
                ? mi.GetGenericArguments()
                : Type.EmptyTypes;

            List<IlInstruction> insns = DecodeInstructions(il);
            for (int i = 0; i < insns.Count; i++)
            {
                OpCode op = insns[i].Op;
                if (op != OpCodes.Call && op != OpCodes.Callvirt && op != OpCodes.Newobj)
                    continue;

                MethodBase target;
                try
                {
                    target = module.ResolveMethod(insns[i].IntOperand, typeArgs, methodArgs);
                }
                catch
                {
                    continue;
                }

                if (target == null)
                    continue;

                if (targetPredicate(target))
                    return true;

                if (inspectIteratorStateMachine && op == OpCodes.Newobj && target.DeclaringType != null &&
                    typeof(System.Collections.IEnumerator).IsAssignableFrom(target.DeclaringType))
                {
                    MethodInfo moveNext = target.DeclaringType.GetMethod(
                        "MoveNext",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (moveNext != null && MethodInvokesAny(moveNext, targetPredicate, inspectIteratorStateMachine: false))
                        return true;
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }
}
