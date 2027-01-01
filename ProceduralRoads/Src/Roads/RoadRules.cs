using System;
using UnityEngine;
using System.Collections.Generic;

namespace ProceduralRoads;

/// <summary>
/// The rule values a biome changes, in one place: each rule's global value, and beside them every biome's overrides, read
/// through <see cref="For"/> alone (docs/OWNERS.md): a biome's overrides sit next to the global values they
/// override. Which biome a place is in is asked of <see cref="RoadBiome"/>.
/// A rule that no biome changes keeps its value with its owner (docs/OWNERS.md).
/// It is also the one settings record (DESIGN-ROADSETTINGS, step 5): one immutable instance per generation, built once at its start
/// (<see cref="Default"/>, the game's values; the tests' <c>Plain</c>, their plain roads) and passed down to the owners as an
/// argument. No static holds an instance and nothing changes one: a different setting is a different instance (<c>with</c>).
/// </summary>
public sealed record RoadRules
{
    // ---- Settings: what an instance holds (the route and shape features the suite turns off; the game runs Default) ----

    /// <summary>The game's settings: every feature on.</summary>
    public static readonly RoadRules Default = new();

    /// <summary>The search's price of slope (RoadPathfinder.SlopeMultiplier's start).</summary>
    public float SlopePrice { get; init; } = RoadConstants.DefaultSlopeMultiplier;
    /// <summary>The share of a step's price a road already laid costs (RoadPathfinder.ReuseFactor's start).</summary>
    public float ReuseFactor { get; init; } = 0.5f;
    /// <summary>The sharpest turn the search takes at a cell, degrees (RoadPathfinder.TurnLimitDegrees' start).</summary>
    public float TurnLimit { get; init; } = 100f;
    /// <summary>The search's price of a turn (RoadPathfinder.TurnWeight's start).</summary>
    public float TurnWeight { get; init; } = 4f;
    /// <summary>The meander's weight (RoadPathfinder.Meander's start), times the biome's factor <see cref="Meander"/>.</summary>
    public float MeanderWeight { get; init; } = 3f;
    /// <summary>A road search's iteration budget (RoadPathfinder.MaxIterations; a pricing search takes half, at least 1000). Not a
    /// setting: the game runs <see cref="RoadConstants.PathfindingMaxIterations"/>; a test sets its own.</summary>
    public int PathfindingMaxIterations { get; init; } = RoadConstants.PathfindingMaxIterations;
    /// <summary>A manual road's search budget (road_path, road_connect, road_mark build) where its command names none: the
    /// generation's, 30 000. A command's budget (ManualRoadCommands.TakeBudget) replaces it for
    /// that road (ManualRoads.SearchRules). Not a setting.</summary>
    public int ManualPathfindingMaxIterations { get; init; } = RoadConstants.PathfindingMaxIterations;
    /// <summary>A road staircase's layout: most pieces one leg searches (RoadStairRuns.GenerationExpansions),
    /// read from the record its search runs with (RoadStairRuns.Plan, RowLay, DeckFlight, a way onto a landing); a manual road's
    /// command budget scales it (ManualRoads.SearchRules).</summary>
    public int StairLegExpansions { get; init; } = RoadStairRuns.GenerationExpansions;
    /// <summary>A road staircase's layout: most pieces every leg and backtrack together search (RoadStairRuns.GenerationTotalExpansions).</summary>
    public int StairTotalExpansions { get; init; } = RoadStairRuns.GenerationTotalExpansions;
    /// <summary>A road staircase's layout: pieces a leg searches without getting nearer its goal before it gives up
    /// (RoadStairRuns.GenerationStall).</summary>
    public int StairStall { get; init; } = RoadStairRuns.GenerationStall;
    /// <summary>Whether a cell's terrain variance is read as a quadratic fit (RoadTerrainSamples).</summary>
    public bool QuadVariance { get; init; } = true;
    /// <summary>
    /// Staircase turns: tight turns with a proper landing, like a staircase
    /// with one flight up and one down. The curved turn needs a 6 m radius
    /// (road width plus blend margin), so on a 127 degree zigzag turn it takes
    /// 12 m of each leg, and the search's 18 m knight legs cannot hold two
    /// turns: "turns too close to fit their curves" would be the largest single
    /// refusal. A staircase turn
    /// is tight (<see cref="RoadSwitchbacks.StairRadius"/>, a 4 m landing) and FLAT: the
    /// landing is the road's one landing (<see cref="JunctionLanding"/> metres along both legs at
    /// <see cref="RoadPitches.JunctionLandingGrade"/>), so where the legs are close they are at
    /// nearly the same height.
    /// <para>Whether a steep road turns as a staircase (RoadSwitchbacks).</para></summary>
    public bool StairTurns { get; init; } = true;
    /// <summary>
    /// Round every ordinary bend with a circular arc of up to this radius, so a
    /// road flows through its waypoints instead of running straight - corner -
    /// straight. Switchbacks keep their tight turns. Each arc takes at most
    /// 45% of the legs beside it. Without it a contouring road reads as a
    /// series of 8 m straights with corners. 0 is no
    /// rounding.
    /// RoadSwitchbacks.Shape is the one owner of tight turns and bend radius (docs/OWNERS.md).
    /// <para>The bend radius roads are shaped to, metres (RoadSwitchbacks); 0 is none.</para></summary>
    public float BendRadius { get; init; } = 24f;
    /// <summary>
    /// A road refused because a switchback's curve would run into water or
    /// cross a location is planned once more without switchback shaping, and kept
    /// if its legs do not interfere at different heights. Measured: about 150
    /// roads a run were refused for a curve in water without it, 3 with it.
    ///
    /// <para>Whether a road refused for a switchback is planned again without (RoadSpatialGrid).</para></summary>
    public bool SwitchbackFallback { get; init; } = true;
    /// <summary>
    /// Staircase-tight switchbacks: a 4 m landing with one 2 m leg going up and
    /// one coming down beside it. The search's grid cannot put a switchback's
    /// legs closer than 8 m (two 90 degree steps), so shaping builds it: the
    /// two grid corners of a U-turn are replaced by a flat landing
    /// <see cref="RoadSwitchbacks.TightSpacing"/> between leg centres, the legs narrowed to
    /// <see cref="RoadSwitchbacks.TightWidth"/> there, and each leg widening and spreading back
    /// to its full width and the grid spacing over <see cref="RoadSwitchbacks.TightTaper"/>.
    /// The separation rule is checked per point with these widths; planning
    /// falls back to the ordinary turn when it cannot be met.
    /// <para>Whether switchbacks may be tight (RoadSwitchbacks).</para></summary>
    public bool TightSwitchbacks { get; init; } = true;
    /// <summary>Whether a road's profile follows the ground (RoadSpatialGrid.SmoothingWindow); off, its heights are smoothed over the
    /// long window the road always had.</summary>
    public bool FollowGround { get; init; } = true;
    /// <summary>Whether a joining road aims its end at the height of the road it joins (RoadSpatialGrid).</summary>
    public bool JunctionMatch { get; init; } = true;
    /// <summary>Whether a shaped road has only its curves and landings tested for water and locations (the legs are the route the
    /// search already judged); off, every dense point of a road with switchbacks is tested (RoadSpatialGrid).</summary>
    public bool CurveChecks { get; init; } = true;
    /// <summary>Off, a climb is held to the road's cap alone.<para>Whether last-resort pitches are laid (RoadPitches).</para></summary>
    public bool Pitches { get; init; } = true;
    /// <summary>
    /// The last metres of a road that joins another road are a level landing
    /// at the joined road's height, so the two meet level instead of one
    /// arriving tilted. The landing counts as an ease.
    /// <para>The level landing a road keeps at a junction, metres (RoadPitches); 0 is none.</para></summary>
    public float JunctionLanding { get; init; } = 6f;
    /// <summary>Whether a road is pulled straight within its tolerance (RoadPathPull).</summary>
    public bool Pull { get; init; } = true;
    /// <summary>
    /// A straight line may only replace waypoints that all lie within this
    /// many metres of it. The pull exists to remove the search's 8 m
    /// staircase, a few metres off any line; with no tolerance it also
    /// flattened every bend on gentle ground, so the meander's bends never
    /// reached the road. 0 is no tolerance.
    /// <para>Metres (RoadPathPull.Pull).</para></summary>
    public float PullTolerance { get; init; } = 5f;
    /// <summary>The sway's amplitude, metres (RoadWiggle), times the biome's factor <see cref="Meander"/>; 0 is none.</summary>
    public float Sway { get; init; } = 10f;
    /// <summary>
    /// After the search, a waypoint within this many metres of a road already
    /// built is moved onto it, so a road that runs alongside another merges
    /// with it and branches off where it leaves, instead of following the
    /// same path beside it. The end waypoints stay. 0 is off.
    /// <para>How far a road snaps to the network, metres (RoadNetworkGenerator.SnapToNetwork); 0 is none.</para></summary>
    public float RoadSnap { get; init; } = 6f;
    /// <summary>
    /// A road running alongside another in the same corridor merges onto it even when it is
    /// further off than <see cref="RoadSnap"/>: a generated world was measured with ~400 m of
    /// road with a second road 8-14 m beside it on the same heading at nearly the same height,
    /// beyond the snap and beyond the reuse discount (which only prices cells the other road
    /// covers). A waypoint is moved onto the other road when that road is within this reach,
    /// heads the same way (within <see cref="CorridorAngle"/>) and stands within
    /// <see cref="CorridorHeight"/> of the ground here, over a run of at least
    /// <see cref="CorridorRun"/> metres; the waypoints either side of a run move halfway, so the
    /// road leans into the join instead of jogging. 0 is off.
    /// <para>How far a road's corridor snaps to the network, metres (RoadNetworkGenerator); 0 is none.</para></summary>
    public float CorridorSnap { get; init; } = 14f;
    /// <summary>Whether the corridor snap reaches past the road snap: the one reading of "the corridor is on" (the network snap's
    /// corridor pass, crossings shared along a corridor, the ways-in rule, LocationWaysIn.On).</summary>
    public bool CorridorOn => CorridorSnap > RoadSnap;
    /// <summary>The height a road joins the network within, metres (RoadPathfinder); 0 is none.</summary>
    public float JunctionStep { get; init; } = RoadPathfinder.DefaultJunctionStep;
    /// <summary>The terrain limit a planned road is held to, metres of cut or fill (vanilla TerrainComp clamps level deltas to
    /// +/-8 m). A road still past it after the re-route retries is refused. 0 is off. The one owner of the earthwork cap
    /// (docs/OWNERS.md), read through <see cref="EarthworkCapped"/>, <see cref="EarthworkLimit"/> and <see cref="ShapedLimit"/>
    /// (RoadNetworkGenerator: the one place its unset case is decided).</summary>
    public float EarthworkCap { get; init; } = RoadNetworkGenerator.DefaultEarthworkCap;
    /// <summary>Whether a cap is set (<see cref="EarthworkCap"/>): the searches that keep a road within it run only then.</summary>
    public bool EarthworkCapped => EarthworkCap > 0f;
    /// <summary>The limit a road, a landing or an end is judged by: <see cref="EarthworkCap"/>, or none (infinity) without one.</summary>
    public float EarthworkLimit => EarthworkCap > 0f ? EarthworkCap : float.PositiveInfinity;
    /// <summary>RoadNetworkGenerator.Shaped of <see cref="EarthworkLimit"/>: the cap, or without one the terrain's own limit.</summary>
    public float ShapedLimit => RoadNetworkGenerator.Shaped(EarthworkLimit);
    /// <summary>
    /// Whether a bridge's ends are walked to the water (RoadCrossingDetector). A bridge spans water, not land. The scan crosses the
    /// whole river band, dry shore included, so a bar, hump or ridge inside it would be decked over, the deck running through it. A run of
    /// ground above RoadCrossingDetector.Waterline at least RoadCrossingDetector.MinLand long inside a jump splits it, the land between
    /// built as road, and a deck end over land standing above the deck is walked in (RoadCrossingDetector.OffLand). Walking every
    /// end in to the water instead, and raising the shore to meet it, built a causeway out to the bridge.
    /// </summary>
    public bool BridgeEndsToWater { get; init; } = true;
    /// <summary>Whether a bank-top climb that would put the deck out of reach of vanilla's structural support
    /// (RoadConstants.MaxBridgePierHeight) is declined: trimmed to the support ceiling (RoadCrossingDetector).</summary>
    public bool DeclineTallClimbs { get; init; } = true;
    /// <summary>Relative odds of each ford style among the styles a site allows (RoadCrossingDetector.PickFordStyle), equal by
    /// default. 0 removes a style; when every allowed style is 0 the site raises the road (always allowed).</summary>
    public float WadeWeight { get; init; } = RoadConstants.DefaultFordStyleWeight;
    /// <summary>The raised ford's odds (<see cref="WadeWeight"/>).</summary>
    public float RaiseWeight { get; init; } = RoadConstants.DefaultFordStyleWeight;
    /// <summary>The spanned ford's odds (<see cref="WadeWeight"/>).</summary>
    public float SpanWeight { get; init; } = RoadConstants.DefaultFordStyleWeight;
    /// <summary>Whether standing water is detected (RoadCrossingDetector.DetectShallows), on the ground before roads, by the same
    /// owner as river crossings.</summary>
    public bool Shallows { get; init; } = true;
    /// <summary>Whether the search offers viaducts (RoadPathfinder.Viaducts' start).</summary>
    public bool Viaducts { get; init; } = true;
    /// <summary>The share of a viaduct raised a step or two (DvergrViaduct).</summary>
    public float ViaductRaiseShare { get; init; } = DvergrViaduct.DefaultRaisedShare;
    /// <summary>Not a feature: whether the island scan stops at the world's land (IslandDetector), for the suite's worlds whose land
    /// lies near the centre; the game scans the whole world.</summary>
    public bool IslandScanToLand { get; init; } = false;
    /// <summary>The road grade cap in force (RoadGrade.Configured's accessor: one value for the search's default and the stored
    /// profile, so the config's); a positive cap, there is no uncapped mode.</summary>
    public float GradeCap { get; init; } = RoadConstants.DefaultMaxRoadGrade;
    /// <summary>The sustained grade: a search step climbing above it pays <see cref="PitchOverWeight"/> per metre per unit of
    /// grade over it (RoadPitches.OverSustainedPrice).</summary>
    public float PitchSustained { get; init; } = 0.30f;
    /// <summary>The price per metre per unit of grade over <see cref="PitchSustained"/> (RoadPitches.OverSustainedPrice); 0 is
    /// free.</summary>
    public float PitchOverWeight { get; init; } = 5f;
    /// <summary>The metres of last-resort pitch a whole world may store (RoadPitches.PitchBudget's accessor: the world's one ledger,
    /// so the config's).</summary>
    public float PitchBudget { get; init; } = 1000f;
    /// <summary>The least metres of climb between two rests (RoadPitches.EaseEveryMin's accessor; RoadPitches.PlacePitches).</summary>
    public float EaseEveryMin { get; init; } = 12f;
    /// <summary>The most metres of climb between two rests (RoadPitches.EaseEveryMax's accessor).</summary>
    public float EaseEveryMax { get; init; } = 25f;
    /// <summary>A rest's least length, metres (RoadPitches.EaseMin's accessor).</summary>
    public float EaseMin { get; init; } = 4f;
    /// <summary>A rest's longest length, metres (RoadPitches.EaseMax's accessor; a staircase's rest, StairLayout.RestFloors).</summary>
    public float EaseMax { get; init; } = 8f;
    /// <summary>A last-resort pitch's longest run, metres (RoadPitches.PitchLength's accessor).</summary>
    public float PitchLength { get; init; } = 8f;
    /// <summary>The terrain writer's face detail as a multiple of vanilla's (RoadEarthworkNoise.Amplitude's accessor); 0 is
    /// none.</summary>
    public float FaceNoise { get; init; } = 1f;

