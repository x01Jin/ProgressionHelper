using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace ProgressionHelper.Core;

public sealed class PlannerPlayer : ModPlayer
{
    public HashSet<string> AcquiredItemIds { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> PinnedGrindIds { get; } = new();

    // Persisted UI & filter state
    public bool ProgressionMode { get; set; } = true;
    public string SelectedStageKey { get; set; } = "";
    public float EntryButtonX { get; set; } = -1f;
    public float EntryButtonY { get; set; } = -1f;
    public float WindowOffsetX { get; set; } = 0f;
    public float WindowOffsetY { get; set; } = 0f;

    public string SavedTab { get; set; } = "Obtainable";
    public string SavedScope { get; set; } = "UnlockedNow";
    public string SavedOwnFilter { get; set; } = "All";
    public string SavedStageKind { get; set; } = "All";
    public string SavedCategory { get; set; } = "Weapons";
    public string SavedSort { get; set; } = "Tier";
    public string SavedClass { get; set; } = "All";
    public string SavedMod { get; set; } = "All";
    public string SavedSource { get; set; } = "All";
    public string SavedSubFilter { get; set; } = "All";
    public string SavedGrindView { get; set; } = "Trees";
    public bool SavedHideVanity { get; set; } = true;
    public bool SavedIncludeUniversal { get; set; } = true;
    public string SavedSelectedItemId { get; set; } = "";

    public override void Initialize()
    {
        ProgressionMode = PlannerConfig.Instance?.DefaultNoSpoilers ?? true;
    }

    public override void OnEnterWorld()
    {
        if (Player.whoAmI != Main.myPlayer)
            return;

        OwnershipScanner.Reset();
        OwnershipScanner.ScanIfStale(Player, 0, force: true);
        ProgressionGraph.RefreshLiveAvailability();

        if (string.IsNullOrEmpty(SelectedStageKey) || BossDiscovery.ResolveStage(SelectedStageKey) == null)
        {
            StageEntry latest = BossDiscovery.GetLatestDownedStage();
            SelectedStageKey = latest?.Key ?? "start";
        }

        UI.PlannerSystem.Instance?.OnWorldEntered(this);
    }

    public override void ProcessTriggers(TriggersSet triggersSet)
    {
        // Toggle keybind is handled in PlannerSystem.PostUpdateInput so it works
        // consistently both during live gameplay and while single-player Auto Pause is active.
    }

    public override bool OnPickup(Item item)
    {
        if (Player.whoAmI != Main.myPlayer)
            return true;

        if (item != null && !item.IsAir && item.type > ItemID.None)
        {
            string fid = ProgressionGraph.GetFullId(item.type);
            if (!string.IsNullOrEmpty(fid))
                AcquiredItemIds.Add(fid);
            OwnershipScanner.MarkDirty();
        }
        return true;
    }

    public bool IsPinned(string fullId)
    {
        return !string.IsNullOrWhiteSpace(fullId) &&
               PinnedGrindIds.Any(x => x.Equals(fullId, StringComparison.OrdinalIgnoreCase));
    }

    public bool TogglePin(string fullId)
    {
        if (string.IsNullOrWhiteSpace(fullId)) return false;
        int idx = PinnedGrindIds.FindIndex(x => x.Equals(fullId, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            PinnedGrindIds.RemoveAt(idx);
            return false;
        }
        PinnedGrindIds.Add(fullId);
        return true;
    }

    public void Pin(string fullId)
    {
        if (string.IsNullOrWhiteSpace(fullId)) return;
        if (!PinnedGrindIds.Any(x => x.Equals(fullId, StringComparison.OrdinalIgnoreCase)))
            PinnedGrindIds.Add(fullId);
    }

    public bool ToggleAcquired(string fullId)
    {
        if (string.IsNullOrWhiteSpace(fullId)) return false;
        if (AcquiredItemIds.Contains(fullId))
        {
            AcquiredItemIds.Remove(fullId);
            return false;
        }
        AcquiredItemIds.Add(fullId);
        return true;
    }

    public override void SaveData(TagCompound tag)
    {
        tag["Acquired"] = AcquiredItemIds.ToList();
        tag["Pinned"] = PinnedGrindIds.ToList();
        tag["ProgressionMode"] = ProgressionMode;
        tag["SelectedStageKey"] = SelectedStageKey ?? "";
        tag["EntryButtonX"] = EntryButtonX;
        tag["EntryButtonY"] = EntryButtonY;
        tag["WindowOffsetX"] = WindowOffsetX;
        tag["WindowOffsetY"] = WindowOffsetY;

        tag["SavedTab"] = SavedTab ?? "Obtainable";
        tag["SavedScope"] = SavedScope ?? "UnlockedNow";
        tag["SavedOwnFilter"] = SavedOwnFilter ?? "All";
        tag["SavedStageKind"] = SavedStageKind ?? "All";
        tag["SavedCategory"] = SavedCategory ?? "Weapons";
        tag["SavedSort"] = SavedSort ?? "Tier";
        tag["SavedClass"] = SavedClass ?? "All";
        tag["SavedMod"] = SavedMod ?? "All";
        tag["SavedSource"] = SavedSource ?? "All";
        tag["SavedSubFilter"] = SavedSubFilter ?? "All";
        tag["SavedGrindView"] = SavedGrindView ?? "Trees";
        tag["SavedHideVanity"] = SavedHideVanity;
        tag["SavedIncludeUniversal"] = SavedIncludeUniversal;
        tag["SavedSelectedItemId"] = SavedSelectedItemId ?? "";
    }

    public override void LoadData(TagCompound tag)
    {
        AcquiredItemIds.Clear();
        PinnedGrindIds.Clear();

        if (tag.ContainsKey("Acquired"))
            foreach (string s in tag.GetList<string>("Acquired"))
                if (!string.IsNullOrWhiteSpace(s)) AcquiredItemIds.Add(s);

        if (tag.ContainsKey("Pinned"))
            foreach (string s in tag.GetList<string>("Pinned"))
                if (!string.IsNullOrWhiteSpace(s)) PinnedGrindIds.Add(s);

        if (tag.ContainsKey("ProgressionMode")) ProgressionMode = tag.GetBool("ProgressionMode");
        if (tag.ContainsKey("SelectedStageKey")) SelectedStageKey = tag.GetString("SelectedStageKey");
        if (tag.ContainsKey("EntryButtonX")) EntryButtonX = tag.GetFloat("EntryButtonX");
        if (tag.ContainsKey("EntryButtonY")) EntryButtonY = tag.GetFloat("EntryButtonY");
        if (tag.ContainsKey("WindowOffsetX")) WindowOffsetX = tag.GetFloat("WindowOffsetX");
        if (tag.ContainsKey("WindowOffsetY")) WindowOffsetY = tag.GetFloat("WindowOffsetY");

        if (tag.ContainsKey("SavedTab")) SavedTab = tag.GetString("SavedTab");
        if (tag.ContainsKey("SavedScope")) SavedScope = tag.GetString("SavedScope");
        if (tag.ContainsKey("SavedOwnFilter")) SavedOwnFilter = tag.GetString("SavedOwnFilter");
        if (tag.ContainsKey("SavedStageKind")) SavedStageKind = tag.GetString("SavedStageKind");
        if (tag.ContainsKey("SavedCategory")) SavedCategory = tag.GetString("SavedCategory");
        if (tag.ContainsKey("SavedSort")) SavedSort = tag.GetString("SavedSort");
        if (tag.ContainsKey("SavedClass")) SavedClass = tag.GetString("SavedClass");
        if (tag.ContainsKey("SavedMod")) SavedMod = tag.GetString("SavedMod");
        if (tag.ContainsKey("SavedSource")) SavedSource = tag.GetString("SavedSource");
        if (tag.ContainsKey("SavedSubFilter")) SavedSubFilter = tag.GetString("SavedSubFilter");
        if (tag.ContainsKey("SavedGrindView")) SavedGrindView = tag.GetString("SavedGrindView");
        if (tag.ContainsKey("SavedHideVanity")) SavedHideVanity = tag.GetBool("SavedHideVanity");
        if (tag.ContainsKey("SavedIncludeUniversal")) SavedIncludeUniversal = tag.GetBool("SavedIncludeUniversal");
        if (tag.ContainsKey("SavedSelectedItemId")) SavedSelectedItemId = tag.GetString("SavedSelectedItemId");
    }
}
