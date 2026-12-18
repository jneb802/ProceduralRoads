using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>A staircase wider than a stair ends in a straight opening its whole width wide (StairEnds.StraightOnOnly: a
/// 4 m stair always ends with a 4 m straight railing opening), and a square end landing (two rows, as deep as it is wide)
/// across a whole side too, never across one lane's far edge and round the corner along the other lane's side (2 m, a
/// corner, 2 m). The railing opens one whole edge (StairRailing), the end rule lands a 4 m floor only so (StairEnds.Exit,
/// Lands), the end reader reads a lane's floor as its row or square (StairEnds.Read). One stair wide, a floor still lands by
/// its sides.</summary>
public sealed class WideStairEndOpeningTests : IDisposable
{
    private const float Foot = 35f, Width = 4f;
    private static readonly Vector2 FootAt = new(100f, 200f);
    private readonly ITestOutputHelper _out;
    private readonly ValheimWorldScope _scope = new();

    public WideStairEndOpeningTests(ITestOutputHelper output) => _out = output;

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        _scope.Dispose();
    }

    /// <summary>A straight 4 m flight in <paramref name="kit"/> heading north from its foot, its stairs then
    /// <paramref name="rows"/> rows of floors (two: a square end landing), over the ground at the foot's height.</summary>
    private static StairRun Flight(StairKit kit, int rows)
    {
        var c = new StairLayout.Composed(FootAt, Foot, 0f, Width).Stairs(StairGallery.StraightStairs).Floors(rows);
        StairPlan plan = c.Lay(kit, (x, z) => Foot);
        return StairRun.FromPlan(c.Foot, c.Edge, Width, plan, kit);
    }

    /// <summary>The end landing: its walking surface, its west and east sides, its end row's back edge, its first row's back edge
    /// and its far edge (heading north).</summary>
    private static (float surface, float west, float east, float endBack, float back, float front) Landing(StairRun run)
    {
        StairKit kit = StairStructures.KitOf(run);
        var floors = run.Pieces.Where(p => p.Kind == StructurePieceKind.StairFloor).ToList();
        float far = floors.Max(p => p.Position.z), near = floors.Min(p => p.Position.z);
        float half = StairLayout.PieceRun / 2f;
        return (floors[0].Position.y + kit.FloorTop, floors.Min(p => p.Position.x) - half, floors.Max(p => p.Position.x) + half,
            far - half, near - half, far + half);
    }

    /// <summary>The metres railed (by a beam within a rail's half length) along the far edge, and along the west and east
    /// sides from <paramref name="from"/> to the far edge.</summary>
    private static (float front, float west, float east) Railed(List<StructurePiece> dressed,
        (float surface, float west, float east, float endBack, float back, float front) l, float from)
    {
        var beams = dressed.Where(p => p.Kind == StructurePieceKind.Beam && p.Position.y >= l.surface - 0.1f).ToList();
        float Closed(Func<StructurePiece, bool> onEdge, Func<StructurePiece, float> along, float lo, float hi)
        {
            float metres = 0f;
            for (float t = lo + 0.25f; t < hi; t += 0.5f)
                if (beams.Any(b => onEdge(b) && FloatBits.Abs(along(b) - t) <= 1f)) metres += 0.5f;
            return metres;
        }
        bool Within(float v, float lo, float hi) => v > lo - 1f && v < hi + 1f;
        // Parapet blocks sit 0.5 m outside the edge (ParapetHalf); wooden rails sit on the edge.
        float reach = 0.65f;
        float front = Closed(b => FloatBits.Abs(b.Position.z - l.front) < reach && Within(b.Position.x, l.west, l.east), b => b.Position.x, l.west, l.east);
        float west = Closed(b => FloatBits.Abs(b.Position.x - l.west) < reach && Within(b.Position.z, from, l.front), b => b.Position.z, from, l.front);
        float east = Closed(b => FloatBits.Abs(b.Position.x - l.east) < reach && Within(b.Position.z, from, l.front), b => b.Position.z, from, l.front);
        return (front, west, east);
    }

    private static Func<int, int, float> Vertices(Func<float, float, float> ground) => (x, z) => ground(x, z);

    private static List<StructurePiece> Dress(StairRun run, Func<float, float, float> ground) =>
        StairGallery.Dress(run, ground, Vertices(ground), new StairSupport.Shortfall(), null);

    /// <summary>The flight's top end on a shelf beside and past its end floors, the shelf <paramref name="under"/> their walking
    /// surface (a ledge of 0.6 m, within StairRailing.LedgeDrop, past a step): its far edge is left open across its whole width
    /// (4 m), and its sides railed, a single row's and a square landing's alike.</summary>
    [Theory]
    [InlineData("stone", 1)]
    [InlineData("blackmarble", 1)]
    [InlineData("stone", 2)]
    [InlineData("blackmarble", 2)]
    public void AFourMetreStaircaseEndsInAFourMetreStraightRailingOpening(string kitName, int rows)
    {
        StairRun run = Flight(StairKit.Named(kitName)!, rows);
        var l = Landing(run);
        const float under = 0.6f;
        Func<float, float, float> ground = (x, z) => z <= l.back - 0.01f ? Foot
            : x > l.west + 0.01f && x < l.east - 0.01f && z < l.front - 0.01f ? l.surface : l.surface - under;
        var (front, west, east) = Railed(Dress(run, ground), l, l.back);
        _out.WriteLine(FormattableString.Invariant($"{kitName} x{rows}: landing x {l.west:F1}..{l.east:F1}, z {l.back:F1}..{l.front:F1}; railed front {front:F1}, west {west:F1}, east {east:F1}"));
        Assert.Equal(0f, front);
        Assert.Equal(l.front - l.back, west);
        Assert.Equal(l.front - l.back, east);
    }

    /// <summary>The flight's top end on a shelf at its walking height all round its end floors and beyond, flush: its end row
    /// (the last 2 m) is left unrailed, its sides as its far edge, the rows behind it railed (as at a 4 m stone staircase's top
    /// at 5445.0,119.4,-6136.8 in the test world: with no railing on the last 2 m the landing is flat with no drop-off on either
    /// side, and does not look as if it intrudes). The same at a foot (<see cref="AFlushFootRowIsLeftUnrailed"/>).</summary>
    [Theory]
    [InlineData("stone", 1)]
    [InlineData("blackmarble", 1)]
    [InlineData("stone", 2)]
    [InlineData("blackmarble", 2)]
    public void AFlushEndRowIsLeftUnrailed(string kitName, int rows)
    {
        StairRun run = Flight(StairKit.Named(kitName)!, rows);
        var l = Landing(run);
        Func<float, float, float> ground = (x, z) => z > l.back - 0.01f ? l.surface : Foot;
        var (front, west, east) = Railed(Dress(run, ground), l, l.back);
        _out.WriteLine(FormattableString.Invariant($"{kitName} x{rows}: railed front {front:F1}, west {west:F1}, east {east:F1}"));
        Assert.Equal(0f, front);
        Assert.Equal(l.endBack - l.back, west);
        Assert.Equal(l.endBack - l.back, east);
    }

    /// <summary>The flight's top end on a shelf level with its end floors past their far edge, the ground beside them
    /// <paramref name="westOver"/> and <paramref name="eastOver"/> over their walking surface (under it where negative), the rows
    /// behind standing the same. An end row landing flush straight on with the ground beside both its sides at walking height (not
    /// over the ledge, StairRailing.LedgeDrop, however far over the floor) has nothing beside it to fall off: left unrailed, the
    /// rows behind it railed. One side over the ledge keeps the end row's sides railed, as the rows' behind it (as in game: a 4 m
    /// stone staircase's top row at -9293.1,161.2,-1210.9, level with the ground past it and on one side, 0.34 m over it on the
    /// other, unrailed).</summary>
    [Theory]
    [InlineData("stone", 1, -0.34f, 0.04f, true)]
    [InlineData("blackmarble", 1, -0.34f, 0.04f, true)]
    [InlineData("stone", 2, -0.34f, 0.55f, true)]
    [InlineData("blackmarble", 2, 2f, -0.8f, true)]
    [InlineData("stone", 1, -1.5f, 0.04f, false)]
    [InlineData("blackmarble", 1, 0.04f, -1.2f, false)]
    [InlineData("stone", 2, -1.5f, -0.34f, false)]
    public void AnEndRowAtWalkingHeightBesideItIsLeftUnrailed(string kitName, int rows, float westOver, float eastOver, bool flush)
    {
        StairRun run = Flight(StairKit.Named(kitName)!, rows);
        var l = Landing(run);
        Func<float, float, float> ground = (x, z) => z <= l.back - 0.01f ? Foot
            : z > l.front - 0.01f ? l.surface
            : x < l.west + 0.01f ? l.surface + westOver
            : x > l.east - 0.01f ? l.surface + eastOver
            : l.surface;
        var (front, west, east) = Railed(Dress(run, ground), l, l.back);
        _out.WriteLine(FormattableString.Invariant($"{kitName} x{rows} {westOver}/{eastOver}: railed front {front:F1}, west {west:F1}, east {east:F1}"));
        Assert.Equal(0f, front);
        float sides = flush ? l.endBack - l.back : l.front - l.back;
        Assert.Equal(sides, west);
        Assert.Equal(sides, east);
    }

    /// <summary>The mirror at a foot: a 4 m flight climbing north from one row of floors laid on level ground flush all round
    /// them: that row is left unrailed (one rule for both ends, <see cref="AFlushEndRowIsLeftUnrailed"/>).</summary>
    [Theory]
    [InlineData("stone")]
    [InlineData("blackmarble")]
    public void AFlushFootRowIsLeftUnrailed(string kitName)
    {
        StairKit kit = StairKit.Named(kitName)!;
        var c = new StairLayout.Composed(FootAt, Foot, 0f, Width).Floors(1).Stairs(StairGallery.StraightStairs);
        StairPlan plan = c.Lay(kit, (x, z) => Foot);
        StairRun run = StairRun.FromPlan(c.Foot, c.Edge, Width, plan, kit);
        var floors = run.Pieces.Where(p => p.Kind == StructurePieceKind.StairFloor).ToList();
        Assert.NotEmpty(floors);
        float surface = floors[0].Position.y + kit.FloorTop, half = StairLayout.PieceRun / 2f;
        float back = floors.Min(p => p.Position.z) - half, front = floors.Max(p => p.Position.z) + half;
        // The ground flush with the floors round them and before them; the flight climbs from their far edge.
        Func<float, float, float> ground = (x, z) => z < front - 0.01f ? surface : Foot;
        var dressed = Dress(run, ground);
        float west = floors.Min(p => p.Position.x) - half, east = floors.Max(p => p.Position.x) + half;
        var beams = dressed.Where(p => p.Kind == StructurePieceKind.Beam && p.Position.z > back - 0.5f && p.Position.z < front - 0.5f
            && (FloatBits.Abs(p.Position.x - west) < 0.65f || FloatBits.Abs(p.Position.x - east) < 0.65f)).ToList();
        _out.WriteLine(FormattableString.Invariant($"{kitName}: foot floors z {back:F1}..{front:F1}, side beams {beams.Count}"));
        Assert.Empty(beams);
    }

    /// <summary>The site in game: the shelf at walking height on the end's west side and in front of its west lane, the ground
    /// falling away 3 m past its east lane's far edge. Per floor its west lane landed straight on and its east lane by its side:
    /// 2 m, a corner, 2 m. A single 4 m row there: no side opened, and the 4 m floor does not land (StairEnds.Lands), so the
    /// layout's finish falls through and the staircase is searched again.</summary>
    [Theory]
    [InlineData("stone")]
    [InlineData("blackmarble")]
    public void ASingleFourMetreRowIsNeverOpenedRoundACorner(string kitName)
    {
        StairRun run = Flight(StairKit.Named(kitName)!, 1);
        var l = Landing(run);
        float middle = (l.west + l.east) / 2f;
        Func<float, float, float> ground = (x, z) =>
            z <= l.back - 0.01f ? Foot : z > l.front - 0.01f && x > middle + 0.5f ? l.surface - 3f : l.surface;
        var (front, west, east) = Railed(Dress(run, ground), l, l.back);
        _out.WriteLine(FormattableString.Invariant($"{kitName}: railed front {front:F1}, west {west:F1}, east {east:F1}"));
        Assert.Equal(l.front - l.back, west);
        Assert.Equal(l.front - l.back, east);
        Func<float, float, float> mesh = (x, z) => BuriedPieces.MeshHeight(x, z, Vertices(ground));
        Assert.False(StairEnds.Lands(new Vector2(middle, l.back), new Vector2(0f, 1f), l.surface, Width, mesh));
    }

    /// <summary>A square end landing (two 4 m rows) on ground falling away 3 m past its far edge's east half and its east side,
    /// its west side level: it is left open across its whole west side (4 m, straight), its far edge and east side railed,
    /// never the far edge's west half and round the corner (the 4 m side of a two-row (4x4) end landing is an opening, as well
    /// as straight on).</summary>
    [Theory]
    [InlineData("stone")]
    [InlineData("blackmarble")]
    public void AFourByFourEndLandingOpensAWholeFourMetreSide(string kitName)
    {
        StairRun run = Flight(StairKit.Named(kitName)!, 2);
        var l = Landing(run);
        float middle = (l.west + l.east) / 2f;
        Func<float, float, float> ground = (x, z) =>
            z <= l.back - 0.01f ? Foot : (z > l.front - 0.01f || x > l.east - 0.01f) && x > middle + 0.5f ? l.surface - 3f : l.surface;
        var (front, west, east) = Railed(Dress(run, ground), l, l.back);
        _out.WriteLine(FormattableString.Invariant($"{kitName}: railed front {front:F1}, west {west:F1}, east {east:F1}"));
        Assert.Equal(l.east - l.west, front);
        Assert.Equal(0f, west);
        Assert.Equal(l.front - l.back, east);
        // The end rule: the square lands by its west side; its end row alone does not.
        Func<float, float, float> mesh = (x, z) => BuriedPieces.MeshHeight(x, z, Vertices(ground));
        Assert.True(StairEnds.Lands(new Vector2(middle, l.back), new Vector2(0f, 1f), l.surface, Width, mesh, depth: StairEnds.SquareEndDepth(Width)));
        Assert.False(StairEnds.Lands(new Vector2(middle, l.endBack), new Vector2(0f, 1f), l.surface, Width, mesh));
    }

    /// <summary>The end rule on a floor's four corners (its back two level, its far left one 3 m over falling ground, its far
    /// right one level): a single 4 m row's sides are a floor deep, narrower than the staircase, and it does not land, the rule's
    /// own width (the staircase's, StairWidth.TwoStairsMetres) the same; a 4 m square end landing lands by that whole side; its
    /// far edge level, it lands straight on.</summary>
    [Fact]
    public void AFourMetreFloorLandsOnlyStraightOnOrAcrossASquaresSide()
    {
        var sideOnly = (backLeft: 0f, backRight: 0f, farLeft: 3f, farRight: 0f);
        Assert.Equal(StairEnds.FloorEdge.None, StairEnds.Exit(sideOnly));
        Assert.Equal(StairEnds.FloorEdge.None, StairEnds.Exit(sideOnly, width: Width));
        Assert.Equal(StairEnds.FloorEdge.Right, StairEnds.Exit(sideOnly, width: Width, depth: StairEnds.SquareEndDepth(Width)));
        Assert.NotEqual(StairEnds.Case.Floor, StairEnds.Choose(sideOnly, out _));
        Assert.NotEqual(StairEnds.Case.Floor, StairEnds.Choose(sideOnly, out _, Width));
        var level = (backLeft: 0f, backRight: 0f, farLeft: 0f, farRight: 0f);
        Assert.Equal(StairEnds.FloorEdge.Front, StairEnds.Exit(level));
        Assert.Equal(StairEnds.FloorEdge.Front, StairEnds.Exit(level, width: Width));
        Assert.Equal(StairEnds.FloorEdge.Front, StairEnds.Exit(level, width: Width, depth: StairEnds.SquareEndDepth(Width)));
    }

    /// <summary>An unpainted start pad levelled under a 4 m top floor landing (RoadEndRing.PadUnder: 1 m wide points on a 0.5 m grid)
    /// must never be mistaken for a painted road meeting the side of the landing: both sides stay railed (for stone wooden railings
    /// and black marble parapets alike) while the front edge meeting the painted road stays open.</summary>
    [Theory]
    [InlineData("stone")]
    [InlineData("blackmarble")]
    public void AnUnpaintedStartPadUnderATopLandingNeverDropsSideRailings(string kitName)
    {
        StairRun run = Flight(StairKit.Named(kitName)!, 1);
        var l = Landing(run);
        float midX = (l.west + l.east) / 2f;
        run.ToMeet = new Vector2(midX, l.front);

        // Unpainted start pad directly under the top floor row, reaching right to its side edges (0.5 m grid, 1 m width).
        var padPts = new List<Vector2>();
        var padHs = new List<float>();
        for (float x = l.west; x <= l.east + 0.01f; x += 0.5f)
            for (float z = l.back; z <= l.front + 0.01f; z += 0.5f)
            {
                padPts.Add(new Vector2(x, z));
                padHs.Add(l.surface - RoadEndRing.PadUnderFloor);
            }
        RoadSpatialGrid.CommitLevelled(padPts, padHs, width: 1f, unpainted: true);

        // Painted road continuing straight north off the front edge only.
        var roadPts = new List<Vector2>();
        var roadHs = new List<float>();
        for (float z = l.front + 1.5f; z <= l.front + 8f; z += 1f)
        {
            roadPts.Add(new Vector2(midX, z));
            roadHs.Add(l.surface);
        }
        RoadSpatialGrid.CommitLevelled(roadPts, roadHs, width: RoadConstants.RoadWidth, unpainted: false);

        // Ground drops 3 m on the west (near) side of the top landing and stands level in front and on the east side.
        Func<float, float, float> ground = (x, z) =>
            z <= l.back - 0.01f ? Foot : x < l.west - 0.01f ? l.surface - 3f : l.surface;
        var (front, west, east) = Railed(Dress(run, ground), l, l.back);
        _out.WriteLine(FormattableString.Invariant($"{kitName} start-pad: railed front {front:F1}, west {west:F1}, east {east:F1}"));
        Assert.Equal(0f, front);
        Assert.Equal(l.front - l.back, west);
        Assert.Equal(l.front - l.back, east);
    }

    /// <summary>A painted road meeting a wide top landing's side opens that side only when the finished ground there stands at
    /// walking height; a side over a drop-off stays railed even if a painted road passes within its half-width.</summary>
    [Theory]
    [InlineData("stone")]
    [InlineData("blackmarble")]
    public void ASideOverADropOffStaysRailedEvenBesideAPaintedRoadWhileALevelPaintedRoadOpensIt(string kitName)
    {
        StairRun run = Flight(StairKit.Named(kitName)!, 1);
        var l = Landing(run);
        float midX = (l.west + l.east) / 2f;
        run.ToMeet = new Vector2(midX, l.front);

        // Painted road strips passing within half-width of BOTH west and east sides at walking height.
        var sideRoad = new List<Vector2>();
        var sideHs = new List<float>();
        for (float z = l.back - 1f; z <= l.front + 2f; z += 1f)
        {
            sideRoad.Add(new Vector2(l.west - 1.5f, z));
            sideHs.Add(l.surface);
            sideRoad.Add(new Vector2(l.east + 1.5f, z));
            sideHs.Add(l.surface);
        }
        RoadSpatialGrid.CommitLevelled(sideRoad, sideHs, width: RoadConstants.RoadWidth, unpainted: false);

        // West side drops 3 m (over a ledge); east side and front stand level at walking height.
        Func<float, float, float> ground = (x, z) =>
            z <= l.back - 0.01f ? Foot : x < l.west - 0.01f ? l.surface - 3f : l.surface;
        var (front, west, east) = Railed(Dress(run, ground), l, l.back);
        _out.WriteLine(FormattableString.Invariant($"{kitName} side-road: railed front {front:F1}, west {west:F1}, east {east:F1}"));
        Assert.Equal(0f, front);
        Assert.Equal(l.front - l.back, west);
        Assert.Equal(0f, east);
    }

    /// <summary>The test world's MountainCave02 at (-9280,-1216): the cave's approach (its pieces as laid) ends on its 4x4 pad,
    /// the first floor that arrives, walked off the pad's side toward the cave (its way in, StairEnd.Into). The pad's front end,
    /// straight on, stands over ground falling away 0.7-2.3 m within 2 m of it: every edge of the final top that is not the
    /// walk-off and drops past the step gets railing.</summary>
    private static readonly (StructurePieceKind kind, string prefab, float x, float y, float z, float yaw)[] CavePad =
    {
        (StructurePieceKind.StairStep, "stone_stair", -9267.947f, 156.037f, -1235.433f, 112.50f),
        (StructurePieceKind.StairStep, "stone_stair", -9267.182f, 156.037f, -1233.585f, 112.50f),
        (StructurePieceKind.StairStep, "stone_stair", -9269.795f, 157.037f, -1234.668f, 112.50f),
        (StructurePieceKind.StairStep, "stone_stair", -9269.029f, 157.037f, -1232.820f, 112.50f),
        (StructurePieceKind.StairStep, "stone_stair", -9271.643f, 158.037f, -1233.902f, 112.50f),
        (StructurePieceKind.StairStep, "stone_stair", -9270.877f, 158.037f, -1232.055f, 112.50f),
        (StructurePieceKind.StairFloor, "stone_floor_2x2", -9273.490f, 158.537f, -1233.137f, 292.50f),
        (StructurePieceKind.StairFloor, "stone_floor_2x2", -9272.725f, 158.537f, -1231.289f, 292.50f),
        (StructurePieceKind.StairStep, "stone_stair", -9275.338f, 159.037f, -1232.372f, 112.50f),
        (StructurePieceKind.StairStep, "stone_stair", -9274.572f, 159.037f, -1230.524f, 112.50f),
        (StructurePieceKind.StairFloor, "stone_floor_2x2", -9277.186f, 159.537f, -1231.606f, 292.50f),
        (StructurePieceKind.StairFloor, "stone_floor_2x2", -9276.420f, 159.537f, -1229.759f, 292.50f),
        (StructurePieceKind.StairFloor, "stone_floor_2x2", -9279.033f, 159.537f, -1230.841f, 292.50f),
        (StructurePieceKind.StairFloor, "stone_floor_2x2", -9278.268f, 159.537f, -1228.993f, 292.50f),
    };

    /// <summary>The pad's walking surface, its middle, and the way straight on (its front end) and to its right (toward the cave).</summary>
    private const float PadSurface = 160.04f;
    private static readonly Vector2 PadMiddle = new(-9277.727f, -1230.30f), PadOn = StairLayout.Forward(292.5f), PadRight = StairLayout.Forward(22.5f);

    /// <summary>The ground round the pad, as the railing reads it: past its front end falling away from <paramref name="front"/>
    /// under its walk at the edge, 0.3 more a metre out and 0.25 more a metre toward its left (half a metre out: 0.45 m under it
    /// at the right lane's middle, 0.95 m at the left's, both within StairRailing.LedgeDrop), or with <paramref name="front"/> 0
    /// level 0.1 m under it; the cave's side flat 0.15 m under it, but a dip of 0.3 m at the corner the last stair meets it (the
    /// square's side read at its corners does not land: in game that side was left the way in's alone and the front end open);
    /// its left side 1.5 m over the ground.</summary>
    private static float PadGround(float x, float z, float front, string ground = "")
    {
        Vector2 d = new Vector2(x, z) - PadMiddle;
        float u = Vector2.Dot(d, PadOn), v = Vector2.Dot(d, PadRight);
        // Unknown past its front end; or the cave's side 1.5 m over the ground, over the ledge.
        if (ground == "unknown" && u > 2f) return float.NaN;
        if (ground == "ledge" && v > 2f && u <= 2f) return PadSurface - 1.5f;
        // Split (front < 0): past its front end, level past the cave-side lane, a metre down past the other.
        if (front < 0f && u > 2f) return v >= -0.5f ? PadSurface - 0.1f : PadSurface - 1f;
        // Level: the pad's ground and, past its front end, the ground out beyond both its far corners (the 1 m terrain mesh
        // blurs a corner into the ground beside it).
        if (front <= 0f && (u > -1.5f && v >= -2f && v <= 2f || u > 1f && v >= -3f && v <= 3f)) return PadSurface - 0.1f;
        if (u > 2f) return PadSurface - front - 0.3f * (u - 2f) - 0.25f * (1f - Mathf.Clamp(v, -2f, 2f));
        if (v > 2f) return u < -1.5f ? PadSurface - 0.3f : PadSurface - 0.15f;
        if (v < -2f) return PadSurface - 1.5f;
        return PadSurface - 0.45f;
    }

    /// <summary>Its front end (straight on, not the walk-off: the walk leaves by the cave's way in across its right side) over
    /// ground falling past a step is railed as it would be by hand, two beams and three posts along its whole edge, and
    /// its side toward the cave stays open. The front is judged for the row as a whole: at -1 the ground past it is level past
    /// the cave-side lane and falls past the other, half a metre past one lane's middle within a step, the row's far corners not
    /// landing, and the whole front is railed. With the ground just past its front end within a step, that end is left open.</summary>
    [Theory]
    [InlineData(0.3f, true)]
    [InlineData(-1f, true)]
    [InlineData(0f, false)]
    public void AnApproachsPadWalkedOffItsSideIsRailedAcrossItsFrontEndOverADrop(float front, bool railed)
    {
        var walking = CavePad.Select(p => new StructurePiece { Kind = p.kind, Prefab = p.prefab, Position = new Vector3(p.x, p.y, p.z), YawDegrees = p.yaw }).ToList();
        var ends = new[]
        {
            new StairEnd(new Vector2(-9266.5f, -1235.0f), new Vector2(-9266.5f, -1235.0f), atLocation: false),
            new StairEnd(new Vector2(-9279.57f, -1229.53f), new Vector2(-9279.57f, -1229.53f), atLocation: true, into: new Vector2(-9280f, -1216f)),
        };
        List<StructurePiece> laid = StairRailing.Lay(StairKit.Stone, walking, ends, (x, z) => PadGround(x, z, front), width: Width);
        string said = string.Join("; ", laid.Select(p => FormattableString.Invariant($"{p.Prefab} ({p.Position.x:F3}, {p.Position.y:F3}, {p.Position.z:F3})")));
        bool Has(string prefab, float x, float y, float z) =>
            laid.Any(p => p.Prefab == prefab && Vector3.Distance(p.Position, new Vector3(x, y, z)) < 0.02f);
        // The railing along the front end: a beam at the walk and a metre over it along each lane, a post at each corner.
        foreach (var (x, z) in new[] { (-9279.191f, -1228.610f), (-9279.957f, -1230.458f) })
            foreach (float y in new[] { 160.037f, 161.037f })
                Assert.True(Has(StairRailing.LevelRailPrefab, x, y, z) == railed, $"beam ({x}, {y}, {z}) {(railed ? "missing" : "laid")}: {said}");
        foreach (var (x, z) in new[] { (-9278.809f, -1227.687f), (-9279.574f, -1229.534f) })
            Assert.True(Has(BridgeLayout.RailPostPrefab, x, 160.537f, z) == railed, $"post ({x}, {z}) {(railed ? "missing" : "laid")}: {said}");
        // The corner post the left side's railing ends at, either way.
        Assert.True(Has(BridgeLayout.RailPostPrefab, -9280.340f, 160.537f, -1231.382f), said);
        // The walk-off toward the cave: no beam along the pad's right side.
        Vector2 right = PadMiddle + PadRight * 2f;
        Assert.DoesNotContain(laid, p => p.Kind == StructurePieceKind.Beam && p.Position.y > PadSurface - 0.1f
            && FloatBits.Abs(Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - right, PadRight)) < 0.1f
            && FloatBits.Abs(Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - right, PadOn)) < 2f);
    }

    /// <summary>The same pad over the same falling ground (front 0.3 m), its front end left open as the landing's where it is
    /// the only way off, or not known: no way in at that end; the way in straight on, or behind the row; the cave's side, the way
    /// in, over the ledge; the ground past its front end not known.</summary>
    [Theory]
    [InlineData("none", "")]
    [InlineData("straight", "")]
    [InlineData("behind", "")]
    [InlineData("cave", "ledge")]
    [InlineData("cave", "unknown")]
    public void AnApproachsPadsFrontEndIsLeftOpenWhereItIsTheOnlyWayOff(string into, string ground)
    {
        var walking = CavePad.Select(p => new StructurePiece { Kind = p.kind, Prefab = p.prefab, Position = new Vector3(p.x, p.y, p.z), YawDegrees = p.yaw }).ToList();
        Vector2? point = into switch
        {
            "cave" => new Vector2(-9280f, -1216f),
            "straight" => PadMiddle + PadOn * 15f,
            "behind" => PadMiddle - PadOn * 15f,
            _ => null,
        };
        var ends = new[]
        {
            new StairEnd(new Vector2(-9266.5f, -1235.0f), new Vector2(-9266.5f, -1235.0f), atLocation: false),
            new StairEnd(new Vector2(-9279.57f, -1229.53f), new Vector2(-9279.57f, -1229.53f), atLocation: true, into: point),
        };
        List<StructurePiece> laid = StairRailing.Lay(StairKit.Stone, walking, ends, (x, z) => PadGround(x, z, 0.3f, ground), width: Width);
        string said = string.Join("; ", laid.Select(p => FormattableString.Invariant($"{p.Prefab} ({p.Position.x:F3}, {p.Position.y:F3}, {p.Position.z:F3})")));
        foreach (var (x, z) in new[] { (-9279.191f, -1228.610f), (-9279.957f, -1230.458f) })
            Assert.False(laid.Any(p => p.Kind == StructurePieceKind.Beam && new Vector2(p.Position.x - x, p.Position.z - z).magnitude < 0.02f),
                $"front beam at ({x}, {z}) laid: {said}");
    }
}
