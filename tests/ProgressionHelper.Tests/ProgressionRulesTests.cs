using ProgressionHelper.Core;
using Xunit;

namespace ProgressionHelper.Tests;

public sealed class ProgressionRulesTests
{
    [Fact]
    public void FiniteSupply_SparseHellstoneBars_CannotCraft20BarRecipes()
    {
        // Regression: 5 placed decorative Hellstone Bars or 7 chest bars must not unlock
        // Molten Pickaxe (20 bars) or Volcano (20 bars).
        Assert.Equal(0, ProgressionRules.ComputeRecipeCraftSupply(new[] { (5, 20) }, resultStack: 1));
        Assert.Equal(0, ProgressionRules.ComputeRecipeCraftSupply(new[] { (7, 20) }, resultStack: 1));
        Assert.Equal(1, ProgressionRules.ComputeRecipeCraftSupply(new[] { (20, 20) }, resultStack: 1));
        Assert.Equal(2, ProgressionRules.ComputeRecipeCraftSupply(new[] { (45, 20) }, resultStack: 1));
    }

    [Fact]
    public void FiniteSupply_RenewableIngredients_ProduceInfiniteSupply()
    {
        int inf = ProgressionRules.InfiniteSupply;
        Assert.Equal(inf, ProgressionRules.ComputeRecipeCraftSupply(new[] { (inf, 3), (inf, 1) }, resultStack: 1));
        Assert.Equal(4, ProgressionRules.ComputeRecipeCraftSupply(new[] { (inf, 3), (4, 1) }, resultStack: 1));
        Assert.Equal(6, ProgressionRules.ComputeRecipeCraftSupply(new[] { (2, 1) }, resultStack: 3));
    }

    [Fact]
    public void WorldTileSupply_MetalBarsAndSparseTilesStayFinite_AbundantOresAreInfinite()
    {
        int inf = ProgressionRules.InfiniteSupply;
        Assert.Equal(5, ProgressionRules.ComputeWorldTileSupply(tileCount: 5, isMetalBarOnly: true, chestCount: 0, ownedNow: 0));
        Assert.Equal(50, ProgressionRules.ComputeWorldTileSupply(tileCount: 50, isMetalBarOnly: true, chestCount: 0, ownedNow: 0));
        Assert.Equal(12, ProgressionRules.ComputeWorldTileSupply(tileCount: 12, isMetalBarOnly: false, chestCount: 0, ownedNow: 0));
        Assert.Equal(15, ProgressionRules.ComputeWorldTileSupply(tileCount: 10, isMetalBarOnly: false, chestCount: 3, ownedNow: 2));
        Assert.Equal(inf, ProgressionRules.ComputeWorldTileSupply(tileCount: 20, isMetalBarOnly: false, chestCount: 0, ownedNow: 0));
        Assert.Equal(inf, ProgressionRules.ComputeWorldTileSupply(tileCount: 250, isMetalBarOnly: false, chestCount: 0, ownedNow: 0));
    }

    [Fact]
    public void CrateAndLockboxGating_NeverMisclassifiesObsidianMaterial()
    {
        // Regression: Obsidian itself must not be gated as an Obsidian Crate.
        Assert.Equal(0f, ProgressionRules.EstimateCrateOrLockboxStage("Obsidian", isFishingCrate: false, isHmCrate: false));
        Assert.Equal(0f, ProgressionRules.EstimateCrateOrLockboxStage("Obsidian Rose", isFishingCrate: false, isHmCrate: false));
        Assert.Equal(3f, ProgressionRules.EstimateCrateOrLockboxStage("Obsidian Crate", isFishingCrate: true, isHmCrate: false));
        Assert.Equal(5f, ProgressionRules.EstimateCrateOrLockboxStage("Obsidian Lock Box", isFishingCrate: false, isHmCrate: false));
        Assert.Equal(5f, ProgressionRules.EstimateCrateOrLockboxStage("Golden Lock Box", isFishingCrate: false, isHmCrate: false));
        Assert.Equal(5f, ProgressionRules.EstimateCrateOrLockboxStage("Dungeon Crate", isFishingCrate: true, isHmCrate: false));
        Assert.Equal(7f, ProgressionRules.EstimateCrateOrLockboxStage("Hellstone Crate", isFishingCrate: true, isHmCrate: true));
    }