    // ---- The player's generation settings (the .cfg's entries, step 6): the game's shipped values here, the player's put on
    // top only by FromConfig at a game entry. No biome overrides any of them. ----

    /// <summary>The share of islands, percent, that get roads (Roads.IslandRoadPercentage; RoadNetworkSelection.Islands). 0 builds
    /// none.</summary>
    public int IslandRoadPercentage { get; init; } = 33;
    /// <summary>Target shared by the selected islands (<see cref="RoadNetworkSelection.Quota"/>).
    /// Minimum quotas, rounding, required locations and available candidates determine the final count.</summary>
    public int WorldDestinationBudget { get; init; } = 272;
    /// <summary>Which islands fill the <see cref="IslandRoadPercentage"/> share, and in what order (Roads.IslandSelectionMode;
    /// RoadNetworkSelection.Islands): the mode orders the draw only, never how many islands or destinations there are.</summary>
    public IslandSelectionMode IslandSelection { get; init; } = IslandSelectionMode.RandomBiomeEqualSpread;
    /// <summary>The biomes no destination is chosen in (Locations.ExcludedDestinationBiomes; <see cref="Allows"/>). A route may still
    /// pass through them.</summary>
    public Heightmap.Biome ExcludedBiomes { get; init; } = Heightmap.Biome.AshLands | Heightmap.Biome.DeepNorth;
    /// <summary>The location mods' locations the player names for roads (Locations.CustomLocations), beside those another mod
    /// registers (RoadNetworkGenerator.RegisterLocation).</summary>
    public LocationNames CustomLocations { get; init; } = LocationNames.None;
    /// <summary>Custom destinations required past the island quota and the island selection share.</summary>
    public LocationNames RequiredLocations { get; init; } = LocationNames.None;
    /// <summary>Whether structures are laid as a ruin a player can repair (Structures.Weathered; <see cref="StructureWear"/>). A
    /// generation setting saved with the network (<see cref="SerializeWriter"/>): a load, and a run that adds to the network
    /// (<see cref="WithTheNetworksWear"/>), lays its structures with the wear its generation chose.</summary>
    public bool Weathered { get; init; } = StructureWear.DefaultWeathered;
    /// <summary>Build every chosen island before play on the first load (Roads.GenerateAllRoadsFirst).</summary>
    public bool GenerateAllRoadsFirst { get; init; }
    /// <summary>Opt-in roadside clutter &amp; props settings. Off by default; purely post-generation
    /// and never alters pathfinding, stairs, or crossing geometry. Saved with the network (<see cref="SerializeWriter"/>).</summary>
    public RoadClutterConfig Clutter { get; init; } = RoadClutterConfig.Default;

    /// <summary>Whether a destination may be chosen in <paramref name="biome"/> (<see cref="ExcludedBiomes"/>).</summary>
    public bool Allows(Heightmap.Biome biome) => (biome & ExcludedBiomes) == 0;

    // ---- The rest of the settings tests vary: each read through its owner's accessor (Ambient), the
    // game's value here and nowhere else. ----

