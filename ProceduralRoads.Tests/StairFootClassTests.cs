using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// One classification of a staircase's foot (RoadStairRuns.Lay): a staircase down from a crest another
/// staircase met is finished at its foot onto the road that carries on past it, as any staircase's own foot is (its stairs
/// carried on down toward the road, StairLayout.LowerFoot), its crest kept as it was met; with no road past its foot, it
/// is finished onto nothing. The crest's meet never keeps its foot from being lowered while the span calls the foot its own
/// road's (RoadStairSpan.OwnFoot).
/// </summary>
[Collection("StairLayout")]
public class StairFootClassTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public StairFootClassTests() { RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StairStructures.Reset(); }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        _scope.Dispose();
    }

    /// <summary>A sharp ridge along z (faces of 1.2 up to a crest line at x = 0, 24 m over flats at 40), its east flats falling
    /// away at <see cref="Fall"/> for 20 m from 4 m past the foot of its face: the staircase down from the crest comes down to the
    /// flat by the road, which falls away from its foot further than the road climbs to it, against the face's bank.</summary>
    private sealed class CrestOverAFallingRoadWorld : WorldGenerator
    {
        public float Rise = 16f, Slope = 1.0f, FallFrom = 20f, Fall = 0.45f;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            float h = 40f + Mathf.Clamp(Rise - Mathf.Abs(wx) * Slope, 0f, Rise);
            return wx > FallFrom ? h - Fall * Mathf.Min(wx - FallFrom, 20f) : h;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>The ridge's staircases laid over the road's path through <paramref name="xs"/> (on z = 0), the steps where the
    /// path climbs past 0.5; the span coming down from the crest.</summary>
    private (List<RoadStairSpan> spans, RoadStairSpan down, string said) LayOver(WorldGenerator world, params float[] xs)
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        _scope.WithWorld(world);
        var path = xs.Select(x => new Vector2(x, 0f)).ToList();
        var steps = new List<(Vector2 from, Vector2 to)>();
        for (int i = 1; i < path.Count; i++)
            if (Mathf.Abs(world.GetHeight(path[i].x, 0f) - world.GetHeight(path[i - 1].x, 0f)) / Vector2.Distance(path[i - 1], path[i]) > 0.5f)
                steps.Add((path[i - 1], path[i]));
        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current, out RoadStairRuns.LayRefusal refused);
        Assert.True(spans != null, $"not laid: {refused.Why} at {refused.Stretch}");
        string said = string.Join(" | ", spans!.Select(s => FormattableString.Invariant(
            $"{s.FromIndex}..{s.ToIndex} rev {s.Plan.Reversed} topMet {s.TopMet} lowered {s.Plan.FootLowered} apron {s.Plan.FootApron} noRoad {s.NoRoadAtFoot} foot {s.Plan.Foot}")));
        RoadStairSpan? down = spans.Find(s => s.TopMet && s.Plan.Reversed);
        Assert.True(down != null, "no staircase down from the crest: " + said);
        return (spans, down!, said);
    }

    /// <summary>The fall past the flat at 70 %, steeper than a 4 m flight: no staircase down from the crest holds the foot rule (the foot
    /// rule is always on), so a road past its foot is refused; with no road past it, the staircase is finished onto nothing.
    /// At 55 % a 4 m staircase lays on down the fall
    /// (<see cref="AStaircaseDownFromACrestIsLaidOnDownAFallGentlerThanAFlightToItsRoad"/>).</summary>
    [Fact]
    public void AStaircaseDownFromACrestIsFinishedOntoTheRoadPastItsFootWithItsCrestKept()
    {
        var world = new CrestOverAFallingRoadWorld { Fall = 0.70f };
        // The foot's rule (StairLayout.FootStep, always on) leaves no staircase down this fall to a road past it: the road is
        // refused, not laid with a foot the rule does not hold.
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        _scope.WithWorld(world);
        var along = new[] { -40f, -32f, -24f, -16f, -8f, 0f, 8f, 16f, 24f, 32f, 40f }.Select(x => new Vector2(x, 0f)).ToList();
        var steps = new List<(Vector2 from, Vector2 to)>();
        for (int i = 1; i < along.Count; i++)
            if (Mathf.Abs(world.GetHeight(along[i].x, 0f) - world.GetHeight(along[i - 1].x, 0f)) / Vector2.Distance(along[i - 1], along[i]) > 0.5f)
                steps.Add((along[i - 1], along[i]));
        Assert.Null(RoadStairRuns.Lay(along, steps, new List<RoadCrossing>(), world, TestRecord.Current, out RoadStairRuns.LayRefusal alongRefused));
        Assert.Equal("NotReached", alongRefused.Why.ToString());
        // Where it could not lay rides on the result too (the stretch the road's next search closes to stairs): a stretch of the road.
        Assert.True(alongRefused.Stretch.from >= 0 && alongRefused.Stretch.from < alongRefused.Stretch.to && alongRefused.Stretch.to < along.Count, alongRefused.Stretch.ToString());
        // No road past its foot (the road's path ends there): finished onto nothing, no bank cut.
        var (_, alone, saidAlone) = LayOver(world, -40f, -32f, -24f, -16f, -8f, 0f, 8f, 16f);
        // At 4 m the flight's foot finishes onto the flat directly (no lowering needed), with no bank cut and no road at its foot.
        Assert.Equal(0, alone.Plan.FootLowered);
        Assert.Equal(0, alone.Plan.FootApron);
        Assert.True(alone.NoRoadAtFoot, saidAlone);
        Assert.Null(alone.OwnFoot);
    }

    /// <summary>The fall past the flat at 55 % (climbable by a 4 m flight): the staircase down from the crest is laid on down it to
    /// the road from the foot started lower (RoadStairRuns.StartLower), its foot on the road's ground there with none left to lower,
    /// and its crest kept as it was met.</summary>
    [Fact]
    public void AStaircaseDownFromACrestIsLaidOnDownAFallGentlerThanAFlightToItsRoad()
    {
        var world = new CrestOverAFallingRoadWorld { Rise = 14.4f, Slope = 1.2f, FallFrom = 16f, Fall = 0.55f };
        var (spans, down, said) = LayOver(world, -40f, -32f, -24f, -16f, -8f, 0f, 8f, 16f, 24f, 32f, 40f);
        Assert.True(down.Plan.Foot is Vector3 foot && foot.x > world.FallFrom + 8f, "not laid on down the fall: " + said);
        Vector3 at = down.Plan.Foot!.Value;
        Assert.True(Mathf.Abs(at.y - world.GetHeight(at.x, at.z)) <= StairLayout.PieceRise, "its foot is off the road's ground: " + said);
        Assert.Equal(0, down.Plan.FootLowered);
        Assert.False(down.NoRoadAtFoot, said);
        RoadStairSpan up = spans[spans.IndexOf(down) - 1];
        Func<float, float, float> ground = (x, z) => RoadStairRuns.GroundAt(x, z, world);
        StairRun first = StairRun.FromPlan(up.FromPoint, up.ToPoint, RoadStairRuns.Width, up.Plan, up.Kit);
        StairRun second = StairRun.FromPlan(down.FromPoint, down.ToPoint, RoadStairRuns.Width, down.Plan, down.Kit);
        StairEnds.End top = StairEnds.Read(first, ground, TestRecord.Current, second.Pieces).Single(e => e.Top);
        Assert.True(top.Joined, "the crest is not joined: " + StairEnds.Line(top) + "; " + said);
    }
}
