using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Xunit;
using Valheim.Testing;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>Staircases over ridges, gullies, wide ridge tops, and ridge-valley-ridge chains.</summary>
public class RoadStairRidgeTests : RoadStairTestBase
{
    /// <summary>Over a ridge or through a gully the road climbs one staircase and
    /// descends another (stairs can go downhill too): a
    /// layout climbs from its lower end, so one staircase cannot cross a crest,
    /// and joined into one the road was refused. Where they meet, edge to edge: in the gully the shared floor was laid on
    /// along the stair above the first's foot floor, 22.5 degrees off that floor, sharing no corner with it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARidgeOrAGullyIsTwoStaircases(bool gully)
    {
        // The gully's floor is 28 m wide: a 4 m foot sets off along the floor facing its road and meets it on its ring
        // (RoadEndRing.Allows). On a 24 m floor the 4 m feet would stand on the faces, 4.8 m up, and the one lowered to
        // the floor would set off with its back to its road, so the ring would refuse it (reject, never protect) and the road between
        // the feet, filled 4 m over the floor, would be refused along a ridge (RoadRidges).
        // The ridge's top is 10 m wide: on an 8 m top, with the road's ridge judge on every staircase (a flight standing more
        // than a player proud of a face is a ridge stair), the two climbs would top out lower
        // and the road between them, cut 4.8 m into the crest for 11 m, would be a trench and refused.
        var world = new RidgeWorld { Gully = gully, Flat = gully ? 14f : 5f };
        _scope.WithWorld(world);
        SetPathfinder(new RoadPathfinder(world, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });

        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(80f, 0f), 0f, 4f, TestRecord.Current, gully ? "gully" : "ridge"), RoadSpatialGrid.LastRefusal);

        Assert.Equal(2, StairStructures.Runs.Count);
        // One climbs the west face, one the east; close over the top, the second is
        // laid to meet the first, with floors between.
        Assert.Contains(StairStructures.Runs, r => r.Pieces.Any(p => p.Position.x < -8f) && r.Pieces.All(p => p.Position.x < 1f));
        Assert.Contains(StairStructures.Runs, r => r.Pieces.Any(p => p.Position.x > 8f));
        // Their tops meet, not one inside the other (save floors level with each other, which overlap at a turn).
        var walked0 = StairStructures.Runs[0].Pieces.Where(p => p.Kind != StructurePieceKind.StairSupport).ToList();
        var walked1 = StairStructures.Runs[1].Pieces.Where(p => p.Kind != StructurePieceKind.StairSupport).ToList();
        foreach (var p in walked0)
            Assert.DoesNotContain(walked1, q => Vector2.Distance(new Vector2(p.Position.x, p.Position.z), new Vector2(q.Position.x, q.Position.z)) < RoadStairRuns.StairOverlap
                && Mathf.Abs(p.Position.y - q.Position.y) < 2f
                && !(p.Kind == StructurePieceKind.StairFloor && q.Kind == StructurePieceKind.StairFloor && Mathf.Abs(p.Position.y - q.Position.y) < 0.05f));
        // And every join between them, and within each, edge to edge (FlatRunJoinTests' rule).
        var walked = StairStructures.Runs.SelectMany(r => r.Pieces).Where(p => p.Kind == StructurePieceKind.StairStep || p.Kind == StructurePieceKind.StairFloor)
            .Select(p => new StairPiece { Kind = p.Kind == StructurePieceKind.StairStep ? StairPieceKind.Stair : StairPieceKind.Landing, Prefab = p.Prefab,
                Position = p.Position, YawDegrees = p.YawDegrees }).ToList();
        Assert.Empty(FlatRunJoinTests.JoinFaults(walked, StairStructures.Runs[0].Kit ?? StairKit.Stone));
    }

    /// <summary>Over a ridge, the staircase down from the crest is carried on to the top row of the
    /// one that climbed to it: the two meet edge to edge, with no road laid between them (at 7842,1803 the two stairs
    /// connect via their snap points without a short road section). Measured before: 1.2 m apart, a road piece over both tops.</summary>
    [Fact]
    public void TwoStaircasesOverARidgeMeetEdgeToEdgeWithNoRoadBetween()
    {
        RidgeMeeting();
    }

    private void RidgeMeeting()
    {
        var world = new RidgeWorld { Rise = 16f, Slope = 1.0f };
        _scope.WithWorld(world);
        SetPathfinder(new RoadPathfinder(world, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });

        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(80f, 0f), 0f, 4f, TestRecord.Current, "ridge"));

        Assert.Equal(2, StairStructures.Runs.Count);
        StairRun up = StairStructures.Runs[0], down = StairStructures.Runs[1];
        // The first one's top row: its highest floor row nearest the crest (x = 0), and that row's
        // forward edge toward the crest. The second has a row whose far edge is that same edge.
        float top = up.Pieces.Where(p => p.Kind != StructurePieceKind.StairSupport).Max(p => p.Position.y);
        var topFloors = up.Pieces.Where(p => p.Kind == StructurePieceKind.StairFloor && p.Position.y > top - 0.1f).ToList();
        StructurePiece nearest = topFloors.OrderBy(p => Mathf.Abs(p.Position.x)).First();
        Vector2 forward = StairLayout.Forward(nearest.YawDegrees);
        float alongNearest = Vector2.Dot(new Vector2(nearest.Position.x, nearest.Position.z), forward);
        var row = topFloors.Where(p => Mathf.Abs(Vector2.Dot(new Vector2(p.Position.x, p.Position.z), forward) - alongNearest) < 0.2f).ToList();
        float height = nearest.Position.y + StairKit.Stone.FloorTop;
        Vector2 middle = new(row.Average(p => p.Position.x), row.Average(p => p.Position.z));
        Vector2 edge = middle + forward;
        Assert.True(RoadStairRuns.TopAt(edge, height, up.Pieces, up.Width).HasValue, $"no top row at {edge}");
        Assert.True(RoadStairRuns.TopAt(edge, height, down.Pieces, down.Width).HasValue,
            $"the second's top does not reach {edge}: its floors at {string.Join(" ", down.Pieces.Where(p => p.Kind == StructurePieceKind.StairFloor && p.Position.y > top - 0.1f).Select(p => p.Position.x.ToString("F1")))}");
        // No road over the crest between the two.
        Vector2 dir = forward;
        for (float d = -4f; d <= 4f; d += 1f)
            Assert.False(RoadSpatialGrid.TryGetRoadWithin(edge + dir * d, 1f, out Vector2 at), $"road at {at}, {d} m from the meeting edge");
    }

    /// <summary>A ridge whose flat top is wider than a rest (StairLayout.RestFloors rows) is crossed as staircase, road,
    /// staircase: each staircase laid to its own rim (RoadStairRuns.RoadOverRidgeTops) and the road across the top between
    /// them. Floored across instead, the 20 m top walked 7 rows level and the road was refused (StairLayout.PastARest); over the
    /// 32 m top the second's foot was left on a causeway and the road refused along a ridge. The 14 and 16 m tops of the lower
    /// ridges were met top to top within the rules, a boardwalk across the top 2 m apart at most: the road over the top does
    /// that work (RoadStairRuns.Lay). A top of a rest or less (8 m) is still met top to top
    /// (<see cref="TwoStaircasesOverARidgeMeetEdgeToEdgeWithNoRoadBetween"/>). The 14 m top's faces are 1.2, not 1: at 1 the first
    /// staircase would stop 2 m under the rim (its top at 50.00 m on a 52 m top), so the road across would climb 2 m off its top's start
    /// pad with no room for its level landing (RoadPitches.ClimbToFoot): 0.23 m over the pad 0.4 m away, a step no one walks up
    /// (RoadNetworkGenerator.WalkStep reads the pads, WalkStepPadTests), refused (reject, never protect).
    /// The 20 m top at 1.6 (10, 24, 1.6) is crossed by road too: staircase, road, staircase (unlike
    /// <see cref="AWideRidgeTopWhoseRoadOverCannotBeLaidKeepsItsStaircasesMetOnTheCrest"/>'s top). Searched and laid under the mod's earthwork cap (RoadNetworkGenerator.
    /// DefaultEarthworkCap), as the release lays it: with the natural ground folded, an uncapped search lays cuts and causeways the
    /// ridge judge refuses with no re-route round them (RoadNetworkGenerator.OffRidges runs only under a cap): the 32 m top's first foot
    /// 4.8 m up its face, on a 4 m causeway. The 16 m top of the 12 m ridge at 1.2 (8, 12, 1.2) is no case under the cap: the road
    /// crosses it on earthwork within the cap, no staircase; the 16 m top at 1.6 (8, 12, 1.6) and the 14 m top at 1.2 (7, 12, 1.2) keep
    /// the 12 m ridge's staircases. The 20 m top at 1.2 (10, 24, 1.2) is not a case at 4 m (its 4 m flight stops below the 64 m rim
    /// and the road over is refused along a ridge); (10, 24, 1.6) covers the 20 m top at 24 m rise and (16, 24, 1.2) covers 1.2
    /// faces at 24 m rise.</summary>
    [Theory]
    [InlineData(16f, 12f, 1.2f)]
    [InlineData(7f, 12f, 1.2f)]
    [InlineData(10f, 12f, 1.6f)]
    public void ARidgeWithATopWiderThanARestIsCrossedAsStaircaseRoadStaircase(float flat, float rise, float slope)
    {
        // Deep North: the subject is the wide top's crossing; in the Mountains a cheaper mid-road
        // entry may lose such a road at its commit, which the world arm counts (no destination lost on the test world).
        var world = new RidgeWorld { Flat = flat, Rise = rise, Slope = slope, Biome = Heightmap.Biome.DeepNorth };
        _scope.WithWorld(world);
        RoadRules capped = TestRecord.Current with { EarthworkCap = RoadNetworkGenerator.DefaultEarthworkCap };
        SetPathfinder(new RoadPathfinder(world, capped) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });

        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(80f, 0f), 0f, 4f, capped, "ridge"), RoadSpatialGrid.LastRefusal);

        Assert.Equal(2, StairStructures.Runs.Count);
        // One staircase on each face, neither over the top's middle.
        var walked = StairStructures.Runs.Select(r => r.Pieces.Where(p => p.Kind != StructurePieceKind.StairSupport).ToList()).ToList();
        Assert.Contains(walked, w => w.All(p => p.Position.x < 0f));
        Assert.Contains(walked, w => w.All(p => p.Position.x > 0f));
        // Their tops further apart than a rest: no floors across.
        float gap = walked.Single(w => w.All(p => p.Position.x > 0f)).Min(p => p.Position.x)
            - walked.Single(w => w.All(p => p.Position.x < 0f)).Max(p => p.Position.x);
        Assert.True(gap > StairLayout.RestFloors * StairLayout.PieceRun, $"tops {gap:F1} m apart");
        // And road across the top between them.
        bool road = false;
        for (float z = -60f; z <= 60f && !road; z += 1f) road = RoadSpatialGrid.TryGetRoadWithin(new Vector2(0f, z), 1f, out _);
        Assert.True(road, "no road across the top");
    }

    /// <summary>Two ridges (<paramref name="rise"/> over the flats, faces of <paramref name="slope"/>, each crest a flat top
    /// <paramref name="top"/> wide) with a valley between them, its bottom 8 m wide at x = 0 so a 4 m flight has room to turn in
    /// the valley: up, over, down, up, over and down again.</summary>
    private sealed class RidgeValleyRidgeWorld : WorldGenerator
    {
        private readonly float _rise, _top, _slope;
        public RidgeValleyRidgeWorld(float rise = 20f, float top = 0f, float slope = 1f) { _rise = rise; _top = top; _slope = slope; }
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            float x = Mathf.Abs(wx), crest = 4f + _rise / _slope;
            return x <= crest ? 40f + _slope * Mathf.Max(0f, x - 4f)
                : x <= crest + _top ? 40f + _rise
                : 40f + Mathf.Max(0f, _rise - _slope * (x - crest - _top));
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    private (bool built, string laid, bool stairs, bool bridge, WorldGenerator world) CrossRidgeValleyRidge(float rise, float top = 0f, float slope = 1f)
    {
        RoadNetworkGenerator.Reset();
        var world = new RidgeValleyRidgeWorld(rise, top, slope);
        _scope.WithWorld(world);
        SetPathfinder(new RoadPathfinder(world, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });
        float outer = 4f + 2f * (rise / slope) + top;
        float startX = Mathf.Max(80f, Mathf.CeilToInt((outer + 24f) / 8f) * 8f);
        bool built = RoadNetworkGenerator.GenerateRoad(new Vector2(-startX, 0f), 0f, new Vector2(startX, 0f), 0f, 4f, TestRecord.Current, "chain");
        var road = new List<Vector2>();
        for (float x = -(outer - 8f); x <= outer - 8f; x += 1f) for (float z = -60f; z <= 60f; z += 1f)
            if (RoadSpatialGrid.TryGetRoadWithin(new Vector2(x, z), 0.5f, out Vector2 at)) road.Add(at);
        int joined = RoadStairRuns.RidgesSnapped + RoadStairRuns.RidgesBridged;
        float crest = 4f + rise / slope;
        var valleyBridges = RoadNetworkGenerator.GetRoadCrossings()
            .Where(c => c.ValleyJump && Mathf.Min(c.FromBank.x, c.ToBank.x) < -(crest - 8f) && Mathf.Max(c.FromBank.x, c.ToBank.x) > crest - 8f).ToList();
        string laid = $"built {built} ({RoadSpatialGrid.LastRefusal}), {StairStructures.Runs.Count} staircase(s) {string.Join(" | ", StairStructures.Runs.Select(r => r.From + "->" + r.To))}, ridges snapped {RoadStairRuns.RidgesSnapped}, bridged {RoadStairRuns.RidgesBridged}, refused {RoadStairRuns.CrestStubs}, valleys {RoadStairRuns.ValleysMet}, valley bridges {valleyBridges.Count}, over their own walk {RoadStairRuns.OverItsOwnWalkRefused}, road off the flats at {string.Join(" ", road.Distinct().Take(8))}";
        // Staircases: four, up, down, up, down, both crests joined, and no road anywhere between the outer feet: the two in the valley
        // meet on a shared floor.
        bool stairs = StairStructures.Runs.Count == 4 && joined >= 2 && RoadStairRuns.ValleysMet >= 1 && road.Count == 0;
        // A bridge: rim to rim over the valley, and a staircase up each outer face to it.
        bool bridge = valleyBridges.Count == 1 && StairStructures.Runs.Count == 2;
        return (built, laid, stairs, bridge, world);
    }

    /// <summary>A chain over ridge, valley and ridge (16 m rise, 1:1 faces, 8 m valley bottom): the road is
    /// built across the valley whichever way costs less — either four staircases meeting at each crest and in the valley with no
    /// road between them, or a bridge from rim to rim with a staircase up each outer face — with every staircase clear of its own
    /// walk and every staircase end walkable (no MISS or GAP ends).</summary>
    [Fact]
    public void ARidgeValleyRidgeChainIsCrossedByStaircasesOrABridge()
    {
        var (built, laid, stairs, bridge, world) = CrossRidgeValleyRidge(16f, top: 0f, slope: 1f);
        Assert.True(built, laid);
        Assert.True(stairs || bridge, laid);
        foreach (StairRun r in StairStructures.Runs)
        {
            var plan = new StairPlan { Reached = true };
            plan.Pieces.AddRange(r.Pieces.Select(StairRun.PieceOf));
            Assert.True(StairLayout.OverItsOwnWalk(plan) == null, laid);
        }
        var (endLines, ok, miss, gap, _, unfinished) = StairEnds.AuditAll(_ => StairEnds.GroundOf(world, TestRecord.Current), TestRecord.Current);
        Assert.True(ok > 0 && miss == 0 && gap == 0 && unfinished == 0, laid + "\n" + string.Join("\n", endLines.Where(l => l.verdict != StairEnds.Verdict.Ok).Select(l => l.line)));
    }

    /// <summary>The sharp-crest 20 m chain (valley 20 m deep, 1:1 faces, knife-edge crests, bottom 8 m): every layout the search
    /// finds coils a stone flight back under a turn's filler 2.0 m over its walk, inside the walker's headroom
    /// (RockClearances.Bottom..Top over the walk): refused as over its own walk (RoadStairRuns.Refusal.OverItsOwnWalk), and
    /// nothing is built through it.</summary>
    [Fact]
    public void ARidgeValleyRidgeChainWhoseFlightsCoilUnderTheirOwnTurnsIsRefusedForHeadroom()
    {
        var (built, laid, _, _, _) = CrossRidgeValleyRidge(20f);
        Assert.False(built, laid);
        Assert.Empty(StairStructures.Runs);
        Assert.True(RoadStairRuns.OverItsOwnWalkRefused > 0, laid);
    }
}
