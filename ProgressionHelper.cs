using Terraria.ModLoader;
using ProgressionHelper.Core;
using ProgressionHelper.UI;

namespace ProgressionHelper;

public class ProgressionHelper : Mod
{
    public static ProgressionHelper Instance { get; private set; }
    public static ModKeybind ToggleKeybind { get; private set; }

    public override void Load()
    {
        Instance = this;
        ToggleKeybind = KeybindLoader.RegisterKeybind(this, "Toggle Progression Helper", "P");
        if (!Terraria.Main.dedServ)
        {
            PlannerAssets.Load();
            ModListJacket.Load();
        }
    }

    public static string GetToggleKeyDisplay()
    {
        var keys = ToggleKeybind?.GetAssignedKeys();
        if (keys != null && keys.Count > 0)
            return string.Join("/", keys);
        return "Unbound";
    }

    public override void Unload()
    {
        ModListJacket.Unload();
        PlannerAssets.Unload();
        WorldSourceScanner.Unload();
        BossDiscovery.Unload();
        ProgressionGraph.Unload();
        OwnershipScanner.Unload();
        BuildStore.Unload();
        PlannerConfig.UnloadConfig();
        ToggleKeybind = null;
        Instance = null;
    }
}
