using System;
using BepInEx;
using BepInEx.Bootstrap;

namespace ProceduralRoads;

internal static partial class FarLandsBridge
{
    internal const string FarLandsGuid = "ru.ivest.farlands";

    /// <summary>Speak to FarLands where it is installed and has the API this mod speaks. Once, as the plugin wakes (FarLands is a soft
    /// dependency, awake before it).</summary>
    internal static void Initialize()
    {
        if (!Chainloader.PluginInfos.TryGetValue(FarLandsGuid, out PluginInfo? farLands) || farLands?.Instance == null) return;
        string refused;
        try
        {
            if (Bind(farLands.Instance.GetType().Assembly, out refused) is Calls calls)
            {
                Connect(calls);
                string what = calls.Pieces != null ? "roads, bridges and staircases" : "roads";
                Log.LogInfo($"[FARLANDS] FarLands {farLands.Metadata.Version} found: {what} are drawn on its distant land.");
                return;
            }
        }
        catch (Exception e) when (!(e is OutOfMemoryException)) { refused = e.Message; }
        Log.LogWarning($"[FARLANDS] FarLands is installed but {refused}: roads are not drawn on its distant land.");
    }
}
