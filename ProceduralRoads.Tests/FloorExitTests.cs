using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// One rule of whether a floor lands (StairEnds.Exit, StairEnds.EdgeIn): a floor lands
/// where one of its free edges (straight on, its left or its right; never its back, the edge it comes off the stair from, nor
/// an edge joined to another walk) has BOTH corners within a step (StairLayout.StepUp) of the ground. That edge is its exit,
/// and the railing leaves it open (StairRailing). Every reader asks the one rule: the layout's (StairEnds.Lands, StairEnds.At,
/// StairLayout.AddTopFloor), the end reader's off a floor and off a bare stair (StairEnds.Read, RoadStairRuns.WayOffItsTop,
/// RoadStairRuns.NoWayOff, StairEnds.Unfinished) and the railing's open edge. Four stairs north from (0, 0) at 40 m, their top
/// at 44 m at z = 8, a floor's place past it from z = 8 to 10 and x = -2 to 2 (a 4 m staircase's row of two lanes; its square
/// end landing two rows, to z = 12), the ground read at whole-metre vertices as the game's mesh spreads it; level with the foot
/// behind it, far below under the flight. A 4 m staircase's end row is walked off straight on only; its side is a way off only
/// as a whole side of a square end landing (StairEnds.StraightOnOnly, SquareEndDepth).
/// </summary>
[Collection("StairLayout")]
public sealed class FloorExitTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    public FloorExitTests() { RoadSpatialGrid.Clear(); StairStructures.Reset(); RoadNetworkGenerator.Reset(); }
    public void Dispose() { RoadSpatialGrid.Clear(); StairStructures.Reset(); RoadNetworkGenerator.Reset(); _scope.Dispose(); }

    /// <summary>The foot's height, over the water (a foot's landing stands above it, RoadWater.BuiltDry), and the top's.</summary>
    private const float Foot = 40f, Top = Foot + 4f;

    /// <summary>The ground round a floor's place: on its left (x &lt;= -1) and its right (x &gt;= 1), at its back (z = 8, 9) and
    /// far on (z &gt;= 10), its far edge's middle and on past it (x = 0, z &gt;= 10), and the rest of its place (x = 0 at z = 8,
    /// 9); level with the foot behind the flight (z &lt;= 0), far below under it. <paramref name="Square"/>: the floor its finish
    /// lays there is a square end landing (its exit a side), else one row.</summary>
    private sealed record Place(string Name, float BackLeft, float BackRight, float FarLeft, float FarRight, float Middle, float Past, StairEnds.FloorEdge Exit,
        bool Square = false)
    {
        public float Vertex(int x, int z)
        {
            if (z <= 0) return Foot;
            if (z < 8) return -50f;
            if (z >= 10 && x > -1 && x < 1) return Past;
            if (x <= -1) return z >= 10 ? FarLeft : BackLeft;
            if (x >= 1) return z >= 10 ? FarRight : BackRight;
            return Middle;
        }
        public float Ground(float x, float z) => BuriedPieces.MeshHeight(x, z, Vertex);
        public override string ToString() => Name;
    }

    private static readonly float Step = StairLayout.StepUp, Ledge = StairRailing.LedgeDrop;

    /// <summary>The floors read: the one-sided top (in game at 5704.6,3590.9: level on its right, the ground falling
    /// away on its left and past its far edge; at 4 m its row does not land straight on, its square end landing lands by its
    /// right side), a floor level across its far edge with its sides over a dip, one within a step at its far corners' middle
    /// only (0.41 m under, 0.61 m over: a road top at -9424.6,-1413.0), and one within a step at one far corner only (0.16 m
    /// and 0.6-0.7 m round the rest: a cave's approach's top at 5046.8,-5892.6).</summary>
    private static readonly Place[] Places =
    {
        new("one-sided", Top - Ledge - 0.5f, Top - Step / 2f, Top - Ledge - 0.5f, Top - Step / 2f, Top - Step / 2f, Top - Ledge - 0.2f, StairEnds.FloorEdge.Right, Square: true),
        new("level ahead", Top - Ledge - 0.5f, Top - Ledge - 0.5f, Top - Step / 2f, Top - Step / 2f, Top - Step / 2f, Top - Step / 2f, StairEnds.FloorEdge.Front),
        new("a step either way", Top, Top, Top + 0.41f, Top - 0.61f, Top, Top - 0.1f, StairEnds.FloorEdge.None),
        new("one corner", Top - 0.6f, Top - 0.6f, Top - 0.16f, Top - 0.7f, Top - 0.6f, Top - 0.6f, StairEnds.FloorEdge.None),
    };

    public static IEnumerable<object[]> Names() => Places.Select(p => new object[] { p.Name });

    /// <summary>Floors read by the railing alone: level within a step all round, so its far edge and both its sides land and its
    /// exit is the first of them (straight on).</summary>
    private static readonly Place[] RailingOnly =
    {
        new("level all round", Top - Step / 2f, Top - Step / 2f, Top - Step / 2f, Top - Step / 2f, Top - Step / 2f, Top - Step / 2f, StairEnds.FloorEdge.Front),
    };

    private static Place Named(string name) => Places.Concat(RailingOnly).Single(p => p.Name == name);

    private static StairPlan Flight(Place place) =>
        StairLayout.LayFlight(new Vector2(0f, 0f), Foot, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, place.Ground);

    private static float Width => RoadStairRuns.Width;
    private static int Lanes => StairLayout.Lanes(Width);
    private static int SquareRows => StairWidth.Of(Width).SquareRows;

    /// <summary>The depth of the floor a place's finish lays: a square end landing's, or a row's.</summary>
    private static float Depth(Place place) => place.Square ? StairEnds.SquareEndDepth(Width) : StairLayout.PieceRun;

    /// <summary>A square end landing laid off <paramref name="plan"/>'s top: its first row as the finisher lays it
    /// (StairLayout.AddTopFloor, square), and the rows on past it, each the row before a floor's depth on, as many as make it
    /// as deep as the staircase is wide.</summary>
    private static void LaySquare(StairPlan plan, Func<float, float, float> ground)
    {
        Assert.True(StairLayout.AddTopFloor(plan, ground, Width, square: true).pieces > 0);
        List<StairPiece> row = plan.Pieces.Skip(plan.Pieces.Count - Lanes).ToList();
        Vector3 on = new Vector3(StairLayout.Forward(plan.EndHeading).x, 0f, StairLayout.Forward(plan.EndHeading).y) * StairLayout.PieceRun;
        for (int k = 1; k < SquareRows; k++)
            foreach (StairPiece p in row)
                plan.Pieces.Add(new StairPiece { Kind = p.Kind, Prefab = p.Prefab, Position = p.Position + on * k, YawDegrees = p.YawDegrees });
        plan.Landings += (SquareRows - 1) * Lanes;
    }

    /// <summary>The flight with the floor its place's finish lays (a row, or a square end landing) laid off its top by hand, as
    /// the finisher lays one (StairLayout.AddTopFloor's on level ground), whatever the ground there.</summary>
    private static StairPlan Floored(Place place)
    {
        float Level(float x, float z) => z <= 0f ? Foot : z < 8f ? -50f : Top;
        StairPlan level = StairLayout.LayFlight(new Vector2(0f, 0f), Foot, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, Level);
        if (place.Square) LaySquare(level, Level);
        else Assert.True(StairLayout.AddTopFloor(level, Level, Width).pieces > 0);
        StairPlan plan = Flight(place);
        foreach (StairPiece floor in level.Pieces.Where(p => p.Kind == StairPieceKind.Landing))
        {
            plan.Pieces.Add(floor);
            plan.Landings++;
        }
        return plan;
    }

    private static readonly Vector2 Edge = new(0f, 8f), North = new(0f, 1f);

    /// <summary>The edges of a floor <paramref name="depth"/> deep off the top, by their corners, and the middles of the rails
    /// along each (one a floor's length): its right side (x = 2), its left (x = -2), straight on (z = 8 + depth).</summary>
    private static (StairEnds.FloorEdge edge, Vector2 a, Vector2 b, Vector2[] middles)[] Edges(float depth)
    {
        float half = Width / 2f, far = 8f + depth;
        Vector2[] Side(float x) => Enumerable.Range(0, Mathf.RoundToInt(depth / StairLayout.PieceRun))
            .Select(k => new Vector2(x, 8f + (k + 0.5f) * StairLayout.PieceRun)).ToArray();
        return new[]
        {
            (StairEnds.FloorEdge.Right, new Vector2(half, 8f), new Vector2(half, far), Side(half)),
            (StairEnds.FloorEdge.Left, new Vector2(-half, 8f), new Vector2(-half, far), Side(-half)),
            (StairEnds.FloorEdge.Front, new Vector2(-half, far), new Vector2(half, far),
                Enumerable.Range(0, Lanes).Select(l => new Vector2((l - (Lanes - 1) / 2f) * StairLayout.PieceRun, far)).ToArray()),
        };
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void EveryReaderOfDoesTheFloorLandAsksTheOneRule(string name)
    {
        Place place = Named(name);
        bool lands = place.Exit != StairEnds.FloorEdge.None;
        // One row lands straight on only (StairEnds.StraightOnOnly): the one-sided top's row does not; its square does, by its side.
        StairEnds.FloorEdge rowExit = place.Square ? StairEnds.FloorEdge.None : place.Exit;
        bool rowLands = rowExit != StairEnds.FloorEdge.None;
        var drops = StairEnds.FloorDrops(Edge, North, Top, Width, place.Ground);
        Assert.Equal(rowExit, StairEnds.Exit(drops, width: Width));
        float depth = Depth(place);
        Assert.Equal(place.Exit, StairEnds.Exit(StairEnds.FloorDrops(Edge, North, Top, Width, place.Ground, depth), width: Width, depth: depth));
        // Its exit the one edge of the floor laid that is a way off (a row: straight on only) with both corners within a step
        // (none: it does not land).
        foreach (var (edge, a, b, _) in Edges(depth))
            if (!StairEnds.StraightOnOnly(Width, depth) || edge == StairEnds.FloorEdge.Front)
                Assert.True((edge == place.Exit) == StairEnds.EdgeIn(Top - place.Ground(a.x, a.y), Top - place.Ground(b.x, b.y), null), $"{name}: its {edge} edge");

        // The layout's readers: its test, the rule's case, the floor it lays (a row; a square's first row).
        Assert.Equal(rowLands, StairEnds.Lands(Edge, North, Top, Width, place.Ground));
        Assert.Equal(lands, StairEnds.Lands(Edge, North, Top, Width, place.Ground, depth: depth));
        Assert.Equal(rowLands, StairEnds.At(Edge, North, Top, Width, place.Ground) == StairEnds.Case.Floor);
        Assert.Equal(rowLands, StairLayout.AddTopFloor(Flight(place), place.Ground, Width).pieces > 0);
        Assert.Equal(lands, StairLayout.AddTopFloor(Flight(place), place.Ground, Width, square: place.Square).pieces > 0);
        // Off the bare stair: the ground a floor off it would stand on.
        Assert.Equal(rowLands, StairEnds.StairStepsOff(Edge, North, Top, Width, Step, place.Ground, out _));

        // The end reader's, of the floor laid: its way off, the audit's verdict and finish, the road's refusal.
        StairPlan plan = Floored(place);
        Assert.Equal(lands, RoadStairRuns.WayOffItsTop(plan, place.Ground, TestRecord.Current));
        StairRun run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 8f + depth), Width, plan, StairKit.Stone);
        StairEnds.End top = StairEnds.Read(run, place.Ground, TestRecord.Current).Single(e => e.Top);
        Assert.True(lands == (top.Verdict == StairEnds.Verdict.Ok), $"{name}: {StairEnds.Line(top)}");
        Assert.True(!lands || StairEnds.Unfinished(top) == null, $"{name}: {StairEnds.Line(top)} UNFINISHED: {StairEnds.Unfinished(top)}");
        Assert.Equal(lands, RoadStairRuns.NoWayOff(new[] { run }, _ => place.Ground, out _, TestRecord.Current) == null);
    }

    /// <summary>The railing of a floor the walk ends on (its end recorded at the last stair's top, so neither the road nor a
    /// location's landing takes the walk over from it): exactly its exit left open, every other free edge railed, the one exit
    /// StairEnds.Exit chooses where several edges land (level all round: straight on). Level all round, flush with the ground,
    /// its sides are left open too: no railing on the end row (StairRailing.Ways.Flush: the landing is flat
    /// with no drop-off on either side, WideStairEndOpeningTests.AFlushEndRowIsLeftUnrailed).</summary>
    [Theory]
    [InlineData("one-sided")]
    [InlineData("level ahead")]
    [InlineData("level all round")]
    public void TheRailingLeavesExactlyTheFloorsExitOpen(string name)
    {
        bool flush = name == "level all round";
        Place place = Named(name);
        StairPlan plan = Floored(place);
        var run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 7f), RoadStairRuns.Width, plan, StairKit.Stone);
        run.KeepsLocationRocks = true;
        List<StructurePiece> rails = StairRailingTests.Railing(run, StairKit.Stone, place.Vertex, natural: place.Ground)
            .Where(p => p.Prefab is StairRailing.LevelRailPrefab or StairRailing.ShortRailPrefab).ToList();
        bool RailedAt(Vector2 at) => rails.Any(r => Vector2.Distance(new Vector2(r.Position.x, r.Position.z), at) < 0.05f);
        foreach (var (edge, _, _, middles) in Edges(Depth(place)))
            foreach (Vector2 middle in middles)
                Assert.True(RailedAt(middle) == (edge != place.Exit && !flush), $"{name}: its {edge} edge at {middle} {(RailedAt(middle) ? "railed" : "open")}, its exit {place.Exit}");
    }

    /// <summary>
    /// An approach's top landing onto a Location leaves its side facing the Location's way in open (StairRailing.Ways.Into: a
    /// stone approach's top landing onto MountainCave02 at -3009.8,138.07,-1786.5 is never railed across its far edge, the side
    /// facing the cave's entrance). The one-sided floor, the approach's end recorded on it (the Location's landing
    /// takes the walk over there, open only at walking height), its far edge over a ledge: its Location straight ahead
    /// (north), its far edge is open as well as its exit (its right side), its left side railed; the Location off to its left
    /// (west), its left side is open and its far edge railed over the ledge.
    /// </summary>
    [Theory]
    [InlineData(0f, 40f, StairEnds.FloorEdge.Front)]
    [InlineData(-40f, 9f, StairEnds.FloorEdge.Left)]
    public void AnApproachsLandingLeavesTheSideFacingItsLocationsWayInOpen(float x, float z, StairEnds.FloorEdge facing)
    {
        Place place = Named("one-sided");
        StairPlan plan = Floored(place);
        var run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 9f), RoadStairRuns.Width, plan, StairKit.Stone);
        run.KeepsLocationRocks = true;
        // Its location: the footprint its top stands in (RoadStairRuns.LocationOf).
        var centre = new Vector2(x, z);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(centre, Vector2.Distance(centre, run.To) + 1f) });
        List<StructurePiece> rails;
        try
        {
            rails = StairRailingTests.Railing(run, StairKit.Stone, place.Vertex, natural: place.Ground)
                .Where(p => p.Prefab is StairRailing.LevelRailPrefab or StairRailing.ShortRailPrefab).ToList();
        }
        finally { RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>()); }
        bool RailedAt(Vector2 at) => rails.Any(r => Vector2.Distance(new Vector2(r.Position.x, r.Position.z), at) < 0.05f);
        foreach (var (edge, _, _, middles) in Edges(Depth(place)))
            foreach (Vector2 middle in middles)
                Assert.True(RailedAt(middle) == (edge != place.Exit && edge != facing), $"its {edge} edge at {middle} {(RailedAt(middle) ? "railed" : "open")}, its exit {place.Exit}, facing in {facing}");
    }

    /// <summary>The exit of the floor a finish laid off <paramref name="plan"/>'s top, <paramref name="rows"/> rows of it
    /// (<see cref="StairPlan.End"/> its last row's back edge, as the finisher leaves it), read by the one rule.</summary>
    private static StairEnds.FloorEdge LaidExit(StairPlan plan, int rows, Func<float, float, float> ground)
    {
        Assert.Equal(rows * Lanes, plan.Pieces.Count(p => p.Kind == StairPieceKind.Landing));
        Vector2 dir = StairLayout.Forward(plan.EndHeading);
        float depth = rows * StairLayout.PieceRun;
        Vector2 back = new Vector2(plan.End.x, plan.End.z) - dir * (depth - StairLayout.PieceRun);
        return StairEnds.Exit(StairEnds.FloorDrops(back, dir, plan.End.y, Width, ground, depth), width: Width, depth: depth);
    }

    /// <summary>The one-sided top (in game at 5704.6,3590.9), as its approach finishes it: its floor laid, level with the
    /// top, a square end landing (its row alone does not land straight on); its exit is its level right side, which the end
    /// reader steps off (its far edge and its left side over the drop).</summary>
    [Fact]
    public void TheOneSidedTopFloorsExitIsItsLevelSide()
    {
        Place place = Named("one-sided");
        StairPlan plan = Flight(place);
        Assert.Equal(StairLayout.TopFinish.TopFloor, RoadStairRuns.FinishOverLedge(plan, place.Ground, Width, _ => true, TestRecord.Current));
        Assert.Equal(StairEnds.FloorEdge.Right, LaidExit(plan, SquareRows, place.Ground));
        StairEnds.End top = RoadStairRuns.TopEnd(plan, place.Ground, TestRecord.Current)!;
        Assert.True(top.Verdict == StairEnds.Verdict.Ok && top.FloorsPast == SquareRows * Lanes && top.StairsPast == 0, StairEnds.Line(top));
    }

    /// <summary>A floor level straight on, its sides over a dip more than a step under it: its exit is its far edge.</summary>
    [Fact]
    public void AFloorLevelStraightOnHasItsFarEdgeForItsExit()
    {
        Place place = Named("level ahead");
        StairPlan plan = Flight(place);
        Assert.Equal(StairLayout.TopFinish.TopFloor, RoadStairRuns.FinishOverLedge(plan, place.Ground, Width, _ => true, TestRecord.Current));
        Assert.Equal(StairEnds.FloorEdge.Front, LaidExit(plan, 1, place.Ground));
        Assert.True(RoadStairRuns.WayOffItsTop(plan, place.Ground, TestRecord.Current));
    }

    /// <summary>The ground of a case as the game's world (its heights; Meadows), for production's own checks of what a top's
    /// finish adds (RoadStairRuns.TopFits: water, places, roads, other staircases).</summary>
    private sealed class World : WorldGenerator
    {
        private readonly Func<float, float, float> _ground;
        public World(Func<float, float, float> ground) { _ground = ground; }
        public override float GetHeight(float wx, float wy) => _ground(wx, wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override int GetSeed() => 109;
    }

    /// <summary>Production's fit of a top's finish (RoadStairRuns.TopFits, as a road staircase's Lay hands it to its top's
    /// finish): what the finish adds past the flight's pieces, on a road climbing the flight and carrying on north past its top.</summary>
    private Func<StairPlan, bool> ProductionFits(StairPlan plan, Func<float, float, float> ground, List<RoadStairSpan>? before = null)
    {
        var world = new World(ground);
        _scope.WithWorld(world);
        int added = plan.Pieces.Count;
        var path = new List<Vector2> { new(0f, -8f), new(0f, 0f), new(0f, 8f), new(0f, 24f) };
        return p => RoadStairRuns.TopFits(p, added, path, 1, 2, world, before ?? new List<RoadStairSpan>(), null, TestRecord.Current, null);
    }

    /// <summary>The one-sided top through production's fit of what its finish adds (<see cref="ProductionFits"/>):
    /// the same floor, its exit its level right side.</summary>
    [Fact]
    public void TheOneSidedTopFloorsExitIsItsLevelSideThroughProductionsFits()
    {
        Place place = Named("one-sided");
        StairPlan plan = Flight(place);
        Assert.Equal(StairLayout.TopFinish.TopFloor, RoadStairRuns.FinishOverLedge(plan, place.Ground, Width, ProductionFits(plan, place.Ground), TestRecord.Current));
        Assert.Equal(StairEnds.FloorEdge.Right, LaidExit(plan, SquareRows, place.Ground));
        Assert.True(RoadStairRuns.WayOffItsTop(plan, place.Ground, TestRecord.Current));

        // Production's fit does judge it: an earlier staircase of the road where the floor's far row lies refuses the floor
        // there. (Another road across the floor at its level is one the top joins, RoadStairRuns.JoinEnds.TopOf: the floor's
        // rows lie within the joining step of the top, and may stand on it as the staircase's own joining step may.)
        StairPlan crossed = Flight(place);
        var earlier = new RoadStairSpan { Plan = new StairPlan { Kit = "stone", Reached = true, Width = Width } };
        earlier.Plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Landing, Prefab = "stone_floor_2x2", Position = new Vector3(1f, place.Ground(1f, 11f), 11f) });
        Func<StairPlan, bool> fits = ProductionFits(crossed, place.Ground, new List<RoadStairSpan> { earlier });
        Assert.NotEqual(StairLayout.TopFinish.TopFloor, RoadStairRuns.FinishOverLedge(crossed, place.Ground, RoadStairRuns.Width, fits, TestRecord.Current));
    }

    /// <summary>The floor then a stair down, its stair its exit, through production's fit (<see cref="ProductionFits"/>): the
    /// top over ground within a step for its first metre and 0.6 m under it on from there (as StairLandingLipTests' falling
    /// landing, over the water here). With no bank the stair down straight off the top fits and is laid first (back to back).
    /// With a bank over the floor's back left corner (the stair down off the top then has its
    /// high edge in it), up to a step over its walk that high edge is within the walk-under allowance (TerminalExit.StepsDownOnto)
    /// and the stair down straight off the top is still laid first, 0.3 m over it the floor is refused
    /// (RoadStairRuns.SurfaceUnderGroundAllowed) and, no other finish fitting, the bare top refused.</summary>
    [Theory]
    [InlineData(0f, StairLayout.TopFinish.LandingThenDown)]
    [InlineData(0.15f, StairLayout.TopFinish.LandingThenDown)]
    [InlineData(0.3f, StairLayout.TopFinish.None)]
    public void AFloorThenAStairDownThroughProductionsFits(float bank, StairLayout.TopFinish expected)
    {
        var falling = new Place("falling", Top - 0.75f * Step, Top - 0.75f * Step, Top - 3f * Step, Top - 3f * Step, Top - 0.75f * Step, Top - 3f * Step, StairEnds.FloorEdge.None);
        float Ground(float x, float z) => bank > 0f && x <= -0.95f && z >= 7.9f && z <= 8.1f ? Top + bank : falling.Ground(x, z);
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), Foot, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, Ground);
        int pieces = plan.Pieces.Count;
        var (finish, bare) = RoadStairRuns.FinishApproachTop(plan, Ground, ProductionFits(plan, Ground), refuseBare: true, TestRecord.Current);
        Assert.Equal(expected, finish);
        if (expected == StairLayout.TopFinish.None) { Assert.True(bare); Assert.Equal(pieces, plan.Pieces.Count); return; }
        StairEnds.End top = RoadStairRuns.TopEnd(plan, Ground, TestRecord.Current)!;
        // A row of floors and a row of stairs down, a piece a lane.
        int floors = expected == StairLayout.TopFinish.FloorThenDown ? Lanes : 0;
        Assert.True(top.Verdict == StairEnds.Verdict.Ok && top.FloorsPast == floors && top.StairsPast == Lanes && StairEnds.Unfinished(top) == null, StairEnds.Line(top));
    }

    /// <summary>Four stairs north from a foot at (0, 0) <paramref name="foot"/> high, a floor laid off their top on level ground
    /// there, and the ground at the foot from <paramref name="vertex"/> (z &lt;= 0; far below under the flight): the staircase
    /// as its road would store it, both ends read by the one end reader.</summary>
    private static StairRun FootCase(float foot, Func<int, int, float> vertex, out Func<float, float, float> ground)
    {
        float top = foot + 4f;
        float V(int x, int z) => z <= 0 ? vertex(x, z) : z < 8 ? -50f : top;
        Func<float, float, float> g = (x, z) => BuriedPieces.MeshHeight(x, z, V);
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), foot, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, g);
        Assert.True(StairLayout.AddTopFloor(plan, g, RoadStairRuns.Width).pieces > 0);
        ground = g;
        return StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 10f), RoadStairRuns.Width, plan, StairKit.Stone);
    }

    /// <summary>A foot on a shoreline: a floor off its bare stair (walking out south) would land straight on (a 4 m row's one way
    /// off, StairEnds.StraightOnOnly), level with the foot at 31 m, built dry (RoadWater.BuiltDry): judged by its exit's own
    /// ground, dry, a way off, its road kept (ConnectionRefusal). With that ground under the water line (30 m), it is wet: no
    /// way off. (One stair wide, the exit would be a side, with a far corner of the front edge under the line: at 4 m a bare
    /// row has no side exit to tell from its front.)</summary>
    [Theory]
    [InlineData(31f, true)]
    [InlineData(30f, false)]
    public void AFootOnAShorelineIsJudgedDryByItsExitsOwnGround(float side, bool dry)
    {
        float foot = side;
        StairRun run = FootCase(foot, (x, z) => side, out var ground);
        StairEnds.End end = StairEnds.Read(run, ground, TestRecord.Current).Single(e => !e.Top);
        Assert.True((end.Verdict == StairEnds.Verdict.Ok) == dry, StairEnds.Line(end));
        Assert.True(StairEnds.Read(run, ground, TestRecord.Current).Single(e => e.Top).Verdict == StairEnds.Verdict.Ok);
        string? refused = RoadStairRuns.ConnectionRefusal(new RoadStairSpan[0], new List<RoadSpatialGrid.PlannedPath>(), out _, TestRecord.Current, new List<StairRun> { run }, _ => ground);
        Assert.Equal(dry ? null : RoadStairRuns.NoWayOffItsEnd, refused);
    }

    /// <summary>A foot with a way off it but not finished as its rule chose refuses its road as such (RoadStairRuns.FootUnfinished:
    /// refuse and reroute, not left to the audit), not as a gap. Walking out south at 40 m, the foot
    /// finished by the foot's own finisher (StairLayout.FinishFoot) with two level floor rows on (more floors on, its table's
    /// finish where nothing nearer is taken), the ground under the first row's far edge 0.5 m under the walk: the rule read off
    /// the bare stair is a stair down (Reverse, both far corners past a step and within a ledge), and none is laid; the far row's
    /// front lands on the level ground past the dip (a way off). The control: level ground, the rule's floor, the same two rows
    /// finished as it chose. (At 4 m a bare foot's front is its only way off, and a front that lands never reads a stair down or
    /// a step back: the floors laid past are what leave it unfinished.)</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFootWithAWayOffButUnfinishedRefusesItsRoadAsUnfinished(bool level)
    {
        const float foot = 40f;
        float top = foot + 4f;
        float V(int x, int z) => z <= 0 ? (level || z != -2 ? foot : foot - 0.5f) : z < 8 ? -50f : top;
        float G(float x, float z) => BuriedPieces.MeshHeight(x, z, V);
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), foot, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, G);
        Assert.True(StairLayout.AddTopFloor(plan, G, Width).pieces > 0);
        Assert.Equal(StairLayout.FootFinish.FloorsOn,
            StairLayout.FinishFoot(plan, G, Width, fits: _ => true, finished: p => p.Landings >= 3 * Lanes));
        var run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 10f), Width, plan, StairKit.Stone);
        StairEnds.End end = StairEnds.Read(run, G, TestRecord.Current).Single(e => !e.Top);
        Assert.True(end.Verdict == StairEnds.Verdict.Ok, StairEnds.Line(end));
        Assert.Equal(2 * Lanes, end.FloorsPast);
        Assert.Equal(level ? StairEnds.Case.Floor : StairEnds.Case.Reverse, end.Rule);
        Assert.Equal(level, StairEnds.Unfinished(end) == null);
        string? refused = RoadStairRuns.ConnectionRefusal(new RoadStairSpan[0], new List<RoadSpatialGrid.PlannedPath>(), out _, TestRecord.Current, new List<StairRun> { run }, _ => G);
        Assert.Equal(level ? null : RoadStairRuns.FootUnfinished, refused);
    }

    /// <summary>The railing's exit stands dry (RoadWater.BuiltDry, as the end reader asks a foot's): a top's square end landing
    /// at 30.6 m on a shore (a 4 m staircase's side a way off only as a square's whole side), the ground within a step of it all
    /// round, its far edge's left corner and left side 0.15 m under it (30.45 m, under the line a road or a staircase is built
    /// dry at), its right side 0.05 m under it (30.55 m, dry). Its exit is its right side, not straight on: open there, railed
    /// straight on and on its left.</summary>
    [Fact]
    public void TheRailingLeavesTheFloorsDryExitOpenOnAShore()
    {
        const float top = 30.6f;
        float V(int x, int z) => z <= 0 ? top - 4f : z < 8 ? -50f : x >= 1 ? top - 0.05f : top - 0.15f;
        float G(float x, float z) => BuriedPieces.MeshHeight(x, z, V);
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), top - 4f, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, G);
        LaySquare(plan, G);
        var run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 7f), Width, plan, StairKit.Stone);
        run.KeepsLocationRocks = true;
        List<StructurePiece> rails = StairRailingTests.Railing(run, StairKit.Stone, V, natural: G)
            .Where(p => p.Prefab is StairRailing.LevelRailPrefab or StairRailing.ShortRailPrefab).ToList();
        bool RailedAt(Vector2 at) => rails.Any(r => Vector2.Distance(new Vector2(r.Position.x, r.Position.z), at) < 0.05f);
        foreach (var (edge, _, _, middles) in Edges(StairEnds.SquareEndDepth(Width)))
            foreach (Vector2 middle in middles)
                Assert.True(RailedAt(middle) == (edge != StairEnds.FloorEdge.Right), $"its {edge} edge at {middle} {(RailedAt(middle) ? "railed" : "open")}");
    }
}
