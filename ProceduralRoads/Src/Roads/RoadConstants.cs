using UnityEngine;
namespace ProceduralRoads;

/// <summary>
/// Centralized constants for the road generation system.
/// </summary>
public static class RoadConstants
{
    public const float ZoneSize = 64f;
    public const float HalfZoneSize = ZoneSize / 2f;
    /// <summary>The zone a world coordinate falls in along one axis: the game's ZoneSystem.GetZone. The one owner of Zone, grid and cell arithmetic (docs/OWNERS.md).</summary>
    public static int ZoneIndex(float coordinate) => Mathf.FloorToInt((coordinate + HalfZoneSize) / ZoneSize);
    /// <summary>The zones a square of half side <paramref name="reach"/> round <paramref name="p"/> may touch, x0..x1 by y0..y1: a
    /// candidate range with a zone of slack each way (floor and ceiling of the bare division), for the caller to filter.</summary>
    public static (int x0, int x1, int y0, int y1) ZonesWithin(Vector2 p, float reach) =>
        (Mathf.FloorToInt((p.x - reach) / ZoneSize), Mathf.CeilToInt((p.x + reach) / ZoneSize),
            Mathf.FloorToInt((p.y - reach) / ZoneSize), Mathf.CeilToInt((p.y + reach) / ZoneSize));
    public const float SeaLevel = 30f;
    // The water lines are read through RoadWater everywhere else (BannedSymbols.txt, RS0030); here is their home.
#pragma warning disable RS0030
    /// <summary>No road on land (and no raised shallow ford) stands lower than this: a cut into
    /// ground at the water line would flood (measured: a swamp road cut 4.8 m into a
    /// hummock ran 105 m under up to 4 m of water). A constant floor never steepens a profile,
    /// so it keeps the grade cap.</summary>
    public const float DryRoadFloor = ShallowWaterHeight;
#pragma warning restore RS0030
    public const float DeepWaterHeight = 28f;
    public const float ShallowWaterHeight = 30.5f;
    /// <summary>THE most steps a structure's end is met by, up or down, for every kit (one cap of
    /// 4, the Dvergr wood stair's): read through StructureEnds.MostEndSteps; past it
    /// an end is met by a flight off its deck or not at all.</summary>
    public const int EndStepsMost = 4;
    public const float TerrainDeltaMin = -8f;
    public const float TerrainDeltaMax = 8f;
    
    public const float PathfindingCellSize = 8f;
    public const int PathfindingMaxIterations = 30000;
    public const float TerrainVarianceSampleRadius = 16f;
    public const int TerrainVarianceSampleCount = 8;
    public const float RiverImpassableThreshold = 0.5f;
    
    public const float DefaultBaseCost = 1f;
    public const float DefaultSlopeMultiplier = 150f;
    public const float DefaultRiverPenalty = 100000f;
    public const float DefaultWaterPenalty = 100000f;
    public const float DefaultSteepSlopePenalty = 2000f;
    public const float DefaultSteepSlopeThreshold = 0.6f;
    public const float DefaultTerrainVariancePenalty = 1000f;
    public const float DefaultTerrainVarianceThreshold = 5f;

    // River fords. With
    // fords on, the pathfinder may jump a river core in a straight line to
    // dry ground within MaxRiverCrossingCells (measured in metres, so a
    // diagonal scan does not stretch it) when the water under the jump is
    // no deeper than FordWadeDepth, at RiverCrossingPenalty on top of the
    // distance; banks may differ in height by MaxFordBankDelta, and a step
    // pays BankDeltaPenalty * delta^2 on top, so near-level banks are
    // preferred. The ford is WADED (painted at ground height, only where
    // the water is at most FordWadeMaxDepth deep, always in a swamp) or
    // RAISED (leveled up to the bank clearance), drawn evenly among the
    // styles a site allows (DefaultFordStyleWeight each).
    // Banks, landings and a raised ford's surface stand BankClearance above
    // the shallow-water line. Swamp roads wade their shallows down to
    // DeepWaterHeight at DefaultStandingWaterPenalty per cell. A jump whose
    // both ends already carry road is an existing crossing: it costs
    // SharedCrossingCostFraction of the crossing price, so a later road
    // detours to share it when the detour costs less than the saving and
    // makes its own crossing beyond that.
    public const int MaxRiverCrossingCells = 6; // 6 * 8 m = 48 m max ford
    /// <summary>The longest ford jump, in metres. The one owner of the longest ford and bridge span (docs/OWNERS.md).</summary>
    public const float MaxFordSpan = MaxRiverCrossingCells * PathfindingCellSize;
    public const float RiverCrossingPenalty = 5000f;
    public const float FordWadeDepth = 0.8f;
    public const float FordWadeMaxDepth = 0.5f;
    public const float MaxFordBankDelta = 4f;
    public const float BankDeltaPenalty = 1250f;
    public const float BankClearance = 0.75f;
    public const float DefaultFordStyleWeight = 1f;
    /// <summary>What a cell of standing water costs the search: a swamp's waded shallows, a puddle, and a standing pool's wet
    /// length per cell, in every biome.</summary>
    public const float DefaultStandingWaterPenalty = 500f;
    public const float SharedCrossingCostFraction = 0.5f;

