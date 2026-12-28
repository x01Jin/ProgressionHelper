using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Terraria;
using Terraria.ModLoader;

namespace ProgressionHelper.Core;

public sealed class ExtraBuildSection
{
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("value")] public string Value { get; set; } = "";
}

public sealed class PlannerBuildDoc
{
    [JsonPropertyName("format")] public string Format { get; set; } = "ProgressionHelperBuild";
    [JsonPropertyName("version")] public int Version { get; set; } = 1;
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "New Build";
    [JsonPropertyName("stageKey")] public string StageKey { get; set; } = "start";
    [JsonPropertyName("stageAlias")] public string StageAlias { get; set; } = "start";
    [JsonPropertyName("classTag")] public string ClassTag { get; set; } = "Summon";
    [JsonPropertyName("favorite")] public bool Favorite { get; set; }
    [JsonPropertyName("notes")] public string Notes { get; set; } = "";
    [JsonPropertyName("extraSections")] public List<ExtraBuildSection> ExtraSections { get; set; } = new();
    [JsonPropertyName("weapons")] public List<string> Weapons { get; set; } = new();
    [JsonPropertyName("armor")] public List<string> Armor { get; set; } = new();
    [JsonPropertyName("accessories")] public List<string> Accessories { get; set; } = new();
    [JsonPropertyName("potions")] public List<string> Potions { get; set; } = new();
    [JsonPropertyName("food")] public List<string> Food { get; set; } = new();

    [JsonIgnore] public string FilePath { get; set; } = "";
    [JsonIgnore] public string ResolvedStageKey { get; set; } = "start";

    public void Normalize()
    {
        Id ??= "";
        Name ??= "";
        StageKey ??= "start";
        StageAlias ??= "start";
        ClassTag ??= "All";
        Notes ??= "";
        ExtraSections ??= new();
        Weapons ??= new();
        Armor ??= new();
        Accessories ??= new();
        Potions ??= new();
        Food ??= new();
    }

    public IEnumerable<string> AllItemIds() =>
        (Weapons ?? Enumerable.Empty<string>())
            .Concat(Armor ?? Enumerable.Empty<string>())
            .Concat(Accessories ?? Enumerable.Empty<string>())
            .Concat(Potions ?? Enumerable.Empty<string>())
            .Concat(Food ?? Enumerable.Empty<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s));
}

public sealed class ItemOverrideEntry
{
    [JsonPropertyName("item")] public string Item { get; set; } = "";
    [JsonPropertyName("stageKey")] public string StageKey { get; set; } = "";
    [JsonPropertyName("tip")] public string Tip { get; set; } = "";
}

public sealed class PlannerOverridesDoc
{
    [JsonPropertyName("format")] public string Format { get; set; } = "ProgressionHelperOverrides";
    [JsonPropertyName("version")] public int Version { get; set; } = 1;
    [JsonPropertyName("description")] public string Description { get; set; } = "Custom item stage overrides and notes. Edit this file and click Reload JSON in-game.";
    [JsonPropertyName("itemOverrides")] public List<ItemOverrideEntry> ItemOverrides { get; set; } = new();
}

