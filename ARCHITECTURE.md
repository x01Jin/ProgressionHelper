# Architecture

Progression Helper separates live game-state analysis (`Core/`) from UI rendering and input handling (`UI/`). Every analyzer reads directly from loaded tModLoader registries, runtime IL/CFG inspection, and live world state rather than hardcoded mod or item lists.

## Directory Layout

### Root
- `ProgressionHelper.cs`: Mod entrypoint, keybind registration, and static resource `Unload()`.
- `build.txt`, `description.txt`, `ProgressionHelper.csproj`: Mod metadata and portable MSBuild target resolution.
- `Localization/en-US_Mods.ProgressionHelper.hjson`: Keybind and ModConfig labels and tooltips.
- `Assets/`: Pixel-art UI sprites (`PanelFrame`, `SlotFrame`, `Icons`, `ModIconSmall`, `AnimatedBook`) loaded asynchronously via `PlannerAssets`.

### Core (`ProgressionHelper.Core`)

#### `Core/Models/`
- `ProgressionGraph.Models.cs`: Data models (`ItemNode`, `DropSourceInfo`, `RecipeSourceInfo`, `ShopSourceInfo`, `BagSourceInfo`, `ScriptedRewardInfo`, `PlannerCategory`).
- `GrindPlanner.Models.cs`: Grind tree, acquisition graph, action plan, and progression compass models.

#### `Core/Analysis/`
- `BossDiscovery.cs`: Queries BossChecklist via `Mod.Call` (falling back to vanilla flags if absent) and orders bosses, mini-bosses, and events by progression weight.
- `NpcSpawnAnalyzer.cs`: Side-effect-free IL analyzer that inspects `ModNPC.SpawnChance` (static `bool` fields and getters, `static bool[]` downed arrays, `Zone*` biome fields and getters, `SpawnCondition.*`, and constant-zero subworld overrides) and analyzes `Terraria.NPC.SpawnNPC` through the shared CFG engine.
- `DynamicContentAnalyzer.cs`: Partial extension of `NpcSpawnAnalyzer` containing the unified `RunFlagGatedCfgBfs` reachability engine (local-variable flag caching, short-circuit `ldc.i4.0` pruning, single unconditional `br` forwarding, and inline `AddWithCondition` guards). Extracts:
  - `ModItem.CanUseItem(Player)` progression gates across loaded mods.
  - Vanilla Traveling Merchant stock (`Chest.SetupTravelShop_GetItem`, `SetupTravelShop_GetPainting`) with exact boss, Hardmode, and world-seed gates.
  - Vanilla fishing catches (`Projectile.FishingCheck_RollItemDrop`) and modded fishing catches across loaded `ModPlayer.CatchFish` overrides.
  - Vanilla Angler quest rewards (`Player.GetAnglerReward_*`).
  - Vanilla tree-shaking fruits (`WorldGen.ShakeTree`) gated by `TreeTypes` biome and World Evil.
- `WorldSourceScanner.cs`: Read-only world tile and unlocked world-gen chest scanner honoring `TileLoader.CanKillTile`, `Chest.IsLocked`, progression walls (Dungeon, Abyss, Voidstone/Astral, Temple), and exact finite tile, bar, and chest supply counts.
- `OwnershipScanner.cs`: Hash-gated inventory, bank, `ModAccessorySlot`, Magic Storage, and player-owned chest scanner (`KnownPlayerChests` persisted per world).

#### `Core/Graph/`
- `ProgressionGraph.cs`: One-time `PostAddRecipes` graph construction across `ContentSamples.ItemsByType`, `Main.ItemDropsDB`, `NPCShopDatabase`, `Main.recipe`, Shimmer transforms, banner-to-NPC binding (`Item.NPCtoBanner` and `ModNPC.BannerItem`), dynamic content sources, multi-tier event synthesis, and boss-minion linking.
- `ProgressionGraph.Live.cs`: Live obtainability engine (`RefreshLiveAvailability`) with `ModItem.CanUseItem` enforcement, cached per-NPC stage and Bestiary metadata, unified `IsConditionReachableLive(Condition)` evaluation for shops and recipes, Town NPC availability (`ModNPC.CanTownNPCSpawn`), biome-aware `ModifyActiveShop` and `NPCLoader.SetupTravelShop` probing, 14-pass fixed-point propagation (pickaxe power, finite world supply, bags and crates, Shimmer locks, recipes), and spoiler-safe lock diagnostics.
- `ProgressionGraph.Classification.cs`: Dynamic weapon class resolution (`DamageClass.CountsAsClass` and `GetModifierInheritance`), class-aware weapon sub-types (separating slot-consuming `Minion` from `Whip`, `Sentry`, and `Active Summon`), armor-set class propagation, vanity detection, Bestiary biome and stat progression estimation, and scripted tooltip reward parsing.

