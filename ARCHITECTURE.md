# Architecture

Progression Helper splits game-state analysis (`Core/`) from UI drawing and input handling (`UI/`). Every analyzer reads loaded tModLoader registries, runtime IL, and live world state instead of hardcoded mod or item lists.

## Directory layout

### Root

- `ProgressionHelper.cs` registers the mod entrypoint, toggle keybind, and static `Unload()` cleanup.
- `build.txt`, `description.txt`, `description_workshop.txt`, `changelog.txt`, and `ProgressionHelper.csproj` define mod metadata, Workshop text, and MSBuild target resolution.
- `Localization/en-US_Mods.ProgressionHelper.hjson` holds keybind and ModConfig strings.
- `Assets/` holds pixel-art sprites (`PanelFrame`, `SlotFrame`, `Icons`, `ModIconSmall`, `AnimatedBook`, `ModListJacket`, `CompassRose`) loaded asynchronously by `PlannerAssets`.

### Core (`ProgressionHelper.Core`)

#### `Core/Models/`

- `ProgressionGraph.Models.cs` defines `ItemNode`, drop/recipe/shop/bag/scripted source models, and `PlannerCategory`.
- `GrindPlanner.Models.cs` defines grind tree, acquisition graph, action plan, and progression compass models.

#### `Core/Analysis/`

- `BossDiscovery.cs` queries the required BossChecklist mod via `Mod.Call` (keeping a defensive vanilla fallback if the call returns empty) and orders bosses, mini-bosses, and events by progression weight.
- `IlCfgEngine.cs` provides the shared, Terraria-independent IL decoder and flag-gated CFG reachability solver (`RunFlagGatedCfgBfs`). It handles both Release and Debug IL (condition temp spills, merge-point returns, cached locals, `ldc.i4.0` short-circuits, negated ORs, static `bool[]` arrays, and inline guards).
- `NpcSpawnAnalyzer.cs` runs `IlCfgEngine` over `ModBiome.IsBiomeActive`, `Terraria.NPC.SpawnNPC`, `GlobalNPC.EditSpawnPool`, and `ModNPC.SpawnChance` (including 1-hop same-mod helpers, `InModBiome<T>()` gate propagation, `SpawnCondition.*`, and non-overriding scripted `ModNPC`s).
- `DynamicContentAnalyzer.cs` extends `NpcSpawnAnalyzer` using `IlCfgEngine` to extract `ModItem.CanUseItem(Player)` gates, vanilla Traveling Merchant stock, vanilla and modded fishing catches, Angler quest rewards, and `WorldGen.ShakeTree` fruits.
- `WorldSourceScanner.cs` scans accessible world tiles and unlocked world-gen chests while honoring `TileLoader.CanKillTile`, `Chest.IsLocked`, progression-locked walls, Hardmode/vault enclosing structures, and finite tile, bar, and chest counts.
- `OwnershipScanner.cs` scans inventory, banks, `ModAccessorySlot` slots, Magic Storage hearts, and player-owned chests (`KnownPlayerChests` saved per world), gated by an inventory hash.

#### `Core/Graph/`

- `ProgressionRules.cs` holds the pure, Terraria-independent progression rules shared by the runtime graph and the test suite: finite-supply recipe math, world-tile supply thresholds, crate and lockbox tier gating, Pre-Hardmode chest guards, and static flag/zone classifiers.
- `ProgressionGraph.cs` runs once in `PostAddRecipes` to index `ContentSamples.ItemsByType`, `Main.ItemDropsDB`, `NPCShopDatabase`, `Main.recipe`, Shimmer transforms, banner-to-NPC bindings, dynamic sources, multi-tier event stages, and boss-minion links.
- `ProgressionGraph.Live.cs` recomputes live obtainability (`RefreshLiveAvailability`) with `ModItem.CanUseItem` checks, cached per-NPC Bestiary metadata, unified `IsConditionReachableLive(Condition)` evaluation, `ModNPC.CanTownNPCSpawn`, biome-aware shop probing with `ModifyActiveShop` removal tracking, deterministic Traveling Merchant probing, finite-supply 14-pass fixed-point propagation, and spoiler-safe lock reasons.
- `ProgressionGraph.Classification.cs` resolves weapon classes through `DamageClass.CountsAsClass` and `GetModifierInheritance`, assigns class-aware weapon sub-types, propagates armor-set classes, detects vanity items, and parses scripted reward tooltips.

#### `tests/`

- `tests/ProgressionHelper.Tests/` runs standalone xUnit regression and invariant tests directly against `IlCfgEngine.cs`, `ProgressionRules.cs`, and `ModListJacketMath.cs` in both Debug and Release configurations (excluded from `.tmod` packaging and run automatically in CI).

