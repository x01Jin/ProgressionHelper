<p align="center">
  <img src="docs/media/book-icon.gif" alt="Progression Helper animated book icon" width="128" height="128">
</p>

<h1 align="center">Progression Helper</h1>

<p align="center">
  A client-side tModLoader mod that shows what gear, items, and upgrades you can obtain right now in your world without spoiling undefeated bosses.
</p>

Modded Terraria packs add thousands of items, new classes, conditional shops, and multi-stage events. Checking wikis spoils later bosses, and recipe browsers show every item in the modpack even when you cannot get it yet. Progression Helper reads your live world state and filters everything down to what you can actually earn at your current stage.

## What it does

- **Spoiler-safe boss and event tracker.** Lists bosses, mini-bosses, and events in order. Undefeated fights stay hidden as `???` while No Spoilers mode is on, and recurring events like Blood Moon or Goblin Army unlock higher-tier drops only when your world reaches them.
- **Live obtainable item catalog.** Shows only the weapons, armor, accessories, potions, tools, and materials reachable right now through bosses, enemies, Town NPC shops, Traveling Merchant stock, fishing, Angler quests, tree shaking, world chests, mining, crates, Shimmer, and crafting. Works out of the box with vanilla and modded content.
- **Smart class and weapon filters.** Picks up vanilla and modded classes (such as Rogue, Bard, or Healer). Choosing a class narrows the weapon type filter to match it, so Summoner splits into Minions, Whips, Sentries, and Active Summons, and Melee splits into True Melee, Swords, Spears, Yoyos, Boomerangs, Flails, and Projectile Melee.
- **Owned item tracking.** Checks your inventory, equipped gear, extra modded accessory slots, personal banks, Magic Storage, and base chests so you see what you already own and what is still missing. Unlooted world chests do not count as owned.
- **Interactive acquisition graph.** Opens a pan-and-zoom graph for any item. Trace crafting recipes, ingredients, mob drops (with enemy sprites), Town NPC shops, loot bags, Shimmer transforms, and world tiles in one view.
- **Progression compass and grind planner.** Pin items you want to build an Action Plan grouped by crafts, shop buys, mob farms, and materials. The Tools tab highlights your next boss gate, available pickaxe or wings upgrades, and missing permanent character upgrades, and supports custom JSON build profiles and themes.

## Optional mod support

Progression Helper has no required mod dependencies. When these mods are installed, it integrates with them on load:

- **BossChecklist** for boss and event order, icons, treasure bags, summon items, and defeat tracking.
- **MagicStorage** for live item counts across Magic Storage networks.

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
