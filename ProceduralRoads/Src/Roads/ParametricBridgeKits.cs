using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Internal parametric bridge and viaduct kit engine (docs/OWNERS.md).
/// Powers ProceduralRoads' built-in parametric bridge &amp; viaduct kits (<see cref="BridgeKits.BuiltInCustomBridgeKits"/>)
/// and developer validation tooling (<c>BridgeKitValidator</c>).
/// <para>
/// Every piece returned in bridge-local coordinates (<see cref="BridgePieceSpec"/>) goes through ProceduralRoads'
/// single-owner safety pipeline: prefab, scale &amp; finite-float validation, world transform,
/// <see cref="BuriedPieces.Omit"/> pruning, <see cref="SupportGraph"/> / <see cref="ViaductSupport"/> stability
/// verification (rejecting and seamlessly falling back to the next matching parametric kit or classic built-in kits
/// on collapse, missing prefab, invalid output, or exception), <see cref="StructureEnds"/> stairs,
/// <see cref="BuiltBridges"/> persistence, and zone-chunked vanilla-compatible spawning.
/// </para>
/// <para>
/// <b>Thread safety:</b> Registered <c>solver</c> and <c>fitFilter</c> delegates execute concurrently
/// on background <see cref="RoadParallel"/> worker threads and must be pure and stateless (no mutable static state,
/// no Unity main-thread API calls).
/// </para>
/// </summary>
internal static partial class ParametricBridgeKits
{
    /// <summary>Maximum number of pieces a parametric kit may emit for a single crossing.</summary>
    public const int MaxCustomPieces = 2200;

    /// <summary>Minimum allowed crossing span in metres for custom kits.</summary>
    public const float MinSpanMeters = 4f;

    /// <summary>Maximum allowed crossing span in metres for custom kits.</summary>
    public const float MaxSpanMeters = 160f;

    /// <summary>Minimum allowed pier-height budget in metres.</summary>
    public const float MinPierHeight = 2f;

    /// <summary>Wood pier vertical ceiling in metres (<see cref="BridgeSupport.MeasuredCeiling"/>).</summary>
    public const float WoodPierCeiling = BridgeSupport.MeasuredCeiling;

    /// <summary>Pure Black Marble / Grausten pier vertical ceiling in metres in Valheim's WearNTear physics.</summary>
    public const float MasonryPierCeiling = 20f;

    /// <summary>Iron-reinforced pier vertical ceiling in metres (<c>iron_wall_2x2</c>, <c>dvergrprops_wood_pole</c>).</summary>
    public const float IronPierCeiling = 27f;

    /// <summary>Minimum crown elevation over water (metres) used to estimate High-Arch watchtower pier height against <see cref="IronPierCeiling"/>.</summary>
    public const float HighArchCrownOverWater = 13.5f;

    /// <summary>Minimum crown rise above flat deck (metres) used by High-Arch kits.</summary>
    public const float HighArchMinCrownRise = 4f;

    // ---- Typed zero-allocation piece & crossing context structs ----

    /// <summary>Value-type bridge-local piece specification returned by parametric kit solvers (zero boxing).</summary>
    internal readonly struct BridgePieceSpec
    {
        public readonly string Prefab;
        public readonly float U;
        public readonly float V;
        public readonly float Y;
        public readonly float Yaw;
        public readonly float Pitch;
        public readonly float Roll;
        public readonly float Health;
        public readonly byte Role;
        public readonly float Scale;

        public BridgePieceSpec(
            string prefab,
            float u,
            float v,
            float y,
            float yaw = 0f,
            byte role = RoleAuto,
            float health = 1f,
            float pitch = 0f,
            float roll = 0f,
            float scale = 1f)
        {
            Prefab = prefab;
            U = u;
            V = v;
            Y = y;
            Yaw = yaw;
            Pitch = pitch;
            Roll = roll;
            Health = health;
            Role = role;
            Scale = scale;
        }
    }

    /// <summary>Typed value-type crossing context passed by <c>in</c> reference to kit solvers and fit filters (zero heap allocation).</summary>
    internal struct BridgeKitContext
    {
        public float BuiltLength;
        public float DeckHeight;
        public float WaterLevel;
        public Heightmap.Biome Biome;
        public int CrossingSeed;
        public int WorldSeed;
        public int RuinSeed;
        public float NavGapStart;
        public float NavGapEnd;
        public bool IsViaduct;
        public bool IsFordSpan;
        public float MaxPierHeight;
        public bool Weathered;
        public bool OpenGap;
        public float PierDepth;
        public float Clearance;
        public float NearBankY;
        public float FarBankY;
        public bool OverWater;
        public bool NearEndHasStairs;
        public bool FarEndHasStairs;
        public bool NearEndRowStairs;
        public bool FarEndRowStairs;
        public float CrossingWidth;
        public float FromBankX;
        public float FromBankZ;
        public float CrossingYaw;
        public bool IsFreeSpan;
        public bool IsValleyJump;
        public float RiverbedHeight;
        public float ShipWayCentre;
        public float ShipWayDeckWidth;
        public float ShipWayPierWidth;
        public float NearEdgeAlong;
        public float FarEdgeAlong;
        public float NearEndRise;
        public float FarEndRise;
        public float MinViaductPier;

        /// <summary>True when an open-deck ship navigation gap applies along <c>[NavGapStart, NavGapEnd]</c>.</summary>
        public readonly bool HasOpenNavGap => OpenGap && NavGapStart >= 0f && NavGapEnd > NavGapStart;

        /// <summary>Horizontal distance in metres from world center <c>(0, 0)</c> to <c>(FromBankX, FromBankZ)</c>.</summary>
        public readonly float OriginDistanceFromCenter =>
            !IsFinite(FromBankX) || !IsFinite(FromBankZ)
                ? 0f
                : (float)Math.Sqrt((double)FromBankX * FromBankX + (double)FromBankZ * FromBankZ);
    }

    /// <summary>Pure, stateless, thread-safe solver delegate returning bridge-local <see cref="BridgePieceSpec"/> records.</summary>
    internal delegate IReadOnlyList<BridgePieceSpec> BridgeKitSolver(in BridgeKitContext ctx, Func<float, float, float> groundAtUV);

    /// <summary>Optional pure, stateless, thread-safe crossing fit predicate evaluated during kit selection (never during A* pathfinding).</summary>
    internal delegate bool BridgeKitFitFilter(in BridgeKitContext ctx);


    // ---- Piece role byte constants ----

    /// <summary>Auto-classify piece kind from prefab name and elevation relative to deck.</summary>
    public const byte RoleAuto = 0;
    /// <summary>Walkable deck piece (<see cref="StructurePieceKind.Deck"/> or <see cref="StructurePieceKind.ViaductDeck"/>).</summary>
    public const byte RoleDeck = 1;
    /// <summary>Vertical pier / support column (<see cref="StructurePieceKind.Post"/> or <see cref="StructurePieceKind.ViaductPier"/>).</summary>
    public const byte RolePost = 2;
    /// <summary>Structural beam / stringer / arch / rail (<see cref="StructurePieceKind.Beam"/>).</summary>
    public const byte RoleBeam = 3;
    /// <summary>Decorative flair piece (<see cref="StructurePieceKind.Flair"/>).</summary>
    public const byte RoleFlair = 4;
    /// <summary>Parapet / railing beam along edge (<see cref="StructurePieceKind.ViaductParapet"/> or <see cref="StructurePieceKind.Beam"/> with <c>Railing = true</c>).</summary>
    public const byte RoleParapet = 5;
    /// <summary>Collapsed debris (<see cref="StructurePieceKind.Debris"/>).</summary>
    public const byte RoleDebris = 6;
    /// <summary>Uniformly scaled rock mound under deep piers (<see cref="StructurePieceKind.ViaductRock"/>, <c>cliff_mistlands2</c>, upright yaw-only):
    /// never omitted by <see cref="BuriedPieces.Omit"/>, and its measured surface grounds piers in <see cref="SupportGraph"/>.</summary>
    public const byte RoleMound = 7;
    /// <summary>Railing post / newel along deck edge (<see cref="StructurePieceKind.Post"/> with <c>Railing = true</c>; <see cref="StructurePieceKind.ViaductParapet"/> on viaducts).</summary>
    public const byte RoleRailingPost = 8;
    /// <summary>Support course directly underneath a bank parapet (<see cref="StructurePieceKind.ViaductParapet"/> on viaducts, <see cref="StructurePieceKind.Beam"/> on bridges, with <c>Railing = false</c>).</summary>
    public const byte RoleParapetSupport = 9;

    // ---- Per-piece status codes returned by EvaluateSupport ----

    /// <summary>Measured piece holds up under Valheim's <see cref="SupportGraph"/> (<c>share &gt;= 1.0</c>).</summary>
    public const int SupportStatusHeld = 1;
    /// <summary>Measured piece collapses under Valheim's <see cref="SupportGraph"/> (<c>share &lt; 1.0</c>).</summary>
    public const int SupportStatusFalls = 2;
    /// <summary>Piece is a terrain/rock mound (<see cref="RoleMound"/> / <see cref="StructurePieceKind.ViaductRock"/>), acting as ground rather than a structural piece.</summary>
    public const int SupportStatusMound = 3;
    /// <summary>Piece was wholly underground and safely pruned by <see cref="BuriedPieces.Omit"/>.</summary>
    public const int SupportStatusBuriedPruned = 4;
    /// <summary>Piece has no measured <see cref="SupportGraph"/> material (or fell only through an unmeasured neighbour) and cannot be judged by <see cref="SupportGraph"/>.</summary>
    public const int SupportStatusUnmeasured = 5;
    /// <summary>Piece record failed coordinate/prefab/scale validation (see <c>error</c>).</summary>
    public const int SupportStatusInvalid = 6;

    // ---- Scale and pier-with-mound bounds ----

    /// <summary>Smallest allowed uniform scale on <c>cliff_mistlands2</c> rock mounds (<see cref="BuriedPieces.PierRockPrefab"/>).</summary>
    public const float MinPieceScale = 0.05f;
    /// <summary>Largest allowed uniform scale on <c>cliff_mistlands2</c> rock mounds (<see cref="BuriedPieces.PierRockPrefab"/>), persisted losslessly in <see cref="BuiltBridges"/> FormatVersion 2.</summary>
    public const float MaxPieceScale = 2.5f;
    /// <summary>Maximum pier-height budget accepted for custom viaduct kits (27 m iron ceiling + ~9 m <c>cliff_mistlands2</c> rock-mound lift; always verified piece-by-piece by <see cref="SupportGraph"/>).</summary>
    public const float MaxViaductPierHeightWithMound = IronPierCeiling + 9f;

    /// <summary>Clamps a requested pier-height budget to Valheim's safe physics ceiling for a bridge (<see cref="IronPierCeiling"/>) or mound-assisted viaduct (<see cref="MaxViaductPierHeightWithMound"/>).</summary>
    public static float ClampPierHeight(float requested, bool isViaduct) =>
        Mathf.Clamp(requested, MinPierHeight, isViaduct ? MaxViaductPierHeightWithMound : IronPierCeiling);

    /// <summary>A biome a custom kit belongs in, as <see cref="RoadRules.Rules.CustomBridgeKits"/> lists it there.</summary>
    internal readonly struct KitPlace
    {
        public readonly Heightmap.Biome Biome;
        public readonly float MinWorldRadius;

        public KitPlace(Heightmap.Biome biome, float minWorldRadius)
        {
            Biome = biome;
            MinWorldRadius = minWorldRadius;
        }
    }

