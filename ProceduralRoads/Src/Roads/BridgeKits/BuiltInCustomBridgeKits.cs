// Single-owner registrar for all 26 built-in custom parametric bridge & viaduct kits
// (17 Nordic Biome Bridges + 9 Community Bridge Kits inspired by Val-Con 2026, NineByte RPGWorld, and Vanillaheim 2026).

using System;
using System.Collections.Generic;
using ProceduralRoads.BridgeKits.Community;
using ProceduralRoads.BridgeKits.Nordic;

namespace ProceduralRoads.BridgeKits;

/// <summary>
/// Single registrar for ProceduralRoads' 26 built-in custom parametric bridge &amp; viaduct kits
/// (docs/OWNERS.md): 17 verified Nordic Biome Bridge kits (8 regular biome bridges, 1 Mistlands high viaduct,
/// 8 High-Arch Sailable Hero Kits) plus 9 Community Bridge Kits inspired by Val-Con 2026 Showcase,
/// NineByte Adventure Map (<c>RPGWorld</c>), and Vanillaheim 2026 Season 1.
/// <para>
/// Every kit registers through ProceduralRoads' internal <see cref="ParametricBridgeKits"/> engine and runs cleanly inside
/// ProceduralRoads' single-owner safety pipeline. In unit tests (<c>ROADS_TESTS</c>), auto-registration is off
/// by default and <see cref="ParametricBridgeKits.ResetForTests"/> clears all kits so existing tests remain 100% deterministic
/// unless a test explicitly calls <see cref="RegisterAll"/>.
/// </para>
/// </summary>
internal static class BuiltInCustomBridgeKits
{
    /// <summary>Default value for <c>Bridges.IncludeBuiltInBridgeKits</c> in live gameplay (opt-in so existing 2.0.2 worlds stay 100% untouched).</summary>
    public const bool DefaultEnabled = false;

    /// <summary>Total number of built-in custom parametric bridge &amp; viaduct kits (17 Nordic + 9 Community).</summary>
    public const int TotalKitCount = 26;

    /// <summary>
    /// Whether <see cref="EnsureRegistered"/> automatically registers built-in custom bridge kits.
    /// Defaults to <see cref="DefaultEnabled"/> (<c>false</c>, opt-in) in both game and test builds
    /// so existing 2.0.2 worlds and unit tests remain isolated at 0 custom kits unless explicitly enabled.
    /// </summary>
    internal static volatile bool Enabled = DefaultEnabled;

    private static readonly object s_gate = new();
    private static volatile bool s_registered;

    /// <summary>All 17 Nordic Biome Bridge kit IDs.</summary>
    public static readonly IReadOnlyList<string> NordicKitIds = new[]
    {
        NordicMeadowsBridge.KitId,
        NordicBlackForestBridge.KitId,
        NordicSwampBridge.KitId,
        NordicMountainBridge.KitId,
        NordicPlainsBridge.KitId,
        NordicMistlandsBridge.KitId,
        NordicMistlandsViaduct.KitId,
        NordicAshlandsBridge.KitId,
        NordicDeepNorthBridge.KitId,
        NordicMeadowsHighArch.KitId,
        NordicBlackForestHighArch.KitId,
        NordicSwampHighArch.KitId,
        NordicMountainHighArch.KitId,
        NordicPlainsHighArch.KitId,
        NordicMistlandsHighArch.KitId,
        NordicAshlandsHighArch.KitId,
        NordicDeepNorthHighArch.KitId,
    };

    /// <summary>All 9 Community Bridge kit IDs (Val-Con 2026, NineByte RPGWorld, Vanillaheim 2026).</summary>
    public static readonly IReadOnlyList<string> CommunityKitIds = new[]
    {
        VanillaheimCorewoodFootbridge.KitId,
        RpgWorldIronLatticeFootbridge.KitId,
        ValconStoneArchFootbridge.KitId,
        ValconSwampBoardwalk.KitId,
        RpgWorldCoveredStonePierBridge.KitId,
        RpgWorldPlainsSuspensionBridge.KitId,
        RpgWorldStoneViaduct.KitId,
        ValconRainbowArchBridge.KitId,
        ValconGraustenViaduct.KitId,
    };

    /// <summary>All 26 built-in custom bridge &amp; viaduct kit IDs.</summary>
    public static readonly IReadOnlyList<string> AllKitIds = CombineIds(NordicKitIds, CommunityKitIds);