    /// <summary>Whether water off a river a ship floats in gets a lane (BridgeLayout.DeepWaterLanes' accessor); always on in a game.</summary>
    public bool DeepWaterLanes { get; init; } = true;
    /// <summary>No viaduct whose tallest pier is under this, metres (DvergrViaduct.MinViaductPier's accessor).</summary>
    public float MinViaductPier { get; init; } = DvergrViaduct.DefaultMinViaductPier;
    /// <summary>The share of its base price a viaduct on piers at the ceiling pays (DvergrViaduct.CeilingPriceShare's accessor).</summary>
    public float ViaductCeilingPriceShare { get; init; } = DvergrViaduct.DefaultCeilingPriceShare;
    /// <summary>Whether every chosen Mistlands destination is placed before its roads (PlacedLocations.PlaceMistlandsDestinations' accessor).</summary>
    public bool PlaceMistlandsDestinations { get; init; } = true;
    /// <summary>Searches round a road's earthwork per road; 0 is none (RoadNetworkGenerator.EarthworkRetries' accessor).</summary>
    public int EarthworkRetries { get; init; } = 2;
    /// <summary>Searches round a road's trenches and ridges per road; 0 is none (RoadNetworkGenerator.RidgeRetries' accessor).</summary>
    public int RidgeRetries { get; init; } = 2;
    /// <summary>Starts' staircases laid out onto one placed location's landing (RoadNetworkGenerator.EntryStairsPerLocation's accessor).</summary>
    public int EntryStairsPerLocation { get; init; } = 4;
    /// <summary>A way onto a placed location's landing: its stair layout's allowance (RoadNetworkGenerator.EntryTotalExpansions' accessor).</summary>
    public int EntryTotalExpansions { get; init; } = RoadStairRuns.GenerationTotalExpansions;
    /// <summary>Its stall (RoadNetworkGenerator.EntryStall's accessor).</summary>
    public int EntryStall { get; init; } = RoadStairRuns.GenerationStall;
    /// <summary>The order the arrival ladder tries its rungs in (RoadNetworkGenerator.ArrivalOrder's accessor).</summary>
    internal RoadNetworkGenerator.ArrivalRung[] ArrivalOrder { get; init; } =
        { RoadNetworkGenerator.ArrivalRung.WayInRoad, RoadNetworkGenerator.ArrivalRung.WayInStairs, RoadNetworkGenerator.ArrivalRung.Fallback, RoadNetworkGenerator.ArrivalRung.RingNearby };
    /// <summary>More junctions a location's join tries once its first is refused (RoadNetworkGenerator.JoinRetries' accessor).</summary>
    public int JoinRetries { get; init; } = 2;
    /// <summary>The longest stretch a generated road's staircase is laid out over, metres (RoadStairRuns.MaxStairSpan's accessor).</summary>
    public float MaxStairSpan { get; init; } = 250f;
    /// <summary>A staircase on its own in mid-road climbing less than this, metres, is not laid: its stretch is laid as road on
    /// earthwork, else the road searched again with it closed to stairs (RoadStairRuns.LoneShortFlight: a short
    /// flight off a bridge or joined to another flight is laid, one on its own is not); 0 is off.</summary>
    public float LoneFlightClimb { get; init; } = 6f;
    /// <summary>Whether a stair layout over level going is refused (RoadStairRuns.RefuseLevelGoing's accessor).</summary>
    public bool RefuseLevelGoing { get; init; } = true;
    /// <summary>One over the share of the allowance a layout gets where another follows (RoadStairRuns.HeldShare's accessor).</summary>
    public int HeldShare { get; init; } = 2;
    /// <summary>Whether far road points are passed over before their noise and batter (RoadTerrainModifier.CullFarPoints' accessor).</summary>
    public bool CullFarPoints { get; init; } = true;
    /// <summary>A vertex this far, metres, off the road's height is a face and not painted; 0 is off (RoadTerrainModifier.PaintFace's accessor).</summary>
    public float PaintFace { get; init; } = 1.5f;
    /// <summary>The share of a short swing's size kept (RoadWiggle.ShortWaveShare's accessor).</summary>
    public float ShortWaveShare { get; init; } = 0.5f;
    /// <summary>How far from either end a staircase's treads are kept clear of other earthwork; 0 is off (StairLayout.EndGuardReach's accessor).</summary>
    public float EndGuardReach { get; init; } = StairLayout.DefaultEndGuardReach;
    /// <summary>The most steps an end of any structure is met by (StructureEnds.MostEndSteps' accessor).</summary>
    public int MostEndSteps { get; init; } = RoadConstants.EndStepsMost;

    // ---- The terrain writer's settings (with FaceNoise, CullFarPoints and PaintFace above): read where the ground is written, at
    // generation and at load alike, so through the network's record (OfNetwork; saved with the network, SerializeWriter); the search
    // reads the shore squeeze through the same accessor, its own record (RoadShoreFill: the land the search assumed is the land laid). ----

    /// <summary>How far apart a location's footprint and water may be before the road between them is refused (the squeeze,
    /// RoadPathfinder.SqueezeCorridor's accessor), metres; 0 is off.</summary>
    public float SqueezeCorridor { get; init; } = 12f;
    /// <summary>How far under the ground a road may stand on (the shallow line; a swamp's deep line) water beside a location is
    /// still land the road builds (RoadShoreFill.FillDepth's accessor), metres; 0 is off (every water is water).</summary>
    public float ShoreFillDepth { get; init; } = 2f;
    /// <summary>Extra side-slope metres per metre of fill above 1 m, on flat ground (RoadEarthworkNoise.FillSpread's accessor);
    /// 0 is none.</summary>
    public float FillSpread { get; init; } = 1f;
    /// <summary>How much the side slope's width wanders along the road, a share of the blend margin either way
    /// (RoadEarthworkNoise.WidthVariation's accessor).</summary>
    public float FaceWidthVariation { get; init; } = 0.3f;
    /// <summary>
    /// How much of the half-width is levelled fully flat: all of it. At the paint's 60 % a 4 m road had a 2.4 m flat top and its
    /// paint (to 85 %) ran onto the shoulder, which on a raised road is the side of the bank. Levelling only: paint keeps its own
    /// bands (RoadProfile.FlatCoreRatio's accessor).
    /// </summary>
    public float FlatCoreRatio { get; init; } = 1f;
    /// <summary>
    /// No paint on ground more than this many metres below the road surface. Paint reaches a set distance across the road however
    /// the ground falls away, so without it paint runs down a raised causeway's bank (RoadTerrainModifier.PaintBelow's accessor);
    /// 0 turns it off.
    /// </summary>
    public float PaintBelow { get; init; } = 0.5f;
    /// <summary>How far the batter widens the release per metre of cut past <see cref="BatterThreshold"/>; fill gets nothing
    /// (RoadTerrainModifier.BatterPerMetre's accessor, RoadTerrainModifier.BatterDivergence).</summary>
    public float BatterPerMetre { get; init; } = 1f;
    /// <summary>
    /// How deep a cut has to be before the batter starts widening at all; below this the road keeps the tight fixed margin. A
    /// batter applied from zero ruins ordinary road: a narrow road winding through the mountains becomes a broad open slope with
    /// no character. Its footprint also scales with the ground's own steepness: on a 2:1 sidehill the release travels much further
    /// before it meets falling ground than on the flat (RoadTerrainModifier.BatterThreshold's accessor).
    /// </summary>
    public float BatterThreshold { get; init; } = 2f;
    /// <summary>
    /// The most the batter may add to the margin, however deep the cut. A trench wants a slope, not an apron, and an unbounded
    /// widening is also an unbounded influence radius, which the zone gather has to pad for (RoadTerrainModifier.BatterMaxExtra's
    /// accessor).
    /// </summary>
    public float BatterMaxExtra { get; init; } = 4f;

    // ---- The record a network was made with (SAVERULES) ----

    /// <summary>The settings a load lays the network in the world with (the terrain writer's, and the deck layout's: a viaduct's
    /// raise, its least pier, a ship's lane): what its generation ran with
    /// (<see cref="RoadNetworkPersistence.NetworkGenerated"/>), or, for a loaded network, the values saved with it
    /// (<see cref="ReadWriter"/>), never the config's: a load lays the ground its generation priced. A search reads its own
    /// record (its finder's) wherever it runs; with no network (a test calling the writer alone) <see cref="Ambient"/>.</summary>
    internal static RoadRules OfNetwork => RoadNetworkGenerator.SearchRules ?? RoadNetworkPersistence.NetworkRules ?? Ambient;

    /// <summary>The saved record's format (<see cref="SerializeWriter"/>). No other is read.</summary>
    internal const int WriterFormat = 1;

    /// <summary>The load-time settings of <paramref name="rules"/> (<see cref="OfNetwork"/>) as the network's record saves them: the format, then
    /// each value in a fixed order (<see cref="ReadWriter"/> reads them back onto <see cref="Default"/>). The clutter settings
    /// follow only while clutter is on (<see cref="RoadClutterConfig.Enabled"/>): with it off the record is the same, byte for
    /// byte, whatever the other clutter settings are.</summary>
    internal static byte[] SerializeWriter(RoadRules rules) => SerializeWriterCore(rules, includeClutter: rules.Clutter.Enabled);

    private static byte[] SerializeWriterCore(RoadRules rules, bool includeClutter)
    {
        using var ms = new System.IO.MemoryStream();
        using (var w = new System.IO.BinaryWriter(ms))
        {
            w.Write(WriterFormat);
            w.Write(rules.FaceNoise); w.Write(rules.FaceWidthVariation); w.Write(rules.FillSpread); w.Write(rules.FlatCoreRatio);
            w.Write(rules.SqueezeCorridor); w.Write(rules.ShoreFillDepth); w.Write(rules.CullFarPoints); w.Write(rules.PaintBelow);
            w.Write(rules.PaintFace); w.Write(rules.BatterPerMetre); w.Write(rules.BatterThreshold); w.Write(rules.BatterMaxExtra);
            w.Write(rules.ViaductRaiseShare); w.Write(rules.MinViaductPier); w.Write(rules.DeepWaterLanes); w.Write(rules.Weathered);
            if (includeClutter)
            {
                RoadClutterConfig clutter = rules.Clutter;
                w.Write(clutter.Enabled); w.Write((int)clutter.Density); w.Write(clutter.AllowArches); w.Write(clutter.AllowLights);
                w.Write(clutter.AllowSigns); w.Write(clutter.DisabledIds ?? "");
            }
        }
        return ms.ToArray();
    }

