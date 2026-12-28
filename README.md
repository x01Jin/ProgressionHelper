<p align="center">
  <img src="docs/media/book-icon.gif" alt="Progression Helper animated book icon" width="128" height="128">
</p>

<h1 align="center">Progression Helper</h1>

<p align="center">
  A client-side tModLoader mod that tracks your current world stage and filters items down to what you can obtain right now across vanilla and modded packs.
</p>

Instead of digging through full modpack item lists or guessing what unlocked after a boss kill, Progression Helper reads your active world state, storage, and installed mods in one window.

## What it does

- **Boss and event tracker.** Lists bosses, mini-bosses, and events in progression order, with an optional `No Spoilers` toggle that hides undefeated stages as `???`. Recurring events unlock higher-tier drops only after your world reaches them.
- **Obtainable item catalog.** Filters weapons, armor, accessories, potions, tools, and materials to items reachable at your current stage across drops, shops, fishing, world tiles, chests, crates, Shimmer, and crafting.
- **Class and weapon type filters.** Detects vanilla and modded classes (such as Rogue, Bard, or Healer) automatically and narrows the weapon type menu to match (such as Minion, Whip, Sentry, and Active Summon for Summoner, or True Melee, Swords, Spears, and Yoyos for Melee).
- **Owned item tracking.** Scans your inventory, equipped gear, extra modded accessory slots, personal banks, Magic Storage, and base chests so you can see what you own and what is missing. Unlooted world chests do not count as owned.
- **Interactive acquisition graph.** Opens a pan-and-zoom graph for any item showing crafting recipes, ingredients, mob drops with enemy sprites, Town NPC shops, loot bags, Shimmer transforms, and world tiles.
- **Grind planner and progression compass.** Pin items to build an Action Plan grouped by crafts, shop buys, mob farms, and materials. The Tools tab tracks your next boss gate, pickaxe and wings upgrades, permanent character upgrades, and custom JSON builds or themes.

## Dependencies

- **Required: Boss Checklist** for boss, mini-boss, and event order, icons, treasure bags, summon items, and defeat tracking across vanilla and modded packs.
- **Optional: Magic Storage** for live item counts across Magic Storage networks.

## Controls

- Press `P` (rebindable in Terraria Controls) or click the floating book icon in your inventory to open the window.
- Hold right-click on the floating book icon to drag it anywhere on screen.
- Press Escape or your Inventory key to step out of search focus, open dropdowns, the graph modal, or the main window.
- Inside the acquisition graph, drag to pan, scroll to zoom, double-click an item node to re-root the graph on it, and right-click an item node to pin or unpin it.

## Building from source

1. Install Terraria and tModLoader through Steam.
2. Link this repository into your tModLoader `ModSources` directory in PowerShell:

```powershell
New-Item -ItemType Junction `
  -Path "$env:USERPROFILE\Documents\My Games\Terraria\tModLoader\ModSources\ProgressionHelper" `
  -Target "C:\path\to\ProgressionHelper"
```

3. Build from the tModLoader install directory using the `ModSources` junction path so `ReLogic` resolves and Develop Mods shows a single entry:

```powershell
Push-Location "C:\Program Files (x86)\Steam\steamapps\common\tModLoader"
try {
    & dotnet ".\tModLoader.dll" -build "$env:USERPROFILE\Documents\My Games\Terraria\tModLoader\ModSources\ProgressionHelper"
} finally {
    Pop-Location
}
```

4. In tModLoader, open Workshop, Develop Mods, Progression Helper, and choose Build + Reload.

## Documentation

- [ARCHITECTURE.md](ARCHITECTURE.md) covers directory layout, the analyzer pipeline, and design invariants for contributors.
- [CONTRIBUTING.md](CONTRIBUTING.md) covers local development rules and the testing checklist.
- [SECURITY.md](SECURITY.md) covers security scope and private reporting.

## License

MIT. See [LICENSE](LICENSE).