    /// <summary>Internal immutable record of a registered custom parametric kit.</summary>
    internal sealed class RegisteredKit
    {
        public string Id { get; }
        /// <summary>The biomes it belongs in, each with its least distance from the world's centre (<see cref="RoadRules"/>'s
        /// biome overrides, read as it registers).</summary>
        public IReadOnlyList<KitPlace> Places { get; }
        /// <summary>Every biome of <see cref="Places"/>.</summary>
        public Heightmap.Biome Biomes { get; }
        public bool IsViaduct { get; }
        public float MinSpan { get; }
        public float MaxSpan { get; }
        public float MinClearance { get; }
        public float MaxPierHeight { get; }
        public float Weight { get; }
        public bool IsHighArch { get; }
        /// <summary>Height of its structure's top over its deck, metres: what the ship's way is read against
        /// (<see cref="BridgeLayout.NavigationChannel(RoadCrossing, WorldGenerator, float, float, float)"/>).</summary>
        public float TopOverDeck { get; }
        /// <summary>Depth of its structure under its deck's walking surface, metres: the ground cut under it and the floor a
        /// pass under it keeps (<see cref="BridgeStructures.DeckDepth(BridgeStructures.Kit)"/>'s reading for a custom kit).</summary>
        public float DeckDepth { get; }
        public BridgeKitSolver Solver { get; }
        public BridgeKitFitFilter? FitFilter { get; }
        public string Source { get; }

        public RegisteredKit(
            string id,
            IReadOnlyList<KitPlace> places,
            bool isViaduct,
            float minSpan,
            float maxSpan,
            float minClearance,
            float maxPierHeight,
            float weight,
            BridgeKitSolver solver,
            string source,
            BridgeKitFitFilter? fitFilter,
            bool isHighArch,
            float topOverDeck,
            float deckDepth)
        {
            Id = id;
            Places = places;
            Heightmap.Biome mask = Heightmap.Biome.None;
            for (int i = 0; i < places.Count; i++) mask |= places[i].Biome;
            Biomes = mask;
            IsViaduct = isViaduct;
            MinSpan = minSpan;
            MaxSpan = maxSpan;
            MinClearance = minClearance;
            MaxPierHeight = maxPierHeight;
            Weight = weight;
            IsHighArch = isHighArch;
            TopOverDeck = topOverDeck;
            DeckDepth = deckDepth;
            Solver = solver;
            FitFilter = fitFilter;
            Source = source;
        }

        /// <summary>The least distance from the world's centre it stands at in <paramref name="biome"/> (0 where it is not
        /// limited, or not listed).</summary>
        public float MinWorldRadiusIn(Heightmap.Biome biome)
        {
            for (int i = 0; i < Places.Count; i++)
                if (Places[i].Biome == biome) return Places[i].MinWorldRadius;
            return 0f;
        }

        /// <summary>The least of its <see cref="Places"/>' distances: nearer the centre than this it belongs nowhere.</summary>
        public float LeastWorldRadius
        {
            get
            {
                float least = float.PositiveInfinity;
                for (int i = 0; i < Places.Count; i++) least = Math.Min(least, Places[i].MinWorldRadius);
                return float.IsPositiveInfinity(least) ? 0f : least;
            }
        }
    }

    private static readonly object s_gate = new();
    private static readonly Dictionary<string, RegisteredKit> s_kits = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> s_warnedKits = new(StringComparer.OrdinalIgnoreCase);
    private static volatile RegisteredKit[] s_snapshot = Array.Empty<RegisteredKit>();
    private static volatile HashSet<string>? s_livePrefabs;
    private static ZNetScene? s_livePrefabsScene;
    private static int s_batchDepth;
    private static bool s_batchDirty;

#if ROADS_TESTS
    internal static Func<string, bool>? PrefabExistsForTests;

    internal static void ResetForTests()
    {
        lock (s_gate)
        {
            s_kits.Clear();
            s_warnedKits.Clear();
            s_snapshot = Array.Empty<RegisteredKit>();
            s_livePrefabs = null;
            s_livePrefabsScene = null;
            s_batchDepth = 0;
            s_batchDirty = false;
            PrefabExistsForTests = null;
        }
        BridgeKits.BuiltInCustomBridgeKits.ResetForTests();
    }

    /// <summary>A test kit's registration in biomes it names itself (<paramref name="biomesCsv"/>, empty for every land biome)
    /// at one least distance from the world's centre, in place of <see cref="RoadRules"/>' biome overrides (which list only the
    /// built-in kits).</summary>
    internal static bool RegisterKit(
        string id,
        string biomesCsv,
        bool isViaduct,
        float minSpan,
        float maxSpan,
        float minClearance,
        float maxPierHeight,
        float weight,
        BridgeKitSolver solver,
        float minWorldRadius = 0f,
        bool isHighArch = false,
        BridgeKitFitFilter? fitFilter = null,
        float topOverDeck = float.NaN,
        float deckDepth = float.NaN)
    {
        if (string.IsNullOrWhiteSpace(id) || !IsFinite(minWorldRadius) || minWorldRadius < 0f) return false;
        if (!TryParseBiomesCsv(biomesCsv, out Heightmap.Biome mask, out string? err))
        {
            WarnOnce(id, $"invalid biomes '{biomesCsv}': {err}");
            return false;
        }
        var places = new List<KitPlace>();
        foreach (Heightmap.Biome b in RoadBiome.LandBiomes)
            if ((mask & b) != 0) places.Add(new KitPlace(b, minWorldRadius));
        return RegisterKitInternal(id, places, isViaduct, minSpan, maxSpan, minClearance, maxPierHeight, weight, solver,
            fitFilter, isHighArch, topOverDeck, deckDepth, "Test");
    }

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
#endif

    /// <summary>
    /// Executes a batch of kit registrations/unregistrations atomically under <see cref="s_gate"/>,
    /// rebuilding the immutable snapshot once and calling <see cref="StructurePlans.InvalidatePlans"/> at most once.
    /// </summary>
    internal static int RunBatch(Func<int> batchAction)
    {
        bool invalidate = false;
        int result;
        lock (s_gate)
        {
            s_batchDepth++;
            try
            {
                result = batchAction();
            }
            finally
            {
                s_batchDepth--;
                if (s_batchDepth == 0 && s_batchDirty)
                {
                    s_batchDirty = false;
                    RefreshStateLocked();
                    invalidate = true;
                }
            }
        }
        if (invalidate && !RoadNetworkGenerator.IsGenerating)
            StructurePlans.InvalidatePlans();
        return result;
    }