    /// <summary>Whether a network is laid in the world the same under <paramref name="other"/>: the road/terrain writer settings
    /// (<see cref="SerializeWriter"/>, excluding opt-in clutter) are the same, however its roads are searched.</summary>
    internal bool LaysTheSame(RoadRules? other) =>
        other != null && (ReferenceEquals(this, other) || System.Linq.Enumerable.SequenceEqual(SerializeWriterCore(this, includeClutter: false), SerializeWriterCore(other, includeClutter: false)));

    /// <summary>The record <see cref="SerializeWriter"/> wrote, as <see cref="Default"/> with its values; null for no record
    /// (a network saved without one is laid with the ambient record's). A record of another format, or one whose length or values
    /// are not a record's, throws (the load keeps it unread).</summary>
    internal static RoadRules? ReadWriter(byte[]? data)
    {
        if (data == null || data.Length == 0) return null;
        using var r = new System.IO.BinaryReader(new System.IO.MemoryStream(data));
        int format = r.ReadInt32();
        if (format != WriterFormat) throw new System.IO.InvalidDataException($"unknown terrain writer settings format {format}");
        float F()
        {
            float x = r.ReadSingle();
            if (float.IsNaN(x) || float.IsInfinity(x) || x < 0f) throw new System.IO.InvalidDataException($"a terrain writer setting of {x}");
            return x;
        }
        var rules = Default with
        {
            FaceNoise = F(), FaceWidthVariation = F(), FillSpread = F(), FlatCoreRatio = F(), SqueezeCorridor = F(), ShoreFillDepth = F(),
            CullFarPoints = r.ReadBoolean(), PaintBelow = F(), PaintFace = F(), BatterPerMetre = F(), BatterThreshold = F(), BatterMaxExtra = F(),
            ViaductRaiseShare = F(), MinViaductPier = F(), DeepWaterLanes = r.ReadBoolean(), Weathered = r.ReadBoolean(),
        };
        if (rules.ViaductRaiseShare > 1f) throw new System.IO.InvalidDataException($"a viaduct raise share of {rules.ViaductRaiseShare}");
        // The clutter settings, saved only while clutter is on (SerializeWriter): a record without them has clutter off.
        if (r.BaseStream.Position < r.BaseStream.Length)
        {
            try
            {
                bool enabled = r.ReadBoolean();
                int density = r.ReadInt32();
                if (!Enum.IsDefined(typeof(ClutterDensity), density)) throw new System.IO.InvalidDataException($"a clutter density of {density}");
                rules = rules with
                {
                    Clutter = new RoadClutterConfig
                    {
                        Enabled = enabled, Density = (ClutterDensity)density, AllowArches = r.ReadBoolean(), AllowLights = r.ReadBoolean(),
                        AllowSigns = r.ReadBoolean(), DisabledIds = r.ReadString(),
                    },
                };
            }
            catch (System.IO.EndOfStreamException e)
            {
                throw new System.IO.InvalidDataException("terrain writer settings run past their values", e);
            }
        }
        if (r.BaseStream.Position != r.BaseStream.Length) throw new System.IO.InvalidDataException("terrain writer settings run past their values");
        return rules;
    }

    /// <summary>The settings a run the player starts uses (a world's first generation, road_generate, road_regen_islands, the manual
    /// road commands): <see cref="Ambient"/> with the .cfg's generation entries on top (ProceduralRoadsPlugin.Configured). The one
    /// place a game entry builds them, on the main thread; the run holds the record it started with, so a .cfg change reaches the
    /// next run only. An owner with no record to hand reads <see cref="Ambient"/>, never this.</summary>
    internal static RoadRules FromConfig() => ProceduralRoadsPlugin.Configured(Ambient);

    /// <summary>This record with the settings a network keeps from its generation (<see cref="Weathered"/>: one wear for a whole
    /// network), read from the record of the network in the world (RoadNetworkPersistence.NetworkRules: its generation's, or the
    /// one saved with it); with no such record (no network, or one saved without it), this record's own. What a run that adds to
    /// the network uses (road_regen_islands, the manual road commands), so its structures are laid as the rest were.</summary>
    internal RoadRules WithTheNetworksWear() =>
        RoadNetworkPersistence.NetworkRules is RoadRules network ? this with { Weathered = network.Weathered } : this;

    /// <summary>The record an owner reads where no record reaches it (a load's writer with no saved one, a road laid with no search
    /// on its thread): <see cref="Default"/> in the game. None of the .cfg's fields is read through it.</summary>
    internal static RoadRules Ambient =>
#if ROADS_TESTS
        AmbientForTests ??
#endif
        Default;

#if ROADS_TESTS
    /// <summary>The suite's plain roads (mechanism isolation): every route and shape feature off, so a test of one mechanism sees
    /// that mechanism and a straight fixture road stays straight. A test of a feature passes <c>Plain with { ... }</c>.</summary>
    internal static readonly RoadRules Plain = Default with
    {
        SlopePrice = 10f, ReuseFactor = 1f, TurnLimit = 0f, TurnWeight = 0f, MeanderWeight = 0f, QuadVariance = false,
        StairTurns = false, BendRadius = 0f, SwitchbackFallback = false, TightSwitchbacks = false, FollowGround = false,
        JunctionMatch = false, CurveChecks = false, Pitches = false, JunctionLanding = 0f, Pull = false,
        PullTolerance = 0f, Sway = 0f, RoadSnap = 0f, CorridorSnap = 0f, JunctionStep = 0f, EarthworkCap = 0f,
        BridgeEndsToWater = false, DeclineTallClimbs = false, Viaducts = false, ViaductRaiseShare = 0f, IslandScanToLand = true,
        LoneFlightClimb = 0f,
    };

    /// <summary>The suite's stand-in for <see cref="Default"/> as <see cref="Ambient"/> (and so under the .cfg in
    /// <see cref="FromConfig"/>): <see cref="Plain"/> from the start (declared after it, so it is set), for the owners no record
    /// reaches; a class that runs commands with a setting of its own sets it and puts it back. A run of the suite's assembly as the
    /// game (the maps exporter) sets <see cref="Default"/>.</summary>
    internal static RoadRules? AmbientForTests = Plain;
#endif

    // ---- Global values: every biome's, unless its override below says otherwise ----

    /// <summary>How dear a staircase is, times the stair prices (RoadPathfinder's stair step). Stairs are a style of road,
    /// wanted more in the mountains than elsewhere, hence a price per biome.</summary>
    public const float StairPrice = 2f;

    /// <summary>The meander's and the sway's biome factor (RoadPathfinder.MeanderCost, RoadWiggle.Apply): 1, the whole wander.</summary>
    public const float Meander = 1f;

    /// <summary>The slope over which the search refuses a step at the water's price (RoadPathfinder's step price), on top of the
    /// grade cap: none.</summary>
    public const float SteepGround = float.PositiveInfinity;

    /// <summary>Whether ground under the shallow line is waded (RoadWater.Of: Waded, not Shallow): no.</summary>
    public const bool WadesShallows = false;

    /// <summary>The lowest ground the search walks (RoadWater.Floor): the shallow line.</summary>
    public const float WalkedFloor = RoadWater.ShallowLine;

    /// <summary>The lowest ground a road may stand on (RoadWater.LandingFloorFor, RoadWater.OnLand): the shallow line plus the
    /// bank clearance.</summary>
    public const float LandingFloor = RoadWater.LandingFloor;

    /// <summary>Whether a river ford may have a bed down to the deep line with a sailable stretch shorter than
    /// <see cref="PotholeFairway"/> (RoadCrossingDetector.IsFord): no, a ford's bed is at wading depth with nothing sailable.</summary>
    public const bool FordsDeepBed = false;

    /// <summary>A sailable stretch shorter than a boat is a pothole, not a fairway (RoadCrossingDetector.IsFord): a standing
    /// pool's ford anywhere, and a river ford where <see cref="FordsDeepBed"/>, may have one this short, metres.</summary>
    public const float PotholeFairway = 8f;

    /// <summary>Whether a river is waded at any depth its ford allows (RoadCrossingDetector.WadeEligibility): no, at most
    /// RoadConstants.FordWadeMaxDepth.</summary>
    public const bool WadesAnyDepth = false;

    /// <summary>How far a river bridge's wet bank is walked out over the shelf to dry ground (RoadCrossingDetector.ExtendOverShelf),
    /// metres: none.</summary>
    public const float ShelfReach = 0f;

    /// <summary>The swamp's <see cref="ShelfReach"/>, metres (read too by the saved crossings' longest span,
    /// RoadNetworkPersistence.MaxCrossingSpan).</summary>
    public const float SwampShelfReach = 120f;

    /// <summary>Whether a bridge's banks are moved off the land toward the water (RoadCrossingDetector.Build, OffLand): yes.</summary>
    public const bool BridgesOffLand = true;

    /// <summary>Whether a road that ends at a location may take a staircase onto it (RoadNetworkGenerator.ApproachStairsAt): no,
    /// it ends at the location's ring.</summary>
    public const bool ApproachStairs = false;

