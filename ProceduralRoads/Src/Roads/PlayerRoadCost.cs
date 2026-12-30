using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>One material requirement line for a player road extension.</summary>
public readonly record struct PlayerRoadMaterial(string PrefabName, string DisplayName, int Count);

/// <summary>Sampled roadbed point used for deterministic cost computation.</summary>
public readonly record struct RoadCostSample(Vector2 Position, float RoadHeight, float NaturalHeight, Heightmap.Biome Biome);

/// <summary>Bridge crossing summary used for deterministic cost computation.</summary>
public readonly record struct BridgeCostInput(float SpanMeters, Heightmap.Biome Biome, bool IsStoneOrAdvanced);

/// <summary>Deterministic material breakdown of a planned or verified player road extension.</summary>
public sealed record PlayerRoadCostBreakdown(
    IReadOnlyList<PlayerRoadMaterial> Items,
    float TotalLengthMeters,
    float HeavyEarthworkMeters,
    int BridgeCount,
    float TotalBridgeSpanMeters,
    int StairCount,
    int StairPieceCount,
    Heightmap.Biome DominantBiome)
{
    public bool IsFree => Items.Count == 0;

    /// <summary>What the road takes to build in one number, to tell two roads apart by (<see cref="PlayerRoadCost.IsBetter"/>): the
    /// carrying weight of its paving, fill, bridges and staircases before the server's cost multiplier, so a road that costs nothing
    /// here has one too.</summary>
    public float Effort { get; init; }

    public string FormatSummary()
    {
        if (Items.Count == 0) return "Free";
        return string.Join(", ", Items.Select(i => string.Format(CultureInfo.InvariantCulture, "{0} {1}", i.Count, i.DisplayName)));
    }
}

/// <summary>
/// Deterministic authoritative material cost calculator for player road extensions.
/// Estimates close vanilla Valheim Hoe + Workbench/Stonecutter build costs across stone paving, fill-only earthwork,
/// bridges, and staircases (using solved structure piece recipes when available), scaled by
/// <see cref="PlayerRoadSettings.CostMultiplier"/> and optional mod extra-cost providers.
/// The one owner of player road material costs (docs/OWNERS.md).
/// </summary>
public static class PlayerRoadCost
{
    /// <summary>Absolute cut or fill depth (metres) above which amber heavy-earthwork preview dots are shown.</summary>
    public const float HeavyEarthworkThreshold = 2.5f;

    /// <summary>Minimum positive fill height (metres) above natural ground before Hoe Raise Ground stone is charged.</summary>
    public const float FillEarthworkThreshold = 0.3f;

    /// <summary>Roadbed unit interval (metres) for paved-road stone estimation.</summary>
    public const float RoadbedUnitMeters = 10f;

    /// <summary>Vanilla Hoe paved road (~1 Stone per 2 m of 4 m wide stone path).</summary>
    public const float BaseStonePer10m = 5f;

    /// <summary>Vanilla Hoe raise ground on fills (~2 Stone per ~0.65 m lift every 2 m = ~1.5 Stone per m length × m fill).</summary>
    public const float FillStonePerMeterSquared = 1.5f;

    /// <summary>Vanilla Workbench wood bridge (~4 m wide wood floors, beams, rails, and posts).</summary>
    public const float WoodBridgeWoodPerMeter = 9f;

    /// <summary>Vanilla Stonecutter stone bridge (~4 m wide stone floors, arches, and piers).</summary>
    public const float StoneBridgeStonePerMeter = 14f;

    /// <summary>Vanilla Mistlands viaduct / marble bridge (~4 m wide black marble deck, arches, piers, and iron framing).</summary>
    public const float MistlandsBridgeMarblePerMeter = 14f;
    public const float MistlandsBridgeIronPerMeter = 1f;

    /// <summary>Fallback per-piece stair cost when solved piece prefabs are unavailable (matches vanilla stone/marble stair pieces).</summary>
    public const float FallbackStairMaterialPerPiece = 6f;

#if !ROADS_TESTS
    /// <summary>Game prefab data cached once on the main thread (lock-free read by planner &amp; verifier threads).</summary>
    private static volatile IReadOnlyDictionary<string, string>? s_displayNames;
    private static volatile IReadOnlyDictionary<string, float>? s_carryWeights;
    private static volatile IReadOnlyDictionary<string, (string prefab, float amount)[]>? s_pieceRecipes;

