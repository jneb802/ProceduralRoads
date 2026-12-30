using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Zero-dependency C# reflection API for custom parametric staircase kits (docs/OWNERS.md).
/// External mods and server-only stair-pack DLLs do NOT need a compile-time reference to <c>ProceduralRoads.dll</c>.
/// <para>
/// Two zero-dependency integration paths are supported, using only <c>System</c> and <c>UnityEngine</c> primitives:
/// <list type="number">
/// <item><b>Push registration via reflection:</b> Call <see cref="RegisterKit"/> or <see cref="RegisterKitWithPricer"/>
/// via <c>MethodInfo.Invoke</c> after checking <see cref="ApiVersion"/>.</item>
/// <item><b>Pull discovery on startup:</b> Annotate a class in a BepInEx plugin with any attribute named
/// <c>ProceduralRoadsStairKitAttribute</c> (defined in your own assembly) or declare static <c>TryDescribeStairKit</c> +
/// <c>TrySolveStairKit</c> (and optional <c>TryPriceStairKit</c>) methods; ProceduralRoads discovers it automatically
/// via <see cref="DiscoverLoadedPluginKits"/>.</item>
/// </list>
/// </para>
/// <para>
/// Every piece returned in stair-local coordinates <c>(u, v, y)</c> goes through ProceduralRoads' single-owner safety pipeline:
/// prefab, scale &amp; finite-float validation, world transform, <see cref="BuriedPieces.Omit"/> pruning,
/// <see cref="StairSupport.Holding(IReadOnlyList{StructurePiece}, Func{int, int, float})"/> (<see cref="SupportGraph"/>)
/// stability verification (rejecting and seamlessly falling through to the next matching custom kit or built-in
/// <see cref="StairKit"/> on collapse, missing prefab, invalid output, or exception), <see cref="BuiltStairs"/> persistence,
/// and zone-chunked vanilla-compatible spawning.
/// </para>
/// <para>
/// <b>Thread safety:</b> Registered <c>solver</c> and <c>pricer</c> delegates execute concurrently on background
/// <see cref="RoadParallel"/> worker threads and must be pure and stateless (no mutable static state, no Unity
/// main-thread API calls).
/// </para>
/// </summary>
public static class StairKitApi
{
    /// <summary>Reflection API contract version. Check via reflection before binding <see cref="RegisterKit"/>.</summary>
    public const int ApiVersion = 1;

    /// <summary>Maximum number of pieces a custom parametric staircase kit may emit for a single run.</summary>
    public const int MaxCustomPieces = 1600;

    /// <summary>Minimum allowed staircase climb in metres for custom kits.</summary>
    public const float MinRiseMeters = StairLayout.PieceRise;

    /// <summary>Maximum allowed staircase climb in metres for custom kits.</summary>
    public const float MaxRiseMeters = 80f;

    /// <summary>Minimum allowed pier/support height budget in metres.</summary>
    public const float MinPierHeight = 1f;

    /// <summary>Wood pier vertical ceiling in metres (<see cref="BridgeSupport.MeasuredCeiling"/>).</summary>
    public const float WoodPierCeiling = BridgeSupport.MeasuredCeiling;

    /// <summary>Pure Black Marble / Grausten pier vertical ceiling in metres in Valheim's WearNTear physics.</summary>
    public const float MasonryPierCeiling = 20f;

    /// <summary>Iron-reinforced pier vertical ceiling in metres (<c>iron_wall_2x2</c>, <c>dvergrprops_wood_pole</c>).</summary>
    public const float IronPierCeiling = 27f;

    /// <summary>Lower clamp on a custom kit's routing price multiplier (keeps A* stair costs strictly positive).</summary>
    public const float MinRoutingPriceMultiplier = 0.1f;

    /// <summary>Upper clamp on a custom kit's routing price multiplier.</summary>
    public const float MaxRoutingPriceMultiplier = 10f;

    // ---- Stair-local solver context float[] indices ----

    /// <summary><c>ctx[0]</c>: Total horizontal run length in metres along stair-local <c>+u</c> (<c>0..runLength</c>, including steps and landings).</summary>
    public const int CtxRunLength = 0;
    /// <summary><c>ctx[1]</c>: Total vertical climb <c>EndHeight - StartHeight</c> in metres (<c>&gt;= 0</c>, uphill along <c>+u</c>).</summary>
    public const int CtxTotalRise = 1;
    /// <summary><c>ctx[2]</c>: Number of stair step rows along the climb.</summary>
    public const int CtxStepCount = 2;
    /// <summary><c>ctx[3]</c>: Horizontal run per step row in metres (default <see cref="StairLayout.PieceRun"/> = 2 m).</summary>
    public const int CtxStepRun = 3;
    /// <summary><c>ctx[4]</c>: Vertical rise per step row in metres (default <see cref="StairLayout.PieceRise"/> = 1 m).</summary>
    public const int CtxStepRise = 4;
    /// <summary><c>ctx[5]</c>: Walking deck width across stair-local <c>v</c> in metres (default 4 m: two 2 m lanes at <c>v = -1, +1</c>).</summary>
    public const int CtxDeckWidth = 5;
    /// <summary><c>ctx[6]</c>: World Y elevation of the walking surface at the stair foot (<c>u = 0</c>).</summary>
    public const int CtxStartHeight = 6;
    /// <summary><c>ctx[7]</c>: World Y elevation of the walking surface at the stair top (<c>u = runLength</c>).</summary>
    public const int CtxEndHeight = 7;
    /// <summary><c>ctx[8]</c>: Dominant <c>(int)Heightmap.Biome</c> cast to float across the staircase.</summary>
    public const int CtxBiomeMask = 8;
    /// <summary><c>ctx[9]</c>: <c>1</c> when weathered/ruined output is requested, <c>0</c> for intact/whole layout.</summary>
    public const int CtxWeathered = 9;
    /// <summary><c>ctx[10]</c>: Low 16 bits (<c>0..65535</c>, exact in IEEE-754 float) of the 32-bit deterministic stair ruin seed; combine with <see cref="CtxRuinSeedHi"/> via <see cref="UnpackInt32"/>.</summary>
    public const int CtxRuinSeedLo = 10;
    /// <summary><c>ctx[11]</c>: High 16 bits (<c>0..65535</c>, exact in IEEE-754 float) of the 32-bit deterministic stair ruin seed.</summary>
    public const int CtxRuinSeedHi = 11;
    /// <summary><c>ctx[12]</c>: Low 16 bits (<c>0..65535</c>, exact in float) of the 32-bit world seed; combine with <see cref="CtxWorldSeedHi"/> via <see cref="UnpackInt32"/>.</summary>
    public const int CtxWorldSeedLo = 12;
    /// <summary><c>ctx[13]</c>: High 16 bits (<c>0..65535</c>, exact in float) of the 32-bit world seed.</summary>
    public const int CtxWorldSeedHi = 13;
    /// <summary><c>ctx[14]</c>: <c>1</c> when the foot (<c>u = 0</c>) connects to a bridge/viaduct deck or another staircase end, <c>0</c> when meeting road/terrain.</summary>
    public const int CtxNearConnectsToBridge = 14;
    /// <summary><c>ctx[15]</c>: <c>1</c> when the top (<c>u = runLength</c>) connects to a bridge/viaduct deck (<see cref="StairRun.DeckTop"/>) or another staircase end, <c>0</c> when meeting road/terrain.</summary>
    public const int CtxFarConnectsToBridge = 15;
    /// <summary><c>ctx[16]</c>: Effective maximum pier/support height budget in metres.</summary>
    public const int CtxMaxPierHeight = 16;
    /// <summary><c>ctx[17]</c>: <c>1</c> when an intermediate rest landing is requested along the flight, <c>0</c> otherwise.</summary>
    public const int CtxHasLanding = 17;
    /// <summary><c>ctx[18]</c>: 0-based count of steps climbed before the intermediate landing starts (e.g. <c>6</c> = after step index 5), or <c>-1</c> when <see cref="CtxHasLanding"/> is <c>0</c>.</summary>
    public const int CtxLandingStartStep = 18;
    /// <summary><c>ctx[19]</c>: Horizontal length of the intermediate landing along <c>+u</c> in metres (<c>0</c> when <see cref="CtxHasLanding"/> is <c>0</c>).</summary>
    public const int CtxLandingLength = 19;
    /// <summary><c>ctx[20]</c>: <c>1</c> when the staircase finishes with a level top landing row, <c>0</c> otherwise.</summary>
    public const int CtxHasTopLanding = 20;
    /// <summary><c>ctx[21]</c>: Horizontal length of the top landing along <c>+u</c> in metres (<c>0</c> when <see cref="CtxHasTopLanding"/> is <c>0</c>).</summary>
    public const int CtxTopLandingLength = 21;
    /// <summary><c>ctx[22]</c>: World X coordinate of the stair foot origin (<c>u = 0, v = 0</c>).</summary>
    public const int CtxOriginX = 22;
    /// <summary><c>ctx[23]</c>: World Z coordinate of the stair foot origin (<c>u = 0, v = 0</c>).</summary>
    public const int CtxOriginZ = 23;
    /// <summary><c>ctx[24]</c>: Staircase world heading in degrees (<c>0</c> = +Z north, <c>90</c> = +X east; matches <see cref="StairLayout.Forward(float)"/>).</summary>
    public const int CtxHeadingYaw = 24;
    /// <summary><c>ctx[25]</c>: Measured deepest drop from walking surface to lowest ground under the staircase (metres).</summary>
    public const int CtxMaxGroundDrop = 25;
    /// <summary><c>ctx[26]</c>: <c>1</c> when the staircase approaches a Location (<see cref="StairRun.KeepsLocationRocks"/>), <c>0</c> otherwise.</summary>
    public const int CtxAtLocation = 26;
    /// <summary><c>ctx[27]</c>: Built-in stair routing price before custom multiplier (<c>0</c> outside pricing).</summary>
    public const int CtxBaseRoutingPrice = 27;
    /// <summary>Total length of the <c>float[]</c> context array passed to custom stair kit solvers and pricers.</summary>
    public const int CtxLength = 28;