    [Fact]
    public void FishingCrateFallback_DoesNotBypassAnalyzedFishingGates()
    {
        // Regression: CalamityMod/MonolithCrate has an IL-analyzed CatchFish source gated to
        // Hardmode Astral Infection, so the generic IsFishingCrate fallback must NOT unlock it.
        Assert.False(ProgressionRules.ShouldUseFishingCrateFallback(
            isFishingCrate: true,
            hasAnalyzedFishingSource: true,
            isHardmodeCrate: false,
            hardMode: false,
            crateStageGateMet: true));

        // Even in Hardmode, analyzed crates defer to their own DynamicSourceKind.Fishing gate.
        Assert.False(ProgressionRules.ShouldUseFishingCrateFallback(
            isFishingCrate: true,
            hasAnalyzedFishingSource: true,
            isHardmodeCrate: true,
            hardMode: true,
            crateStageGateMet: true));

        // Unanalyzed pre-HM crates still unlock via fallback when stage gate is met.
        Assert.True(ProgressionRules.ShouldUseFishingCrateFallback(
            isFishingCrate: true,
            hasAnalyzedFishingSource: false,
            isHardmodeCrate: false,
            hardMode: false,
            crateStageGateMet: true));

        // Unanalyzed HM crates stay locked in pre-HM and unlock in HM.
        Assert.False(ProgressionRules.ShouldUseFishingCrateFallback(
            isFishingCrate: true,
            hasAnalyzedFishingSource: false,
            isHardmodeCrate: true,
            hardMode: false,
            crateStageGateMet: true));
        Assert.True(ProgressionRules.ShouldUseFishingCrateFallback(
            isFishingCrate: true,
            hasAnalyzedFishingSource: false,
            isHardmodeCrate: true,
            hardMode: true,
            crateStageGateMet: true));

        // Unanalyzed crates with unmet tier gate (e.g. Dungeon/Obsidian Crate) remain locked.
        Assert.False(ProgressionRules.ShouldUseFishingCrateFallback(
            isFishingCrate: true,
            hasAnalyzedFishingSource: false,
            isHardmodeCrate: false,
            hardMode: false,
            crateStageGateMet: false));
    }

    [Fact]
    public void OppositeEvilCrate_BlockedOnlyInPreHardmodeNonDrunkWorld()
    {
        Assert.True(ProgressionRules.IsOppositeEvilCrate("Corrupt Crate", isCrimsonWorld: true, hardMode: false, drunkWorld: false));
        Assert.False(ProgressionRules.IsOppositeEvilCrate("Crimson Crate", isCrimsonWorld: true, hardMode: false, drunkWorld: false));
        Assert.True(ProgressionRules.IsOppositeEvilCrate("Crimson Crate", isCrimsonWorld: false, hardMode: false, drunkWorld: false));
        Assert.False(ProgressionRules.IsOppositeEvilCrate("Corrupt Crate", isCrimsonWorld: true, hardMode: false, drunkWorld: true));
        Assert.False(ProgressionRules.IsOppositeEvilCrate("Corrupt Crate", isCrimsonWorld: true, hardMode: true, drunkWorld: false));
    }

    [Fact]
    public void PreHardmodeChestGuard_BlocksVanillaHardmodeItemsButAllowsCustomModRarity()
    {
        const int vanillaRarityCount = 12;

        // LightRed (4) and higher vanilla items inside modded Hardmode structures stay locked in Pre-HM.
        Assert.True(ProgressionRules.IsPreHardmodeChestItemBlocked(rare: 4, vanillaRarityCount, requiresHardmodeTile: false, hardMode: false));
        Assert.True(ProgressionRules.IsPreHardmodeChestItemBlocked(rare: 5, vanillaRarityCount, requiresHardmodeTile: false, hardMode: false));
        Assert.False(ProgressionRules.IsPreHardmodeChestItemBlocked(rare: 4, vanillaRarityCount, requiresHardmodeTile: false, hardMode: true));

        // Pre-Hardmode vanilla rarities (0..3) are allowed unless they place a Hardmode tile.
        Assert.False(ProgressionRules.IsPreHardmodeChestItemBlocked(rare: 3, vanillaRarityCount, requiresHardmodeTile: false, hardMode: false));
        Assert.True(ProgressionRules.IsPreHardmodeChestItemBlocked(rare: 2, vanillaRarityCount, requiresHardmodeTile: true, hardMode: false));

        // Custom ModRarity IDs (>= 12) are never assumed Hardmode by rarity number alone.
        Assert.False(ProgressionRules.IsPreHardmodeChestItemBlocked(rare: 14, vanillaRarityCount, requiresHardmodeTile: false, hardMode: false));
        Assert.True(ProgressionRules.IsPreHardmodeChestItemBlocked(rare: 14, vanillaRarityCount, requiresHardmodeTile: true, hardMode: false));
    }

    [Theory]
    [InlineData("Main", "hardMode", true, true)]
    [InlineData("NPC", "downedBoss2", true, true)]
    [InlineData("WorldFlagsSystem", "DownedMirage", true, true)]
    [InlineData("NPC", "savedGoblin", true, true)]
    [InlineData("CalamityWorld", "revenge", true, false)]
    [InlineData("WorldSavingSystem", "EternityMode", true, false)]
    [InlineData("Main", "dayTime", false, false)]
    [InlineData("Main", "raining", false, false)]
    public void ClassifyStaticFlag_DistinguishesCoreProgressionFromModesAndEnv(
        string declaringType, string memberName, bool expectedAccepted, bool expectedCore)
    {
        ProgressionRules.ClassifyStaticFlag(declaringType, memberName, out bool accepted, out bool isCore);
        Assert.Equal(expectedAccepted, accepted);
        Assert.Equal(expectedCore, isCore);
    }

