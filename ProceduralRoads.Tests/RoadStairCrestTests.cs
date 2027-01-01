using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Xunit;
using Valheim.Testing;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>Staircases meeting over crests, refusal recovery on wide tops, and crest stub prevention.</summary>
public class RoadStairCrestTests : RoadStairTestBase
{
    /// <summary>A ridge whose 11 m top is wider than a rest, where the road over the top between staircases laid to their rims
    /// cannot be laid (RoadStairRuns.RoadOverRidgeTops, asked by RoadStairRuns.Lay): the two staircases stay met top to top on
    /// the crest, as they were laid within the rules, their level runs together a rest at most (StairEnds.LevelRuns with the
    /// other's pieces, as the road's final check reads staircases met end to end). The boardwalk is kept only where no road
    /// does its work. At 4 m the 2 m kit's 20 m top (10, 24, 1.6) is crossed by road
    /// (<see cref="ARidgeWithATopWiderThanARestIsCrossedAsStaircaseRoadStaircase"/>); this 11 m top, still wider than a rest, is one
    /// whose road over the 4 m staircases cannot lay (keep this rule pinned on a 4 m fixture).</summary>
    [Fact]
    public void AWideRidgeTopWhoseRoadOverCannotBeLaidKeepsItsStaircasesMetOnTheCrest()
    {
        // 11.2 m flat top (avoids the exact 64 - 63.2 = 0.800003 > 0.40 * 2 float rounding cliff at x = +/-6 on Flat = 5.5).
        var world = new RidgeWorld { Flat = 5.6f, Rise = 19.2f, Slope = 1.6f };
        _scope.WithWorld(world);
        SetPathfinder(new RoadPathfinder(world, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });

        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(80f, 0f), 0f, 4f, TestRecord.Current, "ridge"), RoadSpatialGrid.LastRefusal);

        Assert.True(RoadStairRuns.RidgeTopsRoaded > 0, "the road over the top was not asked");
        Assert.Equal(2, StairStructures.Runs.Count);
        StairRun up = StairStructures.Runs[0], down = StairStructures.Runs[1];
        var walked = StairStructures.Runs.Select(r => r.Pieces.Where(p => p.Kind != StructurePieceKind.StairSupport).ToList()).ToList();
        float gap = walked.OrderBy(w => w.Average(p => p.Position.x)).Last().Min(p => p.Position.x)
            - walked.OrderBy(w => w.Average(p => p.Position.x)).First().Max(p => p.Position.x);
        Assert.True(gap <= StairLayout.PieceRun, $"tops {gap:F1} m apart: not met on the crest");
        Func<float, float, float> ground = (x, z) => world.GetHeight(x, z);
        Assert.All(StairEnds.LevelRuns(up, ground, down.Pieces), l => Assert.InRange(l.Rows, 1, StairLayout.RestFloors));
        Assert.All(StairEnds.LevelRuns(down, ground, up.Pieces), l => Assert.InRange(l.Rows, 1, StairLayout.RestFloors));
    }

    /// <summary>Two ridges along z across one road, each a <see cref="RidgeWorld"/> ridge about its own centre: the west one's
    /// 12 m top, 16 m high, whose road over between staircases laid to their rims cannot be laid
    /// (<see cref="AWideRidgeTopWhoseRoadOverCannotBeLaidKeepsItsStaircasesMetOnTheCrest"/>), and the east one's 16 m top, met top
    /// to top within the rules and crossed by road over it when asked
    /// (<see cref="ARidgeWithATopWiderThanARestIsCrossedAsStaircaseRoadStaircase"/>).</summary>
    private sealed class TwoRidgesWorld : WorldGenerator
    {
        public const float West = -80f, East = 80f;
        private static float Bump(float wx, float centre, float flat, float rise, float slope) =>
            Mathf.Clamp(rise - (Mathf.Abs(wx - centre) - flat) * slope, 0f, rise);
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            return 40f + Bump(wx, West, 6f, 16f, 1.6f) + Bump(wx, East, 8f, 12f, 1.6f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>One road over two ridges whose staircases each met top to top on a lay that passed, over tops wider than a rest:
    /// the road over each top is asked on its own (RoadStairRuns.Lay). The west one's cannot be laid, and that pair stays met on
    /// its crest as it was laid; the east one's is laid and kept, its staircases laid to their rims and the road across its top.
    /// The west top is 10 m across on the road's line, wider than a rest, so its road over is asked, and it cannot lay. Laid on the
    /// line the road's search found over the two ridges (a diagonal round their faces), with the stair steps it bought.</summary>
    [Fact]
    public void OneRidgePairWhoseRoadOverCannotBeLaidLeavesTheOtherPairsRoadOverItsTop()
    {
        var world = new TwoRidgesWorld();
        _scope.WithWorld(world);
        float[] xz = { -160, 0, -152, -8, -144, -24, -136, -40, -128, -56, -120, -72, -112, -88, -104, -104, -88, -112, -72, -120,
            -56, -112, -40, -104, -24, -96, -8, -88, 8, -80, 24, -72, 40, -64, 48, -56, 56, -48, 64, -40, 80, -32, 96, -24, 112, -16,
            128, -8, 136, -8, 144, -8, 160, 0 };
        var path = new List<Vector2>();
        for (int i = 0; i < xz.Length; i += 2) path.Add(new Vector2(xz[i], xz[i + 1]));
        // Up and down each ridge's faces.
        var steps = new[] { 7, 9, 19, 20 }.Select(i => (path[i], path[i + 1])).ToList();
        // Both tops are wider than a rest, so the road over each is asked: the west one's first, then the east one's.
        Func<Vector2, float> ground = p => world.GetHeight(p.x, p.y);
        Assert.True(RoadStairRuns.TopWiderThanARest(path, (7, 8), (9, 10), ground), "the west top is within a rest");
        Assert.True(RoadStairRuns.TopWiderThanARest(path, (19, 20), (20, 21), ground), "the east top is within a rest");
        int asked = RoadStairRuns.RidgeTopsRoaded;

        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current, out RoadStairRuns.LayRefusal refused);

        string laid = spans == null ? $"not laid ({refused.Why})" : string.Join(" | ", spans.Select(s => FormattableString.Invariant(
            $"{s.FromIndex}..{s.ToIndex} {s.FromPoint}->{s.ToPoint}")));
        Assert.True(spans != null && spans.Count == 4, laid);
        Assert.Equal(2, RoadStairRuns.RidgeTopsRoaded - asked);
        var walked = spans!.Select(s => s.Plan.Pieces.Where(p => p.Walked).ToList()).ToList();
        // Actual 2D gap between the two staircases' closest walked pieces (a road crossing the east ridge on a slant
        // narrows its X projection while keeping > RestFloors * PieceRun of road between the two tops).
        float Gap(int a) => walked[a].Min(u => walked[a + 1].Min(d => Vector2.Distance(new Vector2(u.Position.x, u.Position.z), new Vector2(d.Position.x, d.Position.z))));
        Assert.True(Gap(0) <= StairLayout.PieceRun, $"the west tops {Gap(0):F1} m apart: not met on the crest: {laid}");
        Assert.True(Gap(2) > StairLayout.RestFloors * StairLayout.PieceRun, $"the east tops {Gap(2):F1} m apart: floored across: {laid}");
        // The road across the east top: the east pair's ends are the road's, not each other's.
        Assert.False(spans[2].TopMet, laid);
        Assert.True(Vector2.Distance(spans[2].ToPoint, spans[3].FromPoint) > StairLayout.RestFloors * StairLayout.PieceRun, laid);
    }

    /// <summary>A sharp ridge along z: faces of 1.2 up to a crest line at x = 0, 24 m over the flats either side.</summary>
    private sealed class SharpRidgeWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            // A 4 m crest (one 4 m staircase wide, within a rest) so 4 m staircases meet top to top on it.
            return 40f + Mathf.Clamp(16.8f - Mathf.Max(0f, Mathf.Abs(wx) - 2f) * 1.2f, 0f, 16.8f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>Over a sharp ridge the two staircases meet top to top: the first's top stair, a floor across, the second's
    /// top stair, with no road on the crest (at 3377,6425 the two should snap together, with no road spur at
    /// the top). Laid on the line the road's search found over the ridge (a diagonal across it), with the stair steps it bought.</summary>
    [Fact]
    public void TwoStaircasesOverASharpRidgeMeetTopToTopWithNoRoadOnTheCrest()
    {
        var world = new SharpRidgeWorld();
        _scope.WithWorld(world);
        float[] xz = { -80, 0, -72, 0, -64, 0, -56, 0, -40, -8, -24, -16, -8, -24, 0, -24, 16, -32, 32, -24, 48, -16, 64, -8, 80, 0 };
        var path = new List<Vector2>();
        for (int i = 0; i < xz.Length; i += 2) path.Add(new Vector2(xz[i], xz[i + 1]));
        // Up the west face, over the crest and down the east face.
        var steps = new[] { 5, 6, 7 }.Select(i => (path[i], path[i + 1])).ToList();

        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current, out RoadStairRuns.LayRefusal refused);

        string laid = spans == null ? $"not laid ({refused.Why})" : string.Join(" | ", spans.Select(s => FormattableString.Invariant(
            $"{s.FromIndex}..{s.ToIndex} {s.FromPoint}->{s.ToPoint} {s.FromHeight:F2}->{s.ToHeight:F2}")));
        Assert.True(spans != null && spans.Count == 2, laid);
        // No road on the crest: the first's top is the second's start.
        Assert.True(spans![0].TopMet && Vector2.Distance(spans[0].ToPoint, spans[1].FromPoint) < 0.05f, laid);
        // The second searched down from the far edge of a 2x2 on from the first's top stair (a ridge has at least one 2x2 between the up and down stairs).
        Assert.True(RoadStairRuns.RidgesSnapped >= 1, $"not snapped ({RoadStairRuns.RidgesBridged} bridged): {laid}");
        var runs = spans.Select(s => StairRun.FromPlan(s.FromPoint, s.ToPoint, RoadStairRuns.Width, s.Plan, s.Kit)).ToList();
        // The two tops at one height, joined: the second's highest floors reach the first's top stair's edge.
        float top = runs[0].Pieces.Where(p => p.Kind == StructurePieceKind.StairStep).Max(p => p.Position.y);
        Assert.True(runs[1].Pieces.Exists(p => p.Kind == StructurePieceKind.StairStep && Mathf.Abs(p.Position.y - top) < 0.05f), laid);
        // A 2x2 at the crest, level with the first's top stair: carried on from the first (CarryTopTo), or snapped off as the
        // second's (SnapOffCrest) where the first's top set off from its road's ring leaves no room to carry it.
        float crest = top + StairLayout.PieceRise;
        Assert.Contains(runs.SelectMany(r => r.Pieces), p => p.Kind == StructurePieceKind.StairFloor && Mathf.Abs(p.Position.y + StairKit.Stone.FloorTop - crest) < 0.05f);
    }

    /// <summary>The sharp ridge with its east flats half a metre higher: two staircases laid each up from its own foot end
    /// half a metre apart in height at the crest.</summary>
    private sealed class OffsetRidgeWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            return wx < 0f ? 40f + Mathf.Clamp(24f + wx * 1.2f, 0f, 24f) : 40.5f + Mathf.Clamp(23.5f - wx * 1.2f, 0f, 23.5f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>Over a ridge, two tops that could not be joined (the second laid from its own foot, their heights apart)
    /// leave no stub of road between them on the crest (at 6678,2440, about 2-3 m; short sections of road between two stairs
    /// are not allowed): one staircase over both, or none.</summary>
    [Fact]
    public void TwoTopsOverARidgeLeaveNoStubOfRoadBetweenThem()
    {
        string Lay(out bool built)
        {
            RoadNetworkGenerator.Reset();
            var world = new OffsetRidgeWorld();
            _scope.WithWorld(world);
            SetPathfinder(new RoadPathfinder(world, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });
            built = RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(80f, 0f), 0f, 4f, TestRecord.Current, "ridge");
            var crestRoad = new List<Vector2>();
            for (float x = -12f; x <= 12f; x += 1f) for (float z = -30f; z <= 30f; z += 1f)
                if (world.GetHeight(x, z) > 58f && RoadSpatialGrid.TryGetRoadWithin(new Vector2(x, z), 0.5f, out Vector2 at)) crestRoad.Add(at);
            return $"built {built}, {StairStructures.Runs.Count} staircase(s), {RoadStairRuns.CrestStubs} stub(s), road on the crest at {string.Join(" ", crestRoad.Distinct().Take(6))}";
        }
        string after = Lay(out bool builtAfter);
        // What is built keeps no road on the crest: a stub met on an attempt is refused (CrestStubs counts the attempts).
        Assert.True(!builtAfter || after.EndsWith("road on the crest at ") || StairStructures.Runs.Count == 1, "a stub kept: " + after);
    }

    /// <summary>A sharp ridge along z: faces of 0.8 from flats at 40 up to a crest line at x = 0, 24.3 m over them: a staircase
    /// laid up from a foot at 40 ends a whole number of rises up, 0.3 m off the ground at the crest. Faces of 0.8, which a flight hugs: on 0.9 faces the flight down would stand
    /// more than a player proud of the face for 10 m, a ridge stair the road's ridge judge refuses, and the pair would not be laid.</summary>
    private sealed class OffRiseCrestWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            return 40f + Mathf.Clamp(16.3f - Mathf.Abs(wx) * 0.8f, 0f, 16.3f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>Over a crest whose ground stands off the rise from the first staircase's top, the two still meet there: the
    /// third of a rise between that top and the ground at the crest is no steep road between two staircases going the same
    /// way (merged into one, which cannot cross a crest, crest and pit pairs were lost at 26 places over six worlds: a 0.3-0.5 m
    /// step over the 0.3-1.7 m from the first's end).</summary>
    [Fact]
    public void TwoStaircasesMeetOverACrestOffTheRiseFromTheFirstsTop()
    {
        var world = new OffRiseCrestWorld();
        _scope.WithWorld(world);
        var path = new List<Vector2>();
        for (float x = -48f; x <= 48.01f; x += 8f) path.Add(new Vector2(x, 0f));
        var steps = new List<(Vector2 from, Vector2 to)>();
        for (int i = 1; i < path.Count; i++)
            if (Mathf.Abs(world.GetHeight(path[i].x, 0f) - world.GetHeight(path[i - 1].x, 0f)) / 8f > 0.5f) steps.Add((path[i - 1], path[i]));
        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current);
        string laid = spans == null ? "not laid" : string.Join(" | ", spans.Select(s => FormattableString.Invariant(
            $"{s.FromIndex}..{s.ToIndex} {s.FromHeight:F2}->{s.ToHeight:F2}")));
        Assert.True(spans != null && spans.Count == 2, laid);
        // Up one side and down the other, met with no road between.
        Assert.True(Vector2.Distance(spans![0].ToPoint, spans[1].FromPoint) < 0.05f, laid);
    }
}