    private static readonly string[] KnownMaterialPrefabs = { "Stone", "Wood", "RoundLog", "FineWood", "BlackMarble", "Iron", "Coins", "Resin" };
    private static readonly string[] KnownStructurePrefabs =
    {
        "stone_stair", "stone_floor_2x2", "stone_pillar", "stone_arch", "stone_wall_2x1", "stone_wall_1x1",
        "wood_floor", "wood_stair", "wood_beam", "wood_beam_26", "wood_beam_67", "wood_pole2", "wood_wall_roof_top", "wood_beam_1", "wood_pole",
        "iron_floor_2x2", "iron_wall_2x2",
        "blackmarble_2x2x2", "blackmarble_2x2_enforced", "blackmarble_stair", "blackmarble_floor", "blackmarble_column_3",
        "blackmarble_2x2x1", "blackmarble_2x1x1", "blackmarble_arch", "blackmarble_base_1", "blackmarble_out_1",
        "blackmarble_outcorner", "blackmarble_head_big01", "blackmarble_head_big02", "blackmarble_1x1",
    };

    /// <summary>Reads localized material display names, carry weights, and buildable piece recipes once from loaded Valheim prefabs on the main thread.</summary>
    internal static void PrimeFromGamePrefabs()
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var weights = new Dictionary<string, float>(StringComparer.Ordinal);
        var recipes = new Dictionary<string, (string prefab, float amount)[]>(StringComparer.Ordinal);

        static GameObject? FindPrefab(string name)
        {
            GameObject? go = Jotunn.Managers.PrefabManager.Instance != null ? Jotunn.Managers.PrefabManager.Instance.GetPrefab(name) : null;
            if (go != null) return go;
            if (ZNetScene.instance != null && ZNetScene.instance.GetPrefab(name) is { } scenePrefab) return scenePrefab;
            return ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(name) : null;
        }

        void RecordItem(string prefabName, ItemDrop? drop)
        {
            if (string.IsNullOrEmpty(prefabName) || drop == null) return;
            ItemDrop.ItemData.SharedData? shared = drop.m_itemData?.m_shared;
            if (shared == null) return;
            if (!string.IsNullOrEmpty(shared.m_name))
            {
                string localized = Localization.instance != null ? Localization.instance.Localize(shared.m_name) : shared.m_name;
                if (!string.IsNullOrEmpty(localized) && !localized.StartsWith("$", StringComparison.Ordinal))
                    names[prefabName] = localized;
            }
            if (shared.m_weight > 0f) weights[prefabName] = shared.m_weight;
        }

        for (int i = 0; i < KnownMaterialPrefabs.Length; i++)
        {
            string mat = KnownMaterialPrefabs[i];
            GameObject? go = FindPrefab(mat);
            if (go != null && go.TryGetComponent(out ItemDrop drop)) RecordItem(mat, drop);
        }

        for (int i = 0; i < KnownStructurePrefabs.Length; i++)
        {
            string piecePrefab = KnownStructurePrefabs[i];
            GameObject? go = FindPrefab(piecePrefab);
            if (go == null || !go.TryGetComponent(out Piece piece) || piece.m_resources == null || piece.m_resources.Length == 0) continue;
            var list = new List<(string prefab, float amount)>(piece.m_resources.Length);
            for (int r = 0; r < piece.m_resources.Length; r++)
            {
                Piece.Requirement req = piece.m_resources[r];
                if (req?.m_resItem == null || req.m_amount <= 0) continue;
                string resName = Utils.GetPrefabName(req.m_resItem.gameObject);
                if (string.IsNullOrEmpty(resName)) continue;
                list.Add((resName, req.m_amount));
                RecordItem(resName, req.m_resItem);
            }
            if (list.Count > 0) recipes[piecePrefab] = list.ToArray();
        }