    [Theory]
    [InlineData("get_ZoneHallow", "hardmode")]
    [InlineData("InAstral", "hardmode")]
    [InlineData("get_ZoneDungeon", "skeletron")]
    [InlineData("get_ZoneAbyssLayer3", "skeletron")]
    [InlineData("get_ZoneLihzhardTemple", "golem")]
    [InlineData("get_ZoneMeteor", "evilboss")]
    [InlineData("PillarZone", "cultist")]
    [InlineData("get_ZoneTowerSolar", "cultist")]
    [InlineData("get_ZoneCorrupt", "corrupt")]
    [InlineData("get_ZoneCrimson", "crimson")]
    [InlineData("NoZoneAllowWater", null)]
    [InlineData("NotInHallow", null)]
    [InlineData("get_ZoneJungle", null)]
    [InlineData("get_ZoneUnderworld", null)]
    public void ClassifyGatedZoneTag_MapsProgressionZonesAndIgnoresNegatives(string name, string expected)
    {
        Assert.Equal(expected, ProgressionRules.ClassifyGatedZoneTag(name));
    }

    [Fact]
    public void MultiTileObjectCount_NormalizesCellFootprintsToRealPlacedObjects()
    {
        // Regression: 3 placed 3x2 objects occupy 18 cells -> 3 objects (not 18),
        // and 4 placed 3x2 objects occupy 24 cells -> 4 objects (must stay finite, not >= 20 infinite).
        Assert.Equal(3, ProgressionRules.ComputeMultiTileObjectCount(rawCellCount: 18, cellsPerObject: 6));
        Assert.Equal(4, ProgressionRules.ComputeMultiTileObjectCount(rawCellCount: 24, cellsPerObject: 6));
        Assert.Equal(4, ProgressionRules.ComputeWorldTileSupply(
            tileCount: ProgressionRules.ComputeMultiTileObjectCount(24, 6),
            isMetalBarOnly: false, chestCount: 0, ownedNow: 0));
        Assert.Equal(1, ProgressionRules.ComputeMultiTileObjectCount(rawCellCount: 1, cellsPerObject: 6));
        Assert.Equal(0, ProgressionRules.ComputeMultiTileObjectCount(rawCellCount: 0, cellsPerObject: 6));
        Assert.Equal(12, ProgressionRules.ComputeMultiTileObjectCount(rawCellCount: 12, cellsPerObject: 1));
    }

    [Theory]
    [InlineData("the jungle schematic must be deciphered first", true)]
    [InlineData("the planetoid schematic must be deciphered first", true)]
    [InlineData("mods.calamitymod.misc.tier3arsenalrecipecondition", true)]
    [InlineData("you don't have sufficient knowledge to create this yet", true)]
    [InlineData("after defeating skeletron", true)]
    [InlineData("after defeating polterghast in the dungeon", true)]
    [InlineData("after defeating astrum deus", true)]
    [InlineData("in hardmode", true)]
    [InlineData("in dungeon", false)]
    [InlineData("in astral infection", false)]
    [InlineData("in snow", false)]
    [InlineData("in jungle", false)]
    [InlineData("near water", false)]
    [InlineData("in graveyard", false)]
    public void IsProgressionConditionText_FlagsSchematicsAndGatesWithoutBlockingBiomes(string text, bool expected)
    {
        Assert.Equal(expected, ProgressionRules.IsProgressionConditionText(text));
    }

    [Theory]
    [InlineData("[c/9F5DDE:Umbral Resonance]", "Umbral Resonance")]
    [InlineData("[c/FF0000:Danger] and [i:123] text", "Danger and  text")]
    [InlineData("Plain Buff Name", "Plain Buff Name")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void StripTerrariaTags_RemovesChatColorAndIconMarkup(string input, string expected)
    {
        Assert.Equal(expected, ProgressionRules.StripTerrariaTags(input));
    }

    [Theory]
    [InlineData(0L, "Free")]
    [InlineData(-50L, "Free")]
    [InlineData(42L, "42c")]
    [InlineData(150L, "1s 50c")]
    [InlineData(25050L, "2g 50s")]
    [InlineData(1_050_200L, "1p 5g 2s")]
    [InlineData(2_500_030_400L, "2500p 3g 4s")]
    public void FormatCoins_Handles64BitTotalsWithoutOverflow(long copper, string expected)
    {
        Assert.Equal(expected, ProgressionRules.FormatCoins(copper));
    }

    [Theory]
    [InlineData("Eye of Cthulhu", "eye-of-cthulhu")]
    [InlineData("EyeOfCthulhu", "eye-of-cthulhu")]
    [InlineData("Old One's Army", "old-one-s-army")]
    [InlineData("???", "")]
    [InlineData("   ---   ", "")]
    [InlineData(null, "")]
    public void NormalizeSlug_ReturnsEmptyForSymbolOnlyInputs(string input, string expected)
    {
        Assert.Equal(expected, ProgressionRules.NormalizeSlug(input));
    }
}
