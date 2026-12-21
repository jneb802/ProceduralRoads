using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Black marble's pieces whose cornice columns would stand free of the slope are held straight (StairSupport.StandsFree), as on
/// a 13 m flight off a 24 m viaduct at 5888,78,-3721: stepped cornice columns (blackmarble_out_1) that back
/// onto nothing would reach out both ways. The straight support is stacked black marble blocks, as stone's
/// straight courses are (StairSupport.LayWalls: blackmarble_2x1x1 and blackmarble_1x1 in 1 m courses, running bond), never column
/// pieces (blackmarble_column_1). The cornices stay where the column backs onto the slope. The wall is read with the game's support
/// rule (SupportGraph, StairSupport.Holding) at DvergrViaduct.HoldMargin: StairSupport.MostStraightCourses is the rule's.
/// </summary>
public class StairStraightColumnTests
{
    private static readonly StairKit Kit = StairKit.BlackMarble;
    private static readonly string[] Blocks = { "blackmarble_2x1x1", "blackmarble_1x1" };

    /// <summary>A black marble stair climbing north (turned 180), its foot at (<paramref name="x"/>, <paramref name="underside"/>, 1).</summary>
    private static StructurePiece Stair(float underside, float x = 0f) =>
        new() { Kind = StructurePieceKind.StairStep, Prefab = Kit.Stair, Position = new Vector3(x, underside, 1f), YawDegrees = 180f };

    private static string Say(IEnumerable<ViaductSupport.Held> held) => string.Join(", ", held.OrderBy(h => h.Share).Take(4)
        .Select(h => FormattableString.Invariant($"{h.Piece.Prefab} at {h.Piece.Position} {h.Support:F0} ({h.Share:F2})")));

    private static string Count(IEnumerable<StructurePiece> laid) => string.Join(" ", laid.GroupBy(p => p.Prefab).Select(g => $"{g.Key} x{g.Count()}"));

    private static StructurePiece Block(string prefab, Vector2 at, float y, float yaw) =>
        new() { Kind = StructurePieceKind.StairSupport, Prefab = prefab, Position = new Vector3(at.x, y, at.y), YawDegrees = StairLayout.Wrap(yaw) };

    /// <summary>
    /// The wall StairSupport.LayWalls lays under a stair's <paramref name="downhill"/> half, <paramref name="courses"/> courses
    /// from its underside: a 2x1x1 stretcher across both its metres on every other course from the top, two 1x1 headers on the
    /// others (running bond over two cells).
    /// </summary>
    private static List<StructurePiece> Wall(StairSupport.Walk w, int downhill, int courses)
    {
        var wall = new List<StructurePiece>();
        for (int c = 0; c < courses; c++)
        {
            float y = w.Underside - c - 0.5f, across = 0.5f * downhill;
            if (c % 2 == 0) wall.Add(Block("blackmarble_2x1x1", w.At(1f, across), y, w.Heading - 90f));
            else
            {
                wall.Add(Block("blackmarble_1x1", w.At(0.5f, across), y, w.Heading));
                wall.Add(Block("blackmarble_1x1", w.At(1.5f, across), y, w.Heading));
            }
        }
        return wall;
    }

    /// <summary>
    /// The ceiling is the rule's: a stair on a wall of black marble blocks under its downhill half, <paramref name="courses"/>
    /// courses on level ground, the lowest sunk half a metre. Every piece holds at the margin on StairSupport.MostStraightCourses; a
    /// course more, the stair reads under it.
    /// </summary>
    [Theory]
    [InlineData(StairSupport.MostStraightCourses, true)]
    [InlineData(StairSupport.MostStraightCourses + 1, false)]
    public void TheStraightCeilingIsWhatTheGamesSupportRuleHolds(int courses, bool holds)
    {
        StructurePiece stair = Stair(courses - 0.5f);
        StairSupport.Walk w = StairSupport.WalkOf(stair, Kit)!.Value;
        var pieces = new List<StructurePiece> { stair };
        pieces.AddRange(Wall(w, 1, courses));
        List<ViaductSupport.Held> held = StairSupport.Holding(pieces, (x, z) => 0f);
        Assert.True(holds == held.All(h => h.Share >= DvergrViaduct.HoldMargin), Say(held));
        Assert.Equal(holds, held.Single(h => h.Piece == stair).Share >= DvergrViaduct.HoldMargin);
    }