    /// <summary>Whether a vanilla location may fall back to a road ending off its level (RoadNetworkGenerator.OffLevelAllowed): yes.</summary>
    public const bool KeepsOffLevel = true;

    /// <summary>Whether an end kept at a location's ring reaches it at any height (RoadNetworkGenerator.RingLevel): no, within
    /// two junction steps of its landing.</summary>
    public const bool RingAnyHeight = false;

    /// <summary>Whether a chosen location is always placed before its road (PlacedLocations.NeedsPlacing): no, by its turn and
    /// levelling.</summary>
    public const bool AlwaysPlacedFirst = false;

    /// <summary>Whether a location turned at random, not to its slope, is still read for placing first by its levelling
    /// (PlacedLocations.NeedsPlacing): no.</summary>
    public const bool PlacedWithoutSlopeTurn = false;

    /// <summary>Whether a chosen location is placed only to aim its road at (PlacedLocations.AimsAt, while
    /// PlacedLocations.PlaceMistlandsDestinations): no.</summary>
    public const bool AimedAt = false;

    /// <summary>Whether the black-marble and Dvergr kits belong here (StairKit.MistlandsKitBelongs, the share rule's
    /// "advanced" test for staircases and bridges): no.</summary>
    public const bool MistlandsKits = false;

    /// <summary>Whether a stone bridge belongs here over a wooden one (StairKit.StoneOverWoodBelongs): yes.</summary>
    public const bool StoneOverWood = true;

    /// <summary>Whether vanilla's vines grow here (StairSupport's vines; every location that hangs one stands in the Meadows or
    /// the Mistlands): no.</summary>
    public const bool Vines = false;

    /// <summary>The roadside clutter sets a biome's scenery is drawn from (RoadClutterCatalog, each rule's biomes): its own
    /// biome's, and the wider eras it shares. One biome's set, the eras: <see cref="ClutterSet.Temperate"/> (the Meadows, the
    /// Black Forest, the Plains: timber, torches, mileposts) and <see cref="ClutterSet.StoneEra"/> (the Black Forest, the
    /// Swamp, the Mountains, the Plains: stone ruins).</summary>
    [Flags]
    public enum ClutterSet
    {
        None = 0,
        Meadows = 1 << 0,
        BlackForest = 1 << 1,
        Swamp = 1 << 2,
        Mountain = 1 << 3,
        Plains = 1 << 4,
        Mistlands = 1 << 5,
        AshLands = 1 << 6,
        DeepNorth = 1 << 7,
        Temperate = 1 << 8,
        StoneEra = 1 << 9,
    }

    /// <summary>The roadside clutter sets a biome hosts (<see cref="ClutterSet"/>): none.</summary>
    public const ClutterSet ClutterSets = ClutterSet.None;

    /// <summary>Whether roadside clutter stands more worn here, a harsh and abandoned wilderness (RoadClutterPlanner's wear): no.</summary>
    public const bool ClutterWorn = false;

    /// <summary>The earthwork faces' coarse and fine detail, metres (RoadEarthworkNoise.Detail: vanilla's own).</summary>
    public const float FaceDetailCoarse = 2f, FaceDetailFine = 0.6f;

    /// <summary>Whether a searched road over standing water is shaped before its crossings are found
    /// (RoadNetworkGenerator.PlanCandidate's shaping first): yes, unless any point of it is where a biome says no.</summary>
    public const bool ShapedFirst = true;

    /// <summary>Whether an island's cells here count toward its start (RoadNetworkGenerator.MistlandsCells: the islands with the
    /// most such cells start first): no.</summary>
    public const bool StartsIslandFirst = false;

    // ---- Staircases hugging the slope (where a biome turns it on, a
    // staircase sits against the mountain, more earthwork and tight switchbacks, not a traverse out on corbels) ----

    /// <summary>A shaped staircase row's battered face rises this many metres a metre out from its terrace (StairLayout.Shape.cs,
    /// about 56 degrees, varied by StairLayout.BatterVary along the contour): 1.5.</summary>
    public const float BatterRise = 1.5f;

    /// <summary>Whether a staircase here hugs the slope (the battered face and the hug prices below; RoadRules.Mountain and
    /// RoadRules.Mistlands): no.</summary>
    public const bool HugsSlope = false;

    /// <summary>The battered face's rise where staircases hug the slope, 3 m a metre (about
    /// 72 degrees).</summary>
    public const float HugBatterRise = 3f;

    /// <summary>Where staircases hug the slope, a piece held off it (StairSupport.Choose's price:
    /// its air, a wall, an arch and its corbels, cornices) costs this many times its price elsewhere.</summary>
    public const float HugSupportFactor = 2f;

    /// <summary>Where staircases hug the slope, a shaped row's or wedge's digging
    /// (StairLayout.ShapePrice) costs this share of its price elsewhere.</summary>
    public const float HugShapeFactor = 0.5f;

    /// <summary>Where staircases hug the slope, a switchback's price for the steep ground round its pad
    /// (StairLayout.SwitchbackSteepPrice) is this share of its price elsewhere: none, so a flight turns back on the face
    /// instead of traversing it.</summary>
    public const float HugSwitchbackSteepFactor = 0f;

    /// <summary>The battered face's rise in <paramref name="biome"/> (StairLayout.BatterRiseAt, the one reader): the global
    /// <see cref="BatterRise"/>, or where staircases hug the slope <see cref="HugBatterRise"/>.</summary>
    public static float BatterRiseIn(Heightmap.Biome biome) =>
        For(biome).HugsSlope ? HugBatterRise : BatterRise;

    /// <summary>Whether a staircase's piece in <paramref name="biome"/> is priced to hug the slope (a biome that
    /// hugs).</summary>
    public static bool HugPricedIn(Heightmap.Biome biome) => For(biome).HugsSlope;

    // ---- Mid-road staircases as a style (a road climbing far in the Mountains may take a
    // staircase partway along it, not only at a Location; the Mountains only) ----

    /// <summary>Whether a road here may be priced into a staircase partway along it for its style, its entry cheaper the more
    /// rise is left to the search's goal (<see cref="StairEntryShare"/>; RoadRules.Mountain): no.</summary>
    public const bool MidRoadStairs = false;

    /// <summary>The rise still to go to the search's goal at which a staircase's entry (RoadPathfinder.StairEntryCost) is free
    /// where roads take mid-road staircases; the entry falls in a straight line from its whole price at no rise left to nothing
    /// at this one, and stays at nothing past it (at the biome's own stair
    /// price).</summary>
    public const float StairEntryFreeRise = 100f;

    /// <summary>The share of a staircase's entry paid in <paramref name="biome"/> with <paramref name="riseLeft"/> metres still to
    /// climb or descend to the search's goal (RoadPathfinder's stair step, the one reader): all of it, or where roads take
    /// mid-road staircases 1 - riseLeft / <see cref="StairEntryFreeRise"/>, never under 0.</summary>
    public static float StairEntryShare(Heightmap.Biome biome, float riseLeft)
    {
        if (!For(biome).MidRoadStairs) return 1f;
        return Mathf.Clamp01((StairEntryFreeRise - riseLeft) / StairEntryFreeRise);
    }

    // A stretch's ridge and trench values (RoadRidges.Find): RoadRidges.Depth over RoadRidges.MinLength, a trench at
    // RoadRidges.TrenchMinLength or RoadRidges.TrenchMinDepth, everywhere no biome gives its own RoadRidges.Override (Ridge).

    /// <summary>The Mistlands' trench depth (the Depth of the trench values of its RoadRidges.Override, RoadRules.Mistlands'
    /// Ridge): a trench there shorter than RoadRidges.TrenchMinLength counts only where any
    /// point of it is deeper than this, whether or not its road has a viaduct. It is the earthwork cap, so what a road may cut is what its trench
    /// may be, and both allow exactly that deep: read through the cap's accessor (ShapedLimit, the cap, or
    /// without one the terrain's own limit), so a cap set otherwise moves both.</summary>
    public static float MistlandsTrenchDepth(RoadRules rules) => rules.ShapedLimit;

    /// <summary>The Mistlands' ridge depth (the Depth of the ridge values of its RoadRidges.Override, RoadRules.Mistlands' Ridge): a
    /// ridge there shorter than its long length counts only where it holds one deeper than this for
    /// RoadRidges.MinLength, metres: 4 m. Its own value:
    /// RoadRidges.TrenchMinDepth, the global depth at which a trench's worst point makes it one at any length, is a different
    /// rule that shares the number.</summary>
    public const float MistlandsRidgeDepth = 4f;

    /// <summary>The most cut a staircase's start may lie in at <paramref name="biome"/>: the cut side of its two 1 m limits, the
    /// ground over the line the road climbs on from a top (RoadStairRuns.ApproachFill, RoadStairRuns.ApproachOver), a trench
    /// on the road to a foot (RoadStairRuns.FootRidge, RoadStairRuns.RidgeToFoot) (a start pad has no limit of its own: the
    /// earthwork cap and the ridge judge, RoadEndRing.PadUnder). The global value is theirs, RoadStairRuns.ApproachFill (1 m); a biome
    /// with its own trench values (its Ridge, the Mistlands') reads its trench depth (MistlandsTrenchDepth, the earthwork cap),
    /// so a staircase there may start from a road its trench rule builds (the fill side keeps
    /// 1 m everywhere). The one reader of the override for the two.</summary>
    public static float StartCut(Heightmap.Biome biome, RoadRules rules) => For(biome).Ridge?.Of(RoadRidges.Kind.Trench).Depth(rules) ?? RoadStairRuns.ApproachFill;