    // ---- Piece role byte constants ----

    /// <summary>Auto-classify piece kind from prefab name.</summary>
    public const byte RoleAuto = 0;
    /// <summary>Walkable stair tread piece (<see cref="StructurePieceKind.StairStep"/>).</summary>
    public const byte RoleStep = 1;
    /// <summary>Walkable level landing / floor piece (<see cref="StructurePieceKind.StairFloor"/>).</summary>
    public const byte RoleLanding = 2;
    /// <summary>Walkable turn wedge or step filler (<see cref="StructurePieceKind.StairFiller"/>).</summary>
    public const byte RoleFiller = 3;
    /// <summary>Structural pier, wall course, arch, cornice, or support post (<see cref="StructurePieceKind.StairSupport"/>).</summary>
    public const byte RoleSupport = 4;
    /// <summary>Sloped or level wooden/metal handrail beam (<see cref="StructurePieceKind.Beam"/> with <c>Railing = true</c>).</summary>
    public const byte RoleRail = 5;
    /// <summary>Railing post / newel (<see cref="StructurePieceKind.Post"/> with <c>Railing = true</c>).</summary>
    public const byte RoleRailingPost = 6;
    /// <summary>Masonry parapet slope, cap, or curb block (<see cref="StructurePieceKind.Beam"/> with <c>Railing = true</c>).</summary>
    public const byte RoleParapet = 7;
    /// <summary>Support course directly underneath a parapet (<see cref="StructurePieceKind.Beam"/> with <c>Railing = false</c>).</summary>
    public const byte RoleParapetSupport = 8;
    /// <summary>Decorative flair piece: torch, lantern, vine, brazier (<see cref="StructurePieceKind.Flair"/>).</summary>
    public const byte RoleFlair = 9;
    /// <summary>Collapsed debris (<see cref="StructurePieceKind.Debris"/>).</summary>
    public const byte RoleDebris = 10;

    // ---- Per-piece status codes returned by EvaluateSupport ----

    /// <summary>Measured piece holds up under Valheim's <see cref="SupportGraph"/> (<c>share &gt;= 1.0</c>).</summary>
    public const int SupportStatusHeld = 1;
    /// <summary>Measured piece collapses under Valheim's <see cref="SupportGraph"/> (<c>share &lt; 1.0</c>).</summary>
    public const int SupportStatusFalls = 2;
    /// <summary>Piece was wholly underground and safely pruned by <see cref="BuriedPieces.Omit"/>.</summary>
    public const int SupportStatusBuriedPruned = 4;
    /// <summary>Piece has no measured <see cref="SupportGraph"/> material (or fell only through an unmeasured neighbour) and cannot be judged by <see cref="SupportGraph"/>.</summary>
    public const int SupportStatusUnmeasured = 5;
    /// <summary>Piece record failed decoding or coordinate/scale validation (see <c>error</c>).</summary>
    public const int SupportStatusInvalid = 6;

    /// <summary>Clamps a requested pier-height budget to Valheim's safe physics ceiling (<see cref="IronPierCeiling"/>).</summary>
    public static float ClampPierHeight(float requested) =>
        Mathf.Clamp(requested, MinPierHeight, IronPierCeiling);

    /// <summary>Internal immutable record of a registered custom parametric staircase kit.</summary>
    internal sealed class RegisteredKit
    {
        public string Id { get; }
        public string BiomesCsv { get; }
        public Heightmap.Biome Biomes { get; }
        public float MinRise { get; }
        public float MaxRise { get; }
        public float MaxPierHeight { get; }
        public float Weight { get; }
        public Func<float[], Func<float, float, float>, object[]> Solver { get; }
        public Func<float[], float>? Pricer { get; }
        public string Source { get; }

        public RegisteredKit(
            string id,
            string biomesCsv,
            Heightmap.Biome biomes,
            float minRise,
            float maxRise,
            float maxPierHeight,
            float weight,
            Func<float[], Func<float, float, float>, object[]> solver,
            string source,
            Func<float[], float>? pricer = null)
        {
            Id = id;
            BiomesCsv = biomesCsv;
            Biomes = biomes;
            MinRise = minRise;
            MaxRise = maxRise;
            MaxPierHeight = maxPierHeight;
            Weight = weight;
            Solver = solver;
            Pricer = pricer;
            Source = source;
        }
    }

    // Lock ordering: always acquire s_discoveryGate BEFORE s_gate (never reversed).
    private static readonly object s_discoveryGate = new();
    private static readonly object s_gate = new();
    private static readonly Dictionary<string, RegisteredKit> s_kits = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> s_warnedKits = new(StringComparer.OrdinalIgnoreCase);
    private static volatile RegisteredKit[] s_snapshot = Array.Empty<RegisteredKit>();
    private static volatile bool s_pluginsDiscovered;
    private static volatile bool s_hasPricingHooks;
    private static volatile HashSet<string>? s_livePrefabs;
    private static ZNetScene? s_livePrefabsScene;

#if ROADS_TESTS
    internal static Func<string, bool>? PrefabExistsForTests;

    internal static void ResetForTests()
    {
        lock (s_discoveryGate)
        {
            lock (s_gate)
            {
                s_kits.Clear();
                s_warnedKits.Clear();
                s_snapshot = Array.Empty<RegisteredKit>();
                s_pluginsDiscovered = true;
                s_hasPricingHooks = false;
                s_livePrefabs = null;
                s_livePrefabsScene = null;
                PrefabExistsForTests = null;
            }
        }
    }
#endif

    /// <summary>
    /// Registers a parametric staircase kit without requiring a compile-time reference to ProceduralRoads.
    /// Bind via <c>Type.GetType("ProceduralRoads.StairKitApi, ProceduralRoads")?.GetMethod("RegisterKit")</c>.
    /// </summary>
    /// <param name="id">Unique kit identifier (case-insensitive; re-registering replaces the previous kit).</param>
    /// <param name="biomesCsv">Comma-separated biome names (e.g. <c>"Meadows,BlackForest"</c>, <c>"Mistlands"</c>, or <c>"All"</c>).</param>
    /// <param name="minRise">Minimum supported climb rise in metres (&gt;= 1 m).</param>
    /// <param name="maxRise">Maximum supported climb rise in metres (&lt;= 80 m).</param>
    /// <param name="maxPierHeight">Maximum support/pier drop height in metres (clamped to <see cref="IronPierCeiling"/> = 27 m; always verified by <see cref="SupportGraph"/>).</param>
    /// <param name="weight">Relative selection weight among matching custom kits (&gt; 0, default 1.0).</param>
    /// <param name="solver">
    /// Pure, stateless, thread-safe solver function taking <c>(float[] ctx, Func&lt;float, float, float&gt; groundAtUV)</c> and returning <c>object[]</c>
    /// of stair-local piece records: each element may be an <c>object[]</c>, a <c>ValueTuple</c>/<c>Tuple</c>, or a semicolon-delimited string
    /// of 4..10 fields (<c>prefab;u;v;y;localYaw;localPitch;localRoll;role;health;scale</c>).
    /// Coordinates: <c>u</c> along climb (<c>0..runLength</c>), <c>v</c> lateral right offset, <c>y</c> world elevation matching <c>StartHeight</c>, <c>EndHeight</c>, and <c>groundAtUV(u, v)</c>.
    /// </param>
    /// <returns>True if registered; false if any argument is invalid.</returns>
    public static bool RegisterKit(
        string id,
        string biomesCsv,
        float minRise,
        float maxRise,
        float maxPierHeight,
        float weight,
        Func<float[], Func<float, float, float>, object[]> solver) =>
        RegisterKitInternal(id, biomesCsv, minRise, maxRise, maxPierHeight, weight, solver, pricer: null, "API");

    /// <summary>
    /// Registers a parametric staircase kit together with an optional fit &amp; routing price hook.
    /// Bind via <c>Type.GetType("ProceduralRoads.StairKitApi, ProceduralRoads")?.GetMethod("RegisterKitWithPricer")</c>.
    /// </summary>
    /// <param name="pricer">
    /// Optional pure, thread-safe function receiving the same <c>float[] ctx</c> layout as <paramref name="solver"/> and returning
    /// a finite positive routing price multiplier (clamped to <c>[0.1, 10.0]</c>; <c>1.0</c> = unchanged default price),
    /// or <c>&lt;= 0</c> / <c>float.NaN</c> to decline this staircase for the kit. Pass <c>null</c> for default <c>1.0</c>.
    /// </param>
    public static bool RegisterKitWithPricer(
        string id,
        string biomesCsv,
        float minRise,
        float maxRise,
        float maxPierHeight,
        float weight,
        Func<float[], Func<float, float, float>, object[]> solver,
        Func<float[], float>? pricer) =>
        RegisterKitInternal(id, biomesCsv, minRise, maxRise, maxPierHeight, weight, solver, pricer, "API");