    private static string[] CombineIds(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var all = new string[a.Count + b.Count];
        for (int i = 0; i < a.Count; i++) all[i] = a[i];
        for (int i = 0; i < b.Count; i++) all[a.Count + i] = b[i];
        return all;
    }

    /// <summary>
    /// Ensures all 26 built-in custom bridge &amp; viaduct kits are registered when <see cref="Enabled"/> is <c>true</c>.
    /// Safe to call repeatedly. Returns the number of kits registered on this call (0 if disabled or already registered).
    /// </summary>
    public static int EnsureRegistered()
    {
        if (!Enabled || s_registered) return 0;
        lock (s_gate)
        {
            if (!Enabled || s_registered) return 0;
            return RegisterAllLocked();
        }
    }

    /// <summary>
    /// Makes the registered built-in kits what <see cref="Enabled"/> says: all of them where it is on, none where it is off.
    /// Main thread, where no generation is running (plugin start, a generation's start, a world's reset, a change of the
    /// setting outside a generation), so one generation reads one set of kits from its first crossing to its last.
    /// Returns the number of kits registered or unregistered on this call.
    /// </summary>
    public static int Apply() => Enabled ? EnsureRegistered() : s_registered ? UnregisterAll() : 0;

    /// <summary>
    /// Explicitly registers all 26 built-in custom bridge &amp; viaduct kits (17 Nordic + 9 Community) via
    /// <see cref="ParametricBridgeKits"/> regardless of <see cref="Enabled"/>. Returns the count successfully registered.
    /// </summary>
    public static int RegisterAll()
    {
        lock (s_gate)
            return RegisterAllLocked();
    }

    /// <summary>Unregisters all 26 built-in custom bridge &amp; viaduct kits atomically in a single batch (invalidating plans at most once).</summary>
    public static int UnregisterAll()
    {
        lock (s_gate)
        {
            int removed = ParametricBridgeKits.RunBatch(() =>
            {
                int count = 0;
                for (int i = 0; i < AllKitIds.Count; i++)
                {
                    if (ParametricBridgeKits.UnregisterKit(AllKitIds[i]))
                        count++;
                }
                return count;
            });
            s_registered = false;
            return removed;
        }
    }

#if ROADS_TESTS
    internal static void ResetForTests()
    {
        lock (s_gate)
        {
            s_registered = false;
            Enabled = false;
        }
    }
#endif

    private static int RegisterAllLocked()
    {
        int registered = ParametricBridgeKits.RunBatch(() =>
        {
            int count = 0;

            // 17 Nordic Biome Bridge Kits (8 regular + 1 Mistlands High Viaduct + 8 High-Arch Sailable Hero Kits)
            if (NordicMeadowsBridge.Register()) count++;
            if (NordicBlackForestBridge.Register()) count++;
            if (NordicSwampBridge.Register()) count++;
            if (NordicMountainBridge.Register()) count++;
            if (NordicPlainsBridge.Register()) count++;
            if (NordicMistlandsBridge.Register()) count++;
            if (NordicMistlandsViaduct.Register()) count++;
            if (NordicAshlandsBridge.Register()) count++;
            if (NordicDeepNorthBridge.Register()) count++;
            if (NordicMeadowsHighArch.Register()) count++;
            if (NordicBlackForestHighArch.Register()) count++;
            if (NordicSwampHighArch.Register()) count++;
            if (NordicMountainHighArch.Register()) count++;
            if (NordicPlainsHighArch.Register()) count++;
            if (NordicMistlandsHighArch.Register()) count++;
            if (NordicAshlandsHighArch.Register()) count++;
            if (NordicDeepNorthHighArch.Register()) count++;

            // 9 Community Bridge Kits (Val-Con 2026 Showcase, NineByte Adventure Map / RPGWorld, Vanillaheim 2026 Season 1)
            if (VanillaheimCorewoodFootbridge.Register()) count++;
            if (RpgWorldIronLatticeFootbridge.Register()) count++;
            if (ValconStoneArchFootbridge.Register()) count++;
            if (ValconSwampBoardwalk.Register()) count++;
            if (RpgWorldCoveredStonePierBridge.Register()) count++;
            if (RpgWorldPlainsSuspensionBridge.Register()) count++;
            if (RpgWorldStoneViaduct.Register()) count++;
            if (ValconRainbowArchBridge.Register()) count++;
            if (ValconGraustenViaduct.Register()) count++;

            return count;
        });

        s_registered = true;
        return registered;
    }
}