    /// <summary>How far along the road from a viaduct's end a Mistlands ridge is judged by its override (the ViaductReach of
    /// its ridge values, RoadRidges.Judged; a trench there has none), metres: travelled
    /// along the road from a bank end of one of its own viaducts or of one already laid. A ridge further from every one is judged by the global rule.
    /// Infinite: the whole of a road whose route has a viaduct of its own (its crossings, one it
    /// rides included), at any distance; a laid viaduct elsewhere does not count, and a road without one of its own is judged
    /// by the global rule.</summary>
    public const float MistlandsRidgeViaductReach = float.PositiveInfinity;

    // ---- Mistlands viaducts (the Dvergr kit, built only where RoadBiome.Leans says Mistlands): values beside the globals
    // they replace ----

    /// <summary>The headings a valley viaduct is offered on (RoadPathfinder's valley probe): the grid's eight, the first eight
    /// of RoadPathfinder.Directions' sixteen, on which every water crossing is offered. On a knight's heading the cheaper
    /// jump would be bought before the grid's at the same valley, its end is not met (no way reached from the road, or none
    /// landed within the earthwork cap, though the site alone meets it), and the searches again it costs, with the bans its
    /// neighbours fall under, leave the grid's viaduct unbuilt.</summary>
    public const int ViaductHeadings = 8;

    // A road under a deck (BridgeStructures.PassUnder, the one rule, whose headroom is a player's: RockClearances; the search's
    // step cost, its viaduct line test and the build's under-deck checks all ask it).

    /// <summary>The share of a road's normal price it pays for its stretch under a deck (RoadPathfinder's step cost).</summary>
    public const float ViaductUnderPriceShare = 0.5f;

    /// <summary>The share of a bridge's price
    /// (RoadConstants.DefaultBridgeCostFixed + DefaultBridgeCostPerMeter per metre of span, times
    /// RoadPathfinder.BridgeHeightFactor) a valley viaduct over a river or water pays (DvergrViaduct.Price, through RoadPathfinder.BridgePrice). The most
    /// conservative of the measured candidates: a river
    /// viaduct pays a bridge's whole price for its span, so it wins only where its line saves the road more than its longer
    /// span costs.</summary>
    public const float DefaultRiverViaductPriceShare = 1f;
    /// <summary>The share in use (fixed, no setting):
    /// <see cref="DefaultRiverViaductPriceShare"/>. The one accessor.</summary>
    public static float RiverViaductPriceShare => DefaultRiverViaductPriceShare;

    /// <summary>Whether a viaduct's pier the support rule does not hold may
    /// stand on a rock (DvergrViaduct.PierRockOf, the vanilla viaduct's cliff_mistlands2 under each pier): no; the Mistlands
    /// override says yes (the Mistlands only). Read at the pier's own centre.</summary>
    public const bool PierRock = false;

    /// <summary>One biome's values. Each parameter's default is its global value above; an override names only what it changes.</summary>
    public sealed class Rules
    {
        /// <summary><see cref="RoadRules.StairPrice"/> here.</summary>
        public readonly float StairPrice;
        /// <summary><see cref="RoadRules.Meander"/> here.</summary>
        public readonly float Meander;
        /// <summary><see cref="RoadRules.SteepGround"/> here.</summary>
        public readonly float SteepGround;
        /// <summary><see cref="RoadRules.WadesShallows"/> here.</summary>
        public readonly bool WadesShallows;
        /// <summary><see cref="RoadRules.WalkedFloor"/> here.</summary>
        public readonly float WalkedFloor;
        /// <summary><see cref="RoadRules.LandingFloor"/> here.</summary>
        public readonly float LandingFloor;
        /// <summary><see cref="RoadRules.FordsDeepBed"/> here.</summary>
        public readonly bool FordsDeepBed;
        /// <summary><see cref="RoadRules.WadesAnyDepth"/> here.</summary>
        public readonly bool WadesAnyDepth;
        /// <summary><see cref="RoadRules.ShelfReach"/> here.</summary>
        public readonly float ShelfReach;
        /// <summary><see cref="RoadRules.BridgesOffLand"/> here.</summary>
        public readonly bool BridgesOffLand;
        /// <summary><see cref="RoadRules.ApproachStairs"/> here.</summary>
        public readonly bool ApproachStairs;
        /// <summary><see cref="RoadRules.KeepsOffLevel"/> here.</summary>
        public readonly bool KeepsOffLevel;
        /// <summary><see cref="RoadRules.RingAnyHeight"/> here.</summary>
        public readonly bool RingAnyHeight;
        /// <summary><see cref="RoadRules.AlwaysPlacedFirst"/> here.</summary>
        public readonly bool AlwaysPlacedFirst;
        /// <summary><see cref="RoadRules.PlacedWithoutSlopeTurn"/> here.</summary>
        public readonly bool PlacedWithoutSlopeTurn;
        /// <summary><see cref="RoadRules.AimedAt"/> here.</summary>
        public readonly bool AimedAt;
        /// <summary><see cref="RoadRules.MistlandsKits"/> here.</summary>
        public readonly bool MistlandsKits;
        /// <summary><see cref="RoadRules.StoneOverWood"/> here.</summary>
        public readonly bool StoneOverWood;
        /// <summary><see cref="RoadRules.Vines"/> here.</summary>
        public readonly bool Vines;
        /// <summary><see cref="RoadRules.ClutterSets"/> here.</summary>
        public readonly ClutterSet ClutterSets;
        /// <summary><see cref="RoadRules.ClutterWorn"/> here.</summary>
        public readonly bool ClutterWorn;
        /// <summary><see cref="RoadRules.FaceDetailCoarse"/> here.</summary>
        public readonly float FaceDetailCoarse;
        /// <summary><see cref="RoadRules.FaceDetailFine"/> here.</summary>
        public readonly float FaceDetailFine;
        /// <summary><see cref="RoadRules.ShapedFirst"/> here.</summary>
        public readonly bool ShapedFirst;
        /// <summary><see cref="RoadRules.StartsIslandFirst"/> here.</summary>
        public readonly bool StartsIslandFirst;
        /// <summary><see cref="RoadRules.HugsSlope"/> here.</summary>
        public readonly bool HugsSlope;
        /// <summary><see cref="RoadRules.MidRoadStairs"/> here.</summary>
        public readonly bool MidRoadStairs;
        /// <summary><see cref="RoadRules.PierRock"/> here.</summary>
        public readonly bool PierRock;
        /// <summary>Its own ridge and trench values (RoadRidges.Find), null for the global ones.</summary>
        public readonly RoadRidges.Override? Ridge;

        public Rules(float stairPrice = RoadRules.StairPrice, float meander = RoadRules.Meander, float steepGround = RoadRules.SteepGround,
            bool wadesShallows = RoadRules.WadesShallows, float walkedFloor = RoadRules.WalkedFloor, float landingFloor = RoadRules.LandingFloor,
            bool fordsDeepBed = RoadRules.FordsDeepBed, bool wadesAnyDepth = RoadRules.WadesAnyDepth, float shelfReach = RoadRules.ShelfReach,
            bool bridgesOffLand = RoadRules.BridgesOffLand, bool approachStairs = RoadRules.ApproachStairs, bool keepsOffLevel = RoadRules.KeepsOffLevel,
            bool ringAnyHeight = RoadRules.RingAnyHeight, bool alwaysPlacedFirst = RoadRules.AlwaysPlacedFirst,
            bool placedWithoutSlopeTurn = RoadRules.PlacedWithoutSlopeTurn, bool aimedAt = RoadRules.AimedAt,
            bool mistlandsKits = RoadRules.MistlandsKits, bool stoneOverWood = RoadRules.StoneOverWood, bool vines = RoadRules.Vines,
            float faceDetailCoarse = RoadRules.FaceDetailCoarse, float faceDetailFine = RoadRules.FaceDetailFine,
            bool shapedFirst = RoadRules.ShapedFirst, bool startsIslandFirst = RoadRules.StartsIslandFirst, RoadRidges.Override? ridge = null,
            bool hugsSlope = RoadRules.HugsSlope, bool pierRock = RoadRules.PierRock, bool midRoadStairs = RoadRules.MidRoadStairs,
            ClutterSet clutterSets = RoadRules.ClutterSets, bool clutterWorn = RoadRules.ClutterWorn)
        {
            ClutterSets = clutterSets;
            ClutterWorn = clutterWorn;
            MidRoadStairs = midRoadStairs;
            PierRock = pierRock;
            StairPrice = stairPrice;
            Meander = meander;
            SteepGround = steepGround;
            WadesShallows = wadesShallows;
            WalkedFloor = walkedFloor;
            LandingFloor = landingFloor;
            FordsDeepBed = fordsDeepBed;
            WadesAnyDepth = wadesAnyDepth;
            ShelfReach = shelfReach;
            BridgesOffLand = bridgesOffLand;
            ApproachStairs = approachStairs;
            KeepsOffLevel = keepsOffLevel;
            RingAnyHeight = ringAnyHeight;
            AlwaysPlacedFirst = alwaysPlacedFirst;
            PlacedWithoutSlopeTurn = placedWithoutSlopeTurn;
            AimedAt = aimedAt;
            MistlandsKits = mistlandsKits;
            StoneOverWood = stoneOverWood;
            Vines = vines;
            FaceDetailCoarse = faceDetailCoarse;
            FaceDetailFine = faceDetailFine;
            ShapedFirst = shapedFirst;
            StartsIslandFirst = startsIslandFirst;
            HugsSlope = hugsSlope;
            Ridge = ridge;
        }
    }

    /// <summary>The global values, as one biome's.</summary>
    public static readonly Rules Global = new();

    // ---- Biome overrides: every one, here, beside the globals ----