    // Bridges. A jump
    // longer than a ford or over water deeper than wading is a BRIDGE, up
    // to MaxBridgeCrossingCells (measured in metres), at BridgeCostFixed +
    // BridgeCostPerMeter per metre (DefaultBridgeCostFixed and
    // DefaultBridgeCostPerMeter), between banks within MaxBridgeBankDelta of
    // each other. For scale in this cost model: easy ground costs about 1
    // per metre of road, rough or steep ground 1000-2000 per cell, so the
    // defaults make a 100 m bridge worth roughly 1 km of rough detour; a
    // bridge appears where the way around is long or there is none.
    public const int MaxBridgeCrossingCells = 16; // 16 * 8 m = 128 m, dry cell to dry cell
    /// <summary>The longest bridge jump, in metres. The one owner of the longest ford and bridge span (docs/OWNERS.md).</summary>
    public const float MaxBridgeSpan = MaxBridgeCrossingCells * PathfindingCellSize;
    public const float MaxBridgeBankDelta = 2.5f;
    public const float DefaultBridgeCostFixed = 60000f;
    public const float DefaultBridgeCostPerMeter = 600f;
    /// <summary>The share of its price (<see cref="DefaultBridgeCostFixed"/>, <see cref="DefaultBridgeCostPerMeter"/>) a
    /// bridge of the longest span (<see cref="MaxBridgeSpan"/>) pays where its deck stands as tall as the stone kit stands
    /// (BridgeLayout.StoneHeightReach 1), where a stone deck belongs (BridgeStructures.StoneBelongs). The price falls
    /// geometrically to it with the deck's height, as a viaduct's falls with its piers' (DvergrViaduct.HeightFactor), and the
    /// fall is weighted by the span from nothing at the longest ford (<see cref="MaxFordSpan"/>) to the whole at the longest
    /// bridge (RoadPathfinder.BridgeHeightFactor): a short bridge may sit low, a long one is bought tall. 0.3: milder than the viaduct's tenth at its price ceiling (DvergrViaduct.DefaultCeilingPriceShare), so
    /// a tall crossing wins among a river's sites while few detours turn into new long bridges.</summary>
    public const float DefaultBridgeHeightShare = 0.3f;
    /// <summary>Starting a staircase in the Mountains (other biomes multiply it,
    /// RoadRules.StairPrice and its biome overrides): about a 1 km detour of easy road. Swept
    /// on RoadSeedA with stairs only where road cannot climb:
    /// 300/6 gave 457 staircases, 1000/10 371, 2000/10 243, 3000/20 183;
    /// 1000/10 is used; fixed in code, no config.</summary>
    public const float DefaultStairCostFixed = 1000f;
    /// <summary>Per metre a staircase climbs, in the Mountains.</summary>
    public const float DefaultStairCostPerMeterClimbed = 10f;

