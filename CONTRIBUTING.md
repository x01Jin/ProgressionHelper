# Contributing to Progression Helper

Thank you for contributing to Progression Helper. Please read [ARCHITECTURE.md](ARCHITECTURE.md) before making structural changes.

## Prerequisites

- Terraria and tModLoader installed via Steam.
- .NET 8 SDK (or the bundled `dotnet` inside your tModLoader install directory).

## Local Setup

1. Clone this repository into your development workspace.
2. Link it into your tModLoader `ModSources` directory:

```powershell
New-Item -ItemType Junction `
  -Path "$env:USERPROFILE\Documents\My Games\Terraria\tModLoader\ModSources\ProgressionHelper" `
  -Target "C:\path\to\ProgressionHelper"
```

3. Compile from the tModLoader install directory so `ReLogic` resolves:

```powershell
Push-Location "C:\Program Files (x86)\Steam\steamapps\common\tModLoader"
try {
    & dotnet ".\tModLoader.dll" -build "C:\path\to\ProgressionHelper"
} finally {
    Pop-Location
}
```

> Note: If tModLoader is currently running and holding `ProgressionHelper.tmod`, `tModLoader.dll -build` still runs full C# compilation and reports all compiler errors and warnings before failing with `TML003` on the final `.tmod` write. Use **Workshop -> Develop Mods -> Progression Helper -> Build + Reload** in-game to package and reload live.

## Design Guidelines

- **No hardcoded mod content**: Do not add mod-specific item names, NPC names, or boss lists to `Core/` or `UI/`. Fix leaks and missing unlocks using engine registries, `Condition` singletons, `ItemID.Sets` / `ProjectileID.Sets` / `TileID.Sets`, BossChecklist metadata, or IL/CFG analysis in `Core/Analysis/`.
- **Keep hot paths allocation-free**: UI `Draw` methods run every frame. Cache palettes, lookup tables, and layout sets instead of allocating per frame.
- **Keep `Unload()` complete**: Clear every new static collection, cache, reflection handle, or `Asset<T>` in `Unload()`.
- **Preserve spoiler safety**: When `PlannerPlayer.ProgressionMode` (No Spoilers) is enabled, never expose locked boss names, undefeated event names, or locked drop sources in UI labels, tooltips, or exports.
- **Avoid `AssetRequestMode.ImmediateLoad`**: Request textures asynchronously (`AssetRequestMode.AsyncLoad`) and guard with `PlannerAssets.GetLoaded(...)`.

## Verification Checklist

Before opening a pull request:

1. Compile with **0 errors and 0 warnings**.
2. Reload in-game (**Build + Reload**) and confirm `tModLoader-Logs/client.log` reports zero errors or warnings from `ProgressionHelper`.
3. Inspect affected items in the **Obtainable** tab, **Right Inspector**, and **Acquisition Graph** (checking both **Unlocked** and **All** scopes, plus **No Spoilers** on and off).
4. When changing progression logic, test across at least two progression states (for example, Pre-Hardmode Pre-Evil Boss and Hardmode) and check both Crimson and Corruption worlds for evil-gated content.