    /// <summary>Meadows: a wooden bridge over a stone one; vines grow here.</summary>
    public static readonly Rules Meadows = new(stoneOverWood: false, vines: true, clutterSets: ClutterSet.Meadows | ClutterSet.Temperate);
    public static readonly Rules Plains = new(clutterSets: ClutterSet.Plains | ClutterSet.Temperate | ClutterSet.StoneEra);
    public static readonly Rules BlackForest = new(meander: 0.7f, clutterSets: ClutterSet.BlackForest | ClutterSet.Temperate | ClutterSet.StoneEra);
    /// <summary>Swamps: waded down to the deep line, a ford's bed too (with a pothole), at any depth; a bridge's banks walked
    /// out over the shelf, not moved off the land.</summary>
    public static readonly Rules Swamp = new(meander: 0.5f, wadesShallows: true, walkedFloor: RoadWater.DeepLine,
        landingFloor: RoadWater.DeepLine, fordsDeepBed: true, wadesAnyDepth: true, shelfReach: SwampShelfReach, bridgesOffLand: false,
        clutterSets: ClutterSet.Swamp | ClutterSet.StoneEra, clutterWorn: true);
    /// <summary>Mountains: stairs cheaper (they are wanted there most), no wander, steep ground refused over 0.4; a location is
    /// placed first and reached at its height or not at all (its approach staircase or its landing, no off-level fallback); its
    /// staircases hug the slope (HugsSlope); its roads may take a staircase partway along
    /// them for its style (MidRoadStairs).</summary>
    public static readonly Rules Mountain = new(stairPrice: 0.5f, meander: 0f, steepGround: 0.4f, approachStairs: true, keepsOffLevel: false,
        alwaysPlacedFirst: true, hugsSlope: true, midRoadStairs: true,
        clutterSets: ClutterSet.Mountain | ClutterSet.StoneEra, clutterWorn: true);
    public static readonly Rules DeepNorth = new(stairPrice: 0.5f, meander: 0.5f, clutterSets: ClutterSet.DeepNorth, clutterWorn: true);
    public static readonly Rules AshLands = new(meander: 0.5f, clutterSets: ClutterSet.AshLands, clutterWorn: true);
    /// <summary>Mistlands: the cliffs get short stair runs; no wander (its ground bends its roads on its own); a location's ring
    /// is reached at any height, every location is placed to aim at, one turned at random read for placing by its levelling;
    /// the black-marble and Dvergr kits belong here, vines grow, the earthwork faces carry
    /// its coarser detail. A road with any point here is planned on its
    /// searched line alone, never shaped first (its ground bends its roads, and its valley roads are planned once); islands
    /// with the most of it start first. Its trenches (up to 8 m deep, as long as they are
    /// not long, whether or not the road has a viaduct): one shorter than RoadRidges.TrenchMinLength
    /// counts only where it is deeper than the earthwork cap (MistlandsTrenchDepth). Its ridges (4 m ones are allowed as
    /// long as they are not long, on a road with a viaduct of its own): a ridge shorter than RoadRidges.TrenchMinLength counts only where it is deeper than 4 m
    /// (a player's-height ridge rule there would take about half the road the Mistlands has); "long" is the length past which a trench is one at
    /// any depth, for ridges too: the shortest of 15, 16, 20 and 24 m that gained the Mistlands' road back, measured on two
    /// worlds. Its scope: a stretch with any one point in the Mistlands is judged by it
    /// (RoadRidges.Find), so one at a border lying mostly in another biome is too; and a part of a short ridge deeper than
    /// MistlandsRidgeDepth is allowed, at any depth the earthwork cap allows, while that part is shorter than
    /// RoadRidges.MinLength. Its staircases hug the slope (HugsSlope).
    /// A viaduct's pier at its limit may stand on a rock (PierRock).</summary>
    public static readonly Rules Mistlands = new(stairPrice: 1f, meander: 0f, ringAnyHeight: true, placedWithoutSlopeTurn: true, aimedAt: true,
        mistlandsKits: true, vines: true, faceDetailCoarse: 6f, faceDetailFine: 2f,
        shapedFirst: false, startsIslandFirst: true, ridge: new RoadRidges.Override(
            trench: new RoadRidges.Limits(depth: MistlandsTrenchDepth, deepFor: 0f, longLength: RoadRidges.TrenchMinLength),
            ridge: new RoadRidges.Limits(depth: MistlandsRidgeDepth, deepFor: RoadRidges.MinLength, longLength: RoadRidges.TrenchMinLength,
                viaductReach: MistlandsRidgeViaductReach)), hugsSlope: true, pierRock: true, clutterSets: ClutterSet.Mistlands);
    public static readonly Rules Ocean = new(meander: 0f);
    /// <summary>No biome (no world, or a value that is not one biome): no wander.</summary>
    public static readonly Rules Unlisted = new(meander: 0f);

    /// <summary>The biomes <see cref="For"/> lists.</summary>
    private static readonly Heightmap.Biome[] Listed =
    {
        Heightmap.Biome.Meadows, Heightmap.Biome.Plains, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain,
        Heightmap.Biome.DeepNorth, Heightmap.Biome.AshLands, Heightmap.Biome.Mistlands, Heightmap.Biome.Ocean,
    };

    /// <summary>The biomes whose overrides host every one of <paramref name="sets"/> (<see cref="Rules.ClutterSets"/>), as one mask.</summary>
    public static Heightmap.Biome ClutterBiomes(ClutterSet sets)
    {
        Heightmap.Biome mask = Heightmap.Biome.None;
        foreach (Heightmap.Biome biome in Listed)
            if ((For(biome).ClutterSets & sets) == sets)
                mask |= biome;
        return mask;
    }

    /// <summary>The values in <paramref name="biome"/>: the one reader of the overrides.</summary>
    public static Rules For(Heightmap.Biome biome) => biome switch
    {
        Heightmap.Biome.Meadows => Meadows,
        Heightmap.Biome.Plains => Plains,
        Heightmap.Biome.BlackForest => BlackForest,
        Heightmap.Biome.Swamp => Swamp,
        Heightmap.Biome.Mountain => Mountain,
        Heightmap.Biome.DeepNorth => DeepNorth,
        Heightmap.Biome.AshLands => AshLands,
        Heightmap.Biome.Mistlands => Mistlands,
        Heightmap.Biome.Ocean => Ocean,
        _ => Unlisted,
    };
}

/// <summary>
/// The rule values a Location changes, in one place, as <see cref="RoadRules"/> holds a biome's: each rule's global value, and
/// beside it the exceptions, keyed by the Location's prefab name, read through <see cref="For"/> alone (docs/OWNERS.md). A Location
/// not listed takes the globals. An exception is a line in <see cref="Exceptions"/>; a new per-Location rule is a field of
/// <see cref="Rules"/> with its global beside the others.
/// </summary>
public static class LocationRules
{
    // ---- Global values: every Location's, unless its exception below says otherwise ----

    /// <summary>Whether a staircase may serve the Location: yes. Two readers: an approach staircase from a road's end up onto its landing,
    /// on every rung of the arrival ladder (RoadNetworkGenerator.ApproachStairsAt), and a road's own staircase ending within
    /// the one reach of a landing of the Location the road ends at (<see cref="PlacedLocation.WithinReach"/>; RoadNetworkGenerator.RoadRefusal, via
    /// <see cref="NoStaircaseEndingAt"/>). Where no, its roads still end on its landing or at its ring as any road does; a through road to
    /// another destination may climb a staircase past it. Only Locations placed first are covered by the road-staircase check (a known,
    /// rare cut: one not placed first is judged by ApproachStairsAt alone).</summary>
    public const bool Staircase = true;

    /// <summary>Whether a Location is entered only from its front: no. Its readers: <c>PlacedLocationShape</c> (the entrance side, the
    /// ring behind it, a landing's door) and <c>PlacedLocations</c> (placing it first). Where yes, its back is the blocked rock or wall
    /// of the building; its landing is already in front, and a road that got no further than the ring reaches it on its entrance side
    /// only, not anywhere round it.</summary>
    public const bool FrontOnly = false;

    /// <summary>Whether a Location's mouth is cut into a rock that is part of the prefab itself, so no boulder of its body stands for it:
    /// no. Where yes, its way in comes from the entrance side near the landing (<c>PlacedLocationShape.FrontLaneOnly</c>), not from the
    /// side, where a road ran in under a troll cave's overhang to its mouth.</summary>
    public const bool CutIntoRock = false;

    /// <summary>Whether a Location is reached only by a road onto its own landing, not by one passing within reach of it: no. Its
    /// readers are the callers of <c>RoadNetworkGenerator.OwnLandingOnly</c> (what counts as reached, its approach staircase, the
    /// off-level second attempt, placing it first).</summary>
    public const bool OwnLandingOnly = false;

    /// <summary>Whether a Location keeps every rock an approach would clear, small ones included: no. Its reader is
    /// <c>LocationRock.KeepsEveryRock</c> (PlacedLocationReader's record, the rock probe). Where yes, the landing near by is still
    /// reached; the boulder blocking Hildir's cave is not disturbed.</summary>
    public const bool KeepsEveryRock = false;

    /// <summary>Whether a Location is never a road's destination, whatever its priority or the settings: no. Its reader is
    /// <c>RoadNetworkGenerator.IsRoadLocation</c>. Where yes, it is left for a player, as the game leaves it (Hildir's quest
    /// Locations, like the traders' pool).</summary>
    public const bool NeverADestination = false;

    /// <summary>The Location pieces a way clears out of its own path, by name prefix (a Dvergr stake wall's stakes, dvergrprops_wood_stake
    /// and the like): the same in every Location, so a piece rule and not a per-prefab one. The rock pass removes, whole, every one a
    /// walk's clearance box meets; every other piece is kept off by the walker's own body. Read through <see cref="ClearedForAWay"/>.</summary>
    public const string ClearedPiecePrefix = "dvergrprops_wood_stake";