        if (names.Count > 0) s_displayNames = names;
        if (weights.Count > 0) s_carryWeights = weights;
        if (recipes.Count > 0) s_pieceRecipes = recipes;
    }
#endif

    /// <summary>What one of a material weighs in a player's pack (read from Valheim item prefabs when loaded).</summary>
    private static float CarryWeight(string prefabName)
    {
#if !ROADS_TESTS
        if (s_carryWeights != null && s_carryWeights.TryGetValue(prefabName, out float w)) return w;
#endif
        return prefabName == "Iron" ? 12f : 2f;
    }

    /// <summary>Two roads that differ in length by less than this are as long as each other: a player reads whole metres.</summary>
    internal const float AsLongMeters = 1f;

    /// <summary>Whether a road is to take the place of one shown: shorter, whatever it takes to build, or as long
    /// (<see cref="AsLongMeters"/>) and less to build (<see cref="PlayerRoadCostBreakdown.Effort"/>). Never a longer one.</summary>
    internal static bool IsBetter(float meters, float effort, float shownMeters, float shownEffort) =>
        meters <= shownMeters - AsLongMeters || meters < shownMeters + AsLongMeters && effort < shownEffort;

    /// <summary>Human-friendly display names for Valheim material prefabs (localized from game prefabs when loaded).</summary>
    public static string DisplayNameFor(string prefabName)
    {
#if !ROADS_TESTS
        if (s_displayNames != null && s_displayNames.TryGetValue(prefabName, out string? localized) && !string.IsNullOrEmpty(localized)) return localized!;
#endif
        return prefabName switch
        {
            "Stone" => "Stone",
            "Wood" => "Wood",
            "RoundLog" => "Core Wood",
            "FineWood" => "Fine Wood",
            "BlackMarble" => "Black Marble",
            "Iron" => "Iron",
            "Coins" => "Coins",
            _ => prefabName,
        };
    }

    /// <summary>
    /// The single owner measuring the full built route length (metres) of a player road extension:
    /// land roadbed segments plus valid decked bridge spans plus new staircase spans.
    /// Shared across client preview, server policy/quotas, HUD, ledger, and API hooks so all agree on one figure
    /// while land, bridge, and stair material pricing remain separate.
    /// </summary>
    public static float MeasureRouteLength(
        IReadOnlyList<RoadSpatialGrid.PlannedPath> paths,
        IReadOnlyList<RoadCrossing> crossings,
        IReadOnlyList<RoadStairSpan> stairs)
    {
        float total = 0f;
        for (int p = 0; p < (paths?.Count ?? 0); p++) total += LengthOf(paths![p]);
        for (int i = 0; i < (crossings?.Count ?? 0); i++) total += LengthOf(crossings![i]);
        for (int i = 0; i < (stairs?.Count ?? 0); i++) total += LengthOf(stairs![i]);
        return total;
    }

    /// <summary>What a piece of roadbed counts for in <see cref="MeasureRouteLength"/>.</summary>
    internal static float LengthOf(RoadSpatialGrid.PlannedPath path)
    {
        if (path.TotalLength > 0f && !float.IsNaN(path.TotalLength) && !float.IsInfinity(path.TotalLength)) return path.TotalLength;
        float length = 0f;
        for (int i = 1; i < path.Points.Count; i++) length += Vector2.Distance(path.Points[i - 1], path.Points[i]);
        return length;
    }

    /// <summary>What a bridge counts for in <see cref="MeasureRouteLength"/>: bank to bank; nothing without a deck.</summary>
    internal static float LengthOf(RoadCrossing c) => !c.Invalid && BridgeStructures.HasDeck(c) ? Vector2.Distance(c.FromBank, c.ToBank) : 0f;

    /// <summary>What a new staircase counts for in <see cref="MeasureRouteLength"/>: end to end, however it turns.</summary>
    internal static float LengthOf(RoadStairSpan st) => st.Existing ? 0f : Vector2.Distance(st.FromPoint, st.ToPoint);

    /// <summary>
    /// Computes the deterministic material cost breakdown from sampled roadbed points, bridges, staircases,
    /// <paramref name="costMultiplier"/>, and optional flat extra-cost strings (<c>"Prefab:Count,..."</c>).
    /// </summary>
    public static PlayerRoadCostBreakdown Compute(
        IReadOnlyList<RoadCostSample> samples,
        IReadOnlyList<BridgeCostInput> bridges,
        int stairCount,
        int stairPieceCount,
        float costMultiplier,
        IEnumerable<string>? extraCostSpecs = null) =>
        ComputeSegments(
            samples.Count > 0 ? new[] { samples } : Array.Empty<IReadOnlyList<RoadCostSample>>(),
            bridges,
            stairCount,
            stairPieceCount,
            stairSpanMeters: 0f,
            costMultiplier,
            extraCostSpecs);

    /// <summary>
    /// Computes deterministic material costs keeping land roadbed segments, bridge spans, and staircases priced separately,
    /// while reporting <see cref="PlayerRoadCostBreakdown.TotalLengthMeters"/> as the full built route length
    /// (land + bridges + staircases).
    /// </summary>
    public static PlayerRoadCostBreakdown ComputeSegments(
        IReadOnlyList<IReadOnlyList<RoadCostSample>> landSegments,
        IReadOnlyList<BridgeCostInput> bridges,
        int stairCount,
        int stairPieceCount,
        float stairSpanMeters,
        float costMultiplier,
        IEnumerable<string>? extraCostSpecs = null,
        IReadOnlyList<string>? stairPiecePrefabs = null,
        IReadOnlyList<string>? bridgePiecePrefabs = null)
    {
        float mult = Mathf.Max(0f, float.IsNaN(costMultiplier) ? 1f : costMultiplier);
        var raw = new Dictionary<string, float>(StringComparer.Ordinal);
        var biomeMeters = new Dictionary<Heightmap.Biome, float>();

        void Add(string prefab, float amount)
        {
            if (amount <= 0f) return;
            raw[prefab] = raw.TryGetValue(prefab, out float cur) ? cur + amount : amount;
        }

        float landLength = 0f;
        float heavyMeters = 0f;

        for (int s = 0; s < landSegments.Count; s++)
        {
            IReadOnlyList<RoadCostSample> samples = landSegments[s];
            for (int i = 1; i < samples.Count; i++)
            {
                RoadCostSample prev = samples[i - 1];
                RoadCostSample cur = samples[i];
                float segLen = Vector2.Distance(prev.Position, cur.Position);
                if (segLen <= 0.001f) continue;

                landLength += segLen;
                Heightmap.Biome biome = cur.Biome != Heightmap.Biome.None ? cur.Biome : prev.Biome;
                biomeMeters[biome] = biomeMeters.TryGetValue(biome, out float bm) ? bm + segLen : segLen;

                // Vanilla Hoe Pave Road: ~1 Stone per 2 m of 4 m wide stone path.
                float units = segLen / RoadbedUnitMeters;
                Add("Stone", units * BaseStonePer10m);

                // Vanilla Hoe Raise Ground: only fills consume stone (pickaxe cuts consume 0 stone).
                float fillPrev = Mathf.Max(0f, prev.RoadHeight - prev.NaturalHeight);
                float fillCur = Mathf.Max(0f, cur.RoadHeight - cur.NaturalHeight);
                float avgFill = 0.5f * (fillPrev + fillCur);
                if (avgFill > FillEarthworkThreshold)
                    Add("Stone", segLen * (avgFill - FillEarthworkThreshold) * FillStonePerMeterSquared);

                float earthwork = Mathf.Max(
                    Mathf.Abs(prev.RoadHeight - prev.NaturalHeight),
                    Mathf.Abs(cur.RoadHeight - cur.NaturalHeight));
                if (earthwork > HeavyEarthworkThreshold)
                    heavyMeters += segLen;
            }
        }

        Heightmap.Biome dominantBiome = Heightmap.Biome.None;
        float bestBiomeMeters = -1f;
        foreach (var kv in biomeMeters)
        {
            if (kv.Value > bestBiomeMeters)
            {
                bestBiomeMeters = kv.Value;
                dominantBiome = kv.Key;
            }
        }

        float totalBridgeSpan = 0f;
        bool useSolvedBridgeRecipes = bridgePiecePrefabs != null && bridgePiecePrefabs.Count > 0;
        for (int i = 0; i < bridges.Count; i++)
        {
            BridgeCostInput b = bridges[i];
            float span = Mathf.Max(0f, b.SpanMeters);
            totalBridgeSpan += span;
            if (useSolvedBridgeRecipes) continue;
            RoadRules.Rules bRules = RoadRules.For(b.Biome);
            if (bRules.MistlandsKits && b.IsStoneOrAdvanced)
            {
                Add("BlackMarble", span * MistlandsBridgeMarblePerMeter);
                Add("Iron", span * MistlandsBridgeIronPerMeter);
            }
            else if (b.IsStoneOrAdvanced || bRules.StoneOverWood)
            {
                Add("Stone", span * StoneBridgeStonePerMeter);
            }
            else
            {
                Add("Wood", span * WoodBridgeWoodPerMeter);
            }
        }
        if (useSolvedBridgeRecipes)
        {
            for (int i = 0; i < bridgePiecePrefabs!.Count; i++)
                AddPieceRecipe(bridgePiecePrefabs[i], Add);
        }

        int safeStairPieces = Math.Max(0, stairPieceCount);
        if (stairPiecePrefabs != null && stairPiecePrefabs.Count > 0)
        {
            safeStairPieces = Math.Max(safeStairPieces, stairPiecePrefabs.Count);
            for (int i = 0; i < stairPiecePrefabs.Count; i++)
                AddPieceRecipe(stairPiecePrefabs[i], Add);
        }
        else if (safeStairPieces > 0)
        {
            string stairMat = RoadRules.For(dominantBiome).MistlandsKits ? "BlackMarble" : "Stone";
            Add(stairMat, safeStairPieces * FallbackStairMaterialPerPiece);
        }

        float effort = 0f;
        foreach (var kv in raw) effort += kv.Value * CarryWeight(kv.Key);

        var finalCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (mult > 0f)
        {
            foreach (var kv in raw)
            {
                int count = Mathf.CeilToInt(kv.Value * mult);
                if (count > 0) finalCounts[kv.Key] = count;
            }
        }

        // Merge flat extra-cost specs ("PrefabName:Count,PrefabName:Count") from RoadExtensionApi providers.
        if (extraCostSpecs != null)
        {
            foreach (string spec in extraCostSpecs)
                MergeExtraCostSpec(spec, finalCounts);
        }

        var ordered = finalCounts
            .Where(kv => kv.Value > 0)
            .OrderBy(kv => SortRank(kv.Key))
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new PlayerRoadMaterial(kv.Key, DisplayNameFor(kv.Key), kv.Value))
            .ToList();

        float totalBuiltLength = landLength + totalBridgeSpan + Mathf.Max(0f, stairSpanMeters);
        return new PlayerRoadCostBreakdown(
            ordered,
            totalBuiltLength,
            heavyMeters,
            bridges.Count,
            totalBridgeSpan,
            Math.Max(0, stairCount),
            safeStairPieces,
            dominantBiome) { Effort = effort };
    }

    /// <summary>Computes cost breakdown directly from a planned/verified set of road paths, crossings, and stairs,
    /// pricing each land segment separately from bridges and staircases while measuring the full built route length once.</summary>
    public static PlayerRoadCostBreakdown ComputeFromPlan(
        IReadOnlyList<RoadSpatialGrid.PlannedPath> paths,
        IReadOnlyList<RoadCrossing> crossings,
        IReadOnlyList<RoadStairSpan> stairs,
        WorldGenerator world,
        float costMultiplier,
        IEnumerable<string>? extraCostSpecs = null,
        RoadRules? rules = null,
        IReadOnlyList<(RoadCrossing site, List<StructurePiece> pieces)>? solvedBridges = null)
    {
        RoadRules effectiveRules = rules ?? RoadRules.OfNetwork;
        var landSegments = new List<IReadOnlyList<RoadCostSample>>(paths.Count);
        for (int p = 0; p < paths.Count; p++)
        {
            RoadSpatialGrid.PlannedPath path = paths[p];
            if (path.Points.Count < 2) continue;
            var segSamples = new List<RoadCostSample>(path.Points.Count);
            for (int i = 0; i < path.Points.Count; i++)
            {
                Vector2 pt = path.Points[i];
                float roadH = i < path.Heights.Count ? path.Heights[i] : RoadNetworkGenerator.GroundBeforeRoads(pt.x, pt.y, world);
                float natH = RoadNetworkGenerator.GroundBeforeRoads(pt.x, pt.y, world);
                Heightmap.Biome biome = RoadBiome.At(world, pt.x, pt.y);
                segSamples.Add(new RoadCostSample(pt, roadH, natH, biome));
            }
            landSegments.Add(segSamples);
        }

        var bridgeInputs = new List<BridgeCostInput>();
        var bridgePrefabs = new List<string>();
        bool allBridgesSolved = true;
        for (int i = 0; i < crossings.Count; i++)
        {
            RoadCrossing c = crossings[i];
            if (c.Invalid || !BridgeStructures.HasDeck(c)) continue;
            float span = Vector2.Distance(c.FromBank, c.ToBank);
            Heightmap.Biome biome = RoadBiome.At(world, c.Center.x, c.Center.y);
            bool stoneOrAdv = c.Kit is BridgeStructures.Kit.Stone || c.ValleyJump;
            bridgeInputs.Add(new BridgeCostInput(span, biome, stoneOrAdv));
        }
        if (bridgeInputs.Count > 0)
        {
            IReadOnlyList<(RoadCrossing site, List<StructurePiece> pieces)> sites =
                solvedBridges is { Count: > 0 }
                    ? solvedBridges
                    : StructureAppendQueue.Solved(crossings, effectiveRules, world);
            for (int i = 0; i < sites.Count; i++)
            {
                List<StructurePiece> solved = sites[i].pieces;
                for (int k = 0; k < solved.Count; k++)
                    bridgePrefabs.Add(solved[k].Prefab);
            }
            if (bridgePrefabs.Count == 0) allBridgesSolved = false;
        }

        int stairPieces = 0;
        float stairSpanMeters = 0f;
        int newStairCount = 0;
        var stairPrefabs = new List<string>();
        for (int i = 0; i < stairs.Count; i++)
        {
            RoadStairSpan st = stairs[i];
            if (st.Existing) continue;
            newStairCount++;
            if (st.Plan != null && st.Plan.Pieces.Count > 0)
            {
                stairPieces += st.Plan.Pieces.Count;
                for (int k = 0; k < st.Plan.Pieces.Count; k++)
                    stairPrefabs.Add(st.Plan.Pieces[k].Prefab);
            }
            stairSpanMeters += Vector2.Distance(st.FromPoint, st.ToPoint);
        }

        PlayerRoadCostBreakdown breakdown = ComputeSegments(
            landSegments,
            bridgeInputs,
            newStairCount,
            stairPieces,
            stairSpanMeters,
            costMultiplier,
            extraCostSpecs,
            stairPrefabs,
            allBridgesSolved && bridgePrefabs.Count > 0 ? bridgePrefabs : null);
        float authoritativeLength = MeasureRouteLength(paths, crossings, stairs);
        return new PlayerRoadCostBreakdown(
            breakdown.Items,
            authoritativeLength,
            breakdown.HeavyEarthworkMeters,
            breakdown.BridgeCount,
            breakdown.TotalBridgeSpanMeters,
            breakdown.StairCount,
            breakdown.StairPieceCount,
            breakdown.DominantBiome) { Effort = breakdown.Effort };
    }

    /// <summary>Adds the vanilla Valheim build-piece material recipe for a single solved structure prefab (read from loaded game prefabs when available).</summary>
    internal static void AddPieceRecipe(string? prefabName, Action<string, float> add)
    {
        if (string.IsNullOrEmpty(prefabName)) return;
#if !ROADS_TESTS
        if (s_pieceRecipes != null && s_pieceRecipes.TryGetValue(prefabName!, out var cached))
        {
            for (int i = 0; i < cached.Length; i++) add(cached[i].prefab, cached[i].amount);
            return;
        }
#endif
        switch (prefabName)
        {
            // Stone kit (Stonecutter)
            case "stone_stair": add("Stone", 8f); break;
            case "stone_floor_2x2": add("Stone", 6f); break;
            case "stone_pillar": add("Stone", 5f); break;
            case "stone_arch":
            case "stone_wall_2x1": add("Stone", 4f); break;
            case "stone_wall_1x1": add("Stone", 3f); break;

            // Wood kit (Workbench)
            case "wood_floor":
            case "wood_stair":
            case "wood_beam":
            case "wood_beam_26":
            case "wood_beam_67":
            case "wood_pole2":
            case "wood_wall_roof_top":
            case "dvergrprops_wood_beam":
            case "dvergrprops_wood_pole":
            case "dvergrprops_wood_stair": add("Wood", 2f); break;
            case "wood_beam_1":
            case "wood_pole": add("Wood", 1f); break;

            // Iron structural pieces (Forge)
            case "iron_floor_2x2":
            case "iron_wall_2x2": add("Iron", 2f); break;

            // Black marble kit (Black Forge / Stonecutter)
            case "blackmarble_2x2x2": add("BlackMarble", 8f); break;
            case "blackmarble_2x2_enforced":
                add("BlackMarble", 8f);
                add("Iron", 1f);
                break;
            case "blackmarble_stair":
            case "blackmarble_floor":
            case "blackmarble_column_3":
            case "blackmarble_2x2x1": add("BlackMarble", 6f); break;
            case "blackmarble_2x1x1":
            case "blackmarble_arch":
            case "blackmarble_base_1":
            case "blackmarble_out_1":
            case "blackmarble_outcorner":
            case "blackmarble_head_big01":
            case "blackmarble_head_big02": add("BlackMarble", 4f); break;
            case "blackmarble_1x1": add("BlackMarble", 3f); break;

            default:
                if (prefabName!.StartsWith("blackmarble_", StringComparison.Ordinal))
                    add("BlackMarble", 4f);
                else if (prefabName.StartsWith("stone_", StringComparison.Ordinal))
                    add("Stone", 4f);
                else if (prefabName.StartsWith("wood_", StringComparison.Ordinal))
                    add("Wood", 2f);
                break;
        }
    }

    /// <summary>Encodes positive material items from <paramref name="cost"/> as <c>"PrefabName:Count,..."</c> (empty when free).</summary>
    public static string EncodeMaterials(PlayerRoadCostBreakdown? cost)
    {
        if (cost == null || cost.IsFree) return string.Empty;
        return string.Join(",", cost.Items
            .Where(i => !string.IsNullOrWhiteSpace(i.PrefabName) && i.Count > 0)
            .Select(i => string.Format(CultureInfo.InvariantCulture, "{0}:{1}", i.PrefabName, i.Count)));
    }

    /// <summary>Parses <c>"PrefabName:Count,PrefabName:Count"</c> and adds positive entries into <paramref name="into"/>.</summary>
    public static void MergeExtraCostSpec(string? spec, IDictionary<string, int> into)
    {
        if (string.IsNullOrWhiteSpace(spec)) return;
        string[] parts = spec!.Split(',');
        for (int i = 0; i < parts.Length; i++)
        {
            string entry = parts[i].Trim();
            if (entry.Length == 0) continue;
            int sep = entry.IndexOf(':');
            if (sep <= 0 || sep >= entry.Length - 1) continue;
            string prefab = entry.Substring(0, sep).Trim();
            string numText = entry.Substring(sep + 1).Trim();
            if (prefab.Length == 0) continue;
            if (!int.TryParse(numText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) || count <= 0)
                continue;
            into[prefab] = into.TryGetValue(prefab, out int cur) ? cur + count : count;
        }
    }

    private static int SortRank(string prefab) => RoadSuppliesLayout.MaterialOrder(prefab);
}