#### `Core/Planning/`

- `GrindPlanner.cs` builds recursive grind trees, aggregates pinned items into the Action Plan, builds the Progression Compass, and filters reversible conversion recipes.
- `GrindPlanner.Graph.cs` lays out the cycle-safe left-to-right Acquisition Graph for the modal.
- `ProgressionExporter.cs` formats a spoiler-safe Markdown progression summary and writes or copies it on demand.

#### `Core/Data/`

- `BuildStore.cs` loads and saves JSON build profiles, item overrides, custom themes, and snapshots under `Mods/ProgressionHelper/`.
- `PlannerPlayer.cs` persists per-character pinned items, ever-acquired history, and UI filter selections.
- `PlannerConfig.cs` defines client-side `ModConfig` options and statically caches the built-in theme palettes.

### UI (`ProgressionHelper.UI`)

- `PlannerSystem.cs` handles `PostAddRecipes`, world load/unload, UI layer insertion, Escape/Inventory key closing, and `PlannerChestTracker` (`GlobalTile`).
- `PlannerAssets.cs` loads textures asynchronously and releases them on unload.
- `ModListJacket.cs` hooks `UIPanel.DrawSelf`, `UIModItem.Draw`, `UIText.DrawSelf`, and `UIModStateText.DrawSelf` through `MonoModHooks` to draw the animated Midnight Gold mod card, floating book icon, styled title and version tag, and glowing emerald `Enabled` badge in tModLoader's Mods List.
- `ModListJacketMath.cs` holds the pure, Terraria-independent title/version split and color animation math tested by `ModListJacketMathTests.cs`.
- `PlannerUI.cs` owns `PlannerUIState` lifecycle, the floating book button, top bar, boss timeline, and shared drawing helpers.
- `PlannerUI.Obtainable.cs` drives the class, sub-type, and source filter pipeline, search, sorting, and virtualized item grid.
- `PlannerUI.Builds.cs` draws the build browser and inline build editor.
- `PlannerUI.Grind.cs` draws pinned target cards and the Action Plan view.
- `PlannerUI.Inspector.cs` draws the right-hand item inspector with storage counts, unlock/lock provenance, drops, shops, dynamic sources, recipes, and upgrade paths.
- `PlannerUI.Tools.cs` draws the Progression Compass, Permanent Upgrades checklist, theme and data actions, diagnostics, and the compact Markdown export footer.
- `PlannerUI.GraphModal.cs` draws the pan-and-zoom Acquisition Graph overlay with live item and NPC sprites.
- `PlannerUI.Dropdown.cs` draws the reusable floating dropdown menu.

## Core design invariants

1. **Per-source OR semantics.** An item unlocks when at least one independent source (world tile, accessible chest, fishable crate, spawnable mob drop, defeated boss or event, available Town NPC shop, Traveling Merchant, fishing, Angler reward, tree shaking, unlocked Shimmer transform, or craftable recipe with reachable stations and enough supply) is live right now, and `ModItem.CanUseItem` is not blocked.
2. **Zero hardcoded mod content.** No mod-specific item IDs, NPC IDs, or boss lists belong in `Core/` or `UI/`. Progression rules come from BossChecklist, `ItemDropsDB`, `NPCShopDatabase`, `ModNPC.CanTownNPCSpawn`, `DamageClass` inheritance, `Projectile.minionSlots`, `ShimmerTransforms`, Bestiary tags, and IL/CFG analysis.
3. **Concrete IL gates stay authoritative.** Concrete progression flags (`Main.hardMode`, `NPC.downed*`, mod `DownedBossSystem.*`, `CanUseItem` guards) are never bypassed by Bestiary kill counts or stat heuristics.
4. **Full unload cleanup.** Every static collection, cache, reflection handle, and `Asset<Texture2D>` reference is cleared in `ProgressionHelper.Unload()`.

## Known engine boundaries

- **Deep multi-hop spawn helpers.** `NpcSpawnAnalyzer` inlines 1-hop same-mod helper methods inside `SpawnChance` and `EditSpawnPool`. Deeply nested custom spawn managers or reflection-driven spawners fall back to Bestiary biome tags, enemy stat tiers, drop rule conditions, and `BestiaryTracker.Kills`.
- **Multiplayer tile visibility.** Singleplayer clients hold the full `Main.tile` array. Multiplayer clients hold synced chunks around players, so `WorldSourceScanner` scans loaded chunks while chests, crates, mobs, shops, fishing, and recipes resolve normally.
- **Hot-reload reference warning.** Calling `BossChecklist.Call("GetBossInfoDictionary", mod, ...)` keeps a `Mod` reference inside BossChecklist until BossChecklist unloads. This only occurs during single-mod hot-reloads in development.