    /// <summary>The name part that marks a boss's entrance, in any case (a custom name too): every such prefab takes
    /// <see cref="BossEntrance"/>'s values, whatever its full name. Matched only in <see cref="For"/>.</summary>
    public const string BossEntranceMatch = "BossEntrance";

    /// <summary>One Location's values. Each parameter's default is its global value above; an exception names only what it
    /// changes.</summary>
    public sealed class Rules
    {
        /// <summary><see cref="LocationRules.Staircase"/> here.</summary>
        public readonly bool Staircase;

        /// <summary><see cref="LocationRules.FrontOnly"/> here.</summary>
        public readonly bool FrontOnly;

        /// <summary><see cref="LocationRules.CutIntoRock"/> here.</summary>
        public readonly bool CutIntoRock;

        /// <summary><see cref="LocationRules.OwnLandingOnly"/> here.</summary>
        public readonly bool OwnLandingOnly;

        /// <summary><see cref="LocationRules.KeepsEveryRock"/> here.</summary>
        public readonly bool KeepsEveryRock;

        /// <summary><see cref="LocationRules.NeverADestination"/> here.</summary>
        public readonly bool NeverADestination;

        public Rules(bool staircase = LocationRules.Staircase, bool frontOnly = LocationRules.FrontOnly,
            bool cutIntoRock = LocationRules.CutIntoRock, bool ownLandingOnly = LocationRules.OwnLandingOnly,
            bool keepsEveryRock = LocationRules.KeepsEveryRock, bool neverADestination = LocationRules.NeverADestination)
        {
            Staircase = staircase;
            FrontOnly = frontOnly;
            CutIntoRock = cutIntoRock;
            OwnLandingOnly = ownLandingOnly;
            KeepsEveryRock = keepsEveryRock;
            NeverADestination = neverADestination;
        }
    }

    /// <summary>The global values, as one Location's.</summary>
    public static readonly Rules Global = new();

    /// <summary>A troll cave's mouth and the bear cave's, the same cave (their prefabs carry the same six terrain modifiers, its
    /// landing a 4 m flat before the mouth under the overhang): no staircase: the landing is too small for one to
    /// look right, and the roads a staircase would have reached are given up.</summary>
    private static readonly Rules SmallCaveMouth = new(staircase: false);

    /// <summary>A troll cave (its overhang over its mouth, read off the placed game with only its treasure chest in its footprint):
    /// no staircase, and its mouth is cut into rock.</summary>
    private static readonly Rules TrollCave = new(staircase: false, cutIntoRock: true);

    /// <summary>A crypt: the Black Forest's burial chambers (Crypt2, Crypt3, Crypt4), Hildir's crypt (Crypt4's building) and the swamp's
    /// sunken crypt (SunkenCrypt4): no staircase, as a troll cave has none: a staircase onto a crypt's small landing comes down
    /// beside its mouth and does not join its road at the top; its roads still end on its landing or at its ring.</summary>
    private static readonly Rules Crypt = new(staircase: false);

    /// <summary>A frost cave: its mouth is cut into rock too (its staircase rule is the global).</summary>
    private static readonly Rules FrostCave = new(cutIntoRock: true);

    /// <summary>A Dvergr town entrance: a mine shaft (Mistlands_DvergrTownEntrance1, its gate on the prefab's +z) and the same building
    /// as the Queen's entrance (Mistlands_DvergrTownEntrance2, its stairs up to the door on +z). Entered only from the front; the back
    /// is the blocked rock or wall of the building.</summary>
    private static readonly Rules DvergrTownEntrance = new(frontOnly: true);

    /// <summary>Hildir's quest Locations, her cave and her tower (Hildir_cave, Hildir_plainsfortress): never a destination, left for a
    /// player as the game leaves them (like the traders' pool), and every rock kept (the boulder blocking her cave's entrance).</summary>
    private static readonly Rules HildirQuest = new(keepsEveryRock: true, neverADestination: true);

    /// <summary>Hildir's crypt (Crypt4's building): a crypt (<see cref="Crypt"/>, no staircase) and one of her quest Locations
    /// (<see cref="HildirQuest"/>).</summary>
    private static readonly Rules HildirCrypt = new(staircase: false, keepsEveryRock: true, neverADestination: true);

    /// <summary>Hildir's camp (unique, a vendor; not a quest Location): every rock kept, as at her quest Locations.</summary>
    private static readonly Rules HildirCamp = new(keepsEveryRock: true);

    /// <summary>A boss's entrance: reached only on its own landing. Not listed in <see cref="Exceptions"/>: <see cref="For"/> matches
    /// <see cref="BossEntranceMatch"/> in the name.</summary>
    internal static readonly Rules BossEntrance = new(ownLandingOnly: true);

    // ---- Exceptions: every one, here, beside the globals ----

    /// <summary>The Locations whose values are not the globals, by prefab name (exact, as the game names it).</summary>
    internal static readonly IReadOnlyDictionary<string, Rules> Exceptions = new Dictionary<string, Rules>
    {
        ["TrollCave02"] = TrollCave,
        ["BearCave"] = SmallCaveMouth,
        ["Crypt2"] = Crypt,
        ["Crypt3"] = Crypt,
        ["Crypt4"] = Crypt,
        ["Hildir_crypt"] = HildirCrypt,
        ["Hildir_cave"] = HildirQuest,
        ["Hildir_plainsfortress"] = HildirQuest,
        ["Hildir_camp"] = HildirCamp,
        ["SunkenCrypt4"] = Crypt,
        ["MountainCave02"] = FrostCave,
        ["Mistlands_DvergrTownEntrance1"] = DvergrTownEntrance,
        ["Mistlands_DvergrTownEntrance2"] = DvergrTownEntrance,
    };

#if ROADS_TESTS
    /// <summary>Exceptions a test adds over <see cref="Exceptions"/>: the test build only.</summary>
    internal static IReadOnlyDictionary<string, Rules>? TestExceptions { get; set; }
#endif

    /// <summary>The values at the Location <paramref name="prefab"/> (null where not known: the globals): the one reader of the
    /// exceptions.</summary>
    public static Rules For(string? prefab) =>
        prefab == null ? Global
#if ROADS_TESTS
        : TestExceptions != null && TestExceptions.TryGetValue(prefab, out Rules? t) ? t
#endif
        : Exceptions.TryGetValue(prefab, out Rules? r) ? r
        : prefab.IndexOf(BossEntranceMatch, StringComparison.OrdinalIgnoreCase) >= 0 ? BossEntrance : Global;

    /// <summary>Whether a Location's own built piece named <paramref name="name"/> is one a road or staircase clears out of its way
    /// (<see cref="ClearedPiecePrefix"/>): the one reader of the prefix (<c>LocationRock.ClearedForAWay</c> asks it).</summary>
    public static bool ClearedForAWay(string? name) => name != null && name.StartsWith(ClearedPiecePrefix, StringComparison.Ordinal);

    /// <summary>Why no staircase serves the Location <paramref name="prefab"/> by its rule (<see cref="Rules.Staircase"/>), for the
    /// roads log; null where one may.</summary>
    public static string? NoStaircase(string? prefab) => For(prefab).Staircase ? null : $"no staircase to {prefab} (rule)";

    /// <summary>Whether a staircase of a road the road lays itself (not one an earlier road laid) ends at the Location the road ends at, where
    /// that Location's rule says none serves it: either end of the staircase within the one reach of a landing of one of the road's
    /// <paramref name="ends"/> (<see cref="PlacedLocation.WithinReach"/>; its end Locations placed first; a through road to another
    /// destination may climb past the Location). The reason for the roads log and where, null where none.</summary>
    internal static string? NoStaircaseEndingAt(IEnumerable<RoadStairSpan> stairs, IEnumerable<PlacedLocation> ends, out Vector2 at)
    {
        foreach (PlacedLocation placed in ends)
        {
            if (NoStaircase(placed.Record.Prefab) is not string refused) continue;
            foreach (RoadStairSpan stair in stairs)
            {
                if (stair.Existing) continue;
                foreach (Vector2 end in new[] { stair.FromPoint, stair.ToPoint })
                    if (placed.WithinReach(end)) { at = end; return refused; }
            }
        }
        at = default;
        return null;
    }
}

/// <summary>A set of location names compared by value (a record's field: <see cref="RoadRules.CustomLocations"/>): trimmed, blanks
/// dropped, case kept, ordered, so two lists naming the same locations are the same setting.</summary>
public sealed class LocationNames : IEquatable<LocationNames>
{
    public static readonly LocationNames None = new(Array.Empty<string>());
    private readonly HashSet<string> m_names;
    private readonly string m_text;

    public LocationNames(IEnumerable<string> names)
    {
        var list = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string name in names)
            if (!string.IsNullOrWhiteSpace(name)) list.Add(name.Trim());
        m_names = new HashSet<string>(list, StringComparer.Ordinal);
        m_text = string.Join(",", list);
    }

    /// <summary>The names of a comma-separated list (the CustomLocations entry's text).</summary>
    public static LocationNames Parse(string? text) => string.IsNullOrWhiteSpace(text) ? None : new LocationNames(text!.Split(','));

    public bool Contains(string name) => m_names.Contains(name);
    public IEnumerable<string> Names => m_names;
    public int Count => m_names.Count;

    public bool Equals(LocationNames? other) => other is not null && other.m_text == m_text;
    public override bool Equals(object? obj) => Equals(obj as LocationNames);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(m_text);
    public override string ToString() => "[" + m_text + "]";
}
