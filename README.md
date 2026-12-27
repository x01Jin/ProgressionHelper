# Progression Helper

Client-side tModLoader mod that tracks live world progression without spoilers, filters currently obtainable items across your active modpack, tracks owned storage, and maps crafting and farming routes in an interactive graph.

## Features

- **Spoiler-Safe Progression Timeline**: Reads bosses, mini-bosses, and events dynamically from BossChecklist (with a vanilla fallback) and synthesizes multi-tier event stages when recurring events unlock stronger drops in Hardmode or later. Undefeated stages stay masked as `???` while No Spoilers mode is enabled.
- **Live Obtainability Engine**: Evaluates every loaded vanilla and modded item directly from game state: downed bosses, live drop rule conditions, IL/CFG-analyzed NPC spawn gates and `ModItem.CanUseItem` locks, Town NPC availability, active shop hooks, Traveling Merchant stock, vanilla and modded fishing (`ModPlayer.CatchFish`), Angler quest rewards, tree-shaking fruits, banner-to-NPC bindings, accessible world tiles and unlocked world-gen chests, fishing crates, Shimmer locks, finite world supply counts, and multi-pass recipe and pickaxe propagation.
- **Dynamic Class and Weapon Sub-Type Filters**: Discovers vanilla and custom modded classes (`Rogue`, `Bard`, `Healer`, etc.) through `DamageClass` inheritance and updates weapon sub-type filters per selected class (separating slot-consuming `Minion` staves from `Whip`, `Sentry`, and `Active Summon`, plus `True Melee`, `Swords`, `Bows`, `Guns`, `Staves`, and more).
- **Live Storage and Ownership Tracking**: Scans inventory, equipped gear (including extra modded accessory slots), personal banks, Magic Storage hearts, and player-placed or opened world chests. Unlooted world-gen chests never mark items as owned.
- **Interactive Acquisition Graph**: Pan-and-zoom modal showing left-to-right routes from any target item to its crafting recipes, ingredients, bags, Shimmer transforms, mob drops (with live NPC sprites), Town NPC shops, and world tile sources.
- **Progression Compass and Tools**: Tracks your next progression gate, pickaxe and wings upgrades, permanent character upgrades, customizable themes, JSON build profiles, and optional snapshot/Markdown export under `Documents/My Games/Terraria/tModLoader/Mods/ProgressionHelper/`.

## Optional Integrations

Progression Helper has no hard mod dependencies and adapts automatically when these mods are loaded:

- **BossChecklist**: Live boss and event order, icons, treasure bags, summon items, and downed status.
- **MagicStorage**: Live item count scanning across Magic Storage hearts.

## Local Development Setup

1. Install Terraria and tModLoader via Steam.
2. Link this repository into your tModLoader `ModSources` directory with a Windows directory junction (PowerShell):

```powershell
New-Item -ItemType Junction `
  -Path "$env:USERPROFILE\Documents\My Games\Terraria\tModLoader\ModSources\ProgressionHelper" `
  -Target "C:\path\to\ProgressionHelper"
```

3. Build from the tModLoader install directory so `ReLogic` resolves:

```powershell
Push-Location "C:\Program Files (x86)\Steam\steamapps\common\tModLoader"
try {
    & dotnet ".\tModLoader.dll" -build "C:\path\to\ProgressionHelper"
} finally {
    Pop-Location
}
```

4. In tModLoader, open **Workshop -> Develop Mods -> Progression Helper -> Build + Reload**.

## Documentation

- [ARCHITECTURE.md](ARCHITECTURE.md): Module layout, analyzer pipeline, and design invariants.
- [CONTRIBUTING.md](CONTRIBUTING.md): Contribution guidelines and testing checklist.
- [SECURITY.md](SECURITY.md): Security policy and private reporting.

## License

MIT. See [LICENSE](LICENSE).