    /// <summary>
    /// A Mistlands viaduct over a dry valley (DvergrViaduct): what the search pays
    /// to jump the valley at the high level, against the staircase down and the staircase up
    /// it would otherwise buy. Bridges are preferred over stairs in the Mistlands. The
    /// stair multipliers (2 / Mistlands 1 / Mountain 0.5) are NOT touched. A valley pair costs
    /// at least one staircase start (1000 x the Mistlands' 1, varied +-30 %: 700 at the
    /// cheapest site) plus 10 per metre climbed down and up, so 820 and up at the 6 m least.
    /// <para>The viaduct's own price, this plus <see cref="DefaultViaductCostPerMeter"/> per
    /// metre of span, is what it costs on piers 10 m tall (DvergrViaduct.PriceHeight); lower it
    /// goes in inverse to the height, higher it falls steeply to a tenth at the 26 m ceiling
    /// (DvergrViaduct.HeightFactor: the price falls as the piers get taller,
    /// up to the pier ceiling, so a deep valley crossed high beats a shallow one crossed low).
    /// 250 + 4 x 64 = 506 for a 64 m valley at 10 m, 843 at the 6 m least, 285 at 14 m, 51 at
    /// the ceiling: a tall viaduct is priced low, so a high crossing wins where it fits. On top come the end stairs
    /// (<see cref="DefaultViaductEndStairCostPerMeter"/>) and the road's own 1 per metre. Easy
    /// road (about 1 per metre) keeps a valley the road can walk through.</para>
    /// </summary>
    public const float DefaultViaductCostFixed = 250f;
    /// <summary>Per metre of a viaduct's span, on top of the road's own price per metre; scaled with
    /// <see cref="DefaultViaductCostFixed"/> by the piers' height.</summary>
    public const float DefaultViaductCostPerMeter = 4f;
    /// <summary>Per metre of a viaduct's end stairs, bank to deck, each end (stairs to or from a
    /// viaduct cost much more than ordinary stairs, so viaducts whose banks are both at about deck height are preferred): ten
    /// times an ordinary staircase's metre (<see cref="DefaultStairCostPerMeterClimbed"/>), so the 3 m most at both
    /// ends (StructureEnds.MostEndRise) adds 600, about a 64 m viaduct's own price, and a level pair of banks is
    /// bought over a stepped one wherever there is a choice.</summary>
    public const float DefaultViaductEndStairCostPerMeter = 100f;

    /// <summary>How far from a viaduct's ends the road's own steps are priced at <see cref="DefaultViaductApproachFactor"/>:
    /// the last metres up to its near bank and the first from its far bank, along the search's own steps, so the search takes a
    /// viaduct route more often (RoadPathfinder.ApproachAfterJump, ApproachToJump). A price only: every road is judged by the
    /// same rules.</summary>
    public const float DefaultViaductApproachReach = 50f;
    /// <summary>What a step within <see cref="DefaultViaductApproachReach"/> of a viaduct's end costs, of its price.</summary>
    public const float DefaultViaductApproachFactor = 0.5f;

    // A ford may also be SPANNED: a short low footbridge
    // with a step at each end, where the crossing is at least
    // FordSpanMinWidth wide; its deck stands FordSpanDeckClearance above
    // the water and FordSpanDeckRise above the higher bank. A swamp BRIDGE
    // walks its banks outward over the wade shelf up to its biome's
    // RoadRules.ShelfReach to find ground above the waterline.
    public const float FordSpanMinWidth = 6f;
    public const float FordSpanDeckClearance = 1f;
    public const float FordSpanDeckRise = 1f;

    // High bridge: when the ground within HighBankReach of each bank along
    // the road stands at least HighBankRise above that bank, the deck
    // springs from the bank tops (abutments there, piers taller, the road
    // stopping at the top) instead of from the water's edge.
    public const float HighBankReach = 12f;
    public const float HighBankRise = 2.5f;

    // The tallest a wooden pier may stand above the channel bed. Not a taste
    // limit: vanilla's structural support decays geometrically up a column of
    // poles, and above this height the deck's support falls under the
    // material's minimum and the bridge collapses some time after it is built.
    // Derived from the decompiled rule in BridgeSupport rather than chosen, so
    // that a Valheim patch moves it by moving the material table.
    //
    // This is applied where the height is OPTIONAL. The bank-top climb is an
    // adjustment the crossing does not need - "the crossing is sound either
    // way" - so a climb that would put the deck out of the support rule's
    // reach is declined and the water's-edge deck stands instead. Lower deck,
    // longer approach, a bridge that is still there next week.
    public static float MaxBridgePierHeight => BridgeSupport.MaxPierHeight();

