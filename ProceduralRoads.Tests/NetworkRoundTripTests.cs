using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A network this build generates and saves is read back by this same build. Generated whole, on a world with
/// a wading ford, a bridge and a ridge climbed by two staircases, saved through the metadata ZDO and loaded
/// through the same door a world load uses.
///
/// A network with a staircase's cuts carries the append block whether or not anything was appended, so the reader accepts
/// an empty one there: otherwise such a world would load with no roads ("a saved road network this build cannot read"),
/// and a modded client would refuse the server's snapshot of it.
/// </summary>
public sealed class NetworkRoundTripTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        RoadNetworkPersistence.Reset();
        _scope.Dispose();
    }

    /// <summary>Meadows at 33 m inside 400 m, sea beyond. A knee-deep gully at x = -150 (a ford), a river
    /// 11 m deep and 40 m wide at x = -280 (a bridge), and a ridge along z at x = +120: faces of 1.2 rising
    /// 12 m to a 32 m top, too steep for road, so it is climbed on one staircase and descended on another.</summary>
    private sealed class MixedWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 400f || Mathf.Abs(wy) > 400f) return 0f;
            float h = 33f;
            float gully = Mathf.Abs(wx + 150f);
            if (gully < 22f) h = Mathf.Lerp(29.5f, 33f, Mathf.Clamp01((gully - 10f) / 12f));
            if (Mathf.Abs(wx + 280f) < 20f) h = 22f;
            return h + Mathf.Clamp(12f - (Mathf.Abs(wx - 120f) - 16f) * 1.2f, 0f, 12f);
        }

        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows;

        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            float gully = Mathf.Abs(wx + 150f), river = Mathf.Abs(wx + 280f);
            if (gully < 24f) { weight = Mathf.Clamp01(1f - gully / 24f); width = 48f; return; }
            if (river < 40f) { weight = Mathf.Clamp01(1f - river / 40f); width = 80f; return; }
            weight = 0f; width = 0f;
        }

        public override int GetSeed() => 77;
    }

    /// <summary>The mixed world's network, generated: its four locations, then the whole generation, under the mod's earthwork cap
    /// as the release generates (RoadRules.Default's; with no cap the ridge's road is refused along a ridge with no re-route
    /// round it, RoadNetworkGenerator.OffRidges runs only under a cap). The two west destinations are villages: a location with a
    /// door that turns with it (a crypt) gets a road only where it was placed before its roads (PlacedLocations.NotPlaced), and
    /// none is placed here.</summary>
    /// <summary>What the whole-network gates read of the mixed world's network, generated once for all tests in this class.</summary>
    private static (int stairs, List<(StairEnds.Verdict verdict, string line)> lines, int ok, int miss, int gap, int unverified,
        int unfinished, List<string> twins, Dressed dressed, List<string> onOwnRoad)? s_gates;

    /// <summary>The network's stored road points, read with the gates above while the network stands.</summary>
    private static List<RoadSpatialGrid.RoadPoint> s_roadPoints = new();

    /// <summary>What the network's staircases lay, dressed by their kits on the finished ground as their first build lays them.</summary>
    private sealed record Dressed(int laid, int buried, List<string> buriedAndFalling);

    private static readonly string[] RecordKeys =
    {
        "ProceduralRoads_GlobalData", "ProceduralRoads_StartPoints", "ProceduralRoads_Crossings",
        "ProceduralRoads_BridgeZones", "ProceduralRoads_AppendBridges", "ProceduralRoads_PlacedLocations",
        "ProceduralRoads_StairRuns", "ProceduralRoads_BuiltBridges", "ProceduralRoads_BuiltStairs", "ProceduralRoads_ClearedZones",
        "ProceduralRoads_LaidRoads",
    };

    private sealed record CachedSave(
        byte[] Grid, int Version, int Stairs, int StairPieces, int Crossings,
        bool HasFord, bool HasBridge, bool HasRoad, bool HasCutOnly, bool HasPaintOnly, bool HasAddition,
        bool AllCrossingsValid, Dictionary<string, byte[]> Records);

    private static CachedSave? s_saved;

    private MixedWorld SetupWorld()
    {
        var world = new MixedWorld();
        _scope.WithWorld(world).WithZoneSystem();
        foreach ((string name, float x, float z, float radius) in new[]
                 {
                     ("StartTemple", -60f, 0f, 25f), ("Eikthyrnir", 260f, 30f, 10f),
                     ("WoodVillage1", -360f, 60f, 18f), ("WoodVillage1", -220f, -200f, 18f),
                 })
            TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
            {
                m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(name), m_exteriorRadius = radius },
                m_position = new Vector3(x, world.GetHeight(x, z), z),
            });
        _scope.WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        return world;
    }

    private MixedWorld Generate()
    {
        MixedWorld world = SetupWorld();
        RoadNetworkGenerator.GenerateRoads(RoadRules.Plain with { EarthworkCap = RoadNetworkGenerator.DefaultEarthworkCap, RaiseWeight = 0f, SpanWeight = 0f }, force: true);
        return world;
    }

    private (int stairs, List<(StairEnds.Verdict verdict, string line)> lines, int ok, int miss, int gap, int unverified, int unfinished, List<string> twins,
        Dressed dressed, List<string> onOwnRoad) Gates()
    {
        if (s_gates is { } read) return read;
        MixedWorld world = Generate();
        var (lines, ok, miss, gap, unverified, unfinished) = StairEnds.AuditAll(run => StairEnds.GroundOf(world, TestRecord.Current), TestRecord.Current);
        s_roadPoints = RoadSpatialGrid.SnapshotAllRoadPoints();
        s_gates = (StairStructures.Runs.Count, lines, ok, miss, gap, unverified, unfinished, LocationWaysIn.Twins().Select(t => t.line).ToList(),
            Dress(world), OnTheirOwnRoads());

        List<RoadCrossing> crossings = RoadNetworkGenerator.GetRoadCrossings().ToList();
        byte[] grid = RoadSpatialGrid.SerializeAllRoadPoints()!;
        int version = RoadSpatialGrid.RoadNetworkVersion;
        int stairs = StairStructures.Runs.Count;
        int stairPieces = StairStructures.Runs.Sum(r => r.Pieces.Count);
        RoadNetworkGenerator.SaveGlobalRoadData();
        var records = RecordKeys.ToDictionary(k => k, k => (byte[])(RoadNetworkPersistence.SavedRecord(k) ?? Array.Empty<byte>()).Clone());
        s_saved = new CachedSave(
            grid, version, stairs, stairPieces, crossings.Count,
            crossings.Any(c => c.Kind == CrossingKind.Ford),
            crossings.Any(c => c.Kind == CrossingKind.Bridge),
            s_roadPoints.Any(p => p.IsRoad),
            s_roadPoints.Any(p => p.cutOnly),
            s_roadPoints.Any(p => p.paintOnly),
            s_roadPoints.Any(p => p.addition > 0),
            crossings.All(c => RoadNetworkPersistence.CrossingRecordFault(c) == null),
            records);
        return s_gates.Value;
    }

    private (MixedWorld world, CachedSave saved) LoadCachedSave()
    {
        Gates();
        CachedSave saved = s_saved!;
        MixedWorld world = SetupWorld();
        RoadNetworkPersistence.Reset();
        RoadNetworkPersistence.EnsureMetadataInstance();
        foreach (var kv in saved.Records)
            if (kv.Value.Length > 0) RoadNetworkPersistence.SetSavedRecord(kv.Key, (byte[])kv.Value.Clone());
        RoadNetworkGenerator.Reset();
        return (world, saved);
    }

    private static Dressed Dress(WorldGenerator world)
    {
        Func<int, int, float> finished = StructureGround.Vertices(world, TestRecord.Current);
        int laid = 0, buried = 0;
        var both = new List<string>();
        foreach (StairRun run in StairStructures.Runs)
        {
            List<StructurePiece> pieces = StairStructures.Dressing(run, world, finished, new StairSupport.Shortfall(), true);
            laid += pieces.Count;
            var falling = new HashSet<StructurePiece>(StairSupport.Holding(pieces, finished).Where(h => h.Falls).Select(h => h.Piece));
            foreach (StructurePiece p in pieces)
            {
                if (p.RollDegrees != 0f || !BuriedPieces.Buried(p.Prefab, p.Position, p.YawDegrees, finished, p.PitchDegrees)) continue;
                buried++;
                if (falling.Contains(p))
                    both.Add(FormattableString.Invariant($"{p.Kind} {p.Prefab} at ({p.Position.x:F1}, {p.Position.y:F2}, {p.Position.z:F1}) of the staircase {run.From} -> {run.To}"));
            }
        }
        return new Dressed(laid, buried, both);
    }

    /// <summary>Each walked piece of a staircase standing on the road that meets one of its ends (StairRun.FromRoad, ToRoad: its
    /// centre within RoadStairRuns.OnRoad of that road's line) past the piece that joins it there (further than
    /// RoadStairRuns.JoiningStep from the staircase's own end there, <see cref="OwnEnd"/>), but a floor the road is carried over level with it (within a step of the
    /// road's stored surface there: its end floors), one line each: the rule a staircase's layout keeps to
    /// (RoadStairRuns.OverRoad), read on the network as it stands.</summary>
    private static List<string> OnTheirOwnRoads()
    {
        var lines = new List<string>();
        foreach (StairRun run in StairStructures.Runs)
            foreach (var (end, road) in new[] { (run.From, run.FromRoad), (run.To, run.ToRoad) })
            {
                if (road == null || road.Points.Count < 2) continue;
                RoadSpatialGrid.RoadPoint[]? stored = road.Stored();
                var (own, heading) = OwnRowEnd(run.Pieces, end, run.Width);
                foreach (StructurePiece p in run.Pieces)
                {
                    if (p.Kind is not (StructurePieceKind.StairStep or StructurePieceKind.StairFloor)) continue;
                    var at = new Vector2(p.Position.x, p.Position.z);
                    if (RoadStairRuns.JoinsAt(at, own, heading, run.Width) <= RoadStairRuns.JoiningStep) continue;
                    for (int i = 1; i < road.Points.Count; i++)
                        if (Geometry2D.DistanceToSegment(at, road.Points[i - 1], road.Points[i]) < RoadStairRuns.OnRoad)
                        {
                            // A floor the road is carried over, level with it (RoadStairRuns.CarryRoadOntoStairs), is where they join.
                            if (p.Kind == StructurePieceKind.StairFloor && stored != null
                                && Mathf.Min(Mathf.Abs(stored[i - 1].h - RoadStairRuns.Surface(p)), Mathf.Abs(stored[i].h - RoadStairRuns.Surface(p))) <= StairLayout.StepUp)
                                break;
                            lines.Add(FormattableString.Invariant($"{p.Kind} at ({at.x:F1}, {p.Position.y:F2}, {at.y:F1}) walk {RoadStairRuns.Surface(p):F2}, {Vector2.Distance(at, own):F1} m from its end at ({own.x:F1}, {own.y:F1}), on that end's road (point {i}: {(stored == null ? "not stored" : stored[i].h.ToString("F2", System.Globalization.CultureInfo.InvariantCulture))}; run {run.From}->{run.To}, {run.Pieces.Count(q => q.Kind == StructurePieceKind.StairFloor)} floors)"));
                            break;
                        }
                }
            }
        return lines;
    }

    /// <summary>A staircase's own end nearest <paramref name="end"/> (a run's From or To): the outer edge's middle of its first
    /// walked piece from there (a foot's sunk step's low edge), where its layout measures the joining step from
    /// (RoadStairRuns.OverRoad: the piece within RoadStairRuns.JoiningStep of the point the staircase is laid from). A run's
    /// recorded end at a road's end is the centre of the ring the road sets off from (RoadStairRuns.RoadEndAt), a ring's radius
    /// or more out past the foot and to the side a turned foot is set on: measured from there, a joining step was read on its
    /// own road.</summary>
    internal static Vector2 OwnEnd(IReadOnlyList<StructurePiece> pieces, Vector2 end) => OwnRowEnd(pieces, end, StairLayout.PieceRun).end;

    /// <summary><see cref="OwnEnd"/> for a staircase <paramref name="width"/> wide, with its heading there: at a row wider than a
    /// stair (StairLayout.IsRow), the middle of the end row's own ends (each lane's piece in the row nearest the end, the same
    /// edge), where the layout measures the joining step from across the row (RoadStairRuns.JoinsAt, as RoadStairRuns.OverRoad
    /// reads it). Measured from one lane's end, the far lane's joining piece of a 4 m row stood 3.6 m off and was read on its
    /// own road.</summary>
    internal static (Vector2 end, float heading) OwnRowEnd(IReadOnlyList<StructurePiece> pieces, Vector2 end, float width)
    {
        StructurePiece first = pieces.Where(p => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor)
            .OrderBy(p => Vector2.Distance(new Vector2(p.Position.x, p.Position.z), end)).First();
        var (back, heading, _, depth, _) = StairLayout.Footprint(StairRun.PieceOf(first));
        Vector2 front = back + StairLayout.Forward(heading) * depth;
        bool atBack = Vector2.Distance(back, end) <= Vector2.Distance(front, end);
        if (!StairLayout.IsRow(width)) return (atBack ? back : front, heading);
        // The end row: the walked pieces level with the first, turned as it is, beside it across the row (none ahead or behind).
        Vector2 along = StairLayout.Forward(heading), centre = new(first.Position.x, first.Position.z);
        var ends = new List<Vector2>();
        foreach (StructurePiece p in pieces)
        {
            if (p.Kind != first.Kind || Mathf.Abs(p.Position.y - first.Position.y) > 0.05f
                || Mathf.Abs(Mathf.DeltaAngle(p.YawDegrees, first.YawDegrees)) > 1f) continue;
            Vector2 at = new(p.Position.x, p.Position.z);
            if (Mathf.Abs(Vector2.Dot(at - centre, along)) > 0.1f || Vector2.Distance(at, centre) > width) continue;
            var (b, h, _, d, _) = StairLayout.Footprint(StairRun.PieceOf(p));
            ends.Add(atBack ? b : b + StairLayout.Forward(h) * d);
        }
        return (new Vector2(ends.Average(e => e.x), ends.Average(e => e.y)), heading);
    }

    /// <summary>A generated foot (a 54-staircase network's, its road ending level with the step it joins at 32.50): the sunk
    /// step, the joining step at the road's level and the stair on up. Its recorded end, the centre of the ring its road set
    /// off from, stood 3.3 m from the joining step's middle, past RoadStairRuns.JoiningStep (3.2), and the joining step was
    /// read on its own road. From the staircase's own end (the sunk step's low edge) it stands 3 m in, the stair on up 5 m.</summary>
    [Fact]
    public void AStaircasesJoiningStepIsMeasuredFromItsOwnFoot()
    {
        StructurePiece Step(float x, float y, float z) => new() { Kind = StructurePieceKind.StairStep, Prefab = "blackmarble_stair",
            Position = new Vector3(x, y, z), YawDegrees = 45f };
        var pieces = new List<StructurePiece> { Step(8902.18f, 31.5f, -383.28f), Step(8900.77f, 32.5f, -384.69f), Step(8899.35f, 33.5f, -386.11f) };
        // The ring's centre: a ring's radius out past the foot and to the side, as the end was recorded.
        var ring = new Vector2(8903.6f, -383.1f);
        Assert.True(Vector2.Distance(new Vector2(8900.77f, -384.69f), ring) > RoadStairRuns.JoiningStep);
        Vector2 own = OwnEnd(pieces, ring);
        Assert.True(Vector2.Distance(own, new Vector2(8902.89f, -382.57f)) < 0.02f, $"own end at {own}");
        Assert.True(Vector2.Distance(new Vector2(8900.77f, -384.69f), own) <= RoadStairRuns.JoiningStep);
        Assert.True(Vector2.Distance(new Vector2(8899.35f, -386.11f), own) > RoadStairRuns.JoiningStep);
    }

    /// <summary>The staircase-end gate (StairEnds, the one end reader; tools' ends check reads the same lines from a whole
    /// world's generation): every end of every staircase the generation lays has a way off it, read on its finished ground.
    /// A miss (a top with nothing laid past its last stair) or a gap (no edge stepped off) fails with its line, coordinates
    /// and all.</summary>
    [Fact]
    public void EveryStaircaseEndOfTheGeneratedNetworkHasAWayOff()
    {
        var (stairs, lines, ok, miss, gap, unverified, unfinished, _, _, _) = Gates();
        Assert.True(stairs >= 2, $"{stairs} staircase(s); the ridge should take two");
        Assert.True(miss + gap + unverified + unfinished == 0, $"ends: {ok} ok, {miss} miss, {gap} gap, {unverified} not verified, {unfinished} unfinished\n"
            + string.Join("\n", lines.Where(l => l.verdict != StairEnds.Verdict.Ok || l.line.Contains(" UNFINISHED: ")).Select(l => l.line)));
        Assert.Equal(2 * stairs, ok);
    }

    /// <summary>The grade cap gate beside it (tools' ends check reads the same over a whole world's exported roads): no two
    /// stored road points 0.8-1.5 m apart (one or two of a road's ~1 m steps, the length RoadGrade.Limit holds to the cap)
    /// climb past RoadGrade.Configured. Exempt as not road: a ford's paint-only points (the river bed), staircases' cuts and
    /// structures' mounds (RoadSpatialGrid.RoadPoint.IsRoad). A pair past it fails with its coordinates.</summary>
    [Fact]
    public void NoStoredRoadOfTheGeneratedNetworkClimbsPastTheGradeCap()
    {
        Gates();
        var road = s_roadPoints.Where(q => q.IsRoad).ToList();
        Assert.True(road.Count > 100, $"{road.Count} road points");
        var cells = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < road.Count; i++)
        {
            var key = (Mathf.FloorToInt(road[i].p.x / 2f), Mathf.FloorToInt(road[i].p.y / 2f));
            if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<int>();
            list.Add(i);
        }
        var past = new List<string>();
        for (int i = 0; i < road.Count; i++)
        {
            var (cx, cz) = (Mathf.FloorToInt(road[i].p.x / 2f), Mathf.FloorToInt(road[i].p.y / 2f));
            for (int gx = cx - 1; gx <= cx + 1; gx++)
                for (int gz = cz - 1; gz <= cz + 1; gz++)
                {
                    if (!cells.TryGetValue((gx, gz), out var list)) continue;
                    foreach (int j in list)
                    {
                        if (j <= i) continue;
                        float run = Vector2.Distance(road[i].p, road[j].p);
                        if (run < 0.8f || run > 1.5f) continue;
                        float grade = Mathf.Abs(road[j].h - road[i].h) / run;
                        if (grade > RoadGrade.Configured + RoadSpatialGrid.HeldCapMargin)
                            past.Add($"{grade:P0} from ({road[i].p.x:F1}, {road[i].p.y:F1}) to ({road[j].p.x:F1}, {road[j].p.y:F1})");
                    }
                }
        }
        Assert.True(past.Count == 0, $"{past.Count} stored road step(s) past the {RoadGrade.Configured:P0} cap:\n" + string.Join("\n", past.Take(20)));
    }

    /// <summary>The twin gate beside it (LocationWaysIn.Twins, the rule's own test over the whole network; tools' ends check
    /// reads its "twins: N" line from a whole world's generation): no location the generation reaches has two ways in arriving
    /// the same way. A twin fails with its line, its location and both ways' ends.</summary>
    [Fact]
    public void NoLocationOfTheGeneratedNetworkHasTwoWaysInUpOneFace()
    {
        List<string> twins = Gates().twins;
        Assert.True(twins.Count == 0, $"twins: {twins.Count}\n" + string.Join("\n", twins));
    }

    /// <summary>The buried-piece gate on the generated network, dressed as its first build lays it: no laid piece is both
    /// wholly in the finished ground and read by the support rule as falling (BuriedPieces.Omit leaves such a piece out:
    /// the game grounds no wholly buried piece, and one nothing carries breaks into rock litter). Offline maps read
    /// staircases before they are dressed; this reads what is laid.</summary>
    [Fact]
    public void NoLaidPieceOfTheDressedNetworkIsWhollyInTheGroundAndFalling()
    {
        var (stairs, _, _, _, _, _, _, _, dressed, _) = Gates();
        Assert.True(dressed.laid > stairs, $"{dressed.laid} piece(s) laid over {stairs} staircase(s)");
        Assert.True(dressed.buriedAndFalling.Count == 0, $"{dressed.buriedAndFalling.Count} of {dressed.buried} buried piece(s) laid and falling\n"
            + string.Join("\n", dressed.buriedAndFalling));
    }

    /// <summary>The own-road gate on the generated network: no walked piece of a staircase stands on the road that meets one
    /// of its ends past the piece joining it there (a staircase across or along its own road blocks it).</summary>
    [Fact]
    public void NoStaircaseOfTheGeneratedNetworkStandsOnItsOwnRoad()
    {
        var (stairs, _, _, _, _, _, _, _, _, onOwnRoad) = Gates();
        Assert.True(StairStructures.Runs.Count == 0 || StairStructures.Runs.Any(r => r.FromRoad != null || r.ToRoad != null) || stairs == 0,
            "no staircase records the road meeting it");
        Assert.True(onOwnRoad.Count == 0, $"{onOwnRoad.Count} walked piece(s) on their own road\n" + string.Join("\n", onOwnRoad));
    }

    [Fact]
    public void AGeneratedNetworkWithFordsBridgesAndStaircasesLoadsBackAsItWasSaved()
    {
        var (_, saved) = LoadCachedSave();

        // What makes this network realistic, so the test proves something: every kind of point and structure.
        Assert.True(saved.HasRoad);
        Assert.True(saved.HasCutOnly);           // a staircase's earthwork
        Assert.True(saved.HasPaintOnly);         // a waded ford
        Assert.False(saved.HasAddition);         // generated, nothing appended: the case that broke
        Assert.True(saved.Stairs >= 2, $"{saved.Stairs} staircase(s); the ridge should take two");
        Assert.True(saved.HasFord);
        Assert.True(saved.HasBridge);
        Assert.Equal(4, BitConverter.ToInt32(saved.Grid, 0));
        Assert.Equal(RoadSpatialGrid.SavedEncoding, BitConverter.ToInt32(saved.Grid, 4));
        Assert.Equal(0, RoadSpatialGrid.StoredPointRecords);
        Assert.Empty(StairStructures.Runs);

        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData(),
            $"the network this build saved did not load back: {RoadSpatialGrid.LastReadRefusal}");
        Assert.False(RoadNetworkPersistence.LastLoadUnreadable);
        Assert.Null(RoadSpatialGrid.LastReadRefusal);
        Assert.Equal(saved.Grid, RoadSpatialGrid.SerializeAllRoadPoints());
        Assert.Equal(saved.Version, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(saved.Crossings, RoadNetworkGenerator.GetRoadCrossings().Count);
        Assert.Equal(saved.Stairs, StairStructures.Runs.Count);
        Assert.Equal(saved.StairPieces, StairStructures.Runs.Sum(r => r.Pieces.Count));
    }
    /// <summary>A world load builds the structure plans once: the generated network with its locations saved and loaded back,
    /// then each location's ground published as a load places it (PlacedLocations.Preload) and every planned zone read as its spawn
    /// reads it (StructurePlans.BuildablePlanFor), location after location. A load once made the plans again at every location's ground
    /// published, tens of thousands of pieces each time, and froze the loading hold.</summary>
    [Fact]
    public void AWorldLoadBuildsTheStructurePlansOnce()
    {
        var (world, saved) = LoadCachedSave();
        Assert.True(saved.Stairs > 0);
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData(), RoadSpatialGrid.LastReadRefusal);
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();

        int before = StructurePlans.Builds;
        List<Vector2s> zones = StructurePlans.PlannedZones;
        Assert.NotEmpty(zones);
        Assert.Equal(before + 1, StructurePlans.Builds);
        var locations = new[] { new Vector2(-60f, 0f), new Vector2(260f, 30f), new Vector2(-360f, 60f), new Vector2(-220f, -200f) };
        foreach (Vector2 location in locations)
        {
            PlacedLocations.Preload(location, (x, z) => world.GetHeight(x, z));
            foreach (Vector2s zone in zones) StructurePlans.BuildablePlanFor(zone);
            StructurePlans.ClearAreas(zones[0]);
            StructurePlans.WalksNear(zones[0]);
        }
        Assert.Equal(before + 1, StructurePlans.Builds);
    }

    /// <summary>Every crossing of the generated network is one the record holds (RoadNetworkPersistence.CrossingRecordFault),
    /// and saved through the metadata ZDO each one loads back. A crossing the record cannot hold (one of no span, as a road
    /// turning back in a pool once made) is not saved, and the others load without it: one bad crossing once made the load
    /// refuse the whole record, and the world lost every crossing at each restart.</summary>
    [Fact]
    public void EveryCrossingOfTheGeneratedNetworkLoadsBackAndOneOfNoSpanTakesNoOtherWithIt()
    {
        var (_, saved) = LoadCachedSave();
        Assert.True(saved.AllCrossingsValid);
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData(), RoadSpatialGrid.LastReadRefusal);
        var registry = RoadNetworkGenerator.CrossingRegistry;
        Assert.NotEmpty(registry);
        Assert.All(registry, c => Assert.Null(RoadNetworkPersistence.CrossingRecordFault(c)));
        int made = registry.Count;
        var noSpan = RoadCrossing.Between(new Vector2(-150f, 40f), new Vector2(-150f, 40f), 29.5f, new Vector2(-148f, 40f), 0f,
            CrossingKind.Ford, FordStyle.Wade);
        noSpan.Shallow = true;
        registry.Add(noSpan);

        RoadNetworkGenerator.SaveGlobalRoadData();
        RoadNetworkGenerator.Reset();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData(), RoadSpatialGrid.LastReadRefusal);
        Assert.False(RoadNetworkPersistence.LastLoadUnreadable);
        Assert.Empty(RoadNetworkPersistence.KeptRecords);
        Assert.Equal(made, RoadNetworkGenerator.GetRoadCrossings().Count);
    }

    /// <summary>Every record the network is saved with, written by this build, reads back through the load and is written
    /// again byte for byte (write -> read parity): the points, start points, crossings, bridge zones, owed
    /// pieces, locations placed first, staircases, built bridges and staircases, and the cleared zones.</summary>
    [Fact]
    public void EveryRecordThisBuildSavesReadsBackAndSavesTheSameBytes()
    {
        LoadCachedSave();
        string[] keys = RecordKeys;
        var owed = new Dictionary<Vector2s, int> { [new Vector2s(1, 2)] = 1 };
        RoadNetworkPersistence.SaveClearedZones(s_saved!.Version, new[] { new Vector2s(0, 0) }, owed);
        var first = keys.ToDictionary(k => k, k => RoadNetworkPersistence.SavedRecord(k));
        Assert.All(keys, k => Assert.True(first[k] is { Length: > 0 }, $"{k} was not saved"));

        RoadNetworkGenerator.Reset();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData(), RoadSpatialGrid.LastReadRefusal);
        Assert.Empty(RoadNetworkPersistence.KeptRecords);
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        foreach (string k in keys) RoadNetworkPersistence.SetSavedRecord(k, Array.Empty<byte>());
        RoadNetworkPersistence.SaveGlobalRoadData(RoadNetworkGenerator.GetRoadStartPoints(), RoadNetworkGenerator.GetRoadCrossings(),
            StructurePlans.SpawnedZones);
        RoadNetworkGenerator.SaveClearedZones();
        foreach (string k in keys) Assert.True(first[k]!.SequenceEqual(RoadNetworkPersistence.SavedRecord(k)!), $"{k} was not written again as it was read");
    }

    /// <summary>A world saved by a build that speaks the first format (Fixtures/network-format-1), and what that build sent of it: loaded,
    /// it is saved again byte for byte, so either build loads the other's; a peer of that build is sent the very bytes its own server
    /// would send; and they are read here. So are those of a build that speaks the second (Fixtures/network-format-2).</summary>
    [Fact]
    public void TheBuildsOfTheFirstFormatsAndThisOneReadEachOthersSavesAndPackages()
    {
        var theirs = RecordFixture.Read("network-format-1");
        var second = RecordFixture.Read("network-format-2");
        SetupWorld();
        // A point with no location mixes the runtime's own hash of NaN into the version: what they wrote says it as this runtime has it.
        byte[] recorded = theirs["ProceduralRoads_ClearedZones"].Skip(4).Take(4).ToArray();
        Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(theirs["ProceduralRoads_GlobalData"]));
        byte[] here = BitConverter.GetBytes(RoadSpatialGrid.RoadNetworkVersion);
        foreach (byte[] bytes in theirs.Values.Concat(second.Values))
            for (int i = 0; i + 4 <= bytes.Length; i++)
                if (bytes.Skip(i).Take(4).SequenceEqual(recorded)) here.CopyTo(bytes, i);
        RoadSpatialGrid.Clear();
        RoadNetworkPersistence.Reset();
        RoadNetworkPersistence.EnsureMetadataInstance();
        foreach (string k in RecordKeys) RoadNetworkPersistence.SetSavedRecord(k, (byte[])theirs[k].Clone());
        RoadNetworkGenerator.Reset();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData(), RoadSpatialGrid.LastReadRefusal);
        Assert.Empty(RoadNetworkPersistence.KeptRecords);
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        foreach (string k in RecordKeys) RoadNetworkPersistence.SetSavedRecord(k, Array.Empty<byte>());
        RoadNetworkPersistence.SaveGlobalRoadData(RoadNetworkGenerator.GetRoadStartPoints(), RoadNetworkGenerator.GetRoadCrossings(), StructurePlans.SpawnedZones);
        RoadNetworkGenerator.SaveClearedZones();
        foreach (string k in RecordKeys) Assert.True(theirs[k].SequenceEqual(RoadNetworkPersistence.SavedRecord(k)!), k);

        int version = RoadSpatialGrid.RoadNetworkVersion, points = RoadSpatialGrid.StoredPointRecords;
        var peer = new PeerFormat(1, ProceduralRoadsPlugin.ModVersion);
        Assert.Equal(theirs["package"], RoadNetworkSync.Package(version, RoadNetworkGenerator.SentRecords(), peer));
        Assert.Equal(theirs["gone"], RoadNetworkSync.Package(0, null, peer));
        peer = new PeerFormat(2, ProceduralRoadsPlugin.ModVersion);
        Assert.Equal(second["package"], RoadNetworkSync.Package(version, RoadNetworkGenerator.SentRecords(), peer, order: 1));
        Assert.Equal(second["gone"], RoadNetworkSync.Package(0, null, peer, order: 2));
        var links = RoadNetworkGenerator.GetRoadCrossings().Select(c => (RoadTopology.SourceLink)(c.FromBank, c.ToBank)).ToList();
        RoadTopology sent = RoadTopology.Deserialize(theirs["topology"])!;
        Assert.Equal(sent.Hash, RoadTopology.Build(sent.NetworkVersion, RoadRide.Reach, RoadSpatialGrid.SnapshotAllRoadPoints().Where(p => !p.cutOnly)
            .Select(p => new RoadTopology.SourcePoint(p.p, p.h, p.w, p.IsRoad)), links, Array.Empty<RoadTopology.SourceLocation>()).Hash);

        ZNet.instance.Server = false;
        Assert.True(RoadNetworkSync.Receive(new ZPackage(theirs["package"])));
        Assert.Equal((version, points), (RoadSpatialGrid.RoadNetworkVersion, RoadSpatialGrid.StoredPointRecords));
        Assert.False(RoadNetworkSync.Receive(new ZPackage(theirs["gone"])));
        Assert.False(RoadLifecycleManager.HasNetwork);
        Assert.True(RoadNetworkSync.Receive(new ZPackage(second["package"])));
        Assert.Equal((version, points), (RoadSpatialGrid.RoadNetworkVersion, RoadSpatialGrid.StoredPointRecords));
        Assert.False(RoadNetworkSync.Receive(new ZPackage(second["gone"])));
        Assert.False(RoadLifecycleManager.HasNetwork);
    }

    /// <summary>A start an island hidden while it builds records, even at the same place and label as a published one, waits
    /// for its show: the starts read (and saved, and sent) are the published ones; a list read before is not changed by a later
    /// record; shown, its starts join in the order it recorded them; forgotten while hidden, the published start stays.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHiddenIslandsStartsWaitForItsShow(bool show)
    {
        const int hidden = 8;
        try
        {
            var a = (new Vector2(10f, 10f), "Road 1");
            var b = (new Vector2(500f, 500f), "Road 2");
            CrossIslandReads.Current = 2;
            try { RoadNetworkGenerator.RecordStart(a.Item1, a.Item2); }
            finally { CrossIslandReads.Current = 0; }
            IReadOnlyList<(Vector2 position, string label)> held = RoadNetworkGenerator.GetRoadStartPoints();

            CrossIslandReads.Hide(hidden);
            CrossIslandReads.Current = hidden;
            try
            {
                RoadNetworkGenerator.RecordStart(a.Item1, a.Item2);
                RoadNetworkGenerator.RecordStart(b.Item1, b.Item2);
            }
            finally { CrossIslandReads.Current = 0; }
            Assert.Equal(new[] { a }, RoadNetworkGenerator.GetRoadStartPoints());
            Assert.Single(held);

            if (show)
            {
                RoadNetworkGenerator.FoldStagedStarts(hidden);
                CrossIslandReads.Show(hidden);
                Assert.Equal(new[] { a, a, b }, RoadNetworkGenerator.GetRoadStartPoints());
                Assert.Single(held);
            }
            else
            {
                RoadNetworkGenerator.ForgetStagedIsland(hidden, p => p.x > 400f);
                CrossIslandReads.Discard(hidden);
                RoadNetworkGenerator.FoldStagedStarts(hidden);
                Assert.Equal(new[] { a }, RoadNetworkGenerator.GetRoadStartPoints());
            }
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); }
    }

    /// <summary>A hidden island's points, start and crossing change no record the network is saved with and no byte a peer is
    /// sent, while it builds and after it is forgotten: every record, the empty and optional ones too, and the peer's records
    /// read as before. Shown, its work is in both.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHiddenIslandChangesNoSavedRecordAndNoPeerByteUntilItsShow(bool show)
    {
        const int hidden = 9;
        Generate();
        string[] keys =
        {
            "ProceduralRoads_GlobalData", "ProceduralRoads_StartPoints", "ProceduralRoads_Crossings", "ProceduralRoads_ReachedLocations",
            "ProceduralRoads_BridgeZones", "ProceduralRoads_AppendBridges", "ProceduralRoads_PlacedLocations", "ProceduralRoads_StairRuns",
            "ProceduralRoads_WalkOn", "ProceduralRoads_BuiltBridges", "ProceduralRoads_BuiltStairs", "ProceduralRoads_Pitches",
            "ProceduralRoads_LaidRoads", "ProceduralRoads_WriterRules",
        };
        Dictionary<string, byte[]?> Saved()
        {
            RoadNetworkGenerator.SaveGlobalRoadData();
            return keys.ToDictionary(k => k, k => RoadNetworkPersistence.SavedRecord(k));
        }
        List<(string name, byte[] bytes)> Sent() => RoadNetworkGenerator.SentRecords();
        void Same(Dictionary<string, byte[]?> was, Dictionary<string, byte[]?> now)
        {
            foreach (string k in keys)
                Assert.True(was[k] == null ? now[k] == null : now[k] != null && was[k]!.SequenceEqual(now[k]!), $"{k} changed");
        }
        var before = Saved();
        var sentBefore = Sent();
        int crossings = RoadNetworkGenerator.GetRoadCrossings().Count;
        try
        {
            CrossIslandReads.Hide(hidden);
            CrossIslandReads.Current = hidden;
            try
            {
                var points = new List<Vector2> { new(200f, -300f), new(240f, -300f), new(280f, -300f) };
                RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => 33f), 4f, 80f, false));
                RoadNetworkGenerator.RecordStart(points[0], "Road hidden");
            }
            finally { CrossIslandReads.Current = 0; }
            RoadCrossing ford = RoadCrossing.Between(new Vector2(-170f, -300f), new Vector2(-130f, -300f), 29.5f, new Vector2(-150f, -300f), 20f,
                CrossingKind.Ford, FordStyle.Wade);
            ford.Island = hidden;
            RoadNetworkGenerator.CrossingRegistry.Add(ford);

            Same(before, Saved());
            Assert.Equal(sentBefore.Select(r => r.name), Sent().Select(r => r.name));
            Assert.All(sentBefore.Zip(Sent(), (first, second) => (First: first, Second: second)), p => Assert.Equal(p.First.bytes, p.Second.bytes));

            if (show)
            {
                RoadSpatialGrid.FoldStaged(hidden);
                RoadNetworkGenerator.FoldStagedStarts(hidden);
                CrossIslandReads.Show(hidden);
                var after = Saved();
                Assert.False(before["ProceduralRoads_GlobalData"]!.SequenceEqual(after["ProceduralRoads_GlobalData"]!));
                Assert.False(before["ProceduralRoads_StartPoints"]!.SequenceEqual(after["ProceduralRoads_StartPoints"]!));
                Assert.Equal(crossings + 1, RoadNetworkGenerator.GetRoadCrossings().Count);
                Assert.All(sentBefore.Zip(Sent(), (first, second) => (First: first, Second: second)), p => Assert.NotEqual(p.First.bytes, p.Second.bytes));
            }
            else
            {
                RoadNetworkGenerator.ForgetStagedIsland(hidden, _ => false);
                CrossIslandReads.Discard(hidden);
                Same(before, Saved());
                Assert.All(sentBefore.Zip(Sent(), (first, second) => (First: first, Second: second)), p => Assert.Equal(p.First.bytes, p.Second.bytes));
            }
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); }
    }

    /// <summary>Several hidden islands forgotten together (RoadNetworkGenerator.ForgetStagedIslands, as a road built while they
    /// are being built stops them) leave every record the network is saved with as it was before any of them, and an island
    /// not among them as hidden, and as whole, as it was.</summary>
    [Fact]
    public void HiddenIslandsForgottenTogetherLeaveTheNetworkAsItWas()
    {
        Generate();
        string[] keys = { "ProceduralRoads_GlobalData", "ProceduralRoads_StartPoints", "ProceduralRoads_Crossings", "ProceduralRoads_StairRuns" };
        List<byte[]?> Saved() { RoadNetworkGenerator.SaveGlobalRoadData(); return keys.Select(RoadNetworkPersistence.SavedRecord).ToList(); }
        var before = Saved();
        Vector2 At(int island) => new(200f + 100f * island, -300f);
        try
        {
            for (int island = 7; island <= 10; island++)
            {
                CrossIslandReads.Hide(island);
                CrossIslandReads.Current = island;
                try
                {
                    var points = new List<Vector2> { At(island), At(island) + new Vector2(40f, 0f) };
                    RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => 33f), 4f, 40f, false));
                    RoadNetworkGenerator.RecordStart(points[0], $"Road {island}");
                }
                finally { CrossIslandReads.Current = 0; }
            }
            int[] gone = { 7, 8, 10 };
            RoadNetworkGenerator.ForgetStagedIslands(gone.Select(t => (t, (Func<Vector2, bool>)(_ => false), false)).ToList());
            foreach (int island in gone) CrossIslandReads.Discard(island);
            Assert.Equal(before, Saved());
            Assert.True(CrossIslandReads.IsHidden(9));

            RoadSpatialGrid.FoldStaged(9);
            RoadNetworkGenerator.FoldStagedStarts(9);
            CrossIslandReads.Show(9);
            Assert.Contains(RoadNetworkGenerator.GetRoadStartPoints(), s => s.label == "Road 9");
            Assert.DoesNotContain(RoadNetworkGenerator.GetRoadStartPoints(), s => s.label is "Road 7" or "Road 8" or "Road 10");
            Assert.NotEmpty(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(At(9).x, 0f, At(9).y), 5f));
            foreach (int island in gone)
                Assert.Empty(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(At(island).x, 0f, At(island).y), 5f));
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); }
    }

    // ---- The staged queue's record (StagedQueueRecord) ----

    /// <summary>The staged queue's record reads back as written: every setting of the run (a float, a flags enum, a list of
    /// names, the arrival ladder's order among them), each waiting island with its destinations and pool, the failed numbers
    /// and the explored zones; it is saved on the network's metadata and read from there.</summary>
    [Fact]
    public void AStagedQueueRecordReadsBackAsWritten()
    {
        RoadRules rules = RoadRules.Default with
        {
            SlopePrice = 7.25f, ExcludedBiomes = Heightmap.Biome.Swamp | Heightmap.Biome.Mountain, GenerateAllRoadsFirst = true,
            CustomLocations = LocationNames.Parse("Crypt4,StoneTower1"),
            ArrivalOrder = new[] { RoadNetworkGenerator.ArrivalRung.RingNearby, RoadNetworkGenerator.ArrivalRung.WayInRoad },
        };
        var island = new StagedQueueRecord.Waiting(5, new Vector2(1800.5f, -20.25f), 912, 0.125f,
            new() { ("WoodVillage1", new Vector3(1950f, 45f, 150f), 12f) },
            new() { ("WoodVillage1", new Vector3(1950f, 45f, 150f), 12f), ("Crypt4", new Vector3(1700f, 46.5f, -80f), 8f) });
        var record = new StagedQueueRecord(-123456, rules, 9, new() { island }, new() { 7 }, new() { new Vector2s(28, 0), new Vector2s(-3, 4) });
        _scope.WithZdos().WithNetwork(server: true);
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadNetworkPersistence.SaveStagedQueue(record.Serialize());

        StagedQueueRecord read = StagedQueueRecord.Read(RoadNetworkPersistence.LoadStagedQueue())!;
        Assert.Equal(record.Serialize(), read.Serialize());
        Assert.Equal(rules with { ArrivalOrder = read.Rules.ArrivalOrder }, read.Rules);
        Assert.Equal(rules.ArrivalOrder, read.Rules.ArrivalOrder);
        Assert.Equal(new[] { 5 }, read.Islands.Select(i => i.Number));
        Assert.Equal(island.Candidates, read.Islands[0].Candidates);
        Assert.Equal(new[] { new Vector2s(28, 0), new Vector2s(-3, 4) }, read.Explored);
    }

    /// <summary>No record and an empty one (a queue that finished) are no queue; a record of another format throws (its load
    /// keeps it as saved); one naming a setting this version lacks, or lacking one it has, is a rules mismatch.</summary>
    [Fact]
    public void AStagedQueueRecordOfAnotherFormatOrOtherSettingsIsRefused()
    {
        Assert.Null(StagedQueueRecord.Read(null));
        Assert.Null(StagedQueueRecord.Read(Array.Empty<byte>()));
        byte[] bytes = new StagedQueueRecord(1, RoadRules.Default, 1, new(), new(), new()).Serialize();
        byte[] other = (byte[])bytes.Clone();
        other[0] = 2;
        Assert.Throws<System.IO.InvalidDataException>(() => StagedQueueRecord.Read(other));
        // The first setting's name (after format, version and count): one letter changed is a setting this version lacks.
        byte[] renamed = (byte[])bytes.Clone();
        renamed[13] ^= 0x20;
        var mismatch = Assert.Throws<StagedQueueRecord.RulesMismatch>(() => StagedQueueRecord.Read(renamed));
        Assert.Contains("has no", mismatch.Message);
    }

    /// <summary>A record whose numbers cannot be a queue's is refused before anything is sized by them: a negative chosen
    /// count, a waiting island numbered twice, a failed one outside the chosen or twice.</summary>
    [Fact]
    public void AStagedQueueRecordWithImpossibleNumbersIsRefused()
    {
        StagedQueueRecord.Waiting Waiting(int number) => new(number, new Vector2(10f, 20f), 5, 0.5f, new(), new());
        byte[] Bytes(int chosen, List<StagedQueueRecord.Waiting> islands, List<int> failed) =>
            new StagedQueueRecord(1, RoadRules.Default, chosen, islands, failed, new()).Serialize();
        Assert.NotNull(StagedQueueRecord.Read(Bytes(3, new() { Waiting(1), Waiting(3) }, new() { 2 })));
        Assert.Throws<System.IO.InvalidDataException>(() => StagedQueueRecord.Read(Bytes(-1, new(), new())));
        Assert.Throws<System.IO.InvalidDataException>(() => StagedQueueRecord.Read(Bytes(3, new() { Waiting(2), Waiting(2) }, new())));
        Assert.Throws<System.IO.InvalidDataException>(() => StagedQueueRecord.Read(Bytes(3, new() { Waiting(1) }, new() { 4 })));
        Assert.Throws<System.IO.InvalidDataException>(() => StagedQueueRecord.Read(Bytes(3, new() { Waiting(1) }, new() { 0 })));
        Assert.Throws<System.IO.InvalidDataException>(() => StagedQueueRecord.Read(Bytes(3, new() { Waiting(1) }, new() { 2, 2 })));
    }

    /// <summary>A saved island that is both waiting and failed waits: the queue goes on with every other, and builds it again.</summary>
    [Fact]
    public void ASavedIslandBothWaitingAndFailedWaits()
    {
        StagedQueueRecord.Waiting Waiting(int number) => new(number, new Vector2(10f, 20f), 5, 0.5f, new(), new());
        StagedQueueRecord read = StagedQueueRecord.Read(
            new StagedQueueRecord(1, RoadRules.Default, 4, new() { Waiting(1), Waiting(3) }, new() { 1, 2 }, new() { new Vector2s(5, 6) }).Serialize())!;
        Assert.Equal(new[] { 1, 3 }, read.Islands.Select(i => i.Number));
        Assert.Equal(new[] { 2 }, read.Failed);
        Assert.Equal(new[] { new Vector2s(5, 6) }, read.Explored);
    }
}