public static class BuildStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static string RootDir => Path.Combine(Main.SavePath, "Mods", "ProgressionHelper");
    public static string BuildsDir => Path.Combine(RootDir, "builds");
    public static string ExportDir => Path.Combine(RootDir, "export");
    public static string OverridesPath => Path.Combine(RootDir, "overrides.json");
    public static string ThemePath => Path.Combine(RootDir, "theme.json");

    public static List<PlannerBuildDoc> Builds { get; } = new();
    public static PlannerOverridesDoc Overrides { get; private set; } = new();
    public static string LastStatusMessage { get; private set; } = "";

    public static void Unload()
    {
        Builds.Clear();
        Overrides = new PlannerOverridesDoc();
        LastStatusMessage = "";
    }

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(RootDir);
        Directory.CreateDirectory(BuildsDir);
        Directory.CreateDirectory(ExportDir);

        if (!File.Exists(OverridesPath))
            File.WriteAllText(OverridesPath, JsonSerializer.Serialize(new PlannerOverridesDoc(), JsonOpts));

        if (!File.Exists(ThemePath))
            File.WriteAllText(ThemePath, JsonSerializer.Serialize(new CustomThemeDoc(), JsonOpts));
    }

    public static void ReloadAll(Mod mod = null)
    {
        EnsureDirectories();
        PlannerConfig.ReloadCustomTheme();
        Builds.Clear();

        try
        {
            if (File.Exists(OverridesPath))
                Overrides = JsonSerializer.Deserialize<PlannerOverridesDoc>(File.ReadAllText(OverridesPath), JsonOpts) ?? new PlannerOverridesDoc();
            Overrides.ItemOverrides ??= new();
        }
        catch (Exception ex)
        {
            mod?.Logger.Warn($"[ProgressionHelper] Failed to read overrides.json: {ex.Message}");
            Overrides = new PlannerOverridesDoc();
        }

        int loaded = 0;
        foreach (string file in Directory.GetFiles(BuildsDir, "*.json", SearchOption.AllDirectories).OrderBy(f => f))
        {
            try
            {
                PlannerBuildDoc doc = JsonSerializer.Deserialize<PlannerBuildDoc>(File.ReadAllText(file), JsonOpts);
                if (doc == null) continue;
                doc.Normalize();
                if (string.IsNullOrWhiteSpace(doc.Name)) continue;

                doc.FilePath = file;
                StageEntry stage = BossDiscovery.ResolveStage(doc.StageKey)
                    ?? BossDiscovery.ResolveStage(doc.StageAlias)
                    ?? BossDiscovery.Stages.FirstOrDefault();
                doc.ResolvedStageKey = stage?.Key ?? "start";
                Builds.Add(doc);
                loaded++;
            }
            catch (Exception ex)
            {
                mod?.Logger.Warn($"[ProgressionHelper] Skipped invalid build '{Path.GetFileName(file)}': {ex.Message}");
            }
        }

        if (ProgressionGraph.IsBuilt)
        {
            ApplyItemOverrides();
            ProgressionGraph.RefreshLiveAvailability(force: true);
        }

        LastStatusMessage = $"Reloaded {loaded} {(loaded == 1 ? "build" : "builds")}, {Overrides.ItemOverrides.Count} {(Overrides.ItemOverrides.Count == 1 ? "override" : "overrides")}, and theme.json";
    }

    public static void ApplyItemOverrides()
    {
        if (Overrides?.ItemOverrides == null) return;
        foreach (ItemOverrideEntry ov in Overrides.ItemOverrides)
        {
            int type = ProgressionGraph.ResolveFullId(ov.Item);
            if (type <= 0 || !ProgressionGraph.ItemsById.TryGetValue(type, out ItemNode node)) continue;

            if (!string.IsNullOrWhiteSpace(ov.StageKey))
            {
                StageEntry st = BossDiscovery.ResolveStage(ov.StageKey);
                if (st != null)
                {
                    node.MinProgression = st.Progression;
                    node.AssignedStageKey = st.Key;
                    node.HasVerifiedSource = true;
                    node.HasOverrideStage = true;
                }
            }
            if (!string.IsNullOrWhiteSpace(ov.Tip))
                node.CustomTip = ov.Tip;
        }
    }

    public static List<PlannerBuildDoc> GetBuildsForStage(StageEntry stage)
    {
        if (stage == null) return new List<PlannerBuildDoc>();
        return Builds
            .Where(b => b.ResolvedStageKey.Equals(stage.Key, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(b => b.Favorite)
            .ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static void SaveBuildFile(PlannerBuildDoc doc)
    {
        EnsureDirectories();
        doc.Normalize();
        if (string.IsNullOrEmpty(doc.FilePath))
        {
            string safe = BossDiscovery.NormalizeSlug(doc.StageAlias);
            if (string.IsNullOrEmpty(safe)) safe = "build";
            string baseName = $"custom_{safe}_{DateTime.Now:yyyyMMdd_HHmmss}";
            string path = Path.Combine(BuildsDir, $"{baseName}.json");
            int suffix = 1;
            while (File.Exists(path))
            {
                path = Path.Combine(BuildsDir, $"{baseName}_{suffix}.json");
                suffix++;
            }
            doc.FilePath = path;
        }
        File.WriteAllText(doc.FilePath, JsonSerializer.Serialize(doc, JsonOpts));
    }

    public static PlannerBuildDoc SaveCurrentPlayerGear(Player player, StageEntry stage, string buildName)
    {
        if (player == null || !player.active) return null;
        stage ??= BossDiscovery.GetLatestDownedStage() ?? BossDiscovery.Stages.FirstOrDefault();
        string stageKey = stage?.Key ?? "start";
        string stageSlug = stage?.Slug ?? "start";
        string stageName = stage?.DisplayName ?? "Start";

        EnsureDirectories();
        var doc = new PlannerBuildDoc
        {
            Id = $"custom_{DateTime.Now:yyyyMMdd_HHmmss}",
            Name = string.IsNullOrWhiteSpace(buildName) ? $"My {stageName}" : buildName,
            StageKey = stageKey,
            StageAlias = stageSlug,
            ClassTag = "All",
            Favorite = true,
            Notes = "Captured from active character loadout. Editable in-game or via JSON.",
            ResolvedStageKey = stageKey
        };

        for (int i = 0; i < 10; i++)
        {
            Item it = player.inventory[i];
            if (it != null && !it.IsAir && it.damage > 0 && it.pick == 0 && it.axe == 0 && it.hammer == 0)
            {
                string fid = ProgressionGraph.GetFullId(it.type);
                if (!string.IsNullOrEmpty(fid) && !doc.Weapons.Contains(fid)) doc.Weapons.Add(fid);
            }
        }
        for (int i = 0; i < 3; i++)
        {
            Item it = player.armor[i];
            if (it != null && !it.IsAir)
            {
                string fid = ProgressionGraph.GetFullId(it.type);
                if (!string.IsNullOrEmpty(fid)) doc.Armor.Add(fid);
            }
        }
        for (int i = 3; i < Math.Min(10, player.armor.Length); i++)
        {
            Item it = player.armor[i];
            if (it != null && !it.IsAir)
            {
                string fid = ProgressionGraph.GetFullId(it.type);
                if (!string.IsNullOrEmpty(fid)) doc.Accessories.Add(fid);
            }
        }

        var potSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var foodSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void ScanConsumables(Item[] arr)
        {
            if (arr == null) return;
            foreach (Item it in arr)
            {
                if (it == null || it.IsAir) continue;
                if (!ProgressionGraph.ItemsById.TryGetValue(it.type, out ItemNode node)) continue;
                if (node.IsFood && foodSet.Count < 2 && foodSet.Add(node.FullId)) doc.Food.Add(node.FullId);
                else if (node.IsPotion && it.buffType > 0 && potSet.Count < 8 && potSet.Add(node.FullId)) doc.Potions.Add(node.FullId);
            }
        }
        ScanConsumables(player.inventory);
        ScanConsumables(player.bank?.item);
        ScanConsumables(player.bank4?.item);

        SaveBuildFile(doc);
        Builds.Add(doc);
        LastStatusMessage = $"Saved build to {Path.GetFileName(doc.FilePath)}";
        return doc;
    }

    public static string AddOrToggleItemInBuild(PlannerBuildDoc doc, ItemNode node)
    {
        if (doc == null || node == null) return "";
        List<string> target = node.Category switch
        {
            PlannerCategory.Weapons => doc.Weapons,
            PlannerCategory.Armor => doc.Armor,
            PlannerCategory.Accessories => doc.Accessories,
            PlannerCategory.Potions when node.IsFood => doc.Food,
            PlannerCategory.Potions => doc.Potions,
            _ => doc.Weapons
        };

        int existing = target.FindIndex(x => x.Equals(node.FullId, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            target.RemoveAt(existing);
            SaveBuildFile(doc);
            return $"Removed {node.DisplayName} from '{doc.Name}'";
        }
        target.Add(node.FullId);
        SaveBuildFile(doc);
        return $"Added {node.DisplayName} to '{doc.Name}'";
    }

    public static void ToggleFavorite(PlannerBuildDoc doc)
    {
        if (doc == null) return;
        doc.Favorite = !doc.Favorite;
        try { SaveBuildFile(doc); } catch { }
    }

    public static void DeleteBuild(PlannerBuildDoc doc)
    {
        if (doc == null) return;
        Builds.Remove(doc);
        if (!string.IsNullOrEmpty(doc.FilePath) && File.Exists(doc.FilePath))
            try { File.Delete(doc.FilePath); } catch { }
    }

    public static string ExportLiveSnapshot(Player player)
    {
        if (player == null || !player.active) return "";
        EnsureDirectories();
        OwnershipScanner.ScanIfStale(player, 0, force: true);
        PlannerPlayer mp = player.GetModPlayer<PlannerPlayer>();
        float curProg = BossDiscovery.GetCurrentWorldProgression();

        var snapshot = new
        {
            exportedAtUtc = DateTime.UtcNow.ToString("O"),
            worldName = Main.worldName,
            playerName = player.name,
            hardMode = Main.hardMode,
            expertMode = Main.expertMode,
            masterMode = Main.masterMode,
            currentProgression = curProg,
            usedBossChecklist = BossDiscovery.UsedBossChecklist,
            magicStorageHearts = OwnershipScanner.MagicStorageHeartsFound,
            availableClasses = ProgressionGraph.AvailableClasses.ToList(),
            installedMods = ModLoader.Mods.Select(m => new { name = m.Name, version = m.Version.ToString() }).ToList(),
            stages = BossDiscovery.Stages.Select(s => new
            {
                key = s.Key,
                slug = s.Slug,
                name = s.DisplayName,
                mod = s.ModSource,
                kind = s.Kind.ToString(),
                progression = s.Progression,
                downed = s.IsDowned()
            }).ToList(),
            pinnedGrindList = mp.PinnedGrindIds.ToList(),
            ownedItemCount = OwnershipScanner.GetAllCached().Values.Count(o => o.TotalOwnedNow > 0),
            everAcquiredCount = mp.AcquiredItemIds.Count,
            equippedItems = player.armor.Take(10).Where(i => i != null && !i.IsAir)
                .Select(i => ProgressionGraph.GetFullId(i.type)).ToList()
        };

        string outPath = Path.Combine(ExportDir, "modpack_snapshot.json");
        File.WriteAllText(outPath, JsonSerializer.Serialize(snapshot, JsonOpts));
        LastStatusMessage = "Exported live snapshot to export/modpack_snapshot.json";
        return outPath;
    }
}