    /// <summary>
    /// A black marble stair standing free over level ground, 5 to 14 m up (the most its cornices are priced to over level ground):
    /// walled straight down to the ground in stacked black marble blocks, as stone is (StairSupport.LayWalls), no cornice and no
    /// column piece; every block under one half, the lowest sunk in the ground, and every piece holds at the margin.
    /// </summary>
    [Theory]
    [InlineData(5f)]
    [InlineData(8f)]
    [InlineData(14f)]
    public void AFreeStandingStairStandsOnStackedBlocks(float underside)
    {
        Func<float, float, float> ground = (x, z) => x < -40f ? 200f : 0f;
        StructurePiece stair = Stair(underside);
        var walking = new List<StructurePiece> { stair };
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> laid = StairSupport.Lay(Kit, walking, ground, (x, z) => ground(x, z), shortfall);
        Assert.DoesNotContain(laid, p => p.Prefab == "blackmarble_out_1");
        Assert.DoesNotContain(laid, p => p.Prefab == "blackmarble_column_1");
        Assert.All(laid, p => Assert.Contains(p.Prefab, Blocks));
        StairSupport.Walk w = StairSupport.WalkOf(stair, Kit)!.Value;
        // Straight: every block under one half (its middle half a metre off the stair's middle line), in 1 m courses from the
        // stair's underside down, none stepped out.
        float across = Vector2.Dot(new Vector2(laid[0].Position.x, laid[0].Position.z) - w.Back, w.Right);
        Assert.Equal(0.5f, Mathf.Abs(across), 2);
        Assert.All(laid, p => Assert.Equal(across, Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - w.Back, w.Right), 2));
        // Down to the ground: a metre course from the underside on, none wholly under the ground (StairSupport.LayWalls).
        int courses = Mathf.CeilToInt(underside);
        Assert.Equal(courses, laid.Select(p => Mathf.Round(p.Position.y * 100f)).Distinct().Count());
        Assert.True(laid.Min(p => p.Position.y) - 0.5f <= 0.01f, Count(laid));
        // Running bond: a stretcher on every other course from the top, two headers on the others.
        Assert.Equal((courses + 1) / 2, laid.Count(p => p.Prefab == "blackmarble_2x1x1"));
        Assert.Equal(2 * (courses / 2), laid.Count(p => p.Prefab == "blackmarble_1x1"));
        Assert.False(shortfall.Any, $"unheld {shortfall.Unheld.Count}, short {shortfall.ShortWalls.Count}, fell {shortfall.Fell.Count}, weak {shortfall.Weak.Count}");
        List<ViaductSupport.Held> held = StairSupport.Holding(walking.Concat(laid).ToList(), (x, z) => ground(x, z));
        Assert.True(held.All(h => h.Share >= DvergrViaduct.HoldMargin), Say(held));
    }

    /// <summary>
    /// Over a 1:1 slope (rising west a metre a metre) the cornice columns stand free of it (StairSupport.StandsFree): 12 m up, the
    /// wall under the stair's downhill half reaches the ground within StairSupport.MostStraightCourses and the stair is walled;
    /// 14 m up it would need more, and the stair keeps the cornice columns the search priced, never a wall the game's support
    /// rule holds under the margin.
    /// </summary>
    [Theory]
    [InlineData(12f, true)]
    [InlineData(14f, false)]
    public void AFreeStandingStairDeeperThanTheCeilingKeepsItsCornices(float underside, bool walled)
    {
        Func<float, float, float> ground = (x, z) => -x;
        var walking = new List<StructurePiece> { Stair(underside) };
        List<StructurePiece> laid = StairSupport.Lay(Kit, walking, ground, (x, z) => ground(x, z));
        Assert.Equal(!walled, laid.Exists(p => p.Prefab == "blackmarble_out_1"));
        Assert.Equal(walled, laid.Exists(p => p.Prefab == "blackmarble_1x1"));
        if (walled) Assert.True(laid.Select(p => Mathf.Round(p.Position.y * 100f)).Distinct().Count() <= StairSupport.MostStraightCourses);
        List<ViaductSupport.Held> held = StairSupport.Holding(walking.Concat(laid).ToList(), (x, z) => ground(x, z));
        Assert.True(held.All(h => h.Share >= DvergrViaduct.HoldMargin), Say(held));
    }

    /// <summary>
    /// A stair against a 2:1 bank (the ground rising west two metres a metre): its cornice columns back onto the slope as they step
    /// into it, every course touching, so it keeps its cornices and is not walled (the cornice stays only against a wall or bank).
    /// </summary>
    [Fact]
    public void AStairAgainstTheBankKeepsItsCornices()
    {
        Func<float, float, float> ground = (x, z) => 8f - 2f * x;
        var walking = new List<StructurePiece> { Stair(12f) };
        List<StructurePiece> laid = StairSupport.Lay(Kit, walking, ground, (x, z) => ground(x, z));
        Assert.Contains(laid, p => p.Prefab == "blackmarble_out_1");
        Assert.DoesNotContain(laid, p => p.Prefab == "blackmarble_column_1");
        // Its only block is the one under the stair's lower half its cornice column holds (StairSupport.LayCornices): no wall.
        Assert.Single(laid, p => p.Prefab == "blackmarble_2x1x1");
        Assert.DoesNotContain(laid, p => p.Prefab == "blackmarble_1x1");
    }

    /// <summary>
    /// A 4 m black marble flight (two lanes side by side, one walk: StairLanes) standing free 10 m over level ground: walled in
    /// stacked blocks under both its outer edges (the outside lane under its downhill half, the inside lane under its uphill half,
    /// as the cornices' row walls them), no cornice and no column piece, and every piece holds at the margin.
    /// </summary>
    [Fact]
    public void AWideFreeStandingFlightStandsOnStackedBlocksUnderBothEdges()
    {
        Func<float, float, float> ground = (x, z) => x < -40f ? 200f : 0f;
        var walking = new List<StructurePiece> { Stair(10f, -1f), Stair(10f, 1f) };
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> laid = StairSupport.Lay(Kit, walking, ground, (x, z) => ground(x, z), shortfall, width: 4f);
        Assert.DoesNotContain(laid, p => p.Prefab == "blackmarble_out_1");
        Assert.DoesNotContain(laid, p => p.Prefab == "blackmarble_column_1");
        Assert.All(laid, p => Assert.Contains(p.Prefab, Blocks));
        Assert.Contains(laid, p => Mathf.Abs(p.Position.x + 1.5f) < 0.01f);
        Assert.Contains(laid, p => Mathf.Abs(p.Position.x - 1.5f) < 0.01f);
        Assert.All(laid, p => Assert.Equal(1.5f, Mathf.Abs(p.Position.x), 2));
        Assert.False(shortfall.Any);
        List<ViaductSupport.Held> held = StairSupport.Holding(walking.Concat(laid).ToList(), (x, z) => ground(x, z));
        Assert.True(held.All(h => h.Share >= DvergrViaduct.HoldMargin), Say(held));
    }
    /// <summary>
    /// The ground rising along the flight is no bank (StairSupport.StandsFree reads contact across the slope, beyond the
    /// staircase's own footprint): a 4 m black marble row turned 67.5 (the stairs at
    /// (-8955.852, 86.442, 2570.493) and (-8955.086, 86.442, 2568.645)) between rows walled
    /// straight down, whose cornice columns' third course would touch the ground of 81.7-82.7 m at its uphill end, under the pieces after
    /// it (the slope rising along the flight), not across it. The ground here: 78.4 m on the outside (-z) side of the row,
    /// rising 0.16 a metre toward +z, as read 5 m out each side; past the row's uphill end, 82.2 m (the next pieces' ground).
    /// One lane and the whole row: walled straight down in the kit's blocks, no cornice column. A bank across the slope still
    /// keeps the cornices (AStairAgainstTheBankKeepsItsCornices).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheGroundRisingAlongTheFlightIsNoBankItsColumnsBackOnto(bool wide)
    {
        var walking = new List<StructurePiece>
        {
            new() { Kind = StructurePieceKind.StairStep, Prefab = Kit.Stair, Position = new Vector3(-8955.086f, 86.442f, 2568.645f), YawDegrees = 67.5f },
        };
        if (wide)
            walking.Add(new() { Kind = StructurePieceKind.StairStep, Prefab = Kit.Stair, Position = new Vector3(-8955.852f, 86.442f, 2570.493f), YawDegrees = 67.5f });
        StairSupport.Walk w = StairSupport.WalkOf(walking[0], Kit)!.Value;
        Func<float, float, float> ground = (x, z) =>
        {
            Vector2 d = new Vector2(x, z) - w.Back;
            float along = Vector2.Dot(d, w.Dir);
            return along > w.Depth ? 82.2f : 78.4f + 0.16f * (z - 2568.645f);
        };
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> laid = StairSupport.Lay(Kit, walking, ground, (x, z) => ground(x, z), shortfall, width: wide ? 4f : 2f);
        Assert.DoesNotContain(laid, p => p.Prefab is "blackmarble_out_1" or "blackmarble_outcorner");
        Assert.Contains(laid, p => p.Prefab == "blackmarble_2x1x1" && p.Position.y < 80f);
        Assert.All(laid, p => Assert.Contains(p.Prefab, Blocks));
        Assert.True(shortfall.Falling.Count == 0 && shortfall.Unheld.Count == 0, Count(laid));
    }
    /// <summary>
    /// A wide row of a generated staircase (Fixtures/stair-walls-wide-bends.txt; the 4 m row of stairs heading 247.5 degrees whose
    /// underside is at 86.44, between rows walled straight down) on near-level ground across it: its outside lane's cornice
    /// columns stepped in under the inside lane and touched the ground only at the row's own uphill edge (8 cm, within the game's
    /// contact growth), then reached their sunk course past it, stepping out of the ground beside the inside lane's wall. The slope
    /// does not reach under the row: it is walled straight down as its neighbours are (where in doubt a wall), no cornice under it.
    /// Read on both its walks' headings (as
    /// ATurnsFloorStandsFreeOnlyWhereItDoesOnBothItsWalksHeadings pins) and with the hillside-backed wide-row read
    /// (<see cref="AWideRowBackedAgainstAHillsideKeepsItsCornicesAndFreeStandingStillWalls"/>): the stair row (whose columns reach past its own uphill edge over the
    /// gulch) stays walled straight down with no cornice under it; cornices turned 67.5 stand only under the non-stair floors
    /// (the turn's wedge beside it and the hillside-backed floor row after it whose uphill edge stands 2.7 m off the slope).
    /// </summary>
    [Fact]
    public void AWideRowWhoseColumnsReachTheGroundOnlyPastItsOwnEdgeIsWalledStraightDown()
    {
        var (walking, natural, finished) = StairWallBendTests.WideBendsStaircase();
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> laid = StairSupport.Lay(Kit, walking, natural, finished, shortfall, width: 4f);
        List<StairSupport.Walk> row = walking.Where(p => p.Kind == StructurePieceKind.StairStep).Select(p => StairSupport.WalkOf(p, Kit)!.Value)
            .Where(w => Mathf.Abs(StairLayout.Wrap(w.Heading - 247.5f + 180f) - 180f) < 0.1f && Mathf.Abs(w.Underside - 86.44f) < 0.05f).ToList();
        Assert.Equal(2, row.Count);
        // A cornice under a row heading 247.5 is turned to 67.5: never under the free-standing stair row (its columns step past
        // its own uphill edge over the gulch); only under the non-stair floors (turn wedge and hillside-backed floor row).
        List<StairSupport.Walk> walks = walking.Select(p => StairSupport.WalkOf(p, Kit)).Where(w => w != null).Select(w => w!.Value).ToList();
        List<StairSupport.Walk> floors = walks.Where(w => !w.Stair && Mathf.Abs(StairLayout.Wrap(w.Heading - 247.5f + 180f) - 180f) < 0.1f
            && Mathf.Abs(w.Underside - 86.44f) < 0.05f).ToList();
        Assert.NotEmpty(floors);
        Assert.All(laid.Where(p => p.Prefab is "blackmarble_out_1" or "blackmarble_outcorner"
                && p.Position.y > 80f && Mathf.Abs(StairLayout.Wrap(p.YawDegrees - 67.5f + 180f) - 180f) < 0.1f),
            p =>
            {
                Assert.Contains(floors, w => Mathf.Abs(Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - w.At(w.Depth / 2f, 0f), w.Dir)) <= w.Depth / 2f + 0.01f);
                Assert.DoesNotContain(row, w => Mathf.Abs(Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - w.At(w.Depth / 2f, 0f), w.Dir)) < w.Depth / 2f - 0.01f);
            });
        foreach (StairSupport.Walk w in row)
            Assert.Contains(laid, p => p.Prefab == "blackmarble_2x1x1" || p.Prefab == "blackmarble_1x1"
                ? p.Position.y < w.Underside - 4f && Mathf.Abs(Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - w.At(w.Depth / 2f, 0f), w.Dir)) < w.Depth / 2f
                    && Mathf.Abs(Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - w.At(w.Depth / 2f, 0f), w.Right)) < w.Across / 2f
                : false);
        Assert.True(shortfall.Falling.Count == 0 && shortfall.Unheld.Count == 0, Count(laid));
    }

    /// <summary>
    /// A small turn's floor is read on both its walks' headings (StairSupport.StandsFree): a black marble
    /// staircase at 9497,-322 on the test world), the 45 degree turn's floor heading 112.5 (underside 56.49) and its other floor
    /// heading 157.5 over its middle. Read on its own heading alone the slope lies off its side and both sides read free, so it would be walled
    /// 5 m straight down beside cornices; read on the run's heading after the turn its column touches the slope above its foot on
    /// side -1 (a cornice fits there). The finished ground as read round the floor's middle at 1 m, rows north to south, columns
    /// west to east.
    /// </summary>
    [Fact]
    public void ATurnsFloorStandsFreeOnlyWhereItDoesOnBothItsWalksHeadings()
    {
        float[,] grid =
        {
            { 52.5f, 51.8f, 51.2f, 51.0f, 50.8f, 50.8f, 50.8f },
            { 53.5f, 52.7f, 52.0f, 51.6f, 51.3f, 51.2f, 51.2f },
            { 54.4f, 53.7f, 52.8f, 52.2f, 51.9f, 51.8f, 51.8f },
            { 55.2f, 54.4f, 53.6f, 52.9f, 52.8f, 52.6f, 52.5f },
            { 55.8f, 55.1f, 54.4f, 54.0f, 54.0f, 53.6f, 53.2f },
            { 56.5f, 55.9f, 55.5f, 55.3f, 55.0f, 54.4f, 54.0f },
            { 57.4f, 56.9f, 56.6f, 56.3f, 55.7f, 55.2f, 55.0f },
        };
        var middle = new Vector2(9496.96f, -321.54f);
        Func<float, float, float> ground = (x, z) =>
        {
            float gx = Mathf.Clamp(x - middle.x + 3f, 0f, 5.999f), gz = Mathf.Clamp(3f - (z - middle.y), 0f, 5.999f);
            int i = Mathf.FloorToInt(gx), k = Mathf.FloorToInt(gz);
            float fx = gx - i, fz = gz - k;
            float top = Mathf.Lerp(grid[k, i], grid[k, i + 1], fx), bottom = Mathf.Lerp(grid[k + 1, i], grid[k + 1, i + 1], fx);
            return Mathf.Lerp(top, bottom, fz);
        };
        StairSupport.Walk Floor(Vector2 mid, float heading) =>
            new(mid - StairLayout.Forward(heading), heading, 2f, 2f, 56.49f, false, Kit.FloorThickness);
        StairSupport.Walk turn = Floor(middle, 112.5f), other = Floor(new Vector2(9497.27f, -321.86f), 157.5f);
        var walks = new List<StairSupport.Walk> { turn, other };
        Assert.True(StairSupport.StandsFreeOn(turn, -1, ground));
        Assert.False(StairSupport.StandsFreeOn(Floor(middle, 157.5f), -1, ground));
        Assert.False(StairSupport.StandsFree(turn, -1, walks, ground));
        Assert.True(StairSupport.StandsFree(turn, -1, new List<StairSupport.Walk> { turn }, ground));
        Assert.True(StairSupport.StandsFree(turn, 1, walks, ground));
    }

    /// <summary>
    /// A 4 m black marble row (and its convex turn's outer wedge floor) backed against a hillside keeps its cornices instead of
    /// flickering cornice -&gt; straight wall -&gt; cornice (as at (4291, -4628) and at
    /// (-2103, 5842)): the downhill outer edge drops 7-9 m over the cliff while the uphill inside edge stands within
    /// <see cref="StairSupport.WallHeight"/> of the slope and the outside lane's cornice columns stay inside the row's uphill
    /// edge (!PastItsRow). On open flat ground (or a slope where the uphill edge also stands above WallHeight), the same wide
    /// row still switches to straight stacked-block walls.
    /// </summary>
    [Fact]
    public void AWideRowBackedAgainstAHillsideKeepsItsCornicesAndFreeStandingStillWalls()
    {
        // Cliff rising west (uphill side -x): at x = +1.5 (downhill edge) ground is 53.5 (7.5 m below y = 61), at x = -1.5
        // (uphill edge) ground is 58.5 (2.5 m below y = 61). Outside lane's cornices sink at c = 2 inside the 4 m footprint.
        Func<float, float, float> cliff = (x, z) => 56f - (5f / 3f) * x;
        var row = new List<StructurePiece>
        {
            // 4 m floor row heading 0 (climbing north), plus an overlapping 45-degree turn wedge floor on the outside lane,
            // followed by a 4 m stair row heading 0.
            new() { Kind = StructurePieceKind.StairFiller, Prefab = Kit.Floor, Position = new Vector3(-1f, 60.5f, 1f), YawDegrees = 0f },
            new() { Kind = StructurePieceKind.StairFiller, Prefab = Kit.Floor, Position = new Vector3(1f, 60.5f, 1f), YawDegrees = 0f },
            new() { Kind = StructurePieceKind.StairFiller, Prefab = Kit.Floor, Position = new Vector3(1.1f, 60.5f, 1.2f), YawDegrees = 45f },
            new() { Kind = StructurePieceKind.StairStep, Prefab = Kit.Stair, Position = new Vector3(-1f, 61f, 3f), YawDegrees = 180f },
            new() { Kind = StructurePieceKind.StairStep, Prefab = Kit.Stair, Position = new Vector3(1f, 61f, 3f), YawDegrees = 180f },
        };
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> onCliff = StairSupport.Lay(Kit, row, cliff, (x, z) => cliff(x, z), shortfall, width: 4f);
        Assert.Contains(onCliff, p => p.Prefab == "blackmarble_out_1" && Mathf.Abs(p.YawDegrees - 0f) < 1f);
        Assert.Contains(onCliff, p => p.Prefab == "blackmarble_out_1" && Mathf.Abs(p.YawDegrees - 45f) < 1f);
        // No straight wall down the downhill edge (x = +1.5): outside lane is held by cornices, not straight blocks.
        Assert.DoesNotContain(onCliff, p => p.Prefab is "blackmarble_2x1x1" or "blackmarble_1x1" && p.Position.x > 1.2f && p.Position.y < 59.5f);
        Assert.False(shortfall.Any, $"unheld {shortfall.Unheld.Count}, fell {shortfall.Fell.Count}, weak {shortfall.Weak.Count}");
        List<ViaductSupport.Held> held = StairSupport.Holding(row.Concat(onCliff).ToList(), (x, z) => cliff(x, z));
        Assert.True(held.All(h => h.Share >= DvergrViaduct.HoldMargin), Say(held));

        // Same 4 m stair row free-standing 6 m over flat ground (uphill edge open > WallHeight): still walled straight down!
        Func<float, float, float> flat = (x, z) => 55f;
        var flatRow = new List<StructurePiece> { Stair(61f, -1f), Stair(61f, 1f) };
        List<StructurePiece> onFlat = StairSupport.Lay(Kit, flatRow, flat, (x, z) => flat(x, z), width: 4f);
        Assert.DoesNotContain(onFlat, p => p.Prefab == "blackmarble_out_1");
        Assert.All(onFlat, p => Assert.Contains(p.Prefab, Blocks));
        Assert.Contains(onFlat, p => Mathf.Abs(p.Position.x - 1.5f) < 0.01f);
        Assert.Contains(onFlat, p => Mathf.Abs(p.Position.x + 1.5f) < 0.01f);
    }

    /// <summary>
    /// A 4 m black marble staircase's 22.5 degree turn without a floor (Fixtures/stair-wedge-between-corniced-rows.txt,
    /// Mistlands at 4228,-4958 on the test world): the wedge's 2x1x1 fillers between two corniced stair rows read
    /// free of the slope one by one and would be walled 12 courses straight down beside the rows' cornices. A turn's wedge sitting on
    /// a corniced row keeps its cornices (as the row does, <see cref="AWideRowBackedAgainstAHillsideKeepsItsCornicesAndFreeStandingStillWalls"/>): a wedge adjoining the row at its
    /// end is held as one lying over its floor is.
    /// </summary>
    [Fact]
    public void ATurnsWedgeBetweenCornicedStairRowsKeepsItsCornices()
    {
        var (walking, natural, finished) = StairWallBendTests.Staircase("stair-wedge-between-corniced-rows.txt");
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> laid = StairSupport.Lay(Kit, walking, natural, finished, shortfall, width: 4f);
        List<StairSupport.Walk> wedge = walking.Where(p => p.Kind == StructurePieceKind.StairFiller && p.Prefab == "blackmarble_2x1x1"
                && Mathf.Abs(p.Position.y - 72.84f) < 0.01f)
            .Select(p => StairSupport.WalkOf(p, Kit)!.Value).ToList();
        Assert.Equal(3, wedge.Count);
        // No block of a straight wall under the wedge (below the walk's own course), and a cornice column under each filler.
        bool Under(StructurePiece p, StairSupport.Walk w) =>
            Mathf.Abs(Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - w.At(w.Depth / 2f, 0f), w.Dir)) < w.Depth / 2f - 0.01f
            && Mathf.Abs(Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - w.At(w.Depth / 2f, 0f), w.Right)) < w.Across / 2f - 0.01f;
        Assert.DoesNotContain(laid, p => p.Prefab is "blackmarble_2x1x1" or "blackmarble_1x1" && p.Position.y < 71f && wedge.Any(w => Under(p, w)));
        foreach (StairSupport.Walk w in wedge)
            Assert.Contains(laid, p => p.Prefab == "blackmarble_out_1" && Mathf.Abs(p.Position.y - (w.Underside - 1f)) < 0.01f && Under(p, w));
        Assert.True(shortfall.Falling.Count == 0 && shortfall.Unheld.Count == 0, Count(laid));
    }

    /// <summary>
    /// A tall steep cliff-hugging 4 m black marble flight (&gt; 6 m drop on the downhill side so
    /// <c>CorniceCourse</c> sinks at <c>last &gt;= 3</c>, past <c>edge = 3.0 m</c>, while the cliff rises solid behind the
    /// uphill edge) keeps its cornices instead of switching to a flat vertical block wall. When the cornice course past
    /// <c>edge</c> genuinely emerges into open air, it still walls plumb.
    /// </summary>
    [Fact]
    public void TallSteepCliffHuggingWideBlackMarbleKeepsCornicesWhileOpenAirPastEdgeStillWalls()
    {
        // Steep cliff: downhill side (+x) drops 9 m below y = 61, inside lane (x = -1) is still 7 m below so c = 2 is not
        // wholly sunk, while uphill edge (x <= -2) rises sharply into solid cliff (y = 60..63), burying c = 3 inside rock.
        Func<float, float, float> steepCliff = (x, z) => x <= -1.9f ? 60f + (-1.9f - x) * 3f : 52f + Mathf.Max(0f, -x) * 2f;
        var stairs = new List<StructurePiece> { Stair(61f, -1f), Stair(61f, 1f) };
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> onCliff = StairSupport.Lay(Kit, stairs, steepCliff, (x, z) => steepCliff(x, z), shortfall, width: 4f);
        Assert.Contains(onCliff, p => p.Prefab == "blackmarble_out_1");
        Assert.DoesNotContain(onCliff, p => p.Prefab is "blackmarble_2x1x1" or "blackmarble_1x1" && p.Position.x > 1.2f && p.Position.y < 59.5f);
        Assert.False(shortfall.Any, $"unheld {shortfall.Unheld.Count}, fell {shortfall.Fell.Count}, weak {shortfall.Weak.Count}");
        List<ViaductSupport.Held> held = StairSupport.Holding(stairs.Concat(onCliff).ToList(), (x, z) => steepCliff(x, z));
        Assert.True(held.All(h => h.Share >= DvergrViaduct.HoldMargin), Say(held));

        // Search/build parity: SupportBoxesOf also predicts cornices (not a downhill plumb wall) on the same steep cliff.
        var joinedWalk = new StairSupport.Walk(new Vector2(0f, 0f), 0f, 2f, 4f, 61f, true, 0f);
        List<StairKeepOut.Box>? boxes = StairSupport.SupportBoxesOf(Kit, joinedWalk, steepCliff);
        Assert.NotNull(boxes);
        Assert.DoesNotContain(boxes!, b => b.Centre.x > 1.2f && b.Low < 58f);

        // Open-air ledge past the uphill edge: ground is 53.5 everywhere (8 m drop, c = 3 emerges into open air past x = -2).
        Func<float, float, float> openLedge = (x, z) => 53.5f;
        List<StructurePiece> onOpen = StairSupport.Lay(Kit, stairs, openLedge, (x, z) => openLedge(x, z), width: 4f);
        Assert.DoesNotContain(onOpen, p => p.Prefab == "blackmarble_out_1");
        Assert.All(onOpen, p => Assert.Contains(p.Prefab, Blocks));
        Assert.Contains(onOpen, p => Mathf.Abs(p.Position.x - 1.5f) < 0.01f);
        Assert.Contains(onOpen, p => Mathf.Abs(p.Position.x + 1.5f) < 0.01f);
    }

    /// <summary>
    /// A black marble stair whose cornice clears over a lower walk or road underneath is NEVER replaced by a
    /// plumb straight wall that would block that lower walk/road — both in <see cref="StairSupport.Lay"/> and in search-time
    /// <see cref="StairSupport.SupportBoxesOf"/> parity.
    /// </summary>
    [Fact]
    public void CorniceClearingLowerWalkOrRoadIsNotReplacedByBlockingPlumbWall()
    {
        // Single-lane BM stair at y = 61 climbing north, over a gentle slope rising west (StandsFree = true because ground
        // is ~54 under x = +0.5, rising to 58 at x = -3). A lower road passes along the downhill edge x = +0.5 at y = 54
        // (headroom top 57.5): a plumb downhill wall at x = +0.5 drops straight through the road (y = 54..61), whereas the
        // cornice column steps west into the slope (x = 0, -1, -2, -3) and clears the road at x = +0.5 completely!
        Func<float, float, float> slope = (x, z) => 54f + Mathf.Max(0f, -x) * 1.2f;
        var stair = new List<StructurePiece> { Stair(61f, 0f) };
        StairClearance roadBox = StairLayout.ClearanceOf(false, new Vector2(0.8f, 0f), new Vector2(0f, 1f), 0f, 54f, 1f, 2f, 0);
        float roadTop = BridgeStructures.PassUnderTop(roadBox);
        StairSupport.ExternalWalkHit roadHit = (in StairKeepOut.Box b, float ownerUnderside) =>
            ownerUnderside >= roadTop - 1e-3f && StairKeepOut.BodyMeetsWalk(b, roadBox) ? roadTop : float.NaN;

        List<StructurePiece> laid = StairSupport.Lay(Kit, stair, slope, (x, z) => slope(x, z), null, null, null, 2f, roadHit);
        Assert.Contains(laid, p => p.Prefab == "blackmarble_out_1");
        Assert.All(laid, p => Assert.False(StairKeepOut.BodyMeetsWalk(StairKeepOut.BodyOf(p), roadBox),
            $"Support {p.Prefab} at {p.Position} blocked lower road"));

        // Search parity: SupportBoxesOf with hitsWalk returns the clearing cornice boxes, not the blocking plumb wall.
        StairSupport.Walk w = StairSupport.WalkOf(stair[0], Kit)!.Value;
        List<StairKeepOut.Box>? boxes = StairSupport.SupportBoxesOf(Kit, w, slope, slope, b => StairKeepOut.BodyMeetsWalk(b, roadBox));
        Assert.NotNull(boxes);
        Assert.All(boxes!, b => Assert.False(StairKeepOut.BodyMeetsWalk(b, roadBox)));
    }
}