    // The steepest a road may climb, as rise over run (RoadGrade.Configured).
    // Without a cap every steep step is a large but finite price and never a
    // refusal, so when a destination sits on a cliff the cheapest expensive
    // line is the direct climb: RoadPathfinder refuses a step over the cap,
    // which leaves the search to traverse across the slope or fail, and
    // RoadGrade holds the stored height profile to it as well, because
    // smoothing and the endpoint ramp both move heights after the search.
    //
    // 0.35 is one metre up for every three along, about 19 degrees. It is the
    // knee of a sweep over one real world (RoadSeedE, 296 destinations): the
    // steepest road built falls from 962% to 35%, and one destination in 296
    // is lost for it. Below the knee the losses arrive quickly - 25% loses
    // thirteen, 20% loses twenty-one, 15% loses thirty-nine - while above it
    // 50% saves nothing more and leaves roads at half again the grade.
    //
    // No road steps past the cap, with one written exception:
    // the last-resort pitch, at most
    // RoadPitches.PitchLength (8 m) at up to RoadPitches.PitchGrade (50 %),
    // within RoadPitches.PitchBudget (1 km) per world. Those three are its
    // only numbers; the offline grade gate exempts a pitch by them alone.
    public const float DefaultMaxRoadGrade = 0.35f;

    /// <summary>
    /// How far above the finished grade cap the SEARCH may cross raw ground,
    /// at the ordinary slope price.
    ///
    /// The ground a route crosses is not the profile the road is built to: the
    /// road is smoothed, ramped at its ends and finally held to the cap, so
    /// refusing every raw step over the cap turns down routes whose finished
    /// profile would have been inside it. Measured over six worlds, this margin
    /// gains 175 destinations and loses 33, gains 8 required and loses 1, and
    /// does 6.5-18% less search work, with the finished cap unchanged.
    ///
    /// This widens what may be FOUND, never what may be BUILT.
    /// </summary>
    public const float SearchGradeMargin = 0.10f;

    // Road cross-section (see RoadProfile): flat core fully leveled and
    // solidly painted; paint fades out strictly inside the leveled footprint
    // so roads keep an unpainted, smoothed verge; leveling eases to natural
    // terrain over TerrainBlendMargin beyond the half-width.
    public const float RoadFlatCoreRatio = 0.6f;
    public const float RoadPaintOuterRatio = 0.85f;

    // Terrain leveling fits a line along the road through the nearby road
    // points (see RoadTerrainModifier.CalculateBlendedHeight): the spread of
    // the prior that holds an undetermined gradient at zero, and the steepest
    // gradient the fit may report (metres per metre).
    public const float HeightFitRidgeMetres = 0.02f;
    public const float HeightFitMaxGradient = 1.5f;
    
    /// <summary>The radius of the world (the game's world size; past it to the game's edge is sea): where the island scan
    /// stops, and the edge of <see cref="InWorld"/>.</summary>
    public const float WorldRadius = 10000f;

    /// <summary>Whether a point (x, z) is in the world: finite, and strictly inside <see cref="WorldRadius"/>. The one rule
    /// for where anything may stand: a typed mark, every saved coordinate (road points, crossings, structures, pending
    /// pieces, held ground) and every built structure, whole (<see cref="StructureSites.SpatialFault"/>). The one owner of
    /// the world's edge (docs/OWNERS.md).</summary>
    public static bool InWorld(Vector2 p) => ManualRoadDraft.IsFinite(p.x) && ManualRoadDraft.IsFinite(p.y) && p.sqrMagnitude < WorldRadius * WorldRadius;

    public const float SpatialGridSize = ZoneSize;
    public const float RoadWidth = 4f;
    public const float EdgeFalloffStart = 0.6f;
    public const int HeightSmoothingWindow = 41;
    public const float OverlapThreshold = 0.3f;
    public const float OverlapSearchRadiusMultiplier = 0.6f;
    public const float OverlapBlendRadiusMultiplier = 0.8f;
    
    public const float TerrainBlendMargin = 2.0f;
    public const float MinHeightDeltaThreshold = 0.01f;
    public const float MinBlendForModification = 0.5f;
    
    /// <summary>Half-size of a road point's vegetation clear area per metre of road width: the middle 90 % of the road is
    /// kept clear, and vegetation and small stones may stand on its outer edge, so the road reads as worn into the ground.</summary>
    public const float VegetationClearMultiplier = 0.45f;
}