    /// <summary>
    /// Attaches, replaces, or clears (<c>null</c>) the optional fit &amp; routing price hook on an already-registered kit.
    /// </summary>
    public static bool SetKitPricer(string id, Func<float[], float>? pricer)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        string cleanId = id.Trim();
        bool updated;
        lock (s_gate)
        {
            if (!s_kits.TryGetValue(cleanId, out RegisteredKit? existing) || existing == null) return false;
            s_kits[cleanId] = new RegisteredKit(
                existing.Id, existing.BiomesCsv, existing.Biomes,
                existing.MinRise, existing.MaxRise, existing.MaxPierHeight,
                existing.Weight, existing.Solver, existing.Source, pricer);
            s_warnedKits.Remove(cleanId);
            RefreshStateLocked();
            updated = true;
        }
        if (updated && !RoadNetworkGenerator.IsGenerating)
            StructurePlans.InvalidatePlans();
        return updated;
    }

    /// <summary>Unregisters a previously registered custom staircase kit by <paramref name="id"/>.</summary>
    public static bool UnregisterKit(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        bool removed;
        lock (s_gate)
        {
            string cleanId = id.Trim();
            s_warnedKits.Remove(cleanId);
            removed = s_kits.Remove(cleanId);
            if (removed) RefreshStateLocked();
        }
        if (removed && !RoadNetworkGenerator.IsGenerating)
            StructurePlans.InvalidatePlans();
        return removed;
    }

    /// <summary>Lists the IDs of all currently registered custom parametric staircase kits in sorted order.</summary>
    public static string[] ListKits()
    {
        RegisteredKit[] kits = SnapshotKits();
        if (kits.Length == 0) return Array.Empty<string>();
        var ids = new string[kits.Length];
        for (int i = 0; i < kits.Length; i++) ids[i] = kits[i].Id;
        return ids;
    }

    /// <summary>Whether at least one custom parametric staircase kit is registered (fast volatile check; zero overhead when none).</summary>
    public static bool HasAny
    {
        get
        {
            if (!s_pluginsDiscovered) EnsurePluginsDiscovered();
            return s_snapshot.Length > 0;
        }
    }

    /// <summary>Whether any registered staircase kit provides a routing price hook.</summary>
    internal static bool HasPricingHooks
    {
        get
        {
            if (!s_pluginsDiscovered) EnsurePluginsDiscovered();
            return s_hasPricingHooks;
        }
    }

    internal static RegisteredKit[] SnapshotKits()
    {
        if (!s_pluginsDiscovered) EnsurePluginsDiscovered();
        return s_snapshot;
    }

    internal static bool TryGetKit(string? id, out RegisteredKit? kit)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            kit = null;
            return false;
        }
        if (!s_pluginsDiscovered) EnsurePluginsDiscovered();
        lock (s_gate)
            return s_kits.TryGetValue(id!.Trim(), out kit);
    }

    private static void RefreshStateLocked()
    {
        RegisteredKit[] snapshot = s_kits.Count == 0
            ? Array.Empty<RegisteredKit>()
            : s_kits.Values.OrderBy(k => k.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        bool anyPricer = false;
        for (int i = 0; i < snapshot.Length; i++)
        {
            if (snapshot[i].Pricer != null) { anyPricer = true; break; }
        }
        s_snapshot = snapshot;
        s_hasPricingHooks = anyPricer;
    }

    private static bool RegisterKitInternal(
        string id,
        string biomesCsv,
        float minRise,
        float maxRise,
        float maxPierHeight,
        float weight,
        Func<float[], Func<float, float, float>, object[]> solver,
        Func<float[], float>? pricer,
        string source)
    {
        if (string.IsNullOrWhiteSpace(id) || solver == null) return false;
        if (!IsFinite(minRise) || !IsFinite(maxRise) || !IsFinite(maxPierHeight) || !IsFinite(weight))
            return false;
        if (weight <= 0f) return false;

        if (!TryParseBiomesCsv(biomesCsv, out Heightmap.Biome mask, out string? err))
        {
            WarnOnce(id, $"invalid biomes '{biomesCsv}': {err}");
            return false;
        }

        float clampedMinRise = Mathf.Clamp(minRise, MinRiseMeters, MaxRiseMeters);
        float clampedMaxRise = Mathf.Clamp(maxRise, clampedMinRise, MaxRiseMeters);
        float clampedMaxPier = ClampPierHeight(maxPierHeight);
        string cleanId = id.Trim();
        string cleanCsv = string.IsNullOrWhiteSpace(biomesCsv) ? "All" : biomesCsv.Trim();

        var kit = new RegisteredKit(cleanId, cleanCsv, mask, clampedMinRise, clampedMaxRise, clampedMaxPier, weight, solver, source, pricer);
        lock (s_gate)
        {
            s_kits[cleanId] = kit;
            s_warnedKits.Remove(cleanId);
            RefreshStateLocked();
        }
        if (!RoadNetworkGenerator.IsGenerating)
            StructurePlans.InvalidatePlans();
        return true;
    }

    // ---- Main-thread prefab snapshot & startup preparation ----

    /// <summary>
    /// Captures an immutable managed snapshot of live prefab names from <see cref="ZNetScene"/> on the main thread
    /// so <see cref="RoadParallel"/> worker threads never touch Unity's <see cref="ZNetScene.instance"/>.
    /// </summary>
    internal static void SnapshotLivePrefabs()
    {
        if (!AnyThreadLog.IsMainThread) return;
        ZNetScene? scene = ZNetScene.instance;
        if (scene == null)
        {
            s_livePrefabs = null;
            s_livePrefabsScene = null;
            return;
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (scene.m_namedPrefabs != null)
        {
            foreach (GameObject? prefab in scene.m_namedPrefabs.Values)
                if (prefab != null && !string.IsNullOrEmpty(prefab.name))
                    names.Add(prefab.name);
        }
        if (scene.m_prefabs != null)
        {
            for (int i = 0; i < scene.m_prefabs.Count; i++)
            {
                GameObject? prefab = scene.m_prefabs[i];
                if (prefab != null && !string.IsNullOrEmpty(prefab.name))
                    names.Add(prefab.name);
            }
        }
        s_livePrefabs = names;
        s_livePrefabsScene = scene;
    }

    /// <summary>
    /// Runs eager main-thread plugin discovery and snapshots live prefabs before road generation spawns worker threads.
    /// </summary>
    internal static void PrepareForGeneration()
    {
        EnsurePluginsDiscovered();
        SnapshotLivePrefabs();
    }

    // ---- Zero-dependency BepInEx plugin pull discovery ----

    /// <summary>
    /// Scans loaded BepInEx plugin assemblies for zero-dependency parametric staircase kit providers.
    /// Strictly bounded to BepInEx plugin assemblies and safe against <see cref="ReflectionTypeLoadException"/>.
    /// </summary>
    public static int DiscoverLoadedPluginKits()
    {
        lock (s_discoveryGate)
        {
            var assemblies = GetBepInExPluginAssemblies();
            int count = 0;
            for (int i = 0; i < assemblies.Count; i++)
                count += DiscoverFromAssembly(assemblies[i]);
            s_pluginsDiscovered = true;
            if (count > 0)
                ProceduralRoadsPlugin.ProceduralRoadsLogger?.LogInfo($"[STAIRS] Discovered {count} parametric staircase kit(s) from loaded plugins");
            return count;
        }
    }

    private static void EnsurePluginsDiscovered()
    {
        if (s_pluginsDiscovered) return;
        lock (s_discoveryGate)
        {
            if (s_pluginsDiscovered) return;
            var assemblies = GetBepInExPluginAssemblies(out bool hasChainloader);
            if (!hasChainloader)
            {
                // Offline tools & unit-test hosts have no BepInEx Chainloader; mark discovered once so HasAny stays a single volatile read.
                s_pluginsDiscovered = true;
                return;
            }
            bool hasScene = s_livePrefabs != null || (AnyThreadLog.IsMainThread && ZNetScene.instance != null);
            if (!hasScene && assemblies.Count == 0)
                return;
            int found = 0;
            for (int i = 0; i < assemblies.Count; i++)
                found += DiscoverFromAssembly(assemblies[i]);
            s_pluginsDiscovered = true;
            if (found > 0)
                ProceduralRoadsPlugin.ProceduralRoadsLogger?.LogInfo($"[STAIRS] Discovered {found} parametric staircase kit(s) from loaded plugins");
        }
    }

    private static List<Assembly> GetBepInExPluginAssemblies() => GetBepInExPluginAssemblies(out _);

    private static List<Assembly> GetBepInExPluginAssemblies(out bool hasChainloader)
    {
        var result = new List<Assembly>();
        hasChainloader = false;
        try
        {
            Type? chainloader = Type.GetType("BepInEx.Bootstrap.Chainloader, BepInEx", throwOnError: false);
            if (chainloader == null) return result;
            hasChainloader = true;
            PropertyInfo? prop = chainloader.GetProperty("PluginInfos", BindingFlags.Public | BindingFlags.Static);
            if (prop?.GetValue(null) is not IDictionary dict) return result;
            var seen = new HashSet<Assembly>();
            Assembly self = typeof(StairKitApi).Assembly;
            foreach (DictionaryEntry entry in dict)
            {
                object? info = entry.Value;
                if (info == null) continue;
                PropertyInfo? instProp = info.GetType().GetProperty("Instance", BindingFlags.Public | BindingFlags.Instance);
                object? plugin = instProp?.GetValue(info);
                Assembly? asm = plugin?.GetType().Assembly;
                if (asm != null && asm != self && seen.Add(asm))
                    result.Add(asm);
            }
        }
        catch
        {
            // Safe no-op in offline/unit-test environments without BepInEx Chainloader.
        }
        return result;
    }

    /// <summary>Scans a single assembly for zero-dependency parametric staircase kit types (used by plugin startup discovery, external stair packs, and unit tests).</summary>
    public static int DiscoverFromAssembly(Assembly assembly)
    {
        if (assembly == null) return 0;
        Type?[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types ?? Array.Empty<Type?>();
        }
        catch
        {
            return 0;
        }

        string source = "Plugin:" + (assembly.GetName().Name ?? "unknown");
        int registered = 0;
        for (int i = 0; i < types.Length; i++)
        {
            Type? type = types[i];
            if (type == null || type.IsInterface || type.IsGenericTypeDefinition) continue;
            if (!IsStairKitCandidate(type)) continue;
            if (TryRegisterDiscoveredType(type, source))
                registered++;
        }
        return registered;
    }

    private const BindingFlags DiscoveryMethodFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

    private static bool IsDescriptorMethod(MethodInfo m)
    {
        if (m.ReturnType != typeof(bool)) return false;
        ParameterInfo[] ps = m.GetParameters();
        return ps.Length == 6
            && ps[0].IsOut && ps[0].ParameterType == typeof(string).MakeByRefType()
            && ps[1].IsOut && ps[1].ParameterType == typeof(string).MakeByRefType()
            && ps[2].IsOut && ps[2].ParameterType == typeof(float).MakeByRefType()
            && ps[3].IsOut && ps[3].ParameterType == typeof(float).MakeByRefType()
            && ps[4].IsOut && ps[4].ParameterType == typeof(float).MakeByRefType()
            && ps[5].IsOut && ps[5].ParameterType == typeof(float).MakeByRefType();
    }

    private static bool IsSolverMethod(MethodInfo m)
    {
        if (m.ReturnType != typeof(bool)) return false;
        ParameterInfo[] ps = m.GetParameters();
        return ps.Length == 3
            && ps[0].ParameterType == typeof(float[])
            && ps[1].ParameterType == typeof(Func<float, float, float>)
            && ps[2].IsOut && ps[2].ParameterType == typeof(object[]).MakeByRefType();
    }

    private static bool IsPricerMethod(MethodInfo m)
    {
        if (m.ReturnType != typeof(bool)) return false;
        ParameterInfo[] ps = m.GetParameters();
        return ps.Length == 2
            && ps[0].ParameterType == typeof(float[])
            && ps[1].IsOut && ps[1].ParameterType == typeof(float).MakeByRefType();
    }

    private static MethodInfo? FindStaticMethod(MethodInfo[] methods, string name, Func<MethodInfo, bool> matches, out bool anyWithName)
    {
        anyWithName = false;
        for (int i = 0; i < methods.Length; i++)
        {
            MethodInfo m = methods[i];
            if (!string.Equals(m.Name, name, StringComparison.Ordinal)) continue;
            anyWithName = true;
            if (matches(m)) return m;
        }
        return null;
    }

    private static bool IsStairKitCandidate(Type type)
    {
        try
        {
            foreach (CustomAttributeData attr in type.GetCustomAttributesData())
            {
                string n = attr.AttributeType.Name;
                if (string.Equals(n, "ProceduralRoadsStairKitAttribute", StringComparison.Ordinal)
                    || string.Equals(n, "ProceduralRoadsStairKit", StringComparison.Ordinal))
                    return true;
            }
        }
        catch { }

        try
        {
            MethodInfo[] methods = type.GetMethods(DiscoveryMethodFlags);
            MethodInfo? desc = FindStaticMethod(methods, "TryDescribeStairKit", IsDescriptorMethod, out _);
            MethodInfo? solve = FindStaticMethod(methods, "TrySolveStairKit", IsSolverMethod, out _);
            return desc != null && solve != null;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryRegisterDiscoveredType(Type type, string source)
    {
        try
        {
            MethodInfo[] methods = type.GetMethods(DiscoveryMethodFlags);
            MethodInfo? desc = FindStaticMethod(methods, "TryDescribeStairKit", IsDescriptorMethod, out _);
            MethodInfo? trySolve = FindStaticMethod(methods, "TrySolveStairKit", IsSolverMethod, out _);
            if (desc == null || trySolve == null)
            {
                WarnOnce(type.FullName ?? type.Name, "marked as stair kit but missing valid static TryDescribeStairKit / TrySolveStairKit");
                return false;
            }

            object?[] invokeArgs = new object?[6];
            if (desc.Invoke(null, invokeArgs) is not true)
                return false;

            string id = invokeArgs[0] as string ?? "";
            string biomesCsv = invokeArgs[1] as string ?? "All";
            float minRise = invokeArgs[2] is float f0 ? f0 : MinRiseMeters;
            float maxRise = invokeArgs[3] is float f1 ? f1 : MaxRiseMeters;
            float maxPierHeight = invokeArgs[4] is float f2 ? f2 : WoodPierCeiling;
            float weight = invokeArgs[5] is float f3 ? f3 : 1f;
            if (string.IsNullOrWhiteSpace(id)) return false;

            Func<float[], Func<float, float, float>, object[]> solver = (ctx, ground) =>
            {
                object?[] callArgs = { ctx, ground, null };
                return trySolve.Invoke(null, callArgs) is true && callArgs[2] is object[] arr
                    ? arr
                    : Array.Empty<object>();
            };

            MethodInfo? tryPrice = FindStaticMethod(methods, "TryPriceStairKit", IsPricerMethod, out bool hasPricerName);
            Func<float[], float>? pricer = null;
            if (tryPrice != null)
            {
                pricer = ctx =>
                {
                    object?[] callArgs = { ctx, 1f };
                    return tryPrice.Invoke(null, callArgs) is true && callArgs[1] is float mult
                        ? mult
                        : float.NaN;
                };
            }
            else if (hasPricerName)
            {
                WarnOnce(id, $"incompatible TryPriceStairKit signature on {type.FullName}; ignoring pricer");
            }

            return RegisterKitInternal(id, biomesCsv, minRise, maxRise, maxPierHeight, weight, solver, pricer, source);
        }
        catch (Exception ex)
        {
            WarnOnce(type.FullName ?? type.Name, $"plugin discovery failed: {ex.Message}");
            return false;
        }
    }

    // ---- Zero-dependency helpers for parametric stair kits ----

    /// <summary>
    /// Returns whether <paramref name="prefab"/> has measured collider bounds AND a <see cref="SupportGraph"/> material
    /// in <see cref="BuriedPieces.DataOf"/> so it participates in Valheim support verification (<see cref="EvaluateSupport"/>).
    /// </summary>
    public static bool IsPrefabMeasured(string prefab) =>
        !string.IsNullOrWhiteSpace(prefab)
        && BuriedPieces.DataOf(prefab.Trim(), out BuriedPieces.Measured data)
        && data.Material.HasValue;

    /// <summary>
    /// Returns the measured unturned collider bounds of <paramref name="prefab"/> about its origin from
    /// <see cref="BuriedPieces.DataOf"/> as <c>float[6] { minX, minY, minZ, maxX, maxY, maxZ }</c>,
    /// or an empty <c>float[]</c> if the prefab is not in the measured table.
    /// </summary>
    public static float[] GetPrefabBounds(string prefab)
    {
        if (string.IsNullOrWhiteSpace(prefab) || !BuriedPieces.DataOf(prefab.Trim(), out BuriedPieces.Measured data))
            return Array.Empty<float>();
        return new[] { data.Min.x, data.Min.y, data.Min.z, data.Max.x, data.Max.y, data.Max.z };
    }

    /// <summary>
    /// Reconstructs an exact lossless 32-bit signed integer from two 16-bit unsigned halves stored in <c>float[] ctx</c>
    /// (such as <see cref="CtxRuinSeedLo"/>/<see cref="CtxRuinSeedHi"/> or <see cref="CtxWorldSeedLo"/>/<see cref="CtxWorldSeedHi"/>).
    /// </summary>
    public static int UnpackInt32(float lo, float hi)
    {
        if (!IsFinite(lo) || !IsFinite(hi)) return 0;
        uint loBits = (uint)Mathf.RoundToInt(lo) & 0xFFFFu;
        uint hiBits = (uint)Mathf.RoundToInt(hi) & 0xFFFFu;
        return unchecked((int)((hiBits << 16) | loBits));
    }

    /// <summary>
    /// Checks whether a piece placed in stair-local coordinates <c>(u, v, y, localYaw)</c> is wholly underground on the
    /// staircase's exact 1 m world heightmap lattice (<see cref="BuriedPieces.Buried"/>).
    /// </summary>
    public static bool IsPieceBuried(
        string prefab,
        float u,
        float v,
        float y,
        float localYaw,
        float[] ctx,
        Func<float, float, float> groundAtUV)
    {
        if (string.IsNullOrWhiteSpace(prefab) || groundAtUV == null
            || !IsFinite(u) || !IsFinite(v) || !IsFinite(y) || !IsFinite(localYaw))
            return false;
        ResolveStairFrame(ctx, out Vector2 origin, out Vector2 dir, out Vector2 right, out float headingYaw);
        Vector2 wp = origin + dir * u + right * v;
        float worldYaw = StairLayout.Wrap(headingYaw + localYaw);
        Func<int, int, float> vertices = MakeWorldVertexReader(origin, dir, right, groundAtUV);
        return BuriedPieces.Buried(prefab.Trim(), new Vector3(wp.x, y, wp.y), worldYaw, vertices);
    }

    /// <summary>
    /// Evaluates <see cref="SupportGraph"/> (<see cref="StairSupport.Holding(IReadOnlyList{StructurePiece}, Func{int, int, float})"/>)
    /// and optional <see cref="BuriedPieces.Omit"/> in the staircase's exact world coordinate frame and 1 m integer heightmap lattice.
    /// Returns per-piece support shares (<c>&gt;= 1.0</c> holds up, <c>&lt; 1.0</c> falls, <c>NaN</c> for pruned buried pieces
    /// or unmeasured prefabs), per-piece status codes (<see cref="SupportStatusHeld"/>..<see cref="SupportStatusInvalid"/>),
    /// and an exact <paramref name="error"/> message on decode/validation failure.
    /// </summary>
    public static float[] EvaluateSupport(
        object[] pieces,
        float[] ctx,
        Func<float, float, float> groundAtUV,
        out int[] statuses,
        out string? error,
        bool omitBuried = true)
    {
        if (ctx == null || ctx.Length <= CtxEndHeight)
        {
            statuses = Array.Empty<int>();
            error = "ctx array is null or too short";
            return Array.Empty<float>();
        }
        ResolveStairFrame(ctx, out Vector2 origin, out Vector2 dir, out Vector2 right, out float headingYaw);

        if (pieces == null)
        {
            statuses = Array.Empty<int>();
            error = "pieces array is null";
            return Array.Empty<float>();
        }
        if (pieces.Length == 0)
        {
            statuses = Array.Empty<int>();
            error = "pieces array is empty";
            return Array.Empty<float>();
        }
        if (groundAtUV == null)
        {
            statuses = Array.Empty<int>();
            error = "groundAtUV callback is null";
            return Array.Empty<float>();
        }
        if (pieces.Length > MaxCustomPieces)
        {
            statuses = Array.Empty<int>();
            error = $"piece count {pieces.Length} exceeds cap {MaxCustomPieces}";
            return Array.Empty<float>();
        }

        var decoded = new List<StructurePiece>(pieces.Length);
        var indexByPiece = new Dictionary<StructurePiece, int>(pieces.Length);
        statuses = new int[pieces.Length];

        for (int i = 0; i < pieces.Length; i++)
        {
            if (!TryBuildPiece(
                pieces[i], i, origin, dir, right, headingYaw,
                clampWeatheredHealth: true, checkPrefab: null, out StructurePiece? sp, out string? pieceErr))
            {
                statuses[i] = SupportStatusInvalid;
                error = pieceErr;
                return Array.Empty<float>();
            }
            decoded.Add(sp!);
            indexByPiece[sp!] = i;
            statuses[i] = SupportStatusUnmeasured;
        }

        Func<int, int, float> vertices = MakeWorldVertexReader(origin, dir, right, groundAtUV);
        var scores = new float[pieces.Length];
        for (int i = 0; i < scores.Length; i++) scores[i] = float.NaN;

        if (omitBuried)
        {
            List<StructurePiece> omitted = BuriedPieces.Omit(decoded, vertices, list => StairSupport.Holding(list, vertices));
            for (int i = 0; i < omitted.Count; i++)
            {
                if (indexByPiece.TryGetValue(omitted[i], out int origIdx))
                    statuses[origIdx] = SupportStatusBuriedPruned;
            }
        }

        List<ViaductSupport.Held> held = StairSupport.Holding(decoded, vertices);
        for (int i = 0; i < held.Count; i++)
        {
            ViaductSupport.Held h = held[i];
            if (!indexByPiece.TryGetValue(h.Piece, out int origIdx)) continue;
            if (h.Falls && h.ThroughUnread)
            {
                statuses[origIdx] = SupportStatusUnmeasured;
                continue;
            }
            scores[origIdx] = h.Share;
            statuses[origIdx] = h.Falls ? SupportStatusFalls : SupportStatusHeld;
        }

        error = null;
        return scores;
    }

    // ---- Integration with StairKit.Dress & StairStructures ----

    /// <summary>
    /// Attempts to dress <paramref name="run"/> using a registered custom staircase kit matching its biome, rise,
    /// pier-height budget, and optional pricer. Straight flights (with or without intermediate/top landings) are
    /// solved in their stair-local <c>(u, v, y)</c> frame and verified through <see cref="BuriedPieces.Omit"/> and
    /// <see cref="StairSupport.Holding(IReadOnlyList{StructurePiece}, Func{int, int, float})"/>; any failure falls
    /// through to the next matching custom kit or returns false so built-in <see cref="StairKit.Dress"/> runs unchanged.
    /// </summary>
    internal static bool TryDressRun(
        StairKit builtInKit,
        StairRun run,
        Func<float, float, float> natural,
        Func<int, int, float> finished,
        bool? weathered,
        IReadOnlyList<StructurePiece>? beside,
        Func<float, float, Heightmap.Biome>? biomeAt,
        out List<StructurePiece> customPieces)
    {
        customPieces = new List<StructurePiece>();
        if (run == null || run.Pieces.Count == 0) return false;

        RegisteredKit[] kits = SnapshotKits();
        if (kits.Length == 0) return false;

        if (!TryExtractStraightRun(run, builtInKit, beside, out StraightRunSpec spec))
            return false;

        float width = run.Width > 0f ? run.Width : StairWidth.TwoStairsMetres;
        Func<Vector2, float> groundAt = p => BuriedPieces.MeshHeight(p.x, p.y, finished);
        float maxGroundDrop = MeasureMaxGroundDrop(spec, groundAt);

        // Determine biome across walked pieces using RoadBiome.Leans (single biome owner).
        List<Vector2> walkedPts = new(run.Pieces.Count);
        for (int i = 0; i < run.Pieces.Count; i++)
        {
            StructurePiece p = run.Pieces[i];
            if (p.Walked) walkedPts.Add(new Vector2(p.Position.x, p.Position.z));
        }
        Heightmap.Biome dominantBiome = ResolveDominantBiome(walkedPts, spec.Origin + spec.Dir * (spec.RunLength * 0.5f), biomeAt);

        var matching = new List<RegisteredKit>();
        int pricerCount = 0;
        for (int i = 0; i < kits.Length; i++)
        {
            RegisteredKit k = kits[i];
            if (spec.TotalRise < k.MinRise - 0.01f || spec.TotalRise > k.MaxRise + 0.01f) continue;
            if (maxGroundDrop > k.MaxPierHeight + 0.01f) continue;
            if (biomeAt != null && walkedPts.Count > 0)
            {
                if (!RoadBiome.Leans(walkedPts, biomeAt, b => (k.Biomes & b) != 0)) continue;
            }
            else if ((k.Biomes & dominantBiome) == 0)
            {
                continue;
            }
            matching.Add(k);
            if (k.Pricer != null) pricerCount++;
        }
        if (matching.Count == 0) return false;

        bool wearOn = weathered ?? StructureWear.Enabled(RoadRules.OfNetwork);
        int worldSeed = WorldGenerator.instance != null ? WorldGenerator.instance.GetSeed() : 0;
        int ruinSeed = ComputeRunSeed(run.From, run.To);

        float[]? baseCtx = null;
        if (pricerCount > 0)
        {
            baseCtx = BuildRunContext(spec, width, dominantBiome, wearOn, ruinSeed, worldSeed,
                maxPierHeight: 0f, maxGroundDrop, run.KeepsLocationRocks, baseRoutingPrice: 0f);
        }

        var accepted = new List<RegisteredKit>(matching.Count);
        for (int i = 0; i < matching.Count; i++)
        {
            RegisteredKit k = matching[i];
            if (k.Pricer != null && baseCtx != null)
            {
                float[] pricerCtx = pricerCount > 1 ? (float[])baseCtx.Clone() : baseCtx;
                pricerCtx[CtxMaxPierHeight] = k.MaxPierHeight;
                if (!TryEvaluatePricer(k, pricerCtx, out _)) continue;
            }
            accepted.Add(k);
        }
        if (accepted.Count == 0) return false;

        List<RegisteredKit> ordered = WeightedOrder(ruinSeed, accepted);
        for (int i = 0; i < ordered.Count; i++)
        {
            RegisteredKit kit = ordered[i];
            float[] ctx = BuildRunContext(spec, width, dominantBiome, wearOn, ruinSeed, worldSeed,
                kit.MaxPierHeight, maxGroundDrop, run.KeepsLocationRocks, baseRoutingPrice: 0f);
            List<StructurePiece> pieces = SolveOnGround(
                kit, ctx, spec.Origin, spec.Dir, spec.Right, spec.HeadingYaw,
                groundAt, finished, wearOn, out _, prefabExists: null, runBuriedOmit: true);
            if (pieces.Count == 0) continue;
            if (!PiecesHold(pieces, finished)) continue;

            customPieces = pieces;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Computes the optional routing price multiplier for a staircase described by <paramref name="ctx"/>.
    /// Returns <c>1.0f</c> immediately whenever no custom kit with a pricer is registered.
    /// </summary>
    internal static float RoutingPriceMultiplier(float[] ctx, Heightmap.Biome biome)
    {
        if (!HasPricingHooks || ctx == null || ctx.Length < CtxLength) return 1f;
        RegisteredKit[] kits = SnapshotKits();
        float totalRise = ctx[CtxTotalRise];
        float maxDrop = ctx[CtxMaxGroundDrop];
        var pool = new List<(RegisteredKit Kit, float Mult)>();
        for (int i = 0; i < kits.Length; i++)
        {
            RegisteredKit k = kits[i];
            if (k.Pricer == null) continue;
            if (totalRise < k.MinRise - 0.01f || totalRise > k.MaxRise + 0.01f) continue;
            if (maxDrop > k.MaxPierHeight + 0.01f) continue;
            if ((k.Biomes & biome) == 0) continue;
            float[] copy = (float[])ctx.Clone();
            copy[CtxMaxPierHeight] = k.MaxPierHeight;
            if (TryEvaluatePricer(k, copy, out float mult))
                pool.Add((k, mult));
        }
        if (pool.Count == 0) return 1f;
        int seed = UnpackInt32(ctx[CtxRuinSeedLo], ctx[CtxRuinSeedHi]);
        var ordered = WeightedOrder(seed, pool, item => item.Kit.Weight);
        return ordered[0].Mult;
    }

    /// <summary>Pure-ground solve core shared by live <see cref="TryDressRun"/>, offline validation, and preview spawning.</summary>
    internal static List<StructurePiece> SolveOnGround(
        RegisteredKit kit,
        float[] ctx,
        Vector2 origin,
        Vector2 dir,
        Vector2 right,
        float headingYaw,
        Func<Vector2, float> groundAtWorld,
        Func<int, int, float> vertices,
        bool weathered,
        out string? error,
        Func<string, bool>? prefabExists = null,
        bool runBuriedOmit = true)
    {
        error = null;
        var empty = new List<StructurePiece>();
        if (kit == null || ctx == null || ctx.Length < CtxLength || groundAtWorld == null || vertices == null)
        {
            error = "invalid arguments";
            return empty;
        }

        Func<float, float, float> groundAtUV = (u, v) =>
        {
            if (!IsFinite(u) || !IsFinite(v)) return float.NaN;
            return groundAtWorld(origin + dir * u + right * v);
        };

        object[]? rawPieces;
        try
        {
            rawPieces = kit.Solver(ctx, groundAtUV);
        }
        catch (Exception ex)
        {
            error = $"solver threw {ex.GetType().Name}: {ex.Message}";
            WarnOnce(kit.Id, error);
            return empty;
        }

        if (rawPieces == null || rawPieces.Length == 0)
        {
            error = "solver returned no pieces";
            return empty;
        }
        if (rawPieces.Length > MaxCustomPieces)
        {
            error = $"piece count {rawPieces.Length} exceeds cap {MaxCustomPieces}";
            WarnOnce(kit.Id, error);
            return empty;
        }

        Func<string, bool>? checkPrefab = prefabExists ?? LivePrefabChecker();
        var pieces = new List<StructurePiece>(rawPieces.Length);

        for (int i = 0; i < rawPieces.Length; i++)
        {
            if (!TryBuildPiece(
                rawPieces[i], i, origin, dir, right, headingYaw,
                clampWeatheredHealth: weathered, checkPrefab: checkPrefab, out StructurePiece? sp, out string? pieceErr))
            {
                error = pieceErr;
                WarnOnce(kit.Id, error!);
                return empty;
            }
            pieces.Add(sp!);
        }

        if (runBuriedOmit && pieces.Count > 0)
            BuriedPieces.Omit(pieces, vertices, list => StairSupport.Holding(list, vertices));

        return pieces;
    }

    /// <summary>Builds a complete <c>float[CtxLength]</c> solver context for a straight staircase flight (used by live dressing, validator, and preview).</summary>
    internal static float[] BuildContext(
        float runLength,
        float totalRise,
        int stepCount,
        float stepRun,
        float stepRise,
        float deckWidth,
        float startHeight,
        float endHeight,
        Heightmap.Biome biome,
        bool weathered,
        int ruinSeed,
        int worldSeed,
        bool nearConnectsToBridge,
        bool farConnectsToBridge,
        float maxPierHeight,
        bool hasLanding,
        int landingStartStep,
        float landingLength,
        bool hasTopLanding,
        float topLandingLength,
        Vector2 origin,
        float headingYaw,
        float maxGroundDrop,
        bool atLocation = false,
        float baseRoutingPrice = 0f)
    {
        var ctx = new float[CtxLength];
        ctx[CtxRunLength] = runLength;
        ctx[CtxTotalRise] = totalRise;
        ctx[CtxStepCount] = stepCount;
        ctx[CtxStepRun] = stepRun;
        ctx[CtxStepRise] = stepRise;
        ctx[CtxDeckWidth] = deckWidth;
        ctx[CtxStartHeight] = startHeight;
        ctx[CtxEndHeight] = endHeight;
        ctx[CtxBiomeMask] = (int)biome;
        ctx[CtxWeathered] = weathered ? 1f : 0f;
        ctx[CtxRuinSeedLo] = (uint)ruinSeed & 0xFFFFu;
        ctx[CtxRuinSeedHi] = ((uint)ruinSeed >> 16) & 0xFFFFu;
        ctx[CtxWorldSeedLo] = (uint)worldSeed & 0xFFFFu;
        ctx[CtxWorldSeedHi] = ((uint)worldSeed >> 16) & 0xFFFFu;
        ctx[CtxNearConnectsToBridge] = nearConnectsToBridge ? 1f : 0f;
        ctx[CtxFarConnectsToBridge] = farConnectsToBridge ? 1f : 0f;
        ctx[CtxMaxPierHeight] = maxPierHeight;
        ctx[CtxHasLanding] = hasLanding ? 1f : 0f;
        ctx[CtxLandingStartStep] = hasLanding ? landingStartStep : -1f;
        ctx[CtxLandingLength] = hasLanding ? landingLength : 0f;
        ctx[CtxHasTopLanding] = hasTopLanding ? 1f : 0f;
        ctx[CtxTopLandingLength] = hasTopLanding ? topLandingLength : 0f;
        ctx[CtxOriginX] = origin.x;
        ctx[CtxOriginZ] = origin.y;
        ctx[CtxHeadingYaw] = StairLayout.Wrap(headingYaw);
        ctx[CtxMaxGroundDrop] = maxGroundDrop;
        ctx[CtxAtLocation] = atLocation ? 1f : 0f;
        ctx[CtxBaseRoutingPrice] = baseRoutingPrice;
        return ctx;
    }

    // ---- Straight-run extraction from StairRun ----

    private readonly struct StraightRunSpec
    {
        public readonly Vector2 Origin;
        public readonly Vector2 Dir;
        public readonly Vector2 Right;
        public readonly float HeadingYaw;
        public readonly float RunLength;
        public readonly float TotalRise;
        public readonly int StepCount;
        public readonly float StartHeight;
        public readonly float EndHeight;
        public readonly bool NearConnectsToBridge;
        public readonly bool FarConnectsToBridge;
        public readonly bool HasLanding;
        public readonly int LandingStartStep;
        public readonly float LandingLength;
        public readonly bool HasTopLanding;
        public readonly float TopLandingLength;

        public StraightRunSpec(
            Vector2 origin, Vector2 dir, Vector2 right, float headingYaw,
            float runLength, float totalRise, int stepCount, float startHeight, float endHeight,
            bool nearConnectsToBridge, bool farConnectsToBridge,
            bool hasLanding, int landingStartStep, float landingLength,
            bool hasTopLanding, float topLandingLength)
        {
            Origin = origin; Dir = dir; Right = right; HeadingYaw = headingYaw;
            RunLength = runLength; TotalRise = totalRise; StepCount = stepCount;
            StartHeight = startHeight; EndHeight = endHeight;
            NearConnectsToBridge = nearConnectsToBridge; FarConnectsToBridge = farConnectsToBridge;
            HasLanding = hasLanding; LandingStartStep = landingStartStep; LandingLength = landingLength;
            HasTopLanding = hasTopLanding; TopLandingLength = topLandingLength;
        }
    }

    private static bool TryExtractStraightRun(StairRun run, StairKit kit, IReadOnlyList<StructurePiece>? beside, out StraightRunSpec spec)
    {
        spec = default;
        var walked = new List<StairSupport.Walk>();
        for (int i = 0; i < run.Pieces.Count; i++)
        {
            StructurePiece p = run.Pieces[i];
            if (!p.Walked) continue;
            if (p.Kind == StructurePieceKind.StairFiller) return false; // Turn wedges belong to turning layouts.
            if (StairSupport.WalkOf(p, kit) is StairSupport.Walk w)
                walked.Add(w);
        }
        if (walked.Count == 0) return false;

        // Every walked piece in a straight run shares one climb heading.
        float headingYaw = float.NaN;
        int stairPieceCount = 0;
        for (int i = 0; i < walked.Count; i++)
        {
            if (walked[i].Stair)
            {
                stairPieceCount++;
                if (float.IsNaN(headingYaw)) headingYaw = walked[i].Heading;
                else if (Mathf.Abs(Mathf.DeltaAngle(headingYaw, walked[i].Heading)) > 1f) return false;
            }
        }
        if (stairPieceCount == 0 || float.IsNaN(headingYaw)) return false;

        for (int i = 0; i < walked.Count; i++)
        {
            if (!walked[i].Stair && Mathf.Abs(Mathf.DeltaAngle(headingYaw, walked[i].Heading)) > 1f
                && Mathf.Abs(Mathf.DeltaAngle(headingYaw + 180f, walked[i].Heading)) > 1f)
                return false;
        }

        Vector2 dir = StairLayout.Forward(headingYaw);
        Vector2 right = StairLayout.Right(headingYaw);

        float minU = float.PositiveInfinity, maxU = float.NegativeInfinity;
        float minH = float.PositiveInfinity, maxH = float.NegativeInfinity;
        float sumV = 0f;
        int vCount = 0;
        for (int i = 0; i < walked.Count; i++)
        {
            StairSupport.Walk w = walked[i];
            float u0 = Vector2.Dot(w.Back, dir);
            float u1 = u0 + w.Depth;
            if (u0 < minU) minU = u0;
            if (u1 > maxU) maxU = u1;
            sumV += Vector2.Dot(w.Back, right);
            vCount++;
            float lowY = w.Stair ? w.Underside : w.Surface(0f, kit);
            float highY = w.Stair ? w.Underside + StairLayout.PieceRise : w.Surface(0f, kit);
            if (lowY < minH) minH = lowY;
            if (highY > maxH) maxH = highY;
        }

        float centreV = sumV / vCount;
        Vector2 origin = dir * minU + right * centreV;
        float runLength = maxU - minU;
        float totalRise = maxH - minH;
        if (runLength < StairLayout.PieceRun * 0.5f || totalRise < StairLayout.StairFitsFrom) return false;

        // Group walked rows by quantized u along the climb to identify step count, mid-landing, and top landing.
        var rows = new SortedDictionary<int, (bool isStair, float depth)>();
        for (int i = 0; i < walked.Count; i++)
        {
            StairSupport.Walk w = walked[i];
            float u = Vector2.Dot(w.Back - origin, dir);
            int key = Mathf.RoundToInt(u * 4f);
            if (!rows.TryGetValue(key, out var existing) || w.Stair)
                rows[key] = (w.Stair, w.Depth);
        }

        int stepCount = 0;
        bool hasLanding = false;
        int landingStartStep = -1;
        float landingLength = 0f;
        bool hasTopLanding = false;
        float topLandingLength = 0f;

        var orderedRows = rows.Values.ToList();
        int lastStairRow = -1;
        for (int i = 0; i < orderedRows.Count; i++)
            if (orderedRows[i].isStair) lastStairRow = i;

        for (int i = 0; i < orderedRows.Count; i++)
        {
            if (orderedRows[i].isStair)
            {
                stepCount++;
            }
            else if (i > lastStairRow)
            {
                hasTopLanding = true;
                topLandingLength += orderedRows[i].depth;
            }
            else if (stepCount > 0)
            {
                if (!hasLanding)
                {
                    hasLanding = true;
                    landingStartStep = stepCount;
                }
                landingLength += orderedRows[i].depth;
            }
        }
        if (stepCount <= 0) return false;

        bool farDeck = (run.DeckTop ?? StairStructures.DeckTopOf(run)).HasValue;
        bool nearBeside = false, farBeside = farDeck;
        Vector2 topEdge = origin + dir * runLength;
        if (beside != null && beside.Count > 0)
        {
            for (int i = 0; i < beside.Count; i++)
            {
                Vector2 bp = new(beside[i].Position.x, beside[i].Position.z);
                if (Vector2.Distance(bp, origin) <= StairLayout.PieceRun * 1.5f) nearBeside = true;
                if (Vector2.Distance(bp, topEdge) <= StairLayout.PieceRun * 1.5f) farBeside = true;
            }
        }

        spec = new StraightRunSpec(
            origin, dir, right, headingYaw,
            runLength, totalRise, stepCount, minH, maxH,
            nearBeside, farBeside,
            hasLanding, landingStartStep, landingLength,
            hasTopLanding, topLandingLength);
        return true;
    }

    private static float[] BuildRunContext(
        in StraightRunSpec spec,
        float width,
        Heightmap.Biome biome,
        bool weathered,
        int ruinSeed,
        int worldSeed,
        float maxPierHeight,
        float maxGroundDrop,
        bool atLocation,
        float baseRoutingPrice) =>
        BuildContext(
            spec.RunLength, spec.TotalRise, spec.StepCount,
            StairLayout.PieceRun, StairLayout.PieceRise, width,
            spec.StartHeight, spec.EndHeight, biome, weathered, ruinSeed, worldSeed,
            spec.NearConnectsToBridge, spec.FarConnectsToBridge, maxPierHeight,
            spec.HasLanding, spec.LandingStartStep, spec.LandingLength,
            spec.HasTopLanding, spec.TopLandingLength,
            spec.Origin, spec.HeadingYaw, maxGroundDrop, atLocation, baseRoutingPrice);

    private static Heightmap.Biome ResolveDominantBiome(List<Vector2> walkedPts, Vector2 fallbackMid, Func<float, float, Heightmap.Biome>? biomeAt)
    {
        if (biomeAt == null) return Heightmap.Biome.Meadows;
        if (walkedPts.Count == 0) return biomeAt(fallbackMid.x, fallbackMid.y);
        var counts = new Dictionary<Heightmap.Biome, int>();
        Heightmap.Biome best = Heightmap.Biome.Meadows;
        int bestCount = 0;
        for (int i = 0; i < walkedPts.Count; i++)
        {
            Heightmap.Biome b = biomeAt(walkedPts[i].x, walkedPts[i].y);
            int c = counts.TryGetValue(b, out int prev) ? prev + 1 : 1;
            counts[b] = c;
            if (c > bestCount) { bestCount = c; best = b; }
        }
        return best;
    }

    private static float MeasureMaxGroundDrop(in StraightRunSpec spec, Func<Vector2, float> groundAt)
    {
        float maxDrop = 0f;
        int samples = Mathf.Max(4, Mathf.CeilToInt(spec.RunLength / StairLayout.PieceRun));
        for (int i = 0; i <= samples; i++)
        {
            float t = i / (float)samples;
            float u = spec.RunLength * t;
            float surfaceY = Mathf.Lerp(spec.StartHeight, spec.EndHeight, t);
            float g = groundAt(spec.Origin + spec.Dir * u);
            if (!float.IsNaN(g))
            {
                float drop = surfaceY - g;
                if (drop > maxDrop) maxDrop = drop;
            }
        }
        return maxDrop;
    }

    internal static bool PiecesHold(List<StructurePiece> pieces, Func<int, int, float> vertices)
    {
        if (pieces.Count == 0) return false;
        if (StructureGround.FirstOnUnknownGround(pieces, vertices) != null)
            return true;
        List<ViaductSupport.Held> held = StairSupport.Holding(pieces, vertices);
        for (int i = 0; i < held.Count; i++)
            if (held[i].Falls && !held[i].ThroughUnread) return false;
        return true;
    }

    // ---- Piece decode, validation & stair-local -> world transform ----

    private static void ResolveStairFrame(float[]? ctx, out Vector2 origin, out Vector2 dir, out Vector2 right, out float headingYaw)
    {
        if (ctx != null && ctx.Length > CtxHeadingYaw
            && IsFinite(ctx[CtxOriginX]) && IsFinite(ctx[CtxOriginZ]) && IsFinite(ctx[CtxHeadingYaw]))
        {
            origin = new Vector2(ctx[CtxOriginX], ctx[CtxOriginZ]);
            headingYaw = StairLayout.Wrap(ctx[CtxHeadingYaw]);
            dir = StairLayout.Forward(headingYaw);
            right = StairLayout.Right(headingYaw);
            return;
        }
        origin = new Vector2(0f, 0f);
        headingYaw = 0f;
        dir = StairLayout.Forward(0f);
        right = StairLayout.Right(0f);
    }

    private static Func<int, int, float> MakeWorldVertexReader(Vector2 origin, Vector2 dir, Vector2 right, Func<float, float, float> groundAtUV) =>
        (x, z) =>
        {
            float dx = x - origin.x;
            float dz = z - origin.y;
            float u = dx * dir.x + dz * dir.y;
            float v = dx * right.x + dz * right.y;
            return groundAtUV(u, v);
        };

    private static bool TryBuildPiece(
        object? raw,
        int index,
        Vector2 origin,
        Vector2 dir,
        Vector2 right,
        float headingYaw,
        bool clampWeatheredHealth,
        Func<string, bool>? checkPrefab,
        out StructurePiece? piece,
        out string? error)
    {
        piece = null;
        if (!TryDecodePiece(raw, out string prefab, out float u, out float v, out float y,
            out float localYaw, out float localPitch, out float localRoll, out byte role, out float health,
            out float scale, out string? decodeErr))
        {
            error = $"piece[{index}]: {decodeErr}";
            return false;
        }
        if (string.IsNullOrWhiteSpace(prefab))
        {
            error = $"piece[{index}]: empty prefab name";
            return false;
        }
        if (checkPrefab != null && !checkPrefab(prefab))
        {
            error = $"piece[{index}]: missing prefab '{prefab}'";
            return false;
        }
        if (!IsFinite(u) || !IsFinite(v) || !IsFinite(y)
            || !IsFinite(localYaw) || !IsFinite(localPitch) || !IsFinite(localRoll) || !IsFinite(health) || !IsFinite(scale))
        {
            error = $"piece[{index}]: non-finite coordinate, rotation, health, or scale on '{prefab}'";
            return false;
        }
        if (Mathf.Abs(u) > MaxRiseMeters * 4f || Mathf.Abs(v) > MaxRiseMeters * 2f || Mathf.Abs(y) > 10000f)
        {
            error = FormattableString.Invariant($"piece[{index}]: out-of-range coordinates ({u:F1}, {v:F1}, {y:F1}) on '{prefab}'");
            return false;
        }
        if (Mathf.Abs(scale - 1f) > 1e-4f)
        {
            error = FormattableString.Invariant($"piece[{index}]: non-unit scale ({scale:F2}) is not supported on staircase piece '{prefab}'");
            return false;
        }

        Vector2 wp2 = origin + dir * u + right * v;
        StructurePieceKind kind = MapRole(role, prefab, out bool isRailing);
        piece = new StructurePiece
        {
            Kind = kind,
            Prefab = prefab,
            Position = new Vector3(wp2.x, y, wp2.y),
            YawDegrees = StairLayout.Wrap(headingYaw + localYaw),
            PitchDegrees = localPitch,
            RollDegrees = localRoll,
            HealthFraction = clampWeatheredHealth ? Mathf.Clamp(health, 0.05f, 1f) : 1f,
            Railing = isRailing,
            Scale = 1f,
        };
        error = null;
        return true;
    }

    private static bool TryDecodePiece(
        object? item,
        out string prefab,
        out float u, out float v, out float y,
        out float yaw, out float pitch, out float roll,
        out byte role,
        out float health,
        out float scale,
        out string? error)
    {
        prefab = "";
        u = v = y = yaw = pitch = roll = 0f;
        role = RoleAuto;
        health = 1f;
        scale = 1f;
        error = null;

        if (item == null) { error = "null piece record"; return false; }

        if (item is object?[] arr)
            return TryDecodeIndexed(arr, null, arr.Length, "object[]", out prefab, out u, out v, out y, out yaw, out pitch, out roll, out role, out health, out scale, out error);

        if (item is ITuple tuple)
            return TryDecodeIndexed(null, tuple, tuple.Length, "tuple", out prefab, out u, out v, out y, out yaw, out pitch, out roll, out role, out health, out scale, out error);

        if (item is string line)
        {
            string[] parts = line.Split(';');
            if (parts.Length < 4 || parts.Length > 10)
            { error = $"string piece has {parts.Length} fields (expected 4..10)"; return false; }
            prefab = parts[0].Trim();
            if (!TryParseF(parts[1], out u) || !TryParseF(parts[2], out v) || !TryParseF(parts[3], out y))
            { error = "invalid u/v/y in string piece"; return false; }
            if (parts.Length > 4 && parts[4].Trim().Length > 0 && !TryParseF(parts[4], out yaw)) { error = "invalid localYaw"; return false; }
            if (parts.Length > 5 && parts[5].Trim().Length > 0 && !TryParseF(parts[5], out pitch)) { error = "invalid localPitch"; return false; }
            if (parts.Length > 6 && parts[6].Trim().Length > 0 && !TryParseF(parts[6], out roll)) { error = "invalid localRoll"; return false; }
            if (parts.Length > 7 && parts[7].Trim().Length > 0 && !byte.TryParse(parts[7].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out role))
            { error = "invalid role"; return false; }
            if (parts.Length > 8 && parts[8].Trim().Length > 0 && !TryParseF(parts[8], out health)) { error = "invalid health"; return false; }
            if (parts.Length == 10 && parts[9].Trim().Length > 0 && !TryParseF(parts[9], out scale)) { error = "invalid scale"; return false; }
            return true;
        }

        error = $"unsupported piece record type '{item.GetType().Name}'";
        return false;
    }

    private static bool TryDecodeIndexed(
        object?[]? arr,
        ITuple? tuple,
        int len,
        string kindName,
        out string prefab,
        out float u, out float v, out float y,
        out float yaw, out float pitch, out float roll,
        out byte role,
        out float health,
        out float scale,
        out string? error)
    {
        prefab = "";
        u = v = y = yaw = pitch = roll = 0f;
        role = RoleAuto;
        health = 1f;
        scale = 1f;
        error = null;

        if (len < 4 || len > 10)
        { error = $"{kindName} length {len} (expected 4..10)"; return false; }

        object? At(int idx) => arr != null ? arr[idx] : tuple![idx];
        if (At(0) is not string p) { error = $"{kindName}[0] must be prefab string"; return false; }
        prefab = p.Trim();
        if (!TryToFloat(At(1), out u) || !TryToFloat(At(2), out v) || !TryToFloat(At(3), out y))
        { error = $"invalid u/v/y in {kindName}"; return false; }
        if (len > 4 && !TryToFloat(At(4), out yaw)) { error = $"invalid localYaw in {kindName}"; return false; }
        if (len > 5 && !TryToFloat(At(5), out pitch)) { error = $"invalid localPitch in {kindName}"; return false; }
        if (len > 6 && !TryToFloat(At(6), out roll)) { error = $"invalid localRoll in {kindName}"; return false; }
        if (len > 7 && !TryToByte(At(7), out role)) { error = $"invalid role in {kindName}"; return false; }
        if (len > 8 && !TryToFloat(At(8), out health)) { error = $"invalid health in {kindName}"; return false; }
        if (len == 10 && !TryToFloat(At(9), out scale)) { error = $"invalid scale in {kindName}"; return false; }
        return true;
    }

    private static StructurePieceKind MapRole(byte role, string prefab, out bool isRailing)
    {
        isRailing = false;
        switch (role)
        {
            case RoleStep: return StructurePieceKind.StairStep;
            case RoleLanding: return StructurePieceKind.StairFloor;
            case RoleFiller: return StructurePieceKind.StairFiller;
            case RoleSupport: return StructurePieceKind.StairSupport;
            case RoleRail: isRailing = true; return StructurePieceKind.Beam;
            case RoleRailingPost: isRailing = true; return StructurePieceKind.Post;
            case RoleParapet: isRailing = true; return StructurePieceKind.Beam;
            case RoleParapetSupport: isRailing = false; return StructurePieceKind.Beam;
            case RoleFlair: return StructurePieceKind.Flair;
            case RoleDebris: return StructurePieceKind.Debris;
            default:
                string lower = prefab.ToLowerInvariant();
                if (lower.Contains("stair")) return StructurePieceKind.StairStep;
                if (lower.Contains("floor") || lower.Contains("dvergrprops_wood_beam")) return StructurePieceKind.StairFloor;
                if (lower.Contains("torch") || lower.Contains("lantern") || lower.Contains("banner")
                    || lower.Contains("brazier") || lower.Contains("demister") || lower.Contains("vine") || lower.Contains("shield"))
                    return StructurePieceKind.Flair;
                if (lower.Contains("beam_26") || lower.Contains("roof_top") || lower.Contains("blackmarble_base_1"))
                {
                    isRailing = true;
                    return StructurePieceKind.Beam;
                }
                return StructurePieceKind.StairSupport;
        }
    }

    // ---- Shared utilities ----

    internal static bool TryParseBiomesCsv(string? csv, out Heightmap.Biome mask, out string? error)
    {
        if (string.IsNullOrWhiteSpace(csv))
        {
            mask = RoadBiome.AllLandBiomes;
            error = null;
            return true;
        }
        mask = Heightmap.Biome.None;
        error = null;
        bool any = false;
        string[] tokens = csv!.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; i++)
        {
            string trimmed = tokens[i].Trim();
            if (trimmed.Length == 0) continue;
            any = true;
            if (!RoadBiome.TryParseName(trimmed, out Heightmap.Biome b))
            {
                error = $"unknown biome '{tokens[i]}'";
                return false;
            }
            mask |= b;
        }
        if (!any)
        {
            error = "biomes list is empty";
            return false;
        }
        return true;
    }

    private static bool TryEvaluatePricer(RegisteredKit kit, float[] ctx, out float multiplier)
    {
        if (kit.Pricer == null) { multiplier = 1f; return true; }
        try
        {
            float m = kit.Pricer(ctx);
            if (!IsFinite(m) || m <= 0f)
            {
                multiplier = 0f;
                return false;
            }
            multiplier = Mathf.Clamp(m, MinRoutingPriceMultiplier, MaxRoutingPriceMultiplier);
            return true;
        }
        catch (Exception ex)
        {
            WarnOnce(kit.Id, $"pricer threw {ex.GetType().Name}: {ex.Message}");
            multiplier = 0f;
            return false;
        }
    }

    private static List<RegisteredKit> WeightedOrder(int seed, IReadOnlyList<RegisteredKit> items) =>
        WeightedOrder(seed, items, k => k.Weight);

    private static List<T> WeightedOrder<T>(int seed, IReadOnlyList<T> items, Func<T, float> weightOf)
    {
        var ordered = new List<T>(items.Count);
        if (items.Count == 0) return ordered;
        if (items.Count == 1) { ordered.Add(items[0]); return ordered; }

        var remaining = new List<T>(items);
        uint state = unchecked((uint)seed ^ 0x57A12001u);
        for (int step = 0; remaining.Count > 1; step++)
        {
            state = Mix(state, unchecked((uint)step + 1u));
            float roll = (state >> 8) / 16777216f;
            float total = 0f;
            for (int i = 0; i < remaining.Count; i++)
                total += Mathf.Max(0f, weightOf(remaining[i]));

            int chosenIdx;
            if (total <= 0f)
            {
                chosenIdx = (int)(roll * remaining.Count);
                if (chosenIdx >= remaining.Count) chosenIdx = remaining.Count - 1;
            }
            else
            {
                float target = roll * total;
                float accum = 0f;
                chosenIdx = remaining.Count - 1;
                for (int i = 0; i < remaining.Count; i++)
                {
                    accum += Mathf.Max(0f, weightOf(remaining[i]));
                    if (target < accum) { chosenIdx = i; break; }
                }
            }
            ordered.Add(remaining[chosenIdx]);
            remaining.RemoveAt(chosenIdx);
        }
        ordered.Add(remaining[0]);
        return ordered;
    }

    internal static int ComputeRunSeed(Vector2 from, Vector2 to)
    {
        uint h = 0x5EEDu;
        h = Mix(h, unchecked((uint)Mathf.RoundToInt(from.x * 100f)));
        h = Mix(h, unchecked((uint)Mathf.RoundToInt(from.y * 100f)));
        h = Mix(h, unchecked((uint)Mathf.RoundToInt(to.x * 100f)));
        h = Mix(h, unchecked((uint)Mathf.RoundToInt(to.y * 100f)));
        return unchecked((int)h);
    }

    private static uint Mix(uint h, uint v)
    {
        unchecked
        {
            h ^= v + 0x9E3779B9u + (h << 6) + (h >> 2);
            h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
            return h;
        }
    }

    internal static Func<string, bool>? LivePrefabChecker()
    {
#if ROADS_TESTS
        if (PrefabExistsForTests != null) return PrefabExistsForTests;
#endif
        HashSet<string>? snapshot = s_livePrefabs;
        if (AnyThreadLog.IsMainThread)
        {
            ZNetScene? scene = ZNetScene.instance;
            if (scene == null)
            {
                if (snapshot != null)
                {
                    s_livePrefabs = null;
                    s_livePrefabsScene = null;
                }
                return null;
            }
            if (snapshot == null || !ReferenceEquals(s_livePrefabsScene, scene))
            {
                SnapshotLivePrefabs();
                snapshot = s_livePrefabs;
            }
        }
        return snapshot != null ? snapshot.Contains : null;
    }

    private static void WarnOnce(string id, string message)
    {
        lock (s_gate)
        {
            if (!s_warnedKits.Add(id)) return;
        }
        ProceduralRoadsPlugin.ProceduralRoadsLogger?.LogWarning($"[STAIRS] Custom stair kit '{id}': {message}");
    }

    private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    private static bool TryParseF(string s, out float value) =>
        float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && IsFinite(value);

    private static bool TryToFloat(object? o, out float value)
    {
        switch (o)
        {
            case float f: value = f; return IsFinite(f);
            case double d: value = (float)d; return IsFinite(value);
            case int i: value = i; return true;
            case long l: value = l; return true;
            case byte b: value = b; return true;
            case string s: return TryParseF(s, out value);
            default: value = 0f; return false;
        }
    }

    private static bool TryToByte(object? o, out byte value)
    {
        switch (o)
        {
            case byte b: value = b; return true;
            case int i when i >= 0 && i <= 255: value = (byte)i; return true;
            case long l when l >= 0 && l <= 255: value = (byte)l; return true;
            case float f when IsFinite(f) && f >= 0f && f <= 255f: value = (byte)Mathf.RoundToInt(f); return true;
            case double d when !double.IsNaN(d) && !double.IsInfinity(d) && d >= 0 && d <= 255: value = (byte)Math.Round(d); return true;
            case string s: return byte.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            default: value = 0; return false;
        }
    }
}
