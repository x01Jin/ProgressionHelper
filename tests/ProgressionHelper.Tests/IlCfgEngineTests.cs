using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using ProgressionHelper.Core;
using Xunit;
using static ProgressionHelper.Core.IlCfgEngine;

namespace ProgressionHelper.Tests;

public sealed class IlCfgEngineTests
{
    // Synthetic flag holders compiled into real IL to exercise every mod pattern.
    private static class FakeWorldFlags
    {
        public static bool HardMode = false;
        public static bool DownedBoss2 = false;
        public static bool RemixWorld = false;
        public static bool OtherCondition = false;
        public static bool[] DownedBoss = new bool[8];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float EarlyReturnHardmode()
    {
        if (!FakeWorldFlags.HardMode)
            return 0f;
        return 0.15f;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float PositiveGuardHardmode()
    {
        if (FakeWorldFlags.HardMode)
            return 0.12f;
        return 0f;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float TernaryHardmode()
    {
        return FakeWorldFlags.HardMode ? 0.1f : 0f;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float DualModeBothNonZero()
    {
        return FakeWorldFlags.HardMode ? 0.2f : 0.7f;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float OrPairHardmodeOrRemix()
    {
        if (!FakeWorldFlags.HardMode && !FakeWorldFlags.RemixWorld)
            return 0f;
        return 0.2f;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float ShortCircuitAndWithOther()
    {
        if (!FakeWorldFlags.OtherCondition && FakeWorldFlags.HardMode && FakeWorldFlags.DownedBoss2)
            return 0.25f;
        return 0f;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float CachedLocalFlag()
    {
        bool hm = FakeWorldFlags.HardMode;
        if (!hm)
            return 0f;
        return 0.3f;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float BoolArrayDownedBoss3()
    {
        if (!FakeWorldFlags.DownedBoss[3])
            return 0f;
        return 0.1f;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float AlwaysZeroSpawn() => 0f;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool DirectReturnHardmode() => FakeWorldFlags.HardMode;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool DirectReturnAndFlags() => FakeWorldFlags.HardMode && FakeWorldFlags.DownedBoss2;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool RightClickOnlyGuard(int altFunctionUse)
    {
        if (altFunctionUse == 2)
            return FakeWorldFlags.HardMode;
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool LeadingGuardPlusRightClickGuard(int altFunctionUse)
    {
        if (!FakeWorldFlags.HardMode)
            return false;
        if (altFunctionUse == 2)
            return FakeWorldFlags.DownedBoss2;
        return true;
    }

    private static (List<IlInstruction> Insns, Dictionary<int, int> Offsets, int Token) PrepareFlagMethod(
        string methodName, string fieldName)
    {
        MethodInfo mi = typeof(IlCfgEngineTests).GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(mi);
        byte[] il = mi.GetMethodBody()?.GetILAsByteArray();
        Assert.NotNull(il);

        List<IlInstruction> insns = DecodeInstructions(il);
        Dictionary<int, int> offsets = BuildOffsetMap(insns);
        int fieldToken = FindStaticFieldToken(insns, mi.Module, fieldName);
        Assert.NotEqual(0, fieldToken);
        return (insns, offsets, fieldToken);
    }

    private static int FindStaticFieldToken(List<IlInstruction> insns, Module module, string fieldName)
    {
        for (int i = 0; i < insns.Count; i++)
        {
            if (insns[i].Op != OpCodes.Ldsfld) continue;
            FieldInfo fi = module.ResolveField(insns[i].IntOperand);
            if (fi != null && fi.Name == fieldName)
                return insns[i].IntOperand;
        }
        return 0;
    }

    private static bool IsFloatMethodGatedOnField(string methodName, string fieldName)
    {
        var (insns, offsets, token) = PrepareFlagMethod(methodName, fieldName);
        var emits = BuildNonZeroFloatReturnEmits(insns, offsets);
        var spec = new CfgFlagSpec { Label = fieldName };
        spec.Tokens.Add(token);
        var locals = DiscoverFlagCachedLocals(insns, new List<CfgFlagSpec> { spec });

        HashSet<int> baseline = RunFlagGatedCfgBfs(insns, offsets, emits, null, locals, null, null);
        Assert.NotEmpty(baseline);

        HashSet<int> withoutFlag = RunFlagGatedCfgBfs(insns, offsets, emits, spec.Tokens, locals, null, null);
        return withoutFlag.Count == 0;
    }

    private static bool IsBoolMethodGatedOnField(string methodName, string fieldName)
    {
        var (insns, offsets, token) = PrepareFlagMethod(methodName, fieldName);
        var emits = BuildNonFalseBoolReturnEmits(insns, offsets);
        var spec = new CfgFlagSpec { Label = fieldName };
        spec.Tokens.Add(token);
        var locals = DiscoverFlagCachedLocals(insns, new List<CfgFlagSpec> { spec });

        HashSet<int> baseline = RunFlagGatedCfgBfs(insns, offsets, emits, null, locals, null, null);
        Assert.NotEmpty(baseline);

        HashSet<int> withoutFlag = RunFlagGatedCfgBfs(insns, offsets, emits, spec.Tokens, locals, null, null);
        return withoutFlag.Count == 0;
    }

    [Fact]
    public void SpawnChance_EarlyReturnHardmode_IsGated()
    {
        Assert.True(IsFloatMethodGatedOnField(nameof(EarlyReturnHardmode), nameof(FakeWorldFlags.HardMode)));
    }

    [Fact]
    public void SpawnChance_PositiveGuardHardmode_IsGated()
    {
        Assert.True(IsFloatMethodGatedOnField(nameof(PositiveGuardHardmode), nameof(FakeWorldFlags.HardMode)));
    }

    [Fact]
    public void SpawnChance_TernaryHardmode_IsGated()
    {
        Assert.True(IsFloatMethodGatedOnField(nameof(TernaryHardmode), nameof(FakeWorldFlags.HardMode)));
    }

    [Fact]
    public void SpawnChance_DualModeBothNonZero_IsNotGated()
    {
        // Regression test: mobs like CactusMimic return different non-zero chances in Pre-HM vs HM.
        Assert.False(IsFloatMethodGatedOnField(nameof(DualModeBothNonZero), nameof(FakeWorldFlags.HardMode)));
    }

    [Fact]
    public void SpawnChance_OrPair_OnlyGatedWhenBothForcedFalse()
    {
        MethodInfo mi = typeof(IlCfgEngineTests).GetMethod(nameof(OrPairHardmodeOrRemix), BindingFlags.Static | BindingFlags.NonPublic);
        List<IlInstruction> insns = DecodeInstructions(mi.GetMethodBody().GetILAsByteArray());
        Dictionary<int, int> offsets = BuildOffsetMap(insns);
        var emits = BuildNonZeroFloatReturnEmits(insns, offsets);

        int hmToken = FindStaticFieldToken(insns, mi.Module, nameof(FakeWorldFlags.HardMode));
        int remixToken = FindStaticFieldToken(insns, mi.Module, nameof(FakeWorldFlags.RemixWorld));

        Assert.NotEmpty(RunFlagGatedCfgBfs(insns, offsets, emits, new HashSet<int> { hmToken }, null, null, null));
        Assert.NotEmpty(RunFlagGatedCfgBfs(insns, offsets, emits, new HashSet<int> { remixToken }, null, null, null));
        Assert.Empty(RunFlagGatedCfgBfs(insns, offsets, emits, new HashSet<int> { hmToken, remixToken }, null, null, null));
    }

    [Fact]
    public void SpawnChance_ShortCircuitAnd_IsGatedOnBothFlags()
    {
        Assert.True(IsFloatMethodGatedOnField(nameof(ShortCircuitAndWithOther), nameof(FakeWorldFlags.HardMode)));
        Assert.True(IsFloatMethodGatedOnField(nameof(ShortCircuitAndWithOther), nameof(FakeWorldFlags.DownedBoss2)));
    }

    [Fact]
    public void SpawnChance_CachedLocalFlag_IsGated()
    {
        Assert.True(IsFloatMethodGatedOnField(nameof(CachedLocalFlag), nameof(FakeWorldFlags.HardMode)));
    }

    [Fact]
    public void SpawnChance_StaticBoolArrayElement_GatesExactIndexOnly()
    {
        var (insns, offsets, arrToken) = PrepareFlagMethod(nameof(BoolArrayDownedBoss3), nameof(FakeWorldFlags.DownedBoss));
        var emits = BuildNonZeroFloatReturnEmits(insns, offsets);

        HashSet<int> baseline = RunFlagGatedCfgBfs(insns, offsets, emits, null, null, null, null);
        Assert.NotEmpty(baseline);

        HashSet<int> wrongIndex = RunFlagGatedCfgBfs(insns, offsets, emits, null, null, null,
            new HashSet<(int, int)> { (arrToken, 1) });
        Assert.NotEmpty(wrongIndex);

        HashSet<int> exactIndex = RunFlagGatedCfgBfs(insns, offsets, emits, null, null, null,
            new HashSet<(int, int)> { (arrToken, 3) });
        Assert.Empty(exactIndex);
    }

    [Fact]
    public void IsAlwaysZeroFloatReturn_DistinguishesZeroFromNonZero()
    {
        MethodInfo zeroMi = typeof(IlCfgEngineTests).GetMethod(nameof(AlwaysZeroSpawn), BindingFlags.Static | BindingFlags.NonPublic);
        MethodInfo gatedMi = typeof(IlCfgEngineTests).GetMethod(nameof(EarlyReturnHardmode), BindingFlags.Static | BindingFlags.NonPublic);

        Assert.True(IsAlwaysZeroFloatReturn(DecodeInstructions(zeroMi.GetMethodBody().GetILAsByteArray())));
        Assert.False(IsAlwaysZeroFloatReturn(DecodeInstructions(gatedMi.GetMethodBody().GetILAsByteArray())));
    }

    [Fact]
    public void CanUseItem_DirectBoolReturn_IsGated()
    {
        Assert.True(IsBoolMethodGatedOnField(nameof(DirectReturnHardmode), nameof(FakeWorldFlags.HardMode)));
        Assert.True(IsBoolMethodGatedOnField(nameof(DirectReturnAndFlags), nameof(FakeWorldFlags.HardMode)));
        Assert.True(IsBoolMethodGatedOnField(nameof(DirectReturnAndFlags), nameof(FakeWorldFlags.DownedBoss2)));
    }

    [Fact]
    public void CanUseItem_RightClickOnlyGuard_DoesNotLockPrimaryAttack()
    {
        Assert.False(IsBoolMethodGatedOnField(nameof(RightClickOnlyGuard), nameof(FakeWorldFlags.HardMode)));
    }

    [Fact]
    public void CanUseItem_LeadingGuardAppliesWhileRightClickGuardDoesNot()
    {
        Assert.True(IsBoolMethodGatedOnField(nameof(LeadingGuardPlusRightClickGuard), nameof(FakeWorldFlags.HardMode)));
        Assert.False(IsBoolMethodGatedOnField(nameof(LeadingGuardPlusRightClickGuard), nameof(FakeWorldFlags.DownedBoss2)));
    }

    private static void SideEffectSentinel() { }

    private static IEnumerable<int> PureDropIterator()
    {
        yield return 1;
        yield return 2;
    }

    private static IEnumerable<int> MutatingDropIterator()
    {
        SideEffectSentinel();
        yield return 1;
    }

    private static void DirectMutatingCall() => SideEffectSentinel();

    [Fact]
    public void MethodInvokesAny_DetectsDirectAndIteratorStateMachineSideEffects()
    {
        static bool IsSentinel(MethodBase m) => m.Name == nameof(SideEffectSentinel);

        MethodInfo pureIter = typeof(IlCfgEngineTests).GetMethod(nameof(PureDropIterator), BindingFlags.Static | BindingFlags.NonPublic);
        MethodInfo mutIter = typeof(IlCfgEngineTests).GetMethod(nameof(MutatingDropIterator), BindingFlags.Static | BindingFlags.NonPublic);
        MethodInfo directMut = typeof(IlCfgEngineTests).GetMethod(nameof(DirectMutatingCall), BindingFlags.Static | BindingFlags.NonPublic);

        Assert.False(MethodInvokesAny(pureIter, IsSentinel, inspectIteratorStateMachine: true));
        Assert.True(MethodInvokesAny(mutIter, IsSentinel, inspectIteratorStateMachine: true));
        Assert.False(MethodInvokesAny(mutIter, IsSentinel, inspectIteratorStateMachine: false));
        Assert.True(MethodInvokesAny(directMut, IsSentinel, inspectIteratorStateMachine: false));
    }
}
