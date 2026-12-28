# Contributing to Progression Helper

Read [ARCHITECTURE.md](ARCHITECTURE.md) before making structural changes.

## Prerequisites

- Terraria and tModLoader installed through Steam.
- .NET 8 SDK (or the bundled `dotnet` inside your tModLoader install directory).

## Local setup

1. Clone this repository into your workspace.
2. Link it into your tModLoader `ModSources` directory:

```powershell
New-Item -ItemType Junction `
  -Path "$env:USERPROFILE\Documents\My Games\Terraria\tModLoader\ModSources\ProgressionHelper" `
  -Target "C:\path\to\ProgressionHelper"
```

3. Compile from the tModLoader install directory using the `ModSources` junction path so `ReLogic` resolves and Develop Mods keeps one entry:

```powershell
Push-Location "C:\Program Files (x86)\Steam\steamapps\common\tModLoader"
try {
    & dotnet ".\tModLoader.dll" -build "$env:USERPROFILE\Documents\My Games\Terraria\tModLoader\ModSources\ProgressionHelper"
} finally {
    Pop-Location
}
```

If tModLoader is currently open and holding `ProgressionHelper.tmod`, `tModLoader.dll -build` still runs full C# compilation and reports all compiler errors and warnings before failing with `TML003` on the `.tmod` write. Use Workshop, Develop Mods, Progression Helper, Build + Reload in-game to package and reload live.

## Design guidelines

- **No hardcoded mod content.** Do not add mod-specific item names, NPC names, or boss lists to `Core/` or `UI/`. Fix leaks and missing unlocks through engine registries, `Condition` singletons, `ItemID.Sets`, `ProjectileID.Sets`, `TileID.Sets`, BossChecklist metadata, or IL/CFG analysis in `Core/Analysis/`.
- **Keep hot paths allocation-free.** UI `Draw` methods run every frame. Cache palettes, lookup tables, and highlight sets instead of allocating per frame.
- **Keep `Unload()` complete.** Clear every new static collection, cache, reflection handle, or `Asset<T>` in `Unload()`.
- **Preserve spoiler safety.** When `PlannerPlayer.ProgressionMode` (No Spoilers) is enabled, never expose locked boss names, undefeated event names, or locked drop sources in UI labels, tooltips, or exports.
- **Avoid `AssetRequestMode.ImmediateLoad`.** Request textures with `AssetRequestMode.AsyncLoad` and guard with `PlannerAssets.GetLoaded(...)`.

## Verification checklist

Before opening a pull request:

1. Compile with 0 errors and 0 warnings.
2. Run unit tests in both Debug and Release (`dotnet test tests/ProgressionHelper.Tests/ProgressionHelper.Tests.csproj -c Debug` and `-c Release`).
3. Reload in-game (Build + Reload) and verify `tModLoader-Logs/client.log` reports zero errors or warnings from `ProgressionHelper`.
4. Check affected items in the Obtainable tab, Right Inspector, and Acquisition Graph across `Unlocked Now`, `New @ Stage`, and `Up To Stage` scopes, with No Spoilers on and off.
5. When changing progression logic, test at least two progression states (for example, Pre-Hardmode Pre-Evil Boss and Hardmode) and check both Crimson and Corruption worlds for evil-gated content.
