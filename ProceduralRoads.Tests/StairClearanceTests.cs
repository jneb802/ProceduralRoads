using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// A staircase clears only its walking box: its walk's width, from just over its walking
/// surface to a player's headroom over it (StairLayout.AddClearance). Rock a support or handrail stands in stays, a rock over a
/// tread goes, its clear areas leave a rock the rock clearing takes to that box, and its cuts never lower the ground under a
/// walk below just under it (a hollow under a flight beside its supporting wall).
/// </summary>
public class StairClearanceTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    private sealed class FlightWorld : SyntheticWorld
    {
        public override float GetHeight(float x, float z) => Ground(x, z);
    }

    private sealed class FlatWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => Flat;
    }

    private const float Flat = 30f;

    public StairClearanceTests()
    {
        StairStructures.Reset();
        StructurePlans.Reset();
        RoadSpatialGrid.Clear();
        RoadClearAreaManager.ClearCache();
    }

    public void Dispose()
    {
        StairStructures.Reset();
        StructurePlans.Reset();
        RoadSpatialGrid.Clear();
        RoadClearAreaManager.ClearCache();
        // The ground a settled staircase held goes with it.
        StructureGround.Rebuild();
        _scope.Dispose();
    }

    /// <summary>A slope a flight climbs, with a 3 m dip it crosses on supports.</summary>
    private static float Ground(float x, float z) => 0.5f * z - (z > 10f && z < 16f ? 3f : 0f);

    /// <summary>Whether a point stands inside a clearance box (its own frame turned by its yaw, local +z along the walk).</summary>
    private static bool Inside(StairClearance box, Vector3 p)
    {
        Vector3 d = p - box.Centre;
        var flat = new Vector2(d.x, d.z);
        return Mathf.Abs(Vector2.Dot(flat, StairLayout.Right(box.YawDegrees))) <= box.Half.x
            && Mathf.Abs(Vector2.Dot(flat, StairLayout.Forward(box.YawDegrees))) <= box.Half.z
            && Mathf.Abs(d.y) <= box.Half.y;
    }

    /// <summary>A walked piece's walk <paramref name="along"/> its footprint from its back edge, on its middle line (a stair's
    /// rising line there, a floor's top).</summary>
    private static Vector3 WalkAt(StructurePiece p, float along)
    {
        var (back, heading, _, _, height) = StairLayout.Footprint(StairRun.PieceOf(p));
        Vector2 at = back + StairLayout.Forward(heading) * along;
        bool stair = p.Kind == StructurePieceKind.StairStep;
        return new Vector3(at.x, height + (stair ? StairLayout.PieceRise * along / StairLayout.PieceRun : 0f), at.y);
    }

    [Fact]
    public void ARockItsSupportsStandInStaysAndARockOverATreadIsCleared()
    {
        _scope.WithWorld(new FlightWorld());
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 40), Ground);
        Assert.True(plan.Reached, plan.Reason);
        var run = StairRun.FromPlan(new Vector2(0, 0), new Vector2(0, 40), 2f, plan);
        StairStructures.Add(run);
        List<StructurePiece> laid = StairStructures.PiecesOf(run, WorldGenerator.instance!);
        List<StructurePiece> supports = laid.Where(p => p.Kind == StructurePieceKind.StairSupport).ToList();
        Assert.NotEmpty(supports);

        // Every support's origin, and the rock it stands in reaching up into the piece over it to just under its walk (the
        // piece's own body), is outside every box: kept.
        foreach (StructurePiece support in supports)
            Assert.DoesNotContain(run.Clearances, box => Inside(box, support.Position));
        // The sunk step under the foot is buried on purpose, its own walk a rise under the first step's: left out.
        List<StairClearance> boxes = run.Clearances.Skip(plan.SunkClearances).ToList();
        var up = new Vector3(0f, 1f, 0f);
        foreach (StructurePiece walked in run.Pieces.Skip(plan.SunkPieces).Where(p => p.Kind != StructurePieceKind.StairSupport))
        {
            // Just under the walk at the low end of each stretch (a stair's box starts over its stretch's lowest walk): kept.
            // (A stair's own boxes: at a turn a piece overlapping it is walked over it.)
            bool stair = walked.Kind == StructurePieceKind.StairStep;
            var (_, _, _, depth, _) = StairLayout.Footprint(StairRun.PieceOf(walked));
            int stretches = stair ? StairLayout.ClearanceStretches : 1;
            List<StairClearance> own = stair ? boxes.Where(box => Over(walked, new Vector2(box.Centre.x, box.Centre.z), box.YawDegrees)).ToList() : boxes;
            if (stair) Assert.Equal(stretches, own.Count);
            for (int i = 0; i < stretches; i++)
            {
                Vector3 under = WalkAt(walked, depth * i / stretches + RoadRockPolicy.ClearanceLift) - up * (StairLayout.CutBelowSurface / 3f);
                Assert.False(own.Any(box => Inside(box, under)), $"{walked.Kind} {walked.Prefab} at {walked.Position}: under its walk {under} in a box");
            }
            // A rock over its tread (three quarters along: inside a stretch), anywhere from just over the walk to a player's
            // height over it: cleared.
            Vector3 walk = WalkAt(walked, depth * 0.75f);
            foreach (float over in new[] { 2f * RoadRockPolicy.ClearanceLift, RoadRockPolicy.PlayerHeight / 2f, RoadRockPolicy.PlayerHeight })
                Assert.Contains(run.Clearances, box => Inside(box, walk + up * over));
        }
    }

    /// <summary>No ground anywhere: a road point is skipped, as where no terrain collider answers.</summary>
    private static bool NoGround(Vector3 at, out float height) { height = 0f; return false; }

    /// <summary>
    /// What the rock clearing takes round a staircase is its walking box and nothing over it: rock is fractured only for the
    /// walk's width and a player's height over it. The probe and the carve both read
    /// RockClearances, the one owner: there a staircase's boxes are the run's own stored walking boxes, the walk's width
    /// across and a player's headroom over the walk, each its own roof, so the carve takes no chunk hanging over the walk
    /// above that headroom (such chunks were a quarter of the chunks carved along a long mountain staircase); so is a
    /// road's. A stair's stretch is its corridor and its tread layer (RockClearances.AddBox), a level stretch its box as
    /// stored. A 4 m row's lanes are one row box (StairStructures.RowsOf): one walker's corridor (RoadRockPolicy.MinOpening)
    /// centred on the row, its tread layer and a level stretch the row's whole width.
    /// </summary>
    [Fact]
    public void TheRockClearingTakesOnlyAStaircasesWalkingBoxAndNothingOverIt()
    {
        _scope.WithWorld(new FlightWorld());
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 40), Ground);
        Assert.True(plan.Reached, plan.Reason);
        var run = StairRun.FromPlan(new Vector2(0, 0), new Vector2(0, 40), RoadStairRuns.Width, plan);
        StairStructures.Add(run);

        List<RockClearance> boxes = RockClearances.Near(new Vector3(0f, 0f, 20f), 40f, NoGround, out _);
        // A 4 m row's lanes are read as one row box (StairStructures.RowsOf): one walker's corridor through its middle.
        List<StairClearance> rows = StairStructures.RowsOf(run.Clearances, run.Width, new Vector2(0f, 20f), 1000f).ToList();
        Assert.True(rows.Count < run.Clearances.Count, $"{rows.Count} rows of {run.Clearances.Count} lane boxes");
        int rising = rows.Count(Rises);
        // Every row of this 4 m flight rises (its layout lays no level stretch here); a level one is read as stored (below).
        Assert.True(rising > 0);
        Assert.Equal(rows.Count + rising, boxes.Count);
        float corridor = RoadRockPolicy.MinOpening;
        foreach (StairClearance stored in rows)
        {
            List<RockClearance> mine = boxes.Where(b => Mathf.Abs(b.Centre.x - stored.Centre.x) < 1e-4f && Mathf.Abs(b.Centre.z - stored.Centre.z) < 1e-4f
                && Mathf.Abs(b.Centre.y - b.Half.y - (stored.Centre.y - stored.Half.y)) < 1e-3f
                && Mathf.Abs(b.Turn.eulerAngles.y - Quaternion.Euler(0f, stored.YawDegrees, 0f).eulerAngles.y) < 1e-3f).ToList();
            foreach (RockClearance box in mine)
            {
                Assert.False(box.WholeOnly);
                Assert.Equal(stored.Half.z, box.Half.z, 4);
            }
            float storedTop = stored.Centre.y + stored.Half.y;
            if (!Rises(stored))
            {
                // A level stretch: its box as stored, a player's headroom over its walk.
                RockClearance box = Assert.Single(mine);
                Assert.Equal(stored.Half, box.Half);
                Assert.Equal(RoadStairRuns.Width, 2f * box.Half.x, 3);
                Assert.Equal(RoadRockPolicy.ClearanceLift + RoadRockPolicy.ClearanceHeight, box.Top - box.Surface, 3);
                continue;
            }
            // A stair's: its corridor, the box's full height, and its tread layer, the walk's width to StepUp over its
            // highest walk.
            Assert.Equal(2, mine.Count);
            RockClearance inner = Assert.Single(mine, b => Mathf.Abs(2f * b.Half.x - corridor) < 1e-3f);
            RockClearance tread = Assert.Single(mine, b => Mathf.Abs(2f * b.Half.x - RoadStairRuns.Width) < 1e-3f);
            Assert.Equal(storedTop, inner.Top, 3);
            Assert.Equal(StairLayout.HighestWalk(stored.Centre, stored.Half, stored.Surface) + StairLayout.StepUp, tread.Top, 3);
        }

        // A road's clearance is a player's height over the road, its own roof too.
        var point = new RoadSpatialGrid.RoadPoint(new Vector2(0f, -10f), RoadConstants.RoadWidth, Flat);
        RockClearance road = RockClearances.Road(point, Flat, new List<RoadSpatialGrid.RoadPoint> { point }, RoadRockPolicy.ClearanceHeight,
            wholeOnly: false, keepsLocationRocks: false);
        Assert.Equal(RockClearances.Top(Flat), road.Top, 3);
        Assert.Equal(Flat + RoadRockPolicy.ClearanceLift + RoadRockPolicy.ClearanceHeight, road.Top, 3);
    }

    /// <summary>A stair's walking box is a road's (RockClearances.Bottom to Top, a lift over the walk and a player's headroom
    /// over that: 2.1 m over it, not 2.0), pinned over walks at zero, under
    /// and over the sea, large and NaN.</summary>
    [Theory]
    [InlineData(0f, 0.1f, 2.1f)]
    [InlineData(1.9f, 2f, 4f)]
    [InlineData(30f, 30.1f, 32.1f)]
    [InlineData(-30.5f, -30.4f, -28.4f)]
    [InlineData(1234.567f, 1234.667f, 1236.667f)]
    [InlineData(float.NaN, float.NaN, float.NaN)]
    public void AStairBoxIsARoadBox(float walk, float bottom, float boxTop)
    {
        Assert.Equal(bottom, RockClearances.Bottom(walk), 3);
        Assert.Equal(boxTop, StairLayout.BoxTop(walk), 3);
        // Exact floats, as the game stores them: the lift added once (one rounding), the headroom added to that (a second).
        float exactBottom = walk + 0.1f;
        float exactTop = exactBottom + 2f;
        Assert.Equal(exactBottom, RockClearances.Bottom(walk));
        Assert.Equal(exactTop, StairLayout.BoxTop(walk));
        Assert.Equal(RockClearances.Top(walk), StairLayout.BoxTop(walk));
    }

    /// <summary>A stair stretch's walking box saved by a build before the headroom became the road's (its top 2.0 m over the
    /// highest walk, not 2.1) reads back the same highest walk as one laid now: read from the bottom and surface, which every
    /// build stored the same way, never from the top.</summary>
    [Fact]
    public void AStairBoxSavedBeforeTheRoadsHeadroomReadsAsLaid()
    {
        float lowest = 10f, highest = 10.25f, surface = 10.125f;
        float bottom = lowest + RoadRockPolicy.ClearanceLift;
        foreach (float top in new[] { highest + 2.0f, StairLayout.BoxTop(highest) })
        {
            var box = new StairClearance(new Vector3(0f, (bottom + top) / 2f, 0f), new Vector3(1f, (top - bottom) / 2f, 0.25f), 0f, surface);
            Assert.Equal(highest, StairLayout.HighestWalk(box.Centre, box.Half, box.Surface), 3);
        }
    }

    /// <summary>Whether a stored walking box is a stair's stretch: its top stands a player's headroom over a walk higher than
    /// its middle one.</summary>
    private static bool Rises(StairClearance box) => StairLayout.HighestWalk(box.Centre, box.Half, box.Surface) > box.Surface + 0.01f;

    /// <summary>Whether a box centred at <paramref name="centre"/>, turned to <paramref name="yaw"/>, is one of a walked piece's
    /// own: standing over its footprint, turned to its heading.</summary>
    private static bool Over(StructurePiece p, Vector2 centre, float yaw)
    {
        var (back, heading, across, depth, _) = StairLayout.Footprint(StairRun.PieceOf(p));
        Vector2 d = centre - (back + StairLayout.Forward(heading) * (depth / 2f));
        return Mathf.Abs(Vector2.Dot(d, StairLayout.Forward(heading))) < depth / 2f && Mathf.Abs(Vector2.Dot(d, StairLayout.Right(heading))) < across / 2f
            && Mathf.Abs(((yaw - heading) % 360f + 540f) % 360f - 180f) < 0.5f;
    }

    /// <summary>Whether a stored (or row) walking box stands over <paramref name="p"/> in plan.</summary>
    private static bool Covers(StairClearance box, Vector2 p)
    {
        Vector2 d = p - new Vector2(box.Centre.x, box.Centre.z);
        return Mathf.Abs(Vector2.Dot(d, StairLayout.Right(box.YawDegrees))) <= box.Half.x + 1e-3f
            && Mathf.Abs(Vector2.Dot(d, StairLayout.Forward(box.YawDegrees))) <= box.Half.z + 1e-3f;
    }

    /// <summary>Whether a point stands inside a rock clearance (its own frame, turned by <see cref="RockClearance.Turn"/>).</summary>
    private static bool Inside(RockClearance box, Vector3 p)
    {
        Vector3 d = Quaternion.Inverse(box.Turn) * (p - box.Centre);
        return Mathf.Abs(d.x) <= box.Half.x + 1e-4f && Mathf.Abs(d.y) <= box.Half.y + 1e-4f && Mathf.Abs(d.z) <= box.Half.z + 1e-4f;
    }

    /// <summary>
    /// Nothing the rock clearing leaves obstructs a stair's walk, and what only clips its edge stays: over every stair's
    /// tread the walker's corridor (the way, RoadRockPolicy.MinOpening, clipped to the walk,
    /// so the whole capsule and its margin fit) is in a box from just over the walk to a player's headroom
    /// (RoadRockPolicy.ClearanceHeight) over it, so no chunk is left there; a point at the walk's edge, outside the corridor,
    /// is in the tread layer up to StairLayout.StepUp over it, and over that in none of the stair's own boxes, so a chunk
    /// only there stays. And the boxes hug the treads: none reaches more than a stretch's rise under the walk, nor more than a
    /// stretch's rise over its headroom.
    /// </summary>
    [Fact]
    public void NoRockIsLeftInAStairsWalkAndRockOnlyAtItsEdgeStays()
    {
        _scope.WithWorld(new FlightWorld());
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 40), Ground);
        Assert.True(plan.Reached, plan.Reason);
        var run = StairRun.FromPlan(new Vector2(0, 0), new Vector2(0, 40), RoadStairRuns.Width, plan);
        StairStructures.Add(run);
        List<RockClearance> boxes = RockClearances.Near(new Vector3(0f, 0f, 20f), 40f, NoGround, out _);

        float rise = StairLayout.PieceRise / StairLayout.ClearanceStretches;
        // One walker's corridor centred on each row (StairStructures.RowsOf), not each lane's own.
        float corridor = RoadRockPolicy.MinOpening / 2f;
        float way = RoadRockPolicy.MinOpening / 2f;
        // The corridor is the way, clipped to the walk: a capsule's whole body and its margin fit in it.
        Assert.Equal(Mathf.Min(RoadStairRuns.Width / 2f, way), corridor, 4);
        Assert.True(2f * corridor >= RoadRockPolicy.MinOpening - 1e-4f, "the capsule and its margin fit in the corridor");
        float edge = (corridor + RoadStairRuns.Width / 2f) / 2f;
        Assert.True(edge > way, "the edge band lies outside the way the carve already left");
        var up = new Vector3(0f, 1f, 0f);
        int stairs = 0;
        foreach (StructurePiece walked in run.Pieces.Skip(plan.SunkPieces).Where(p => p.Kind == StructurePieceKind.StairStep))
        {
            stairs++;
            var (back, heading, _, depth, _) = StairLayout.Footprint(StairRun.PieceOf(walked));
            Vector2 r2 = StairLayout.Right(heading);
            var right = new Vector3(r2.x, 0f, r2.y);
            Vector2 c2 = back + StairLayout.Forward(heading) * (depth / 2f);
            // Its row's middle, across from its lane's (a 4 m row's lanes are one row box, StairStructures.RowsOf).
            StairClearance row = StairStructures.RowsOf(run.Clearances, run.Width, c2, StairLayout.PieceRun).First(b => Covers(b, c2));
            float mid = Vector2.Dot(new Vector2(row.Centre.x, row.Centre.z) - c2, r2);
            // The stair's own boxes: those standing over its row.
            float baseHeight = StairLayout.Footprint(StairRun.PieceOf(walked)).height;
            List<RockClearance> own = boxes.Where(b => Over(walked, new Vector2(b.Centre.x, b.Centre.z) - r2 * mid, b.Turn.eulerAngles.y)
                && b.Centre.y - b.Half.y > baseHeight).ToList();
            Assert.Equal(2 * StairLayout.ClearanceStretches, own.Count);
            for (float along = 0.05f; along < depth; along += 0.1f)
            {
                Vector3 walk = WalkAt(walked, along) + right * mid;
                foreach (float side in new[] { -corridor + 0.01f, 0f, corridor - 0.01f })
                    for (float over = 2f * RoadRockPolicy.ClearanceLift; over <= RoadRockPolicy.ClearanceHeight + 1e-4f; over += 0.1f)
                        Assert.True(boxes.Any(b => Inside(b, walk + right * side + up * over)),
                            $"stair at {walked.Position}: {over:F2} m over its walk {along:F2} m along, {side:F2} m aside, in no box");
                // Outside the corridor, at the walk's edge, up to StepUp: the tread layer.
                foreach (float side in new[] { -edge, edge })
                    for (float over = 2f * RoadRockPolicy.ClearanceLift; over <= StairLayout.StepUp + 1e-4f; over += 0.05f)
                        Assert.True(boxes.Any(b => Inside(b, walk + right * side + up * over)),
                            $"stair at {walked.Position}: {over:F2} m over its walk {along:F2} m along, {side:F2} m aside, in no box");
                // At the walk's edge, over StepUp past the stretch's rise: in none of its own boxes.
                foreach (float side in new[] { -edge, edge })
                    foreach (float over in new[] { StairLayout.StepUp + rise + 0.05f, RoadRockPolicy.PlayerHeight / 2f, RoadRockPolicy.PlayerHeight })
                        Assert.False(own.Any(b => Inside(b, walk + right * side + up * over)),
                            $"stair at {walked.Position}: its edge {side:F2} m aside, {over:F2} m over its walk, in a box");
                // Hugging the treads: nothing more than a stretch's rise under the walk, nor over its headroom.
                Assert.False(own.Any(b => Inside(b, walk - up * (rise + 0.01f))), $"stair at {walked.Position}: under its walk {along:F2} m along");
                Assert.False(own.Any(b => Inside(b, walk + up * (RoadRockPolicy.ClearanceLift + RoadRockPolicy.ClearanceHeight + rise + 0.01f))),
                    $"stair at {walked.Position}: over its headroom {along:F2} m along");
            }
        }
        Assert.True(stairs > 4);
    }

    [Fact]
    public void AStaircasesClearAreaLeavesARockTheClearingTakesToItsWalkingBox()
    {
        var at = new Vector3(5f, 0f, 5f);
        // The game's none, a road's far away, then the staircase's over the point.
        var areas = new List<ZoneSystem.ClearArea>
        {
            new(new Vector3(100f, 0f, 100f), 2f),
            new(at, StairLayout.PieceRun * 0.75f),
        };
        Assert.True(RoadRockPolicy.ClearingTakes("rock4_coast"));
        int rock = "rock4_coast".GetStableHashCode(), tree = "Beech1".GetStableHashCode();
        Assert.False(VegetationClearing.InsideClearArea(new VegetationClearing.ZoneAreas(areas, 0, 1), at, rock));
        // Vegetation stays out of it.
        Assert.True(VegetationClearing.InsideClearArea(new VegetationClearing.ZoneAreas(areas, 0, 1), at, tree));

        // The server's clearing of a zone generated before the staircase: the same.
        var vegetation = new HashSet<int> { rock, tree };
        var p = new Vector2(at.x, at.z);
        var stair = new VegetationClearing.ZoneAreas(new List<ZoneSystem.ClearArea> { new(at, StairLayout.PieceRun * 0.75f) }, 0, 0);
        bool Removed(int prefab) => VegetationClearing.ShouldRemove(prefab, p, false, vegetation, stair,
            new List<VegetationClearing.Footprint>(), new List<VegetationClearing.Footprint>());
        Assert.False(Removed(rock));
        Assert.True(Removed(tree));
    }

    // ---- The ground: a cut lowers it only down to just under a walk (StairStructures.CutFloor). ----

    private static readonly Vector2s Zone = new(0, 0);

    private void FlatNetwork()
    {
        _scope.WithWorld(new FlatWorld());
        // A road far from the staircases: an append needs a network to append to.
        RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(300f, 300f), new(340f, 300f) }, 4f, WorldGenerator.instance, RoadRules.Plain);
        RoadSpatialGrid.FinalizeRoadNetwork();
    }

    /// <summary>A one-piece run walking +z with its back edge's middle at <paramref name="back"/>, walked at
    /// <paramref name="walk"/> there (a floor's top, a stair's low edge).</summary>
    private static StairRun OnePiece(Vector2 back, float walk, bool stair)
    {
        var run = new StairRun { From = back, To = back + new Vector2(0f, StairLayout.PieceRun), Width = StairLayout.PieceRun };
        Vector2 centre = back + new Vector2(0f, StairLayout.PieceRun / 2f);
        run.Pieces.Add(stair
            ? new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = StairKit.Stone.Stair, Position = new Vector3(centre.x, walk, centre.y), YawDegrees = 180f }
            : new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = StairKit.Stone.Floor, Position = new Vector3(centre.x, walk - StairKit.Stone.FloorTop, centre.y) });
        StairStructures.Add(run);
        return run;
    }

    /// <summary>The cut points StairLayout.AddCuts lays under a buried piece walking +z from <paramref name="back"/>: rows every
    /// CutSpacing along, CutSpacing apart across, each CutBelowSurface under the walk at the row.</summary>
    private static List<Vector3> CutsUnder(Vector2 back, float walk, bool stair)
    {
        var cuts = new List<Vector3>();
        for (float along = StairLayout.CutSpacing / 2f; along < StairLayout.PieceRun; along += StairLayout.CutSpacing)
            for (float side = -StairLayout.PieceRun / 2f + StairLayout.CutSpacing / 2f; side < StairLayout.PieceRun / 2f; side += StairLayout.CutSpacing)
                cuts.Add(new Vector3(back.x + side, walk + (stair ? StairLayout.PieceRise * along / StairLayout.PieceRun : 0f) - StairLayout.CutBelowSurface, back.y + along));
        return cuts;
    }

    private static Func<int, int, float> Written()
    {
        Heightmap hm = Heightmap.CreateForZone(Zone);
        TerrainComp tc = hm.m_terrainComp!;
        RoadTerrainModifier.ApplyRoadTerrainModsWithContext(Zone, RoadSpatialGrid.GetRoadPointsInZone(Zone), hm, tc);
        int grid = tc.m_width + 1;
        return (x, z) => Flat + tc.m_levelDelta[(z + tc.m_width / 2) * grid + x + tc.m_width / 2];
    }

    /// <summary>A buried floor's cut and its batter stop short of the raised floor beside it, a flight up, and do
    /// not dig the ground its supports stand in out to a hollow: the ground under the higher walk stays; the buried one is
    /// still uncovered.</summary>
    [Fact]
    public void ACutBesideAHigherFlightLeavesTheGroundUnderItsWalk()
    {
        FlatNetwork();
        float lowWalk = Flat - 1f, highWalk = Flat + StairLayout.PieceRise / 2f;
        var low = new Vector2(0f, 0f);
        // Beside it, a piece's width and a metre over: within the cut's reach and batter.
        var high = new Vector2(StairLayout.PieceRun + 1f, 0f);
        OnePiece(low, lowWalk, stair: false);
        OnePiece(high, highWalk, stair: false);
        RoadSpatialGrid.CommitAppendCuts(CutsUnder(low, lowWalk, stair: false), StairLayout.CutRadius * 2f, RoadSpatialGrid.RoadNetworkVersion);
        // The batter does reach under the higher floor: without the floor the ground there went lower than the natural.
        float batterAtHigh = lowWalk - StairLayout.CutBelowSurface + (high.x - StairLayout.PieceRun / 2f - (StairLayout.PieceRun / 2f - StairLayout.CutSpacing / 2f) - StairLayout.CutRadius) * RoadTerrainModifier.CutBatterSlope;
        Assert.True(batterAtHigh < Flat, $"the batter reaches {batterAtHigh:F2} under the higher floor");

        Func<int, int, float> ground = Written();
        for (int x = Mathf.CeilToInt(high.x - StairLayout.PieceRun / 2f); x <= Mathf.FloorToInt(high.x + StairLayout.PieceRun / 2f); x++)
            for (int z = 0; z <= (int)StairLayout.PieceRun; z++)
                Assert.Equal(Flat, ground(x, z), 3);
        for (int x = -1; x <= 1; x++)
            for (int z = 0; z <= (int)StairLayout.PieceRun; z++)
                Assert.Equal(lowWalk - StairLayout.CutBelowSurface, ground(x, z), 3);
    }

    /// <summary>A staircase taken out of the network (StairStructures.Forget) leaves the floor under every other walk as it was
    /// without it, where they overlapped and beside it, and none where only it stood.</summary>
    [Fact]
    public void AStaircaseForgottenLeavesTheOthersCutFloorsAsTheyWereWithoutIt()
    {
        FlatNetwork();
        OnePiece(new Vector2(0f, 0f), Flat, stair: false);
        OnePiece(new Vector2(3f, 3f), Flat + 1f, stair: true);
        float[] Floors()
        {
            var floors = new List<float>();
            for (int x = -12; x <= 12; x++)
                for (int z = -12; z <= 12; z++)
                    floors.Add(StairStructures.CutFloor(new Vector2(x, z)));
            return floors.ToArray();
        }
        float[] before = Floors();
        StairRun over = OnePiece(new Vector2(1f, 1f), Flat - 1f, stair: false), aside = OnePiece(new Vector2(-6f, -6f), Flat, stair: true);
        Assert.NotEqual(before, Floors());
        StairStructures.Forget(new[] { over, aside });
        Assert.Equal(before, Floors());
    }

    /// <summary>A buried stair's lower rows do not dig under its own higher treads deeper than its walk needs: the ground
    /// under it follows the walk up, just under it, and still uncovers it.</summary>
    [Fact]
    public void AStairsCutFollowsItsWalkUpAndNeverDigsUnderIt()
    {
        FlatNetwork();
        var back = new Vector2(0f, 0f);
        float walk = Flat - 1f;
        OnePiece(back, walk, stair: true);
        RoadSpatialGrid.CommitAppendCuts(CutsUnder(back, walk, stair: true), StairLayout.CutRadius * 2f, RoadSpatialGrid.RoadNetworkVersion);

        Func<int, int, float> ground = Written();
        for (int x = -1; x <= 1; x++)
            for (int z = 0; z <= (int)StairLayout.PieceRun; z++)
            {
                float line = walk + StairLayout.PieceRise * z / StairLayout.PieceRun;
                float g = ground(x, z);
                Assert.True(g >= line - StairLayout.CutBelowSurface - 1e-3f, $"({x}, {z}): the ground {g:F2} is dug under the walk {line:F2}");
                Assert.True(g <= line + StairLayout.CoverTolerance, $"({x}, {z}): the ground {g:F2} covers the walk {line:F2}");
            }
    }

    /// <summary>A floor off the whole-metre grid (as staircases lie) with a cut dug just past its corner: the terrain under the
    /// floor's corner is the mesh between the vertices around it, three of them outside the floor. Held only inside, the cut
    /// would take those three down and the ground under the corner with them: a step under the top floor's pad (as at
    /// (1824.5,-6942.5) on a test world: pad 70.10, the dug point beside it 69.87, 0.23 m; at (830.5,4335.5) on another, 0.72 m).
    /// Every vertex whose cell touches a walked piece is held just under its walk; a vertex whose cells do not is still dug.</summary>
    [Fact]
    public void ACutPastAFloorsCornerNeverDragsTheGroundUnderTheFloorDown()
    {
        FlatNetwork();
        float walk = Flat - 1f, deep = Flat - 3f;
        var back = new Vector2(0.5f, 0.5f);
        OnePiece(back, walk, stair: false);
        RoadSpatialGrid.CommitAppendCuts(new List<Vector3> { new(2.5f, deep, 0f) }, StairLayout.CutRadius * 2f, RoadSpatialGrid.RoadNetworkVersion);

        Func<int, int, float> ground = Written();
        foreach (var (x, z) in new[] { (1, 0), (2, 0), (2, 1), (1, 1) })
            Assert.True(ground(x, z) >= walk - StairLayout.CutBelowSurface - 1e-3f, $"({x}, {z}): the ground {ground(x, z):F2} is dug under the floor's corner, walk {walk:F2}");
        Assert.True(ground(3, 0) < walk - StairLayout.CutBelowSurface - 0.5f, $"(3, 0): the cut past the floor's cells digs, {ground(3, 0):F2}");
    }

    /// <summary>A vertex's cells (the square a metre to each side of it) against a 2 m piece walking +z from its back middle at
    /// the origin, -1..1 across and 0..2 along: overlapping holds it, touching only at an edge or a corner does not, and a
    /// turned piece reads the same.</summary>
    [Theory]
    [InlineData(1.5f, -0.5f, true)]
    [InlineData(1.9f, 2.9f, true)]
    [InlineData(2f, 1f, false)]
    [InlineData(0f, 3f, false)]
    [InlineData(0f, -1f, false)]
    public void AVertexIsHeldWhenOneOfItsCellsOverlapsAPiece(float x, float z, bool touches)
    {
        Assert.Equal(touches, StairStructures.CellTouches(new Vector2(x, z), new Vector2(0f, 1f), new Vector2(1f, 0f), 2f, 2f));
        // The same piece turned a quarter, walking +x: its right is -z.
        Assert.Equal(touches, StairStructures.CellTouches(new Vector2(z, -x), new Vector2(1f, 0f), new Vector2(0f, -1f), 2f, 2f));
    }

    // ---- vegetation in a staircase's walk (its stored walking boxes, laid or buried) ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARunThatLaysNothingClearsNeitherVegetationNorRock(bool withheld)
    {
        _scope.WithWorld(new FlightWorld()).WithZoneSystem();
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 40), Ground);
        Assert.True(plan.Reached, plan.Reason);
        var run = StairRun.FromPlan(new Vector2(0, 0), new Vector2(0, 40), RoadStairRuns.Width, plan);
        var dresser = StairStructures.Dresser;
        try
        {
            // An empty dressing is the support refusal / unknown-ground response. A nonempty one can still be withheld.
            StairStructures.Dresser = (r, _) => ReferenceEquals(r, run) && !withheld ? new List<StructurePiece>() : new(r.Pieces);
            if (withheld)
            {
                NetworkCutoff.SnapshotWorld(new[] { ZoneSystem.GetZone(run.Pieces[0].Position) });
                NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing); NetworkCutoff.UseNewNetwork();
            }
            StairStructures.Add(run);
            // A different, built staircase in the same zone must not make the refused run clear its boxes.
            OnePiece(new Vector2(20f, 0f), 0f, stair: false);
            StairClearance box = run.Clearances[0];
            Vector2s zone = ZoneSystem.GetZone(box.Centre);
            Assert.DoesNotContain(StructurePlans.BuildablePlanFor(zone) ?? new(), p => p.Position.Equals(run.Pieces[0].Position));
            Assert.Empty(StructurePlans.WalksNear(zone));
            Assert.Empty(StructurePlans.ClearancesNear(box.Centre, 0f));
            var at = new Vector2(box.Centre.x, box.Centre.z);
            Assert.NotEqual(VegetationClearing.Lying.Remove,
                Judged("Beech1", at, new VegetationClearing.Body(box.Centre.y, box.Centre.y + 10f)));
        }
        finally { StairStructures.Dresser = dresser; NetworkCutoff.Forget(); }
    }

    /// <summary>What generation (RoadClearAreaManager.OnRoad) and the server bake (VegetationClearing.Decide) make of one piece of
    /// vegetation at <paramref name="at"/>, from the clear areas and road centres both build for the zone
    /// (RoadClearAreaManager.AddRoadAreas, GetOrCreateRoadCentres): the same verdict, asserted, returned.</summary>
    private static VegetationClearing.Lying Judged(string prefab, Vector2 at, VegetationClearing.Body? body, float yaw = 0f)
    {
        Vector2s zone = ZoneSystem.GetZone(new Vector3(at.x, 0f, at.y));
        var areas = RoadClearAreaManager.AddRoadAreas(zone, new List<ZoneSystem.ClearArea>());
        var road = RoadClearAreaManager.GetOrCreateRoadCentres(zone);
        float turned = yaw;
        bool generation = RoadClearAreaManager.OnRoad(areas, road, new Vector3(at.x, 0f, at.y), prefab, 1f, ref turned, body: body);
        int hash = prefab.GetStableHashCode();
        VegetationClearing.Lying bake = VegetationClearing.Decide(hash, at, false, new HashSet<int> { hash }, areas,
            new List<VegetationClearing.Footprint>(), new List<VegetationClearing.Footprint>(), road, 1f, yaw, out _, body: body);
        Assert.Equal(generation, bake == VegetationClearing.Lying.Remove);
        return bake;
    }

    /// <summary>
    /// A flight left out as buried in the ground over it (StairStructures.Settle, BuriedPieces.Drop) is still walked: its
    /// stored walking boxes are its walk (StairStructures.AddWalksNear), read as road centres by the grown-tree and lying
    /// rules (VegetationClearing.CentresOf) from its walking surface up to the headroom over it. A grown tree standing on its
    /// walk and a fallen log lying across it are taken, by generation and the bake alike.
    /// </summary>
    [Fact]
    public void ABuriedFlightsWalkClearsTheTreesAndLogsInItsWay()
    {
        _scope.WithWorld(new FlightWorld());
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 40), Ground);
        Assert.True(plan.Reached, plan.Reason);
        var run = StairRun.FromPlan(new Vector2(0, 0), new Vector2(0, 40), RoadStairRuns.Width, plan);
        // The finished ground a metre and a half over the slope: walked pieces wholly in it, left out.
        Func<int, int, float> buried = (x, z) => Ground(x, z) + 1.5f;
        int walked = run.Pieces.Count(p => p.Kind != StructurePieceKind.StairSupport);
        StairStructures.Settle(run, buried);
        List<StructurePiece> left = run.Pieces.Where(p => p.Kind != StructurePieceKind.StairSupport).ToList();
        Assert.True(left.Count < walked, "no walked piece left out as buried");
        StairStructures.Add(run);

        // A stretch of the walk with no walked piece left within its clear area's reach: its piece was left out.
        StairClearance box = run.Clearances.First(b => left.All(p =>
            Vector2.Distance(new Vector2(p.Position.x, p.Position.z), new Vector2(b.Centre.x, b.Centre.z)) > 2f * StairLayout.PieceRun));
        var at = new Vector2(box.Centre.x, box.Centre.z);
        Assert.NotEmpty(StructurePlans.BuildablePlanFor(ZoneSystem.GetZone(left[0].Position))!);
        // Its clearance is its row's (StairStructures.RowsOf: a 4 m row's lanes are one row box), standing over it.
        Assert.Contains(StructurePlans.ClearancesNear(box.Centre, 0f), c => Mathf.Abs(Mathf.DeltaAngle(c.YawDegrees, box.YawDegrees)) < 0.5f
            && Covers(new StairClearance(c.Centre, c.Half, c.YawDegrees, c.Surface), at));
        float ground = BuriedPieces.MeshHeight(at.x, at.y, buried);
        Assert.True(ground > StairLayout.HighestWalk(box.Centre, box.Half, box.Surface), "the walk is under the ground");
        // A tree rooted in the ground over the walk, reaching up through the walker's headroom.
        Assert.Equal(VegetationClearing.Lying.Remove, Judged("Beech1", at, new VegetationClearing.Body(ground - 0.5f, ground + 10f)));
        // A fallen fir lying across the flight (its length across the walk), its origin off it.
        var side = at + StairLayout.Right(box.YawDegrees) * 2.5f;
        Assert.NotEqual(VegetationClearing.Lying.Clear, Judged("FirTree_oldLog", side, null, box.YawDegrees + 90f));
    }

    /// <summary>
    /// A laid flight's walk is read so too: a grown tree whose origin stands past the flight's clear-area square (a step's
    /// 1.5 m each way round its middle, StairStructures.AddClearAreas) but whose trunk reaches over its walk is taken, as it is
    /// beside a road: a staircase's walk is not its clear areas only.
    /// </summary>
    [Fact]
    public void ATreeWhoseTrunkReachesALaidFlightsWalkIsTaken()
    {
        _scope.WithWorld(new FlightWorld());
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 40), Ground);
        Assert.True(plan.Reached, plan.Reason);
        var run = StairRun.FromPlan(new Vector2(0, 0), new Vector2(0, 40), RoadStairRuns.Width, plan);
        StairStructures.Add(run);
        VegetationClearing.IsGrownTree("Beech1", out float trunk);
        bool any = false;
        foreach (StructurePiece step in StairStructures.PiecesOf(run, WorldGenerator.instance!).Where(p => p.Kind == StructurePieceKind.StairStep))
        {
            var (back, heading, across, depth, height) = StairLayout.Footprint(StairRun.PieceOf(step));
            Vector2 middle = back + StairLayout.Forward(heading) * (depth / 2f);
            // Beside the step, the trunk's reach short of its edge: over the walk.
            Vector2 at = middle + StairLayout.Right(heading) * (across / 2f + trunk - 0.1f);
            Vector2s zone = ZoneSystem.GetZone(new Vector3(at.x, 0f, at.y));
            var areas = RoadClearAreaManager.AddRoadAreas(zone, new List<ZoneSystem.ClearArea>());
            if (VegetationClearing.InsideClearArea(areas, new Vector3(at.x, 0f, at.y), "Beech1".GetStableHashCode())) continue;
            any = true;
            float g = Ground(at.x, at.y);
            Assert.Equal(VegetationClearing.Lying.Remove, Judged("Beech1", at, new VegetationClearing.Body(g - 0.5f, g + 10f)));
        }
        Assert.True(any, "no step with its side past its clear area");
    }
}