#### `Core/Planning/`
- `GrindPlanner.cs`: Recursive grind trees, consolidated Action Plan builder, Progression Compass, and reversible-conversion filtering.
- `GrindPlanner.Graph.cs`: Cycle-safe left-to-right Acquisition Graph layout engine for the interactive modal.
- `ProgressionExporter.cs`: Spoiler-safe Markdown progression summary builder and clipboard/file exporter.

#### `Core/Data/`
- `BuildStore.cs`: JSON persistence for builds, overrides, themes, and snapshots under `Mods/ProgressionHelper/`.
- `PlannerPlayer.cs`: Per-character persistence (pinned items, ever-acquired history, UI filter memory, `OnPickup` hook).
- `PlannerConfig.cs`: Client-side `ModConfig` with statically cached built-in theme palettes.

### UI (`ProgressionHelper.UI`)
- `PlannerSystem.cs`: `ModSystem` lifecycle (`PostSetupContent`, `PostAddRecipes`, world load/unload, UI layer insertion, Inventory/Escape key handling) and `PlannerChestTracker` (`GlobalTile`).
- `PlannerAssets.cs`: Async texture loading and unload cleanup.
- `PlannerUI.cs`: `PlannerUIState` core state, lifecycle, floating toggle button, top bar, boss timeline, and shared drawing primitives.
- `PlannerUI.Obtainable.cs`: Dynamic class, sub-type, and source filter pipeline, search, sorting, and virtualized item grid.
- `PlannerUI.Builds.cs`: Build browser and inline build editor.
- `PlannerUI.Grind.cs`: Pinned target cards and consolidated Action Plan tab.
- `PlannerUI.Inspector.cs`: Right-hand item inspector with storage counts, exact unlock/lock provenance, drops, shops, dynamic sources, recipes, and upgrade paths.
- `PlannerUI.Tools.cs`: Progression Compass, Permanent Upgrades checklist, theme and data actions, Live Modpack Diagnostics, and compact Markdown summary export.
- `PlannerUI.GraphModal.cs`: Pan-and-zoom interactive Acquisition Graph overlay with live item and NPC sprite rendering.
- `PlannerUI.Dropdown.cs`: Reusable floating dropdown component with scroll and keyboard dismissal.

## Core Design Invariants

1. **Per-Source Live OR Semantics**: An item unlocks when at least one independent source (world tile, accessible chest, fishable crate, spawnable mob drop, defeated boss or event, available Town NPC shop, Traveling Merchant, fishing, Angler reward, tree shaking, unlocked Shimmer transform, or craftable recipe with reachable stations and sufficient supply) is live right now, and `ModItem.CanUseItem` is not blocked by a progression gate.
2. **Zero Hardcoded Mod Content**: No mod-specific item IDs, NPC IDs, or boss lists. All progression rules come from BossChecklist, `ItemDropsDB`, `NPCShopDatabase`, `ModNPC.CanTownNPCSpawn`, `DamageClass` inheritance, `Projectile.minionSlots`, `ShimmerTransforms`, Bestiary tags, and IL/CFG analysis.
3. **Strict Concrete Gate Enforcement**: Concrete IL progression gates (`Main.hardMode`, `NPC.downed*`, mod `DownedBossSystem.*`, `CanUseItem` guards) are never bypassed by Bestiary kill credits or stat heuristics.
4. **Clean Unload Hygiene**: Every static collection, cache, reflection handle, and `Asset<Texture2D>` reference is cleared in `ProgressionHelper.Unload()`.

## Known Engine Boundaries

- **Global Spawn Pool Injectors (`GlobalNPC.EditSpawnPool`)**: `NpcSpawnAnalyzer` analyzes `ModNPC.SpawnChance` and `Terraria.NPC.SpawnNPC` directly. NPCs injected solely via `GlobalNPC.EditSpawnPool` rely on Bestiary biome tags, enemy stat tiers, drop rule conditions, and live `BestiaryTracker.Kills`.
- **Multiplayer Tile Visibility**: In singleplayer, `Main.tile` holds the entire world. In multiplayer, clients only hold synced tile chunks around players, so `WorldSourceScanner` scans loaded chunks while chests, crates, mobs, shops, fishing, and recipes resolve normally.
- **Hot-Reload Reference Warning**: Calling `BossChecklist.Call("GetBossInfoDictionary", mod, ...)` keeps a reference to `Mod` inside BossChecklist until BossChecklist unloads. This only appears during single-mod hot-reloads in development.