    /// <summary>
    /// Registers an internal parametric bridge or viaduct kit in the biomes <see cref="RoadRules"/>' overrides list it in
    /// (<see cref="RoadRules.Rules.CustomBridgeKits"/>, each with its least distance from the world's centre); refused where
    /// none lists it. <paramref name="topOverDeck"/> and <paramref name="deckDepth"/> are its structure's height over its deck
    /// and depth under it (NaN: the railed kits' for a bridge, the Dvergr viaduct's for a viaduct,
    /// <see cref="BridgeStructures.TopOverDeck(BridgeStructures.Kit)"/>).
    /// </summary>
    public static bool RegisterKit(
        string id,
        bool isViaduct,
        float minSpan,
        float maxSpan,
        float minClearance,
        float maxPierHeight,
        float weight,
        BridgeKitSolver solver,
        bool isHighArch = false,
        BridgeKitFitFilter? fitFilter = null,
        float topOverDeck = float.NaN,
        float deckDepth = float.NaN)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        string cleanId = id.Trim();
        var places = new List<KitPlace>();
        foreach (Heightmap.Biome b in RoadBiome.LandBiomes)
        {
            IReadOnlyList<RoadRules.CustomBridgeKit> listed = RoadRules.For(b).CustomBridgeKits;
            for (int i = 0; i < listed.Count; i++)
                if (string.Equals(listed[i].Id, cleanId, StringComparison.OrdinalIgnoreCase))
                    places.Add(new KitPlace(b, listed[i].MinWorldRadius));
        }
        if (places.Count == 0)
        {
            WarnOnce(cleanId, "no biome lists it (RoadRules' CustomBridgeKits)");
            return false;
        }
        return RegisterKitInternal(cleanId, places, isViaduct, minSpan, maxSpan, minClearance, maxPierHeight, weight, solver,
            fitFilter, isHighArch, topOverDeck, deckDepth, "BuiltIn");
    }

    /// <summary>Unregisters a previously registered custom bridge or viaduct kit by <paramref name="id"/>.</summary>
    public static bool UnregisterKit(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        bool removed;
        bool invalidate = false;
        lock (s_gate)
        {
            string cleanId = id.Trim();
            s_warnedKits.Remove(cleanId);
            removed = s_kits.Remove(cleanId);
            if (removed)
            {
                if (s_batchDepth > 0)
                    s_batchDirty = true;
                else
                {
                    RefreshStateLocked();
                    invalidate = true;
                }
            }
        }
        if (invalidate && !RoadNetworkGenerator.IsGenerating)
            StructurePlans.InvalidatePlans();
        return removed;
    }

    private static void RefreshStateLocked()
    {
        s_snapshot = s_kits.Count == 0
            ? Array.Empty<RegisteredKit>()
            : s_kits.Values.OrderBy(k => k.Id, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>Lists the IDs of all currently registered custom parametric kits in sorted order.</summary>
    public static string[] ListKits()
    {
        RegisteredKit[] kits = SnapshotKits();
        if (kits.Length == 0) return Array.Empty<string>();
        var ids = new string[kits.Length];
        for (int i = 0; i < kits.Length; i++) ids[i] = kits[i].Id;
        return ids;
    }

    /// <summary>Whether at least one custom parametric kit is registered.</summary>
    public static bool HasAny => s_snapshot.Length > 0;

    internal static RegisteredKit[] SnapshotKits() => s_snapshot;

    internal static bool TryGetKit(string? id, out RegisteredKit? kit)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            kit = null;
            return false;
        }
        lock (s_gate)
            return s_kits.TryGetValue(id!.Trim(), out kit);
    }

    private static bool RegisterKitInternal(
        string id,
        IReadOnlyList<KitPlace> places,
        bool isViaduct,
        float minSpan,
        float maxSpan,
        float minClearance,
        float maxPierHeight,
        float weight,
        BridgeKitSolver solver,
        BridgeKitFitFilter? fitFilter,
        bool isHighArch,
        float topOverDeck,
        float deckDepth,
        string source)
    {
        if (string.IsNullOrWhiteSpace(id) || solver == null) return false;
        if (!IsFinite(minSpan) || !IsFinite(maxSpan) || !IsFinite(minClearance)
            || !IsFinite(maxPierHeight) || !IsFinite(weight))
            return false;
        if (weight <= 0f) return false;
        BridgeStructures.Kit family = isViaduct ? BridgeStructures.Kit.CustomViaduct : BridgeStructures.Kit.Custom;
        float top = float.IsNaN(topOverDeck) ? BridgeStructures.TopOverDeck(family) : topOverDeck;
        float depth = float.IsNaN(deckDepth) ? BridgeStructures.DeckDepth(family) : deckDepth;
        if (!IsFinite(top) || !IsFinite(depth) || top < 0f || depth < 0f) return false;

        float clampedMinSpan = Mathf.Clamp(minSpan, MinSpanMeters, MaxSpanMeters);
        float clampedMaxSpan = Mathf.Clamp(maxSpan, clampedMinSpan, MaxSpanMeters);
        float clampedMinClr = Mathf.Max(0f, minClearance);
        float clampedMaxPier = ClampPierHeight(maxPierHeight, isViaduct);
        string cleanId = id.Trim();

        var kit = new RegisteredKit(cleanId, places, isViaduct, clampedMinSpan, clampedMaxSpan,
            clampedMinClr, clampedMaxPier, weight, solver, source, fitFilter, isHighArch, top, depth);
        bool invalidate = false;
        lock (s_gate)
        {
            s_kits[cleanId] = kit;
            s_warnedKits.Remove(cleanId);
            if (s_batchDepth > 0)
                s_batchDirty = true;
            else
            {
                RefreshStateLocked();
                invalidate = true;
            }
        }
        if (invalidate && !RoadNetworkGenerator.IsGenerating)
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
    /// Resets per-world cached state (warning dedup set and live prefab scene snapshot) on world unload / world switch,
    /// and makes the built-in kits what the setting says (<see cref="BridgeKits.BuiltInCustomBridgeKits.Apply"/>: a change
    /// made during a generation is applied here or at the next generation's start).
    /// </summary>
    internal static void ResetWorldState()
    {
        lock (s_gate)
        {
            s_warnedKits.Clear();
            s_livePrefabs = null;
            s_livePrefabsScene = null;
        }
        BridgeKits.BuiltInCustomBridgeKits.Apply();
    }

    /// <summary>
    /// Ensures built-in parametric bridge kits are registered (when enabled) and snapshots live prefabs on the main thread
    /// before road generation spawns worker threads. Zero work when no kits are enabled or registered.
    /// </summary>
    internal static void PrepareForGeneration()
    {
        BridgeKits.BuiltInCustomBridgeKits.Apply();
        if (HasAny)
            SnapshotLivePrefabs();
    }

    // ---- Internal helpers for parametric kits (prefab data, rock-mound surface & SupportGraph probing) ----

    private static readonly (float LocalX, float LocalZ, float TopY) s_pierRockPeak = ComputePierRockPeak();

    private static (float LocalX, float LocalZ, float TopY) ComputePierRockPeak()
    {
        int x0 = Mathf.FloorToInt(BuriedPieces.PierRockMin.x);
        int x1 = Mathf.CeilToInt(BuriedPieces.PierRockMax.x);
        int z0 = Mathf.FloorToInt(BuriedPieces.PierRockMin.y);
        int z1 = Mathf.CeilToInt(BuriedPieces.PierRockMax.y);

        float maxTop = float.NegativeInfinity;
        for (int z = z0; z <= z1; z++)
        {
            for (int x = x0; x <= x1; x++)
            {
                float h = BuriedPieces.PierRockTop(x, z);
                if (!float.IsNaN(h) && h > maxTop)
                    maxTop = h;
            }
        }
        if (float.IsNegativeInfinity(maxTop))
            return (0f, 0f, 0f);

        // Among cells at the peak plateau, pick the one with the highest surrounding plateau support so piers centered on it sit squarely on the dome.
        float bestX = 0f, bestZ = 0f, bestTop = maxTop;
        float bestNeighSum = float.NegativeInfinity;
        for (int z = z0; z <= z1; z++)
        {
            for (int x = x0; x <= x1; x++)
            {
                float h = BuriedPieces.PierRockTop(x, z);
                if (float.IsNaN(h) || h < maxTop - 0.01f) continue;
                float n1 = BuriedPieces.PierRockTop(x - 1, z);
                float n2 = BuriedPieces.PierRockTop(x + 1, z);
                float n3 = BuriedPieces.PierRockTop(x, z - 1);
                float n4 = BuriedPieces.PierRockTop(x, z + 1);
                float sum = (float.IsNaN(n1) ? -100f : n1)
                    + (float.IsNaN(n2) ? -100f : n2)
                    + (float.IsNaN(n3) ? -100f : n3)
                    + (float.IsNaN(n4) ? -100f : n4);
                if (sum > bestNeighSum)
                {
                    bestNeighSum = sum;
                    bestX = x;
                    bestZ = z;
                    bestTop = h;
                }
            }
        }
        return (bestX, bestZ, bestTop);
    }

    /// <summary>
    /// Returns whether <paramref name="prefab"/> has measured collider bounds AND a <see cref="SupportGraph"/> material
    /// in <see cref="BuriedPieces.DataOf"/> so it participates in Valheim support verification (<see cref="EvaluateSupport"/>); a
    /// staircase piece (<c>wood_stair</c>, no material) is not read, as the built-in kits' end stairs are not.
    /// </summary>
    public static bool IsPrefabMeasured(string prefab) =>
        !string.IsNullOrWhiteSpace(prefab)
        && BuriedPieces.DataOf(prefab.Trim(), out BuriedPieces.Measured data)
        && data.Material.HasValue;

    /// <summary>Returns the measured unturned collider bounds of <paramref name="prefab"/> about its origin (zero allocation).</summary>
    public static bool TryGetPrefabBounds(string prefab, out Vector3 min, out Vector3 max)
    {
        if (string.IsNullOrWhiteSpace(prefab) || !BuriedPieces.DataOf(prefab.Trim(), out BuriedPieces.Measured data))
        {
            min = default;
            max = default;
            return false;
        }
        min = data.Min;
        max = data.Max;
        return true;
    }

    /// <summary>Returns the measured centre-of-mass offset (<c>WearNTear.m_comOffset</c>) of <paramref name="prefab"/> (zero allocation).</summary>
    public static bool TryGetPrefabComOffset(string prefab, out Vector3 comOffset)
    {
        if (string.IsNullOrWhiteSpace(prefab) || !BuriedPieces.DataOf(prefab.Trim(), out BuriedPieces.Measured data))
        {
            comOffset = default;
            return false;
        }
        comOffset = data.ComOffset;
        return true;
    }

    /// <summary>
    /// Samples the measured dome surface of Valheim's <c>cliff_mistlands2</c> pier rock (<see cref="BuriedPieces.PierRockTop"/>)
    /// at rock-local horizontal offset <c>(localX, localZ)</c> and uniform <paramref name="scale"/>, returning metres above the
    /// rock's root Y (or <c>float.NaN</c> outside the rock's collider footprint).
    /// </summary>
    public static float SamplePierRockTop(float localX, float localZ, float scale = 1f)
    {
        if (!IsFinite(localX) || !IsFinite(localZ) || !IsFinite(scale) || scale < MinPieceScale || scale > MaxPieceScale)
            return float.NaN;
        float top = BuriedPieces.PierRockTop(localX / scale, localZ / scale);
        return float.IsNaN(top) ? float.NaN : top * scale;
    }

    /// <summary>
    /// Returns the off-center dome peak of Valheim's <c>cliff_mistlands2</c> pier rock at uniform <paramref name="scale"/>
    /// (zero allocation). At rock <c>yaw = 0</c>, <c>LocalX</c> maps to bridge-local <c>+v</c> and <c>LocalZ</c> maps to
    /// bridge-local <c>+u</c>, so to center the dome peak under a pier at <c>(pu, pv)</c>, place the rock root at
    /// <c>(u = pu - peak.LocalZ, v = pv - peak.LocalX)</c>.
    /// </summary>
    public static bool TryGetPierRockPeakOffset(float scale, out float localX, out float localZ, out float topY)
    {
        if (!IsFinite(scale) || scale < MinPieceScale || scale > MaxPieceScale)
        {
            localX = localZ = topY = 0f;
            return false;
        }
        localX = s_pierRockPeak.LocalX * scale;
        localZ = s_pierRockPeak.LocalZ * scale;
        topY = s_pierRockPeak.TopY * scale;
        return true;
    }

    /// <summary>
    /// Returns the required sailable ship navigation gap widths <c>(DeckGap, PierGap)</c> from
    /// <see cref="Ships.NavigationGapWidth"/> (zero allocation).
    /// </summary>
    public static (float DeckGap, float PierGap) ComputeShipGapWidth(float undersideOverWater, float structureTopOverWater)
    {
        if (!IsFinite(undersideOverWater) || !IsFinite(structureTopOverWater))
            return (0f, 0f);
        return Ships.NavigationGapWidth(undersideOverWater, structureTopOverWater);
    }

    /// <summary>
    /// Tests whether a bridge piece bounding box spanning <c>[uMin, uMax]</c> along the crossing and
    /// <c>[bottomOverWater, topOverWater]</c> metres above <c>WaterLevel</c> completely clears all 3D
    /// <see cref="Ships.RiverShip"/> bands centered at <paramref name="shipCentre"/>.
    /// </summary>
    public static bool TryCheckShipClearance(float uMin, float uMax, float bottomOverWater, float topOverWater, float shipCentre)
    {
        if (!IsFinite(uMin) || !IsFinite(uMax) || !IsFinite(bottomOverWater) || !IsFinite(topOverWater) || !IsFinite(shipCentre))
            return false;
        if (uMax < uMin || topOverWater < bottomOverWater)
            return false;
        return !FindShipBandIntrusion(uMin, uMax, bottomOverWater, topOverWater, shipCentre, out _, out _, out _);
    }

    /// <summary>Single-owner 3D ship band intrusion test shared by <see cref="TryCheckShipClearance"/> and <c>BridgeKitValidator</c>.</summary>
    internal static bool FindShipBandIntrusion(
        float uMin,
        float uMax,
        float bottomOverWater,
        float topOverWater,
        float shipCentre,
        out int bandIndex,
        out float bandLo,
        out float bandHi)
    {
        Ships.Band[] bands = Ships.RiverShip.Bands;
        for (int b = 0; b < bands.Length; b++)
        {
            Ships.Band band = bands[b];
            if (topOverWater <= band.Bottom + 0.01f || bottomOverWater >= band.Top - 0.01f)
                continue;

            float halfClear = band.Width * 0.5f + Ships.PassingMargin + BridgeLayout.FairwayClearance;
            float lo = shipCentre - halfClear;
            float hi = shipCentre + halfClear;
            if (uMax > lo + 0.05f && uMin < hi - 0.05f)
            {
                bandIndex = b;
                bandLo = lo;
                bandHi = hi;
                return true;
            }
        }
        bandIndex = -1;
        bandLo = 0f;
        bandHi = 0f;
        return false;
    }

    /// <summary>The first of <paramref name="pieces"/> (rock mounds aside, they are ground) whose turned box stands in a band of
    /// the ship (<see cref="FindShipBandIntrusion"/>) about the ship's way at <paramref name="shipCentre"/> along the crossing
    /// from <paramref name="from"/>; null where none does. A kit whose pieces stand there cannot hold the lane: it is refused.</summary>
    internal static StructurePiece? FirstInShipBands(IReadOnlyList<StructurePiece> pieces, Vector2 from, Vector2 dir, float waterLevel, float shipCentre)
    {
        for (int i = 0; i < pieces.Count; i++)
        {
            StructurePiece p = pieces[i];
            if (!IsNotMound(p)) continue;
            float u = Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - from, dir);
            ComputePieceUYBounds(p, u, dir, out float minU, out float maxU, out float bottomY, out float topY);
            if (FindShipBandIntrusion(minU, maxU, bottomY - waterLevel, topY - waterLevel, shipCentre, out _, out _, out _))
                return p;
        }
        return null;
    }

    /// <summary>A piece's extent along a crossing (<paramref name="crossingDir"/>, from <paramref name="originU"/>, its origin's)
    /// and its height, from its measured box (<see cref="BuriedPieces.DataOf"/>) as it is turned; a 1 m box for one not measured.</summary>
    internal static void ComputePieceUYBounds(
        StructurePiece p,
        float originU,
        Vector2 crossingDir,
        out float minU,
        out float maxU,
        out float bottomY,
        out float topY)
    {
        if (!BuriedPieces.DataOf(p.Prefab, out BuriedPieces.Measured data))
        {
            minU = originU - 0.5f;
            maxU = originU + 0.5f;
            bottomY = p.Position.y - 0.5f;
            topY = p.Position.y + 0.5f;
            return;
        }

        Vector3 bMin = data.Min;
        Vector3 bMax = data.Max;
        Vector2 pieceRight = StairLayout.Right(p.YawDegrees);
        Vector2 pieceFwd = StairLayout.Forward(p.YawDegrees);
        float dxU = Vector2.Dot(pieceRight, crossingDir);
        float dzU = Vector2.Dot(pieceFwd, crossingDir);

        if (Mathf.Abs(p.PitchDegrees) < 0.01f && Mathf.Abs(p.RollDegrees) < 0.01f)
        {
            float cX0 = dxU * bMin.x, cX1 = dxU * bMax.x;
            float cZ0 = dzU * bMin.z, cZ1 = dzU * bMax.z;
            minU = originU + Mathf.Min(cX0, cX1) + Mathf.Min(cZ0, cZ1);
            maxU = originU + Mathf.Max(cX0, cX1) + Mathf.Max(cZ0, cZ1);
            bottomY = p.Position.y + bMin.y;
            topY = p.Position.y + bMax.y;
            return;
        }

        // Compose local Rx(pitch) * Rz(roll) in Unity ZXY Euler order before projecting into bridge-local (u, y).
        float pr = p.PitchDegrees * Mathf.Deg2Rad;
        float rr = p.RollDegrees * Mathf.Deg2Rad;
        float cp = Mathf.Cos(pr), sp = Mathf.Sin(pr);
        float cr = Mathf.Cos(rr), sr = Mathf.Sin(rr);

        minU = float.PositiveInfinity;
        maxU = float.NegativeInfinity;
        bottomY = float.PositiveInfinity;
        topY = float.NegativeInfinity;
        for (int ix = 0; ix < 2; ix++)
        {
            float lx = ix == 0 ? bMin.x : bMax.x;
            for (int iy = 0; iy < 2; iy++)
            {
                float ly = iy == 0 ? bMin.y : bMax.y;
                // Rz(roll)
                float rx = cr * lx - sr * ly;
                float ry = sr * lx + cr * ly;
                for (int iz = 0; iz < 2; iz++)
                {
                    float lz = iz == 0 ? bMin.z : bMax.z;
                    // Rx(pitch)
                    float py = cp * ry - sp * lz;
                    float pz = sp * ry + cp * lz;
                    float cu = originU + dxU * rx + dzU * pz;
                    float cy = p.Position.y + py;
                    if (cu < minU) minU = cu;
                    if (cu > maxU) maxU = cu;
                    if (cy < bottomY) bottomY = cy;
                    if (cy > topY) topY = cy;
                }
            }
        }
    }

    /// <summary>
    /// Checks whether a piece placed in bridge-local coordinates <c>(u, v, y, localYaw)</c> is wholly underground on the
    /// crossing's exact 1 m world heightmap lattice (<see cref="BuriedPieces.Buried"/>).
    /// </summary>
    public static bool IsPieceBuried(
        string prefab,
        float u,
        float v,
        float y,
        float localYaw,
        in BridgeKitContext ctx,
        Func<float, float, float> groundAtUV)
    {
        if (string.IsNullOrWhiteSpace(prefab) || groundAtUV == null
            || !IsFinite(u) || !IsFinite(v) || !IsFinite(y) || !IsFinite(localYaw))
            return false;
        ResolveCrossingFrame(ctx, out Vector2 from, out Vector2 dir, out Vector2 right, out float crossingYaw);
        Vector2 wp = from + dir * u + right * v;
        float worldYaw = StairLayout.Wrap(crossingYaw + localYaw);
        Func<int, int, float> vertices = MakeWorldVertexReader(from, dir, right, groundAtUV);
        return BuriedPieces.Buried(prefab.Trim(), new Vector3(wp.x, y, wp.y), worldYaw, vertices);
    }

    /// <summary>
    /// Evaluates <see cref="SupportGraph"/> (<see cref="ViaductSupport.Of(ViaductSupport.Grounding, IReadOnlyList{StructurePiece}, bool)"/>)
    /// and optional <see cref="BuriedPieces.Omit"/> on typed <paramref name="pieces"/> directly (zero boxing).
    /// </summary>
    public static float[] EvaluateSupport(
        IReadOnlyList<BridgePieceSpec>? pieces,
        in BridgeKitContext ctx,
        Func<float, float, float> groundAtUV,
        out int[] statuses,
        out string? error,
        bool omitBuried = true)
    {
        if (pieces == null || groundAtUV == null)
        {
            statuses = Array.Empty<int>();
            error = pieces == null ? "pieces list is null" : "groundAtUV is null";
            return Array.Empty<float>();
        }
        if (pieces.Count == 0)
        {
            statuses = Array.Empty<int>();
            error = null;
            return Array.Empty<float>();
        }
        if (pieces.Count > MaxCustomPieces)
        {
            statuses = Array.Empty<int>();
            error = $"piece count {pieces.Count} exceeds cap {MaxCustomPieces}";
            return Array.Empty<float>();
        }

        ResolveCrossingFrame(ctx, out Vector2 from, out Vector2 dir, out Vector2 right, out float crossingYaw);
        float deckHeight = IsFinite(ctx.DeckHeight) ? ctx.DeckHeight : 0f;
        bool isViaduct = ctx.IsViaduct;

        statuses = new int[pieces.Count];
        var decoded = new List<StructurePiece>(pieces.Count);
        var indexByPiece = new Dictionary<StructurePiece, int>(pieces.Count);

        for (int i = 0; i < pieces.Count; i++)
        {
            if (!TryBuildPiece(
                pieces[i], i, from, dir, right, crossingYaw, deckHeight, isViaduct,
                clampWeatheredHealth: true, checkPrefab: null, out StructurePiece? sp, out string? pieceErr))
            {
                statuses[i] = SupportStatusInvalid;
                error = pieceErr;
                return Array.Empty<float>();
            }
            decoded.Add(sp!);
            indexByPiece[sp!] = i;
            statuses[i] = IsNotMound(sp!) ? SupportStatusUnmeasured : SupportStatusMound;
        }

        Func<int, int, float> vertices = MakeWorldVertexReader(from, dir, right, groundAtUV);
        Func<int, int, float> effectiveVertices = WithMoundSurface(vertices, decoded);

        var scores = new float[pieces.Count];
        for (int i = 0; i < scores.Length; i++) scores[i] = float.NaN;

        ViaductSupport.Grounding grounding = ViaductSupport.RentGrounding(effectiveVertices);
        try
        {
            if (omitBuried)
            {
                List<StructurePiece> omitted = BuriedPieces.Omit(decoded, effectiveVertices, list => ViaductSupport.Of(grounding, list, ornamentsCarryNothing: true), candidate: IsNotMound);
                for (int i = 0; i < omitted.Count; i++)
                {
                    if (indexByPiece.TryGetValue(omitted[i], out int origIdx))
                        statuses[origIdx] = SupportStatusBuriedPruned;
                }
            }

            List<ViaductSupport.Held> held = ViaductSupport.Of(grounding, decoded, ornamentsCarryNothing: true);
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
        }
        finally
        {
            ViaductSupport.ReturnGrounding(grounding);
        }

        error = null;
        return scores;
    }

    private static void ResolveCrossingFrame(in BridgeKitContext ctx, out Vector2 from, out Vector2 dir, out Vector2 right, out float crossingYaw)
    {
        if (IsFinite(ctx.FromBankX) && IsFinite(ctx.FromBankZ) && IsFinite(ctx.CrossingYaw))
        {
            from = new Vector2(ctx.FromBankX, ctx.FromBankZ);
            crossingYaw = ctx.CrossingYaw;
            dir = BridgeLayout.HeadingDirection(crossingYaw);
            right = new Vector2(dir.y, -dir.x);
            return;
        }
        from = new Vector2(0f, 0f);
        dir = new Vector2(0f, 1f);
        right = new Vector2(1f, 0f);
        crossingYaw = 0f;
    }

    private static Func<int, int, float> MakeWorldVertexReader(Vector2 from, Vector2 dir, Vector2 right, Func<float, float, float> groundAtUV) =>
        (x, z) =>
        {
            float dx = x - from.x;
            float dz = z - from.y;
            float u = dx * dir.x + dz * dir.y;
            float v = dx * right.x + dz * right.y;
            return groundAtUV(u, v);
        };

    internal static bool IsNotMound(StructurePiece piece) =>
        piece.Kind != StructurePieceKind.ViaductRock && !StructurePiece.Scaled(piece.Prefab);

    /// <summary>
    /// Computes the world-Y top surface of an emitted rock/terrain mound piece (<see cref="StructurePieceKind.ViaductRock"/>)
    /// at world <c>(x, z)</c>, or <c>float.NaN</c> when <c>(x, z)</c> lies outside the mound.
    /// </summary>
    internal static float MoundTopAt(StructurePiece mound, float x, float z)
    {
        float s = mound.Scale;
        if (s < MinPieceScale) return float.NaN;
        Vector2 d = new(x - mound.Position.x, z - mound.Position.z);
        float lx = Vector2.Dot(d, StairLayout.Right(mound.YawDegrees));
        float lz = Vector2.Dot(d, StairLayout.Forward(mound.YawDegrees));
        if (string.Equals(mound.Prefab, BuriedPieces.PierRockPrefab, StringComparison.OrdinalIgnoreCase))
        {
            float top = BuriedPieces.PierRockTop(lx / s, lz / s);
            return float.IsNaN(top) ? float.NaN : mound.Position.y + s * top;
        }
        if (BuriedPieces.BoundsOf(mound.Prefab, out Vector3 min, out Vector3 max))
        {
            if (lx >= min.x * s && lx <= max.x * s && lz >= min.z * s && lz <= max.z * s)
                return mound.Position.y + max.y * s;
        }
        return float.NaN;
    }

    /// <summary>
    /// Returns a vertex height reader that raises <paramref name="vertices"/> to the top of any emitted
    /// <see cref="RoleMound"/> (<see cref="StructurePieceKind.ViaductRock"/>) piece in <paramref name="pieces"/>,
    /// mirroring <see cref="DvergrViaduct.PierRocks.Over(Func{int, int, float})"/>.
    /// Returns <paramref name="vertices"/> unchanged when <paramref name="pieces"/> contains no rock mounds.
    /// </summary>
    internal static Func<int, int, float> WithMoundSurface(Func<int, int, float> vertices, IReadOnlyList<StructurePiece> pieces)
    {
        List<StructurePiece>? mounds = null;
        for (int i = 0; i < pieces.Count; i++)
        {
            StructurePiece p = pieces[i];
            if (p.Kind == StructurePieceKind.ViaductRock || StructurePiece.Scaled(p.Prefab))
            {
                mounds ??= new List<StructurePiece>();
                mounds.Add(p);
            }
        }
        if (mounds == null) return vertices;
        return (x, z) =>
        {
            float ground = vertices(x, z);
            if (float.IsNaN(ground)) return ground;
            float best = ground;
            for (int i = 0; i < mounds.Count; i++)
            {
                float top = MoundTopAt(mounds[i], x, z);
                if (!float.IsNaN(top) && top > best) best = top;
            }
            return best;
        };
    }

    /// <summary>
    /// Evaluates <see cref="ViaductSupport.Of(ViaductSupport.Grounding, IReadOnlyList{StructurePiece}, bool)"/> on
    /// <paramref name="pieces"/> with any emitted rock mounds lifting the terrain grounding surface.
    /// </summary>
    internal static List<ViaductSupport.Held> EvaluatePiecesSupport(IReadOnlyList<StructurePiece> pieces, Func<int, int, float> vertices)
    {
        Func<int, int, float> effective = WithMoundSurface(vertices, pieces);
        ViaductSupport.Grounding grounding = ViaductSupport.RentGrounding(effective);
        try { return ViaductSupport.Of(grounding, pieces, ornamentsCarryNothing: true); }
        finally { ViaductSupport.ReturnGrounding(grounding); }
    }

    /// <summary>
    /// Leaves the wholly buried pieces out of a kit's solve (<see cref="BuriedPieces.Omit"/> over the support rule as
    /// <see cref="EvaluatePiecesSupport"/> reads it, emitted rock mounds lifting the ground and never left out themselves);
    /// removed from <paramref name="pieces"/>, returned in their order.
    /// </summary>
    internal static List<StructurePiece> OmitBuried(List<StructurePiece> pieces, Func<int, int, float> vertices)
    {
        Func<int, int, float> effective = WithMoundSurface(vertices, pieces);
        ViaductSupport.Grounding grounding = ViaductSupport.RentGrounding(effective);
        try { return BuriedPieces.Omit(pieces, effective, list => ViaductSupport.Of(grounding, list, ornamentsCarryNothing: true), candidate: IsNotMound); }
        finally { ViaductSupport.ReturnGrounding(grounding); }
    }

    /// <summary>
    /// Computes the effective High-Arch watchtower pier depth taking into account the raised crown elevation
    /// (<c>WaterLevel + HighArchCrownOverWater</c> over sailable water, or <c>deckH + HighArchMinCrownRise</c> otherwise)
    /// so deep-river High-Arch watchtower piers never exceed <see cref="IronPierCeiling"/>.
    /// </summary>
    internal static float HighArchEffectivePierDepth(float pierDepth, float deckH, float waterLevel, bool hasShipWay)
    {
        float desiredTop = hasShipWay
            ? Mathf.Max(deckH + HighArchMinCrownRise, waterLevel + HighArchCrownOverWater)
            : deckH + HighArchMinCrownRise;
        int steps = Math.Max((int)HighArchMinCrownRise, Mathf.CeilToInt(desiredTop - deckH));
        return pierDepth + steps;
    }

    // ---- Matching & solving integration for BridgeStructures ----

    /// <summary>A custom kit that matches a crossing, and the biome it matched in: of the biomes it belongs in, the one the
    /// most of the crossing stands in (<see cref="RoadBiome.Tally.Most"/>), read for its least distance from the world's
    /// centre and handed to its solver (<see cref="BridgeKitContext.Biome"/>).</summary>
    internal readonly struct KitMatch
    {
        public readonly RegisteredKit Kit;
        public readonly Heightmap.Biome Biome;

        public KitMatch(RegisteredKit kit, Heightmap.Biome biome)
        {
            Kit = kit;
            Biome = biome;
        }
    }

    /// <summary>Whether any registered custom parametric bridge kit fits <paramref name="crossing"/>.</summary>
    public static bool Fits(RoadCrossing crossing, WorldGenerator world, RoadRules rules) =>
        TryMatch(crossing, world, rules, isViaduct: false, out _);

    /// <summary>Whether any registered custom parametric viaduct kit fits <paramref name="crossing"/>.</summary>
    public static bool FitsViaduct(RoadCrossing crossing, WorldGenerator world, RoadRules rules) =>
        TryMatch(crossing, world, rules, isViaduct: true, out _);

    internal static bool TryMatch(RoadCrossing crossing, WorldGenerator world, RoadRules rules, bool isViaduct, out RegisteredKit? selected)
    {
        List<KitMatch>? ordered = Matches(crossing, world, rules, isViaduct);
        selected = ordered != null && ordered.Count > 0 ? ordered[0].Kit : null;
        return selected != null;
    }

    /// <summary>The deepest deck of the custom kits that match <paramref name="crossing"/> (<see cref="RegisteredKit.DeckDepth"/>),
    /// the envelope the ground under its deck is cut to and a pass under it keeps clear; 0 where none matches.</summary>
    internal static float DeepestDeck(RoadCrossing crossing, WorldGenerator world, RoadRules rules, bool isViaduct)
    {
        List<KitMatch>? ordered = Matches(crossing, world, rules, isViaduct);
        float depth = 0f;
        if (ordered != null)
            for (int i = 0; i < ordered.Count; i++) depth = Mathf.Max(depth, ordered[i].Kit.DeckDepth);
        return depth;
    }

    /// <summary>One crossing's custom-kit readings while its structure is solved (<see cref="Remember"/>): its matches, and the
    /// candidate the support check found holding with its pieces, so the solve that follows neither matches nor solves and
    /// checks the kits again.</summary>
    internal sealed class Remembered
    {
        public readonly RoadCrossing Crossing;
        public readonly WorldGenerator World;
        public readonly RoadRules Rules;
        public readonly RegisteredKit[] Snapshot;
        public readonly List<KitMatch>?[] Ordered = new List<KitMatch>?[2];
        public readonly bool[] Matched = new bool[2];
        public readonly Holding?[] Held = new Holding?[2];

        public Remembered(RoadCrossing crossing, WorldGenerator world, RoadRules rules, RegisteredKit[] snapshot)
        {
            Crossing = crossing;
            World = world;
            Rules = rules;
            Snapshot = snapshot;
        }
    }

    /// <summary>The candidate a support check found holding, with the pieces it read (each handed out once).</summary>
    internal sealed class Holding
    {
        public readonly KitMatch Match;
        public List<StructurePiece>? Whole, Built;

        public Holding(KitMatch match, List<StructurePiece> whole, List<StructurePiece> built)
        {
            Match = match;
            Whole = whole;
            Built = built;
        }
    }

    [ThreadStatic] private static Remembered? t_remembered;

    /// <summary>A crossing's solve, while its readings are remembered (<see cref="Remember"/>); disposing it forgets them.</summary>
    internal readonly struct Remembering : IDisposable
    {
        private readonly Remembered? m_previous;
        private readonly bool m_active;

        internal Remembering(Remembered? previous)
        {
            m_previous = previous;
            m_active = true;
        }

        public void Dispose()
        {
            if (m_active) t_remembered = m_previous;
        }
    }

    /// <summary>Remembers <paramref name="crossing"/>'s custom-kit matches and its held candidate on this thread until disposed
    /// (BridgeStructures' solve of one crossing: its kit's choice, then its pieces). Nothing where no custom kit is registered.</summary>
    internal static Remembering Remember(RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        RegisteredKit[] snapshot = s_snapshot;
        if (snapshot.Length == 0 || crossing == null || world == null) return default;
        Remembered? previous = t_remembered;
        t_remembered = new Remembered(crossing, world, rules, snapshot);
        return new Remembering(previous);
    }

    private static Remembered? RememberedFor(RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        Remembered? r = t_remembered;
        return r != null && ReferenceEquals(r.Crossing, crossing) && ReferenceEquals(r.World, world)
            && ReferenceEquals(r.Rules, rules) && ReferenceEquals(r.Snapshot, s_snapshot) ? r : null;
    }

    /// <summary>The custom kits that match <paramref name="crossing"/>, in their drawn order (<see cref="MatchOrderedCore"/>),
    /// read once per solve where it is remembered.</summary>
    private static List<KitMatch>? Matches(RoadCrossing crossing, WorldGenerator world, RoadRules rules, bool isViaduct)
    {
        Remembered? r = RememberedFor(crossing, world, rules);
        int slot = isViaduct ? 1 : 0;
        if (r != null && r.Matched[slot]) return r.Ordered[slot];
        List<KitMatch>? ordered = MatchOrderedCore(crossing, world, rules, isViaduct);
        if (r != null)
        {
            r.Matched[slot] = true;
            r.Ordered[slot] = ordered;
        }
        return ordered;
    }

    private static List<KitMatch>? MatchOrderedCore(RoadCrossing crossing, WorldGenerator world, RoadRules rules, bool isViaduct)
    {
        if (crossing == null || world == null) return null;

        // No custom kit registered: nothing read (before IsViaduct / HasDeck).
        RegisteredKit[] kits = SnapshotKits();
        if (kits.Length == 0) return null;

        if (isViaduct ? !BridgeStructures.IsViaduct(crossing, world, rules) : !BridgeStructures.HasDeck(crossing))
            return null;

        float builtLength = BridgeLayout.BuiltLength(crossing.Width);
        if (builtLength < MinSpanMeters) return null;

        float originDistSq = crossing.FromBank.x * crossing.FromBank.x + crossing.FromBank.y * crossing.FromBank.y;

        // Span and world radius first, before any terrain, biome or ship's-way reading.
        bool anyCandidate = false;
        for (int i = 0; i < kits.Length; i++)
        {
            RegisteredKit k = kits[i];
            if (k.IsViaduct != isViaduct) continue;
            if (builtLength < k.MinSpan || builtLength > k.MaxSpan) continue;
            float least = k.LeastWorldRadius;
            if (least > 0f && originDistSq < least * least) continue;
            anyCandidate = true;
            break;
        }
        if (!anyCandidate) return null;

        Func<Vector2, float> groundAt = StructureGround.At(world, rules);
        float deckH = isViaduct
            ? DvergrViaduct.DeckHeight(crossing, world, rules)
            : BridgeLayout.WoodDeckHeight(crossing, world);
        bool isFreeSpan = !isViaduct && BridgeLayout.IsFreeSpan(crossing, world);

        ResolveEffectiveDeckSpan(crossing, world, isViaduct, null, null, out Vector2 deckOrigin, out builtLength, out float originShift);
        if (builtLength < MinSpanMeters) return null;

        float pierDepth = isViaduct
            ? MeasurePierDepth(deckOrigin, crossing.Direction, builtLength, deckH, groundAt)
            : BridgeLayout.PierHeight(crossing, world);
        float clearance = isViaduct ? pierDepth : deckH - crossing.WaterLevel;

        // Span, clearance, pier depth and biome before any context: the crossing's biomes read once for every kit.
        RoadBiome.Tally? tally = null;
        List<KitMatch>? cheap = null;
        bool needContext = false;
        for (int i = 0; i < kits.Length; i++)
        {
            RegisteredKit k = kits[i];
            if (k.IsViaduct != isViaduct) continue;
            if (builtLength < k.MinSpan || builtLength > k.MaxSpan) continue;
            if (clearance < k.MinClearance) continue;
            // A free span (<= 16 m) places no piers in the deep channel (only bank abutments), so channel pierDepth does not disqualify it;
            // SupportGraph verifies every actual emitted piece in CheckSupport.
            if (!isFreeSpan && pierDepth > k.MaxPierHeight) continue;
            tally ??= RoadBiome.TallyAlong(crossing.FromBank, crossing.ToBank, world);
            if (!tally.LeansTo(k.Biomes)) continue;
            Heightmap.Biome matched = tally.Most(k.Biomes);
            float radius = k.MinWorldRadiusIn(matched);
            if (radius > 0f && originDistSq < radius * radius) continue;
            cheap ??= new List<KitMatch>(4);
            cheap.Add(new KitMatch(k, matched));
            if (k.FitFilter != null || k.IsHighArch) needContext = true;
        }

        if (cheap == null || cheap.Count == 0) return null;

        var pool = cheap;
        if (needContext)
        {
            bool overWater = !crossing.ValleyJump || crossing.RiverbedHeight < crossing.WaterLevel;
            var (nearEnd, farEnd) = ResolveEnds(crossing, world, rules, isViaduct);
            float nearBankY = groundAt(deckOrigin), farBankY = groundAt(deckOrigin + crossing.Direction * builtLength);
            pool = new List<KitMatch>(cheap.Count);
            for (int i = 0; i < cheap.Count; i++)
            {
                KitMatch m = cheap[i];
                RegisteredKit k = m.Kit;
                if (k.FitFilter != null || k.IsHighArch)
                {
                    // The kit's own fit on the crossing's context: the one reading the validator asks too (TryEvaluateKitFit).
                    BridgeLayout.ShipWay? localShipWay = ShiftShipWay(ShipWayFor(k, crossing, world, isFreeSpan), originShift);
                    BridgeKitContext kitCtx = BuildCrossingContext(crossing, world.GetSeed(), deckOrigin, builtLength, originShift, deckH,
                        m.Biome, localShipWay, isViaduct, k.MaxPierHeight, weathered: false, openGap: !crossing.ValleyJump || localShipWay != null,
                        pierDepth, clearance, nearBankY, farBankY, overWater, isFreeSpan, nearEnd, farEnd, rules.MinViaductPier);
                    if (!TryEvaluateKitFit(k, kitCtx)) continue;
                }
                pool.Add(m);
            }
        }

        if (pool.Count == 0) return null;
        return WeightedOrder(crossing, world.GetSeed(), pool, m => m.Kit.Weight);
    }

    /// <summary>A kit's own fit on a crossing's context: its least distance from the world's centre in the biome it matched
    /// (<see cref="BridgeKitContext.Biome"/>), a high arch's watchtower piers under the iron ceiling, and its fit filter.</summary>
    internal static bool TryEvaluateKitFit(RegisteredKit kit, in BridgeKitContext ctx)
    {
        float radius = kit.MinWorldRadiusIn(ctx.Biome);
        if (radius > 0f && ctx.OriginDistanceFromCenter < radius)
            return false;
        if (kit.IsHighArch && !ctx.IsFreeSpan)
        {
            bool hasShip = ctx.HasOpenNavGap || (ctx.ShipWayCentre >= 0f && (ctx.ShipWayDeckWidth >= 0f || ctx.ShipWayPierWidth > 0f));
            if (HighArchEffectivePierDepth(ctx.PierDepth, ctx.DeckHeight, ctx.WaterLevel, hasShip) > IronPierCeiling)
                return false;
        }
        return kit.FitFilter == null || TryEvaluateFitFilter(kit, ctx);
    }

    private static bool TryEvaluateFitFilter(RegisteredKit kit, in BridgeKitContext ctx)
    {
        if (kit.FitFilter == null) return true;
        try
        {
            return kit.FitFilter(ctx);
        }
        catch (Exception ex)
        {
            WarnOnce(kit.Id, $"fitFilter threw {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Solves <paramref name="crossing"/> in its matched custom bridge kit (falling through matching custom kits in deterministic weighted order), or returns empty on failure.</summary>
    public static List<StructurePiece> Solve(RoadCrossing crossing, WorldGenerator world, int seed, bool weathered, bool openGap, RoadRules rules) =>
        SolveMatched(crossing, world, seed, weathered, openGap, rules, isViaduct: false);

    /// <summary>Solves <paramref name="crossing"/> in its matched custom viaduct kit (falling through matching custom kits in deterministic weighted order), or returns empty on failure.</summary>
    public static List<StructurePiece> SolveViaduct(RoadCrossing crossing, WorldGenerator world, int seed, bool weathered, bool openGap, RoadRules rules) =>
        SolveMatched(crossing, world, seed, weathered, openGap, rules, isViaduct: true);

    private static List<StructurePiece> SolveMatched(RoadCrossing crossing, WorldGenerator world, int seed, bool weathered, bool openGap, RoadRules rules, bool isViaduct)
    {
        bool wearOn = StructureWear.Enabled(rules);
        // The support check of this solve found its candidate holding: its pieces, not solved and checked again.
        if (RememberedFor(crossing, world, rules)?.Held[isViaduct ? 1 : 0] is Holding holding)
        {
            if (!weathered && !openGap && holding.Whole is List<StructurePiece> w)
            {
                holding.Whole = null;
                return w;
            }
            if (weathered == wearOn && openGap && holding.Built is List<StructurePiece> b)
            {
                holding.Built = null;
                return b;
            }
            return SolveSpecific(holding.Match.Kit, crossing, world, seed, weathered, openGap, rules, out _, biome: holding.Match.Biome);
        }

        List<KitMatch>? ordered = Matches(crossing, world, rules, isViaduct);
        if (ordered == null || ordered.Count == 0)
            return new List<StructurePiece>();

        if (ordered.Count == 1)
            return SolveSpecific(ordered[0].Kit, crossing, world, seed, weathered, openGap, rules, out _, biome: ordered[0].Biome);

        // Multiple custom kits match: follow the exact same deterministic support-verified order as CheckSupport
        // so a failing higher-priority kit falls through cleanly to the next matching custom kit.
        Func<int, int, float> vertices = StructureGround.Vertices(world, rules);
        for (int i = 0; i < ordered.Count; i++)
        {
            KitMatch m = ordered[i];
            List<StructurePiece> whole = SolveSpecific(m.Kit, crossing, world, seed, weathered: false, openGap: false, rules, out _, biome: m.Biome);
            if (whole.Count == 0) continue;
            List<StructurePiece> built = SolveSpecific(m.Kit, crossing, world, seed, weathered: wearOn, openGap: true, rules, out _, biome: m.Biome);
            if (!CandidateHolds(whole, built, vertices, out _)) continue;

            if (!weathered && !openGap) return whole;
            if (weathered == wearOn && openGap) return built;
            List<StructurePiece> requested = SolveSpecific(m.Kit, crossing, world, seed, weathered, openGap, rules, out _, biome: m.Biome);
            if (requested.Count > 0) return requested;
        }
        return new List<StructurePiece>();
    }

    private static bool CandidateHolds(
        List<StructurePiece> whole,
        List<StructurePiece> built,
        Func<int, int, float> vertices,
        out List<ViaductSupport.Held>? combinedHeld)
    {
        combinedHeld = null;
        if (whole.Count == 0 || built.Count == 0) return false;
        if (StructureGround.FirstOnUnknownGround(whole, vertices) != null
            || StructureGround.FirstOnUnknownGround(built, vertices) != null)
            return true; // Ground not known is no verdict; matches BridgeStructures.CheckSupport.
        List<ViaductSupport.Held> wholeCheck = EvaluatePiecesSupport(whole, vertices);
        for (int i = 0; i < wholeCheck.Count; i++)
            if (wholeCheck[i].Falls && !wholeCheck[i].ThroughUnread) return false;
        List<ViaductSupport.Held> builtCheck = EvaluatePiecesSupport(built, vertices);
        for (int i = 0; i < builtCheck.Count; i++)
            if (builtCheck[i].Falls && !builtCheck[i].ThroughUnread) return false;
        combinedHeld = new List<ViaductSupport.Held>(wholeCheck.Count + builtCheck.Count);
        combinedHeld.AddRange(wholeCheck);
        combinedHeld.AddRange(builtCheck);
        return true;
    }

    /// <summary>Support-check helper for <see cref="BridgeStructures.CheckSupport"/> on <see cref="BridgeStructures.Kit.Custom"/>
    /// and <see cref="BridgeStructures.Kit.CustomViaduct"/>. Iterates matching custom kits in deterministic weighted order
    /// without replacement until one passes support verification, returning pre-evaluated <paramref name="evaluatedHeld"/>
    /// to avoid running <see cref="SupportGraph"/> twice. The candidate it settles on is remembered for the solve that follows
    /// (<see cref="Remember"/>).</summary>
    internal static void CheckSupport(
        RoadCrossing crossing,
        WorldGenerator world,
        RoadRules rules,
        bool isViaduct,
        out bool fits,
        out float margin,
        out string unit,
        out List<StructurePiece> whole,
        out List<StructurePiece> built,
        out List<ViaductSupport.Held>? evaluatedHeld)
    {
        unit = isViaduct ? "m under the custom viaduct pier ceiling" : "m under the custom kit pier ceiling";
        evaluatedHeld = null;
        List<KitMatch>? ordered = Matches(crossing, world, rules, isViaduct);
        if (ordered == null || ordered.Count == 0)
        {
            fits = false;
            margin = float.NegativeInfinity;
            whole = new List<StructurePiece>();
            built = new List<StructurePiece>();
            return;
        }

        float deckH = isViaduct ? DvergrViaduct.DeckHeight(crossing, world, rules) : BridgeLayout.WoodDeckHeight(crossing, world);
        bool isFreeSpan = !isViaduct && BridgeLayout.IsFreeSpan(crossing, world);
        // Align pier-depth measurement span identically with MatchOrderedCore (using DvergrViaduct.EdgesOf for viaducts).
        ResolveEffectiveDeckSpan(crossing, world, isViaduct, null, null, out Vector2 deckOrigin, out float effectiveLen, out _);
        float pierH = isViaduct
            ? MeasurePierDepth(deckOrigin, crossing.Direction, effectiveLen, deckH, StructureGround.At(world, rules))
            : BridgeLayout.PierHeight(crossing, world);

        int seed = world.GetSeed();
        bool wearOn = StructureWear.Enabled(rules);
        Func<int, int, float> vertices = StructureGround.Vertices(world, rules);
        Remembered? remembered = RememberedFor(crossing, world, rules);
        int slot = isViaduct ? 1 : 0;

        bool firstCaptured = false;
        bool firstFits = false;
        float firstMargin = float.NegativeInfinity;
        List<StructurePiece>? firstWhole = null;
        List<StructurePiece>? firstBuilt = null;

        for (int i = 0; i < ordered.Count; i++)
        {
            KitMatch m = ordered[i];
            RegisteredKit kit = m.Kit;
            float candMargin = kit.MaxPierHeight - pierH;
            if (kit.IsHighArch)
            {
                bool hasShip = !isViaduct && !isFreeSpan && ShipWayFor(kit, crossing, world, isFreeSpan).HasValue;
                candMargin = Mathf.Min(candMargin, IronPierCeiling - HighArchEffectivePierDepth(pierH, deckH, crossing.WaterLevel, hasShip));
            }
            bool candFits = isFreeSpan || candMargin >= 0f;
            List<StructurePiece> candWhole = candFits
                ? SolveSpecific(kit, crossing, world, seed, weathered: false, openGap: false, rules, out _, biome: m.Biome)
                : new List<StructurePiece>();
            List<StructurePiece> candBuilt = candFits && candWhole.Count > 0
                ? SolveSpecific(kit, crossing, world, seed, weathered: wearOn, openGap: true, rules, out _, biome: m.Biome)
                : new List<StructurePiece>();
            if (candWhole.Count == 0 || candBuilt.Count == 0) candFits = false;

            if (!firstCaptured)
            {
                firstCaptured = true;
                firstFits = candFits;
                firstMargin = candMargin;
                firstWhole = candWhole;
                firstBuilt = candBuilt;
            }

            if (ordered.Count == 1)
            {
                fits = candFits;
                margin = candMargin;
                whole = candWhole;
                built = candBuilt;
                if (candFits && remembered != null) remembered.Held[slot] = new Holding(m, CopyOf(candWhole), CopyOf(candBuilt));
                return;
            }

            if (candFits && CandidateHolds(candWhole, candBuilt, vertices, out List<ViaductSupport.Held>? held))
            {
                fits = true;
                margin = candMargin;
                whole = candWhole;
                built = candBuilt;
                evaluatedHeld = held;
                if (remembered != null) remembered.Held[slot] = new Holding(m, CopyOf(candWhole), CopyOf(candBuilt));
                return;
            }
        }

        fits = firstFits;
        margin = firstMargin;
        whole = firstWhole ?? new List<StructurePiece>();
        built = firstBuilt ?? new List<StructurePiece>();
    }

    /// <summary>A fresh copy of each of <paramref name="pieces"/>: what the check read stays its own, the solve lays its copy.</summary>
    private static List<StructurePiece> CopyOf(List<StructurePiece> pieces) => pieces.ConvertAll(p => p.Clone());

    /// <summary>
    /// Solves a specific <see cref="RegisteredKit"/> on <paramref name="crossing"/>, validating prefabs &amp; coordinates,
    /// transforming from bridge-local space to world space, and pruning wholly buried pieces via <see cref="BuriedPieces.Omit"/>.
    /// <paramref name="biome"/> is the biome it matched in (<see cref="KitMatch.Biome"/>), read from the crossing where not given.
    /// </summary>
    internal static List<StructurePiece> SolveSpecific(
        RegisteredKit kit,
        RoadCrossing crossing,
        WorldGenerator world,
        int seed,
        bool weathered,
        bool openGap,
        RoadRules rules,
        out string? error,
        Func<string, bool>? prefabExists = null,
        float? overrideDeckHeight = null,
        bool runBuriedOmit = true,
        Heightmap.Biome? biome = null)
    {
        if (kit == null || crossing == null || world == null)
        {
            error = "invalid arguments";
            return new List<StructurePiece>();
        }
        float deckH = overrideDeckHeight ?? (kit.IsViaduct
            ? DvergrViaduct.DeckHeight(crossing, world, rules)
            : BridgeLayout.WoodDeckHeight(crossing, world));
        Heightmap.Biome matched = biome ?? MatchedBiome(kit, crossing, world);
        bool isFreeSpan = !kit.IsViaduct && BridgeLayout.IsFreeSpan(crossing, world);
        BridgeLayout.ShipWay? shipWay = ShipWayFor(kit, crossing, world, isFreeSpan);
        var (nearEnd, farEnd) = ResolveEnds(crossing, world, rules, kit.IsViaduct);
        Func<Vector2, float> groundAtWorld = StructureGround.At(world, rules);
        Func<int, int, float> vertices = StructureGround.Vertices(world, rules);
        return SolveOnGround(kit, crossing, seed, deckH, matched, groundAtWorld, vertices, shipWay, weathered, openGap, out error, prefabExists, runBuriedOmit,
            isFreeSpan, nearEnd, farEnd, rules.MinViaductPier);
    }

    /// <summary>The biome <paramref name="kit"/> matches <paramref name="crossing"/> in (<see cref="KitMatch.Biome"/>): of its
    /// biomes, the one the most of the crossing stands in; its first biome where the crossing stands in none.</summary>
    internal static Heightmap.Biome MatchedBiome(RegisteredKit kit, RoadCrossing crossing, WorldGenerator world)
    {
        Heightmap.Biome most = RoadBiome.TallyAlong(crossing.FromBank, crossing.ToBank, world).Most(kit.Biomes);
        return most != Heightmap.Biome.None ? most : RoadBiome.FirstLandBiome(kit.Biomes);
    }

    /// <summary>The ship's way <paramref name="kit"/> is solved over on <paramref name="crossing"/>: the ship's way
    /// (<see cref="BridgeLayout.NavigationChannel(RoadCrossing, WorldGenerator, float, float, float)"/>) for its deck's depth and
    /// its structure's top over the deck (<see cref="RegisteredKit.DeckDepth"/>, <see cref="RegisteredKit.TopOverDeck"/>),
    /// a viaduct's on the Dvergr viaduct's deck (<see cref="DvergrViaduct.ShipWayUnder(RoadCrossing, WorldGenerator, float, float)"/>),
    /// a bridge's on the wooden deck unless it is a free span (<paramref name="isFreeSpan"/>).</summary>
    internal static BridgeLayout.ShipWay? ShipWayFor(RegisteredKit kit, RoadCrossing crossing, WorldGenerator world, bool isFreeSpan)
    {
        if (kit.IsViaduct) return DvergrViaduct.ShipWayUnder(crossing, world, kit.DeckDepth, kit.TopOverDeck);
        if (crossing.Kind != CrossingKind.Bridge || isFreeSpan) return null;
        float deck = BridgeLayout.DeckHeight(crossing, world);
        return BridgeLayout.NavigationChannel(crossing, world, deck - kit.DeckDepth, deck, kit.TopOverDeck);
    }

    /// <summary>Pure-ground solve core shared by live world solves and offline/in-game validation.</summary>
    internal static List<StructurePiece> SolveOnGround(
        RegisteredKit kit,
        RoadCrossing crossing,
        int seed,
        float deckH,
        Heightmap.Biome biome,
        Func<Vector2, float> groundAtWorld,
        Func<int, int, float> vertices,
        BridgeLayout.ShipWay? shipWay,
        bool weathered,
        bool openGap,
        out string? error,
        Func<string, bool>? prefabExists = null,
        bool runBuriedOmit = true,
        bool isFreeSpan = false,
        StructureEnds.End? resolvedNearEnd = null,
        StructureEnds.End? resolvedFarEnd = null,
        float minViaductPier = DvergrViaduct.DefaultMinViaductPier) =>
        SolveOnGroundCore(kit, crossing, seed, deckH, biome, groundAtWorld, vertices, shipWay, weathered, openGap, out error, out _,
            prefabExists, runBuriedOmit, isFreeSpan, resolvedNearEnd, resolvedFarEnd, minViaductPier, refuseShipBands: true);

    /// <summary><see cref="SolveOnGround"/>, with the context its kit was solved in (<paramref name="context"/>); a kit whose pieces
    /// stand in the ship's bands refused where <paramref name="refuseShipBands"/> (the validator reads each such piece itself).</summary>
    private static List<StructurePiece> SolveOnGroundCore(
        RegisteredKit kit,
        RoadCrossing crossing,
        int seed,
        float deckH,
        Heightmap.Biome biome,
        Func<Vector2, float> groundAtWorld,
        Func<int, int, float> vertices,
        BridgeLayout.ShipWay? shipWay,
        bool weathered,
        bool openGap,
        out string? error,
        out BridgeKitContext context,
        Func<string, bool>? prefabExists,
        bool runBuriedOmit,
        bool isFreeSpan,
        StructureEnds.End? resolvedNearEnd,
        StructureEnds.End? resolvedFarEnd,
        float minViaductPier,
        bool refuseShipBands)
    {
        error = null;
        context = default;
        var empty = new List<StructurePiece>();
        if (kit == null || crossing == null || groundAtWorld == null || vertices == null) { error = "invalid arguments"; return empty; }

        Vector2 dir = crossing.Direction;
        float crossingYaw = BridgeLayout.YawDegrees(dir);
        Vector2 right = new(dir.y, -dir.x);
        // Align bridge-local [0, builtLength] cleanly onto [nearEnd.Edge, farEnd.Edge] whenever both structure ends
        // are known (regular bridges already have nearEnd.Edge == FromBank and span == BuiltLength; viaducts use
        // DvergrViaduct's 2 m module / BayDeckReach grid which can start before FromBank and extend past ToBank).
        ResolveDeckSpan(crossing, resolvedNearEnd, resolvedFarEnd, out Vector2 from, out float builtLength, out float originShift);
        BridgeLayout.ShipWay? localShipWay = ShiftShipWay(shipWay, originShift);

        float pierDepth = MeasurePierDepth(from, dir, builtLength, deckH, groundAtWorld);
        float clearance = kit.IsViaduct ? pierDepth : deckH - crossing.WaterLevel;
        bool overWater = !crossing.ValleyJump || crossing.RiverbedHeight < crossing.WaterLevel;
        float nearBankY = groundAtWorld(from);
        float farBankY = groundAtWorld(from + dir * builtLength);

        BridgeKitContext ctx = BuildCrossingContext(crossing, seed, from, builtLength, originShift, deckH, biome, localShipWay, kit.IsViaduct,
            kit.MaxPierHeight, weathered, openGap, pierDepth, clearance, nearBankY, farBankY, overWater,
            isFreeSpan, resolvedNearEnd, resolvedFarEnd, minViaductPier);
        context = ctx;

        Func<float, float, float> groundAtUV = (u, v) =>
        {
            if (!IsFinite(u) || !IsFinite(v)) return float.NaN;
            return groundAtWorld(from + dir * u + right * v);
        };

        IReadOnlyList<BridgePieceSpec>? rawPieces;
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

        if (rawPieces == null || rawPieces.Count == 0)
        {
            error = "solver returned no pieces";
            return empty;
        }
        if (rawPieces.Count > MaxCustomPieces)
        {
            error = $"piece count {rawPieces.Count} exceeds cap {MaxCustomPieces}";
            WarnOnce(kit.Id, error);
            return empty;
        }

        Func<string, bool>? checkPrefab = prefabExists ?? LivePrefabChecker();
        var pieces = new List<StructurePiece>(rawPieces.Count);

        for (int i = 0; i < rawPieces.Count; i++)
        {
            if (!TryBuildPiece(
                rawPieces[i], i, from, dir, right, crossingYaw, deckH, kit.IsViaduct,
                clampWeatheredHealth: weathered, checkPrefab: checkPrefab, out StructurePiece? sp, out string? pieceErr))
            {
                error = pieceErr;
                WarnOnce(kit.Id, error!);
                return empty;
            }
            pieces.Add(sp!);
        }

        if (runBuriedOmit && pieces.Count > 0)
            OmitBuried(pieces, vertices);

        // Laid with its way open, a kit holds the ship's lane or is refused, as any kit that cannot hold it is.
        if (refuseShipBands && openGap && localShipWay is BridgeLayout.ShipWay lane
            && FirstInShipBands(pieces, from, dir, crossing.WaterLevel, lane.Centre) is StructurePiece inLane)
        {
            error = FormattableString.Invariant($"{inLane.Prefab} at ({inLane.Position.x:F1}, {inLane.Position.y:F1}, {inLane.Position.z:F1}) stands in the ship's way");
            return empty;
        }

        return pieces;
    }

    private static (StructureEnds.End? near, StructureEnds.End? far) ResolveEnds(RoadCrossing crossing, WorldGenerator world, RoadRules rules, bool isViaduct)
    {
        if (crossing.FromEnd is StructureEnds.End fn && fn.IsSet && crossing.ToEnd is StructureEnds.End ft && ft.IsSet)
            return (fn, ft);
        if (isViaduct)
        {
            var (n, f) = DvergrViaduct.Ends(crossing, world, rules);
            return (n.IsSet ? n : crossing.FromEnd, f.IsSet ? f : crossing.ToEnd);
        }
        var (bn, bf) = BridgeStructures.Ends(crossing, world, rules);
        return (bn.IsSet ? bn : crossing.FromEnd, bf.IsSet ? bf : crossing.ToEnd);
    }

    private static void ResolveEffectiveDeckSpan(
        RoadCrossing crossing,
        WorldGenerator world,
        bool isViaduct,
        StructureEnds.End? knownNearEnd,
        StructureEnds.End? knownFarEnd,
        out Vector2 deckOrigin,
        out float builtLength,
        out float originShift)
    {
        deckOrigin = crossing.FromBank;
        builtLength = BridgeLayout.BuiltLength(crossing.Width);
        originShift = 0f;
        if (knownNearEnd is StructureEnds.End kne && kne.IsStructure && knownFarEnd is StructureEnds.End kfe && kfe.IsStructure)
        {
            ResolveDeckSpan(crossing, kne, kfe, out deckOrigin, out builtLength, out originShift);
        }
        else if (isViaduct)
        {
            var (ne, fe) = DvergrViaduct.EdgesOf(crossing, world);
            float na = crossing.Along(ne), fa = crossing.Along(fe);
            if (fa > na + 0.5f)
            {
                deckOrigin = ne;
                builtLength = fa - na;
                originShift = na;
            }
        }
        else if (crossing.FromEnd is StructureEnds.End cne && cne.IsStructure && crossing.ToEnd is StructureEnds.End cfe && cfe.IsStructure)
        {
            ResolveDeckSpan(crossing, cne, cfe, out deckOrigin, out builtLength, out originShift);
        }
    }

    private static void ResolveDeckSpan(
        RoadCrossing crossing,
        StructureEnds.End? nearEnd,
        StructureEnds.End? farEnd,
        out Vector2 deckOrigin,
        out float deckLength,
        out float originShift)
    {
        deckOrigin = crossing.FromBank;
        deckLength = BridgeLayout.BuiltLength(crossing.Width);
        originShift = 0f;
        if (nearEnd is StructureEnds.End ne && ne.IsStructure
            && farEnd is StructureEnds.End fe && fe.IsStructure)
        {
            float nearAlong = crossing.Along(ne.Edge);
            float farAlong = crossing.Along(fe.Edge);
            if (farAlong > nearAlong + 0.5f)
            {
                deckOrigin = ne.Edge;
                deckLength = farAlong - nearAlong;
                originShift = nearAlong;
            }
        }
    }

    private static BridgeLayout.ShipWay? ShiftShipWay(BridgeLayout.ShipWay? shipWay, float originShift) =>
        shipWay is BridgeLayout.ShipWay sw && Mathf.Abs(originShift) > 1e-4f
            ? new BridgeLayout.ShipWay(sw.Centre - originShift, sw.DeckWidth, sw.PierWidth)
            : shipWay;

    private static BridgeKitContext BuildCrossingContext(
        RoadCrossing crossing,
        int seed,
        Vector2 deckOrigin,
        float builtLength,
        float originShift,
        float deckH,
        Heightmap.Biome biome,
        BridgeLayout.ShipWay? shipWay,
        bool isViaduct,
        float maxPierHeight,
        bool weathered,
        bool openGap,
        float pierDepth,
        float clearance,
        float nearBankY,
        float farBankY,
        bool overWater,
        bool isFreeSpan,
        StructureEnds.End? resolvedNearEnd,
        StructureEnds.End? resolvedFarEnd,
        float minViaductPier)
    {
        Vector2 from = deckOrigin;
        bool isFordSpan = crossing.Kind == CrossingKind.Ford && crossing.Style == FordStyle.Span;
        // Deck navigation gap matches BridgeLayout.InNavigationGap (zero when DeckWidth == 0 so ships sail under a continuous deck).
        float deckGapHalf = shipWay is BridgeLayout.ShipWay sw && sw.DeckWidth > 0f
            ? sw.DeckWidth * 0.5f + BridgeLayout.FairwayClearance
            : 0f;
        float navStart = openGap && shipWay is BridgeLayout.ShipWay swStart && deckGapHalf > 0f ? swStart.Centre - deckGapHalf : -1f;
        float navEnd = openGap && shipWay is BridgeLayout.ShipWay swEnd && deckGapHalf > 0f ? swEnd.Centre + deckGapHalf : -1f;
        int ruinSeed = unchecked(seed ^ BridgeLayout.StableSeed(crossing));
        int crossingSeed = ruinSeed & 0x7FFFFF;

        StructureEnds.End? nearEnd = resolvedNearEnd ?? crossing.FromEnd;
        StructureEnds.End? farEnd = resolvedFarEnd ?? crossing.ToEnd;
        bool nearHasStairs = EndHasStairs(nearEnd, deckH, nearBankY);
        bool farHasStairs = EndHasStairs(farEnd, deckH, farBankY);
        bool nearRowStairs = nearEnd is StructureEnds.End nrs && nrs.IsSet && nrs.RowStairs;
        bool farRowStairs = farEnd is StructureEnds.End frs && frs.IsSet && frs.RowStairs;
        float nearEdgeAlong = nearEnd is StructureEnds.End ne && ne.IsSet ? crossing.Along(ne.Edge) - originShift : 0f;
        float farEdgeAlong = farEnd is StructureEnds.End fe && fe.IsSet ? crossing.Along(fe.Edge) - originShift : builtLength;
        float nearEndRise = nearEnd is StructureEnds.End ner && ner.IsSet ? ner.Rise : (IsFinite(nearBankY) ? Mathf.Max(0f, Mathf.Abs(deckH - nearBankY)) : 0f);
        float farEndRise = farEnd is StructureEnds.End fer && fer.IsSet ? fer.Rise : (IsFinite(farBankY) ? Mathf.Max(0f, Mathf.Abs(deckH - farBankY)) : 0f);

        return new BridgeKitContext
        {
            BuiltLength = builtLength,
            DeckHeight = deckH,
            WaterLevel = crossing.WaterLevel,
            Biome = biome,
            CrossingSeed = crossingSeed,
            WorldSeed = seed,
            RuinSeed = ruinSeed,
            NavGapStart = navStart,
            NavGapEnd = navEnd,
            IsViaduct = isViaduct,
            IsFordSpan = isFordSpan,
            MaxPierHeight = maxPierHeight,
            Weathered = weathered,
            OpenGap = openGap,
            PierDepth = pierDepth,
            Clearance = clearance,
            NearBankY = nearBankY,
            FarBankY = farBankY,
            OverWater = overWater,
            NearEndHasStairs = nearHasStairs,
            FarEndHasStairs = farHasStairs,
            NearEndRowStairs = nearRowStairs,
            FarEndRowStairs = farRowStairs,
            CrossingWidth = crossing.Width,
            FromBankX = from.x,
            FromBankZ = from.y,
            CrossingYaw = BridgeLayout.YawDegrees(crossing.Direction),
            IsFreeSpan = isFreeSpan,
            IsValleyJump = crossing.ValleyJump,
            RiverbedHeight = crossing.RiverbedHeight,
            ShipWayCentre = shipWay is BridgeLayout.ShipWay swc ? swc.Centre : -1f,
            ShipWayDeckWidth = shipWay is BridgeLayout.ShipWay swd ? swd.DeckWidth : -1f,
            ShipWayPierWidth = shipWay is BridgeLayout.ShipWay swp ? swp.PierWidth : -1f,
            NearEdgeAlong = nearEdgeAlong,
            FarEdgeAlong = farEdgeAlong,
            NearEndRise = nearEndRise,
            FarEndRise = farEndRise,
            MinViaductPier = minViaductPier,
        };
    }

    private static bool EndHasStairs(StructureEnds.End? recordedEnd, float deckH, float bankY)
    {
        if (recordedEnd is StructureEnds.End end && end.IsSet)
        {
            // End.Flight is not saved: a flight read back from the saved staircases is DvergrViaduct.FlightAt's.
            return end.Steps != 0 || end.Flight != null || end.RowStairs || DvergrViaduct.FlightAt(end);
        }
        return IsFinite(bankY) && !StairLayout.Walkable(deckH, bankY);
    }

    // ---- Shared piece validation & world transform (zero boxing) ----

    private static bool TryBuildPiece(
        in BridgePieceSpec spec,
        int index,
        Vector2 from,
        Vector2 dir,
        Vector2 right,
        float crossingYaw,
        float deckH,
        bool isViaduct,
        bool clampWeatheredHealth,
        Func<string, bool>? checkPrefab,
        out StructurePiece? piece,
        out string? error)
    {
        piece = null;
        if (string.IsNullOrWhiteSpace(spec.Prefab))
        {
            error = $"piece[{index}]: empty prefab name";
            return false;
        }

        string prefab = spec.Prefab.Trim();
        float u = spec.U;
        float v = spec.V;
        float y = spec.Y;
        float localYaw = spec.Yaw;
        float localPitch = spec.Pitch;
        float localRoll = spec.Roll;
        float health = spec.Health;
        byte role = spec.Role;
        float scale = spec.Scale;

        bool isPierRock = string.Equals(prefab, BuriedPieces.PierRockPrefab, StringComparison.OrdinalIgnoreCase);
        if (isPierRock)
            prefab = BuriedPieces.PierRockPrefab;

        if (checkPrefab != null && !checkPrefab(prefab))
        {
            error = $"piece[{index}]: missing prefab '{prefab}'";
            return false;
        }
        if (!IsFinite(u) || !IsFinite(v) || !IsFinite(y)
            || !IsFinite(localYaw) || !IsFinite(localPitch) || !IsFinite(localRoll)
            || !IsFinite(health) || !IsFinite(scale))
        {
            error = $"piece[{index}]: non-finite coordinate or rotation on '{prefab}'";
            return false;
        }
        if (scale < MinPieceScale || scale > MaxPieceScale)
        {
            error = FormattableString.Invariant($"piece[{index}]: invalid scale ({scale:F2}) on '{prefab}'");
            return false;
        }
        if (Mathf.Abs(u) > MaxSpanMeters * 2f || Mathf.Abs(v) > MaxSpanMeters || Mathf.Abs(y) > 10000f)
        {
            error = FormattableString.Invariant($"piece[{index}]: out-of-range coordinates ({u:F1}, {v:F1}, {y:F1}) on '{prefab}'");
            return false;
        }

        bool nonUnitScale = Mathf.Abs(scale - 1f) > 1e-4f;
        if (nonUnitScale && !isPierRock)
        {
            error = FormattableString.Invariant($"piece[{index}]: non-unit scale ({scale:F2}) on '{prefab}' is only supported on '{BuriedPieces.PierRockPrefab}'");
            return false;
        }

        bool isMound = role == RoleMound || isPierRock;
        if (isMound && (Mathf.Abs(localPitch) > 1e-3f || Mathf.Abs(localRoll) > 1e-3f))
        {
            error = FormattableString.Invariant($"piece[{index}]: non-zero pitch/roll ({localPitch:F1}, {localRoll:F1}) is not allowed on mound '{prefab}'");
            return false;
        }

        Vector2 wp2 = from + dir * u + right * v;
        StructurePieceKind kind = MapRole(role, prefab, y, deckH, isViaduct, out bool isRailing);
        piece = new StructurePiece
        {
            Kind = kind,
            Prefab = prefab,
            Position = new Vector3(wp2.x, y, wp2.y),
            YawDegrees = StairLayout.Wrap(crossingYaw + localYaw),
            PitchDegrees = localPitch,
            RollDegrees = localRoll,
            HealthFraction = clampWeatheredHealth ? Mathf.Clamp(health, 0.05f, 1f) : 1f,
            Railing = isRailing,
            Scale = isPierRock && nonUnitScale ? scale : 1f,
        };
        error = null;
        return true;
    }

    private static StructurePieceKind MapRole(byte role, string prefab, float y, float deckH, bool isViaduct, out bool isRailing)
    {
        isRailing = false;
        switch (role)
        {
            case RoleDeck: return isViaduct ? StructurePieceKind.ViaductDeck : StructurePieceKind.Deck;
            case RolePost: return isViaduct ? StructurePieceKind.ViaductPier : StructurePieceKind.Post;
            case RoleBeam: return StructurePieceKind.Beam;
            case RoleFlair: return StructurePieceKind.Flair;
            case RoleParapet: isRailing = true; return isViaduct ? StructurePieceKind.ViaductParapet : StructurePieceKind.Beam;
            case RoleDebris: return StructurePieceKind.Debris;
            case RoleMound: return StructurePieceKind.ViaductRock;
            case RoleRailingPost: isRailing = true; return isViaduct ? StructurePieceKind.ViaductParapet : StructurePieceKind.Post;
            case RoleParapetSupport: isRailing = false; return isViaduct ? StructurePieceKind.ViaductParapet : StructurePieceKind.Beam;
            default:
                // Auto-classify without ever emitting Stair/StairStep (owned by StructureEnds).
                if (StructurePiece.Scaled(prefab))
                    return StructurePieceKind.ViaductRock;
                string lower = prefab.ToLowerInvariant();
                if (lower.Contains("torch") || lower.Contains("lantern") || lower.Contains("banner")
                    || lower.Contains("brazier") || lower.Contains("demister") || lower.Contains("shield"))
                    return StructurePieceKind.Flair;
                if (IsWalkableDeckPrefab(prefab) && y >= deckH - 0.6f)
                    return isViaduct ? StructurePieceKind.ViaductDeck : StructurePieceKind.Deck;
                if (y < deckH - 0.6f && IsVerticalPierPrefab(prefab))
                    return isViaduct ? StructurePieceKind.ViaductPier : StructurePieceKind.Post;
                if (lower.Contains("pole") || lower.Contains("pillar") || lower.Contains("column"))
                    return isViaduct ? StructurePieceKind.ViaductPier : StructurePieceKind.Post;
                return StructurePieceKind.Beam;
        }
    }

    private static bool IsWalkableDeckPrefab(string prefab)
    {
        string lower = prefab.ToLowerInvariant();
        return lower.Contains("floor") || lower.Contains("stair") || lower.Contains("drawbridge")
            || lower.Contains("dvergrprops_wood_beam") || lower.Contains("bridge");
    }

    private static bool IsVerticalPierPrefab(string prefab)
    {
        string lower = prefab.ToLowerInvariant();
        return lower.Contains("pole") || lower.Contains("pillar") || lower.Contains("column")
            || lower.Contains("stone_wall") || lower.Contains("blackmarble_2x") || lower.Contains("grausten_wall")
            || lower.Contains("grausten_pillar") || lower.Contains("icecube") || lower.Contains("iron_wall");
    }

    /// <summary>Ruin role of the draw among the matching custom kits (<see cref="WeightedOrder"/>), apart from the kit's pick
    /// (<see cref="BridgeLayout.RoleKit"/>): the pick draws <see cref="BridgeStructures.Kit.Custom"/> on a band of its roll, so a
    /// draw on that same roll would reach only the custom kits that band covers.</summary>
    internal const int RoleCustomKit = 37;

    /// <summary>
    /// Orders <paramref name="items"/> deterministically by weighted sampling without replacement so a failing
    /// first choice falls through cleanly to the remaining matching kits in stable priority order.
    /// </summary>
    private static List<T> WeightedOrder<T>(RoadCrossing crossing, int worldSeed, IReadOnlyList<T> items, Func<T, float> weightOf)
    {
        var ordered = new List<T>(items.Count);
        if (items.Count == 0) return ordered;
        if (items.Count == 1) { ordered.Add(items[0]); return ordered; }

        var remaining = new List<T>(items);
        var ruin = new BridgeLayout.Ruin(worldSeed, crossing);
        for (int step = 0; remaining.Count > 1; step++)
        {
            float total = 0f;
            for (int i = 0; i < remaining.Count; i++)
                total += Mathf.Max(0f, weightOf(remaining[i]));

            int chosenIdx;
            if (total <= 0f)
            {
                chosenIdx = (int)(ruin.Roll(step, BridgeLayout.Ruin.Centre, RoleCustomKit) * remaining.Count);
                if (chosenIdx >= remaining.Count) chosenIdx = remaining.Count - 1;
            }
            else
            {
                float target = ruin.Roll(step, BridgeLayout.Ruin.Centre, RoleCustomKit) * total;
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

    private static float MeasurePierDepth(Vector2 deckOrigin, Vector2 dir, float length, float deckH, Func<Vector2, float> groundAt)
    {
        float lowest = float.PositiveInfinity;
        int samples = Mathf.Max(4, Mathf.CeilToInt(length / 4f));
        for (int i = 0; i <= samples; i++)
        {
            Vector2 p = deckOrigin + dir * (length * i / samples);
            float g = groundAt(p);
            if (!float.IsNaN(g) && g < lowest) lowest = g;
        }
        return float.IsPositiveInfinity(lowest) ? 0f : Mathf.Max(0f, deckH - lowest);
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
        ProceduralRoadsPlugin.ProceduralRoadsLogger?.LogWarning($"[BRIDGES] Custom kit '{id}': {message}");
    }

    private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
}
