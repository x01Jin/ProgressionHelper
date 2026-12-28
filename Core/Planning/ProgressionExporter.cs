using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Terraria;
using Terraria.ModLoader;

namespace ProgressionHelper.Core;

/// <summary>
/// Formats a spoiler-safe Markdown summary of live world progression, equipped gear,
/// pinned grind targets, and obtainable items, then copies or saves it to disk.
/// </summary>
public static class ProgressionExporter
{
    public sealed class ExportReport
    {
        public string Markdown { get; init; } = "";
        public string ClassFocus { get; init; } = "All";
        public bool SpoilerSafe { get; init; } = true;
        public int ObtainableCount { get; init; }
        public int ModCount { get; init; }
    }

    public static ExportReport BuildMarkdownReport(Player player, PlannerPlayer mp, string requestedClass, bool spoilerSafe)
    {
        if (player == null || !player.active || !ProgressionGraph.IsBuilt)
            return new ExportReport();

        OwnershipScanner.ScanIfStale(player, lightIntervalTicks: 15, force: false);
        ProgressionGraph.RefreshLiveAvailability(force: false);

        string classFocus = ResolveClassFocus(player, requestedClass);
        bool filterByClass = !string.IsNullOrWhiteSpace(classFocus) &&
                             !classFocus.Equals("All", StringComparison.OrdinalIgnoreCase);

        ProgressionCompassSnapshot compass = GrindPlanner.BuildCompass(player, mp);
        var downedStages = BossDiscovery.Stages
            .Where(s => s.Kind != StageKind.Start && s.IsDowned())
            .OrderBy(s => s.Progression)
            .ToList();

        var loadedMods = ModLoader.Mods
            .Where(m => m != null && !m.Name.Equals("ModLoader", StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var obtainable = ProgressionGraph.AllNodes
            .Where(n => n.IsLiveObtainable && !n.IsVanity)
            .ToList();

        var equippedIds = new HashSet<int>();
        var eqArmor = new List<string>();
        var eqAcc = new List<string>();
        for (int i = 0; i < player.armor.Length && i < 10; i++)
        {
            Item it = player.armor[i];
            if (it == null || it.IsAir) continue;
            equippedIds.Add(it.type);
            string entry = FormatEquippedItem(it);
            if (i < 3) eqArmor.Add(entry);
            else eqAcc.Add(entry);
        }
        foreach (Item it in OwnershipScanner.GetEquippedModAccessorySlots(player))
        {
            if (it == null || it.IsAir) continue;
            equippedIds.Add(it.type);
            eqAcc.Add(FormatEquippedItem(it) + " [Extra Slot]");
        }

        var hotbar = new List<string>();
        for (int i = 0; i < 10 && i < player.inventory.Length; i++)
        {
            Item it = player.inventory[i];
            if (it == null || it.IsAir) continue;
            equippedIds.Add(it.type);
            hotbar.Add(FormatEquippedItem(it));
        }

        var miscEquip = new List<string>();
        string[] miscLabels = { "Pet", "Light Pet", "Minecart", "Mount", "Hook" };
        if (player.miscEquips != null)
        {
            for (int i = 0; i < player.miscEquips.Length && i < miscLabels.Length; i++)
            {
                Item it = player.miscEquips[i];
                if (it == null || it.IsAir) continue;
                miscEquip.Add($"{miscLabels[i]}: {FormatEquippedItem(it)}");
            }
        }

        var activeBuffs = new List<string>();
        if (player.buffType != null && player.buffTime != null)
        {
            for (int i = 0; i < player.buffType.Length && i < player.buffTime.Length; i++)
            {
                int bt = player.buffType[i];
                if (bt > 0 && player.buffTime[i] > 0)
                {
                    string bname = ProgressionRules.StripTerrariaTags(Lang.GetBuffName(bt));
                    if (!string.IsNullOrWhiteSpace(bname) && !activeBuffs.Contains(bname))
                        activeBuffs.Add(bname);
                }
            }
        }

        var sb = new StringBuilder(10240);

        sb.AppendLine("# Terraria Progression Summary");
        sb.AppendLine();
        sb.AppendLine(spoilerSafe
            ? "Spoiler-safe snapshot of world progression, installed mods, equipped gear, storage highlights, and currently obtainable items. Undefeated stages are hidden."
            : "Snapshot of world progression, installed mods, equipped gear, storage highlights, and currently obtainable items.");
        sb.AppendLine();

        // World and modpack state
        sb.AppendLine("## 1. World & Modpack");
        string difficulty = Main.masterMode ? "Master" : (Main.expertMode ? "Expert" : "Classic");
        string evil = Main.drunkWorld ? "Drunk World (Both Evils)" : (WorldGen.crimson ? "Crimson" : "Corruption");
        sb.AppendLine($"- World: {Main.worldName} | Difficulty: {difficulty} | Hardmode: {(Main.hardMode ? "Yes" : "No")} | World Evil: {evil}");
        sb.AppendLine($"- Live Progression Tier: {BossDiscovery.GetCurrentWorldProgression():0.##}");
        if (compass.NextBoss != null)
        {
            string nextLabel = spoilerSafe
                ? $"Undefeated Boss (Tier {compass.NextBoss.Progression:0.#}, {compass.NextBoss.ModSource})"
                : $"{compass.NextBoss.DisplayName} (Tier {compass.NextBoss.Progression:0.#}, {compass.NextBoss.ModSource})";
            sb.AppendLine($"- Next Gate: {nextLabel}");
        }
        sb.AppendLine($"- Loaded Mods ({loadedMods.Count}): {string.Join(", ", loadedMods.Select(m => $"{m.Name} v{m.Version}"))}");
        sb.AppendLine();

        // Defeated progression stages
        sb.AppendLine($"## 2. Defeated Bosses & Events ({downedStages.Count})");
        if (downedStages.Count == 0)
        {
            sb.AppendLine("- None defeated yet (Early Pre-Boss)");
        }
        else
        {
            foreach (StageEntry st in downedStages)
                sb.AppendLine($"- {st.DisplayName} ({st.ModSource}, {st.Kind}, Tier {st.Progression:0.##})");
        }
        sb.AppendLine();

        // Character and current gear
        sb.AppendLine("## 3. Character & Equipped Gear");
        sb.AppendLine($"- Player: {player.name} | Class Focus: {classFocus}");
        sb.AppendLine($"- Stats: {player.statLifeMax2} HP | {player.statManaMax2} Mana | {player.statDefense} Defense | {player.maxMinions} Minion Slots | {player.maxTurrets} Sentry Slots");
        sb.AppendLine($"- Max Pickaxe Power: {compass.CurrentPickPower}% | Wings Equipped: {(compass.HasWings ? "Yes" : "No")}");
        sb.AppendLine($"- Armor: {(eqArmor.Count > 0 ? string.Join(", ", eqArmor) : "None")}");
        sb.AppendLine($"- Accessories: {(eqAcc.Count > 0 ? string.Join(", ", eqAcc) : "None")}");
        if (miscEquip.Count > 0)
            sb.AppendLine($"- Utility (Hook/Mount/Pets): {string.Join(", ", miscEquip)}");
        sb.AppendLine($"- Hotbar: {(hotbar.Count > 0 ? string.Join(", ", hotbar) : "Empty")}");
        if (activeBuffs.Count > 0)
            sb.AppendLine($"- Active Buffs: {string.Join(", ", activeBuffs.Take(20))}");
        sb.AppendLine($"- Scanned Storage: {OwnershipScanner.MagicStorageHeartsFound} Magic Storage heart(s), {OwnershipScanner.WorldChestsScanned} player chest(s)");

        var missingUpgrades = compass.PermanentUpgrades.Where(u => !u.Done).Select(u => $"{u.Label} ({u.Status})").ToList();
        var doneUpgrades = compass.PermanentUpgrades.Where(u => u.Done).Select(u => u.Label).ToList();
        sb.AppendLine($"- Permanent Upgrades Done: {(doneUpgrades.Count > 0 ? string.Join(", ", doneUpgrades) : "None")}");
        sb.AppendLine($"- Permanent Upgrades Missing: {(missingUpgrades.Count > 0 ? string.Join(", ", missingUpgrades) : "All tracked upgrades complete")}");

        // Notable owned gear sitting in storage (not currently equipped or on hotbar)
        var storedGear = obtainable
            .Where(n => !equippedIds.Contains(n.ItemType) &&
                        (n.Category == PlannerCategory.Weapons || n.Category == PlannerCategory.Armor || n.Category == PlannerCategory.Accessories) &&
                        (!filterByClass || n.MatchesClassFilter(classFocus, includeUniversal: n.Category != PlannerCategory.Weapons)) &&
                        OwnershipScanner.Get(n.ItemType, mp).TotalOwnedNow > 0)
            .OrderByDescending(n => n.MinProgression)
            .ThenByDescending(n => n.EstimatedDps + n.Defense * 2f)
            .Take(16)
            .ToList();
        if (storedGear.Count > 0)
        {
            sb.AppendLine($"- Notable Relevant Gear Already Owned in Storage: {string.Join(", ", storedGear.Select(n => $"{n.DisplayName} ({n.ModName})"))}");
        }
        sb.AppendLine();

        // Pinned grind targets and pending action plan steps
        if (mp != null && mp.PinnedGrindIds.Count > 0)
        {
            var pinnedIds = mp.PinnedGrindIds
                .Select(ProgressionGraph.ResolveFullId)
                .Where(id => id > 0)
                .Distinct()
                .ToList();
            if (pinnedIds.Count > 0)
            {
                sb.AppendLine($"## 4. Pinned Grind Targets ({pinnedIds.Count})");
                foreach (int id in pinnedIds.Take(12))
                {
                    int own = OwnershipScanner.Get(id, mp).TotalOwnedNow;
                    string status = own > 0 ? $"[OWNED x{own}]" : "[MISSING]";
                    string reason = ProgressionGraph.ItemsById.TryGetValue(id, out ItemNode pn) ? pn.LiveReason : "";
                    sb.AppendLine($"- {status} {Lang.GetItemNameValue(id)} ({ProgressionGraph.GetFullId(id)}){(string.IsNullOrEmpty(reason) ? "" : $" | {reason}")}");
                }

                var plan = GrindPlanner.BuildActionPlan(mp, spoilerSafe);
                if (plan.MobFarms.Count > 0)
                {
                    var farmSummaries = plan.MobFarms
                        .SelectMany(g => g.Items.Select(i =>
                        {
                            string rate = i.DropRate > 0f ? $" {i.DropRate * 100f:0.#}%" : "";
                            return $"{i.DisplayName} x{i.CountNeeded} ({g.MobName}{rate})";
                        }))
                        .Take(8);
                    sb.AppendLine($"- Pending Mob/Boss Farms: {string.Join(", ", farmSummaries)}");
                }
                if (plan.NpcPurchases.Count > 0)
                {
                    var buySummaries = plan.NpcPurchases
                        .SelectMany(g => g.Items.Select(i => $"{i.DisplayName} x{i.CountNeeded} ({g.NpcName})"))
                        .Take(8);
                    sb.AppendLine($"- Pending Shop Purchases: {string.Join(", ", buySummaries)}");
                }
                if (plan.ResourcesToGather.Count > 0)
                {
                    sb.AppendLine($"- Pending Raw Materials: {string.Join(", ", plan.ResourcesToGather.Take(10).Select(g => $"{g.DisplayName} x{g.CountNeeded}"))}");
                }
                sb.AppendLine();
            }
        }

        // Available Town NPC shops
        var availNpcs = ProgressionGraph.LiveTownNpcAvailable
            .Where(kv => kv.Value)
            .Select(kv => ProgressionRules.StripTerrariaTags(Lang.GetNPCNameValue(kv.Key)))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        sb.AppendLine($"## 5. Available Town NPC Shops ({availNpcs.Count})");
        sb.AppendLine(availNpcs.Count > 0 ? string.Join(", ", availNpcs) : "None");
        sb.AppendLine();

        // Live-obtainable catalog highlights
        sb.AppendLine($"## 6. Verified Live-Obtainable Pool (Focus: {classFocus}, Total Non-Vanity Obtainable: {obtainable.Count})");
        sb.AppendLine();

        AppendItemSection(sb, "Top Obtainable Weapons", mp,
            obtainable
                .Where(n => n.Category == PlannerCategory.Weapons && (!filterByClass || n.MatchesClassFilter(classFocus, includeUniversal: false)))
                .OrderByDescending(n => n.MinProgression)
                .ThenByDescending(n => n.EstimatedDps)
                .ThenByDescending(n => n.Damage)
                .Take(28),
            n =>
            {
                string sub = !string.IsNullOrEmpty(n.PrimaryWeaponType) ? n.PrimaryWeaponType : n.ClassName;
                if (n.IsMinion && n.MinionSlots > 0f)
                    sub = $"Minion ({n.MinionSlots:0.##} slot{(n.MinionSlots > 1.001f ? "s" : "")})";
                return $"{n.DisplayName} ({n.ModName}, {sub}, {n.Damage} dmg, ~{n.EstimatedDps:0} DPS) | {n.LiveReason}";
            });

        AppendItemSection(sb, "Top Obtainable Armor", mp,
            obtainable
                .Where(n => n.Category == PlannerCategory.Armor && (!filterByClass || n.MatchesClassFilter(classFocus, includeUniversal: true)))
                .OrderByDescending(n => filterByClass && n.RelevantClasses.Contains(classFocus))
                .ThenByDescending(n => n.MinProgression)
                .ThenByDescending(n => n.Defense)
                .Take(24),
            n => $"{n.DisplayName} ({n.ModName}, {n.Defense} def, {n.FormatClassSummary()}) | {n.LiveReason}");

        AppendItemSection(sb, "Obtainable Wings & Top Accessories", mp,
            obtainable
                .Where(n => n.Category == PlannerCategory.Accessories && (!filterByClass || n.MatchesClassFilter(classFocus, includeUniversal: true)))
                .OrderByDescending(n => n.IsWing)
                .ThenByDescending(n => filterByClass && n.RelevantClasses.Contains(classFocus))
                .ThenByDescending(n => n.MinProgression)
                .ThenByDescending(n => n.Rare)
                .Take(28),
            n =>
            {
                string role = n.IsWing ? "Wings" : n.FormatClassSummary();
                return $"{n.DisplayName} ({n.ModName}, {role}) | {n.LiveReason}";
            });

        AppendItemSection(sb, "Obtainable Combat Buff Potions & Food", mp,
            obtainable
                .Where(n => n.Category == PlannerCategory.Potions && !n.IsHealingPotion && !n.IsManaPotion &&
                            (!filterByClass || n.MatchesClassFilter(classFocus, includeUniversal: true)))
                .OrderByDescending(n => filterByClass && n.RelevantClasses.Contains(classFocus))
                .ThenByDescending(n => n.IsFood)
                .ThenByDescending(n => n.Value)
                .Take(24),
            n => $"{n.DisplayName} ({n.ModName}, {n.FormatClassSummary()}) | {n.LiveReason}");

        var pickUpgrades = obtainable
            .Where(n => n.PickPower > compass.CurrentPickPower)
            .OrderByDescending(n => n.PickPower)
            .Take(6)
            .ToList();
        if (pickUpgrades.Count > 0)
        {
            AppendItemSection(sb, "Available Pickaxe Upgrades", mp, pickUpgrades,
                n => $"{n.DisplayName} ({n.ModName}, {n.PickPower}% pick) | {n.LiveReason}" +
                     (n.LiveMaxSupply < ProgressionGraph.InfiniteSupply ? $" (supply: {n.LiveMaxSupply})" : ""));

            // Append a short unlock provenance trace for the highest obtainable pickaxe so any
            // unexpected crafting or world-gen unlock chain is immediately visible in exports.
            var traceLines = new List<string>(10);
            var traceVisited = new HashSet<int>();
            AppendUnlockTrace(pickUpgrades[0], depth: 0, maxDepth: 5, traceVisited, traceLines);
            if (traceLines.Count > 0)
            {
                sb.AppendLine($"#### Top Pickaxe Unlock Trace ({pickUpgrades[0].DisplayName})");
                foreach (string line in traceLines)
                    sb.AppendLine(line);
                sb.AppendLine();
            }
        }

        return new ExportReport
        {
            Markdown = sb.ToString(),
            ClassFocus = classFocus,
            SpoilerSafe = spoilerSafe,
            ObtainableCount = obtainable.Count,
            ModCount = loadedMods.Count
        };
    }

    public static bool CopyReportToClipboard(Player player, PlannerPlayer mp, string requestedClass, bool spoilerSafe, out ExportReport report, out string statusMessage)
    {
        report = BuildMarkdownReport(player, mp, requestedClass, spoilerSafe);
        if (string.IsNullOrWhiteSpace(report.Markdown))
        {
            statusMessage = "Summary unavailable until a world is loaded";
            return false;
        }

        try
        {
            ReLogic.OS.Platform.Get<ReLogic.OS.IClipboard>().Value = report.Markdown;
            SaveReportFile(report.Markdown);
            statusMessage = $"Copied Markdown summary ({report.Markdown.Length} chars, {report.ClassFocus})";
            return true;
        }
        catch (Exception ex)
        {
            string saved = SaveReportFile(report.Markdown);
            statusMessage = !string.IsNullOrEmpty(saved)
                ? $"Clipboard failed ({ex.Message}); saved to progression_summary.md"
                : $"Could not copy summary: {ex.Message}";
            return false;
        }
    }

    public static string SaveReportFile(string markdown)
    {
        try
        {
            BuildStore.EnsureDirectories();
            string path = Path.Combine(BuildStore.RootDir, "progression_summary.md");
            File.WriteAllText(path, markdown);
            return path;
        }
        catch
        {
            return "";
        }
    }

    private static void AppendItemSection(
        StringBuilder sb,
        string heading,
        PlannerPlayer mp,
        IEnumerable<ItemNode> items,
        Func<ItemNode, string> formatter)
    {
        var list = items.ToList();
        if (list.Count == 0) return;

        sb.AppendLine($"### {heading} ({list.Count})");
        foreach (ItemNode n in list)
        {
            int owned = OwnershipScanner.Get(n.ItemType, mp).TotalOwnedNow;
            string tag = owned > 0 ? "[OWNED]" : "[MISSING]";
            sb.AppendLine($"- {tag} {formatter(n)}");
        }
        sb.AppendLine();
    }

    private static string FormatEquippedItem(Item it)
    {
        string prefix = "";
        if (it.prefix > 0)
        {
            if (it.prefix < Lang.prefix.Length)
                prefix = Lang.prefix[it.prefix].Value;
            else
                prefix = PrefixLoader.GetPrefix(it.prefix)?.DisplayName.Value ?? "";
        }
        string full = ProgressionGraph.GetFullId(it.type);
        return string.IsNullOrWhiteSpace(prefix) ? $"{it.Name} ({full})" : $"{prefix} {it.Name} ({full})";
    }

    private static string ResolveClassFocus(Player player, string requestedClass)
    {
        if (!string.IsNullOrWhiteSpace(requestedClass) &&
            !requestedClass.Equals("Auto", StringComparison.OrdinalIgnoreCase))
            return requestedClass;

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void CountItem(Item it, int weight)
        {
            if (it == null || it.IsAir || !ProgressionGraph.ItemsById.TryGetValue(it.type, out ItemNode node))
                return;
            if (node.Category == PlannerCategory.Weapons && node.ClassName != "Other")
            {
                counts.TryGetValue(node.ClassName, out int c);
                counts[node.ClassName] = c + weight;
            }
            else if (node.Category == PlannerCategory.Armor && node.RelevantClasses.Count == 1)
            {
                string cls = node.RelevantClasses.First();
                counts.TryGetValue(cls, out int c);
                counts[cls] = c + weight;
            }
        }

        for (int i = 0; i < 10 && i < player.inventory.Length; i++)
            CountItem(player.inventory[i], 2);
        for (int i = 0; i < 3 && i < player.armor.Length; i++)
            CountItem(player.armor[i], 3);

        if (counts.Count > 0)
            return counts.OrderByDescending(kv => kv.Value).First().Key;

        return "All";
    }

    private static void AppendUnlockTrace(ItemNode node, int depth, int maxDepth, HashSet<int> visited, List<string> lines)
    {
        if (node == null || depth > maxDepth || !visited.Add(node.ItemType)) return;
        string indent = new string(' ', depth * 2);
        string supplyTag = node.LiveMaxSupply < ProgressionGraph.InfiniteSupply ? $" [supply: {node.LiveMaxSupply}]" : "";
        lines.Add($"{indent}- {node.DisplayName} ({node.FullId}): {node.LiveReason}{supplyTag}");

        if (depth >= maxDepth || string.IsNullOrEmpty(node.LiveReason)) return;

        if (node.LiveReason.StartsWith("Craft (", StringComparison.OrdinalIgnoreCase))
        {
            RecipeSourceInfo chosen = null;
            foreach (RecipeSourceInfo rec in node.Recipes)
            {
                if (rec.Ingredients.Count == 0) continue;
                bool matches = rec.Ingredients.All(x =>
                    ProgressionGraph.ItemsById.TryGetValue(x.ItemType, out ItemNode ing) && ing.IsLiveObtainable);
                if (!matches) continue;

                string expectedLabel = $"Craft ({string.Join(" + ", rec.Ingredients.Take(2).Select(x => Lang.GetItemNameValue(x.ItemType)))})";
                if (expectedLabel.Equals(node.LiveReason, StringComparison.OrdinalIgnoreCase))
                {
                    chosen = rec;
                    break;
                }
                if (chosen == null && rec.Ingredients.All(x => !visited.Contains(x.ItemType)))
                    chosen = rec;
            }
            if (chosen != null)
            {
                foreach (var (ingType, _) in chosen.Ingredients.Take(3))
                {
                    if (ProgressionGraph.ItemsById.TryGetValue(ingType, out ItemNode ingNode))
                        AppendUnlockTrace(ingNode, depth + 1, maxDepth, visited, lines);
                }
            }
        }
        else if (node.LiveReason.StartsWith("Shimmer:", StringComparison.OrdinalIgnoreCase))
        {
            foreach (int srcId in node.ShimmerFrom)
            {
                if (ProgressionGraph.ItemsById.TryGetValue(srcId, out ItemNode srcNode) && srcNode.IsLiveObtainable)
                {
                    AppendUnlockTrace(srcNode, depth + 1, maxDepth, visited, lines);
                    break;
                }
            }
        }
        else if (node.LiveReason.StartsWith("Bag/Crate:", StringComparison.OrdinalIgnoreCase))
        {
            foreach (BagSourceInfo bag in node.FromBags)
            {
                if (ProgressionGraph.ItemsById.TryGetValue(bag.BagItemType, out ItemNode bagNode) && bagNode.IsLiveObtainable)
                {
                    AppendUnlockTrace(bagNode, depth + 1, maxDepth, visited, lines);
                    break;
                }
            }
        }
    }
}
