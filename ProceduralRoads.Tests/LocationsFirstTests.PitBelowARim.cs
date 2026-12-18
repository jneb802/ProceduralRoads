using System;
using System.Collections.Generic;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

public partial class LocationsFirstTests
{
    /// <summary>The mirror of <see cref="SpurToAKnoll"/>: a cave on a pit's floor at 40 out to x 10, the pit's wall climbing 16 m
    /// over 30 m (53 %, over the road's cap) to its rim at 56 at x 40, and past the rim the ground the road comes down to it over:
    /// climbing <see cref="Rise"/> for <see cref="RiseLength"/> m away from the rim, then 0.2. As read at a Dvergr entrance in the
    /// Mistlands (-6016,-2432): its landing 18.4 m under the road's end at the rim, 42.7 m off, the road climbing 4.5 m in its
    /// first 12 m back from its end.</summary>
    private sealed class PitBelowARim : WorldGenerator
    {
        public const float Floor = 40f, FloorEdge = 10f, Rim = 56f, RimAt = 40f, Beyond = 0.2f;
        public float Rise = 0.5f, RiseLength = 20f;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            if (wx <= FloorEdge) return Floor;
            if (wx <= RimAt) return Floor + (Rim - Floor) * (wx - FloorEdge) / (RimAt - FloorEdge);
            float d = wx - RimAt;
            return Rim + Rise * Mathf.Min(d, RiseLength) + Beyond * Mathf.Max(0f, d - RiseLength);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>The frost cave at the origin on the pit's floor, facing the rim.</summary>
    private static PlacedLocation CaveInThePit(PitBelowARim world)
    {
        var record = new PlacedLocationRecord
        {
            Prefab = "MountainCave02", Centre = new Vector2(0f, 0f), Yaw = 90f, Root = PitBelowARim.Floor, RockRadius = 0f,
            Ops = new List<LevelOp>(CaveFloor), X0 = -60, Z0 = -60, W = 121, H = 121,
        };
        Func<float, float, float> grid = PlacedLocationGround.Sampler(record.Ground((x, z) => world.GetHeight(x, z)), record.X0, record.Z0, record.W, record.H);
        Func<float, float, float> ground = (x, z) => grid(x, z) is float h && h < PlacedLocationGround.OffGrid ? h : world.GetHeight(x, z);
        return new PlacedLocation { Record = record, Ground = ground, Shape = PlacedLocationShape.Of(record.Centre, 90f, CaveFloor[0], 0f, null, ground, false, record.Root) };
    }

    /// <summary>The road west from x 140 to the rim (x 40), planned through the one pipeline (PlanFromPath) to the
    /// placed cave, then carried on onto its landing (PlanEntry), its staircases 4 m wide (RoadStairRuns.Width).
    /// <paramref name="planned"/> is shown the road's path as it was planned, before its way in.</summary>
    private (bool entered, RoadNetworkGenerator.RoadPlan planned, RoadStairSpan? span, string why) ToTheRim(PitBelowARim world, PlacedLocation cave,
        Action<List<Vector2>>? planned = null)
    {
        _scope.WithWorld(world);
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        PlacedLocations.Reset();
        PlacedLocations.Ready(cave);
        LocationLevelling.Source = c => c.magnitude < 0.5f ? CaveFloor : null;
        var finder = new RoadPathfinder(world, RoadRules.Plain) { Stairs = false, TerrainVarianceThreshold = 1000f, Meander = 0f };
        SetPathfinder(finder);
        var path = new List<Vector2>();
        for (float x = 140f; x >= PitBelowARim.RimAt; x -= RoadPathfinder.CellSize) path.Add(new Vector2(x, 0f));
        var plan = RoadNetworkGenerator.PlanFromPath(finder, path, path[0], 0f, cave.Centre, 10f, false, true, false, false, 4f, TestRecord.Current);
        Assert.True(plan.Plans != null, "the road to the rim is not planned: " + RoadSpatialGrid.LastRefusal);
        planned?.Invoke(new List<Vector2>(plan.Path));
        bool entered = RoadNetworkGenerator.PlanEntry(cave, false, plan.Path, plan.Plans!, plan.Stairs, plan.Crossings, 4f,
            out RoadSpatialGrid.PlannedPath? road, out RoadStairSpan? span, out string why, TestRecord.Current);
        Assert.True(road == null, "a road onto the landing in the pit, over the cap");
        return (entered, plan, span, why);
    }

    /// <summary>The longest stretch, metres, of the road's last 40 m (its end ramp to the staircase's top) lying more than a
    /// metre under its own ground and the ground a metre out from both its edges (a trench), and its worst point: the mirror of
    /// <see cref="RidgeToTheFoot"/>.</summary>
    private static (float length, Vector2 at, float under) TrenchToTheTop(List<RoadSpatialGrid.PlannedPath> plans, Func<float, float, float> ground)
    {
        RoadSpatialGrid.PlannedPath last = plans[plans.Count - 1];
        float side = RoadConstants.RoadWidth / 2f + 1f;
        (float length, Vector2 at, float under) longest = (0f, default, 0f);
        float run = 0f, worst = 0f, back = 0f;
        Vector2 worstAt = default;
        for (int i = last.Points.Count - 1; i >= 0 && back <= 40f; i--)
        {
            Vector2 p = last.Points[i];
            if (i < last.Points.Count - 1) back += Vector2.Distance(last.Points[i + 1], p);
            Vector2 along = (last.Points[Mathf.Min(i + 1, last.Points.Count - 1)] - last.Points[Mathf.Max(0, i - 1)]).normalized;
            Vector2 across = new(-along.y, along.x);
            Vector2 l = p + across * side, r = p - across * side;
            float h = last.Heights[i];
            float under = Mathf.Min(ground(p.x, p.y) - h, Mathf.Min(ground(l.x, l.y) - h, ground(r.x, r.y) - h));
            if (under <= 1f) { run = 0f; worst = 0f; continue; }
            if (i < last.Points.Count - 1) run += Vector2.Distance(last.Points[i + 1], p);
            if (under > worst) (worst, worstAt) = (under, p);
            if (run > longest.length) longest = (run, worstAt, worst);
        }
        return longest;
    }

    /// <summary>The mirror of <see cref="AStaircaseOntoAPlacedLandingStartsBelowARidgeItsRoadWouldStandOn"/>: a road coming down
    /// to a pit's rim over ground falling 0.5 for 20 m, over its cap. Held to its end at the rim, the road would lie in a cut on the
    /// line falling to it at the cap, a trench to the staircase's top (RoadStairRuns.RidgeToFoot; at the Dvergr entrance at
    /// -6016,-2432, "in a trench, 4.6 m for 25 m"), and every start would be refused by a remedy looking only for fill under a
    /// foot. The staircase's top is moved up the road instead to where its road meets it on its ground (RoadStairRuns.EndOnItsGround,
    /// the top: the landing is under the road's end), the road planned again to its ground there, and the staircase goes down
    /// from there into the pit.</summary>
    [Fact]
    public void AStaircaseIntoAPitBelowItsRoadIsLaidDownFromTheRimItsRoadMeets()
    {
        var world = new PitBelowARim();
        PlacedLocation cave = CaveInThePit(world);
        var (entered, planned, span, why) = ToTheRim(world, cave);

        Assert.True(entered, why);
        Assert.True(span != null, why);
        Assert.True(RoadStairRuns.RidgesToFeet > 0, "no start was refused for a trench to the staircase");
        Assert.Equal(1, RoadStairRuns.FeetStartedLower);
        var trench = TrenchToTheTop(planned.Plans!, cave.Ground);
        Assert.True(trench.length < RoadStairRuns.FootRidgeLength, FormattableString.Invariant(
            $"the road to the staircase's top at {span!.FromPoint} lies under its ground and both sides for {trench.length:F1} m, {trench.under:F1} m at ({trench.at.x:F1}, {trench.at.y:F1})"));
        // Its top up the road from the rim, where the road ends now (the staircase sets off from the ring round it), on the
        // ground the road arrives on, and the staircase down from there onto the landing.
        Vector2 end = planned.Path[planned.Path.Count - 1], top = span!.FromPoint;
        Assert.True(end.x > PitBelowARim.RimAt + RoadNetworkGenerator.EntryCutBacks[RoadNetworkGenerator.EntryCutBacks.Length - 1] / 2f, $"the road ends at {end}");
        Assert.True(Vector2.Distance(end, top) <= RoadConstants.RoadWidth, $"the staircase starts at {top}, the road ends at {end}");
        Assert.True(Mathf.Abs(span.FromHeight - cave.Ground(top.x, top.y)) < RoadStairRuns.LocationFootTolerance, FormattableString.Invariant(
            $"the staircase's top at {span.FromHeight:F1}, its ground {cave.Ground(top.x, top.y):F1}"));
        Assert.True(span.ToHeight < PitBelowARim.Rim - 10f, FormattableString.Invariant($"the staircase goes from {span.FromHeight:F1} to {span.ToHeight:F1}"));
    }

    /// <summary>The mirror of the spur whose crest climbs 0.5 for 40 m (at 2 m no staircase reached its landing; at 4 m one starts
    /// lower down the crest, as <see cref="AStaircaseOntoAPlacedLandingStartsBelowARidgeItsRoadWouldStandOn"/> pins): past the rim the
    /// ground climbs 0.5 away from it for 40 m, over the road's cap, so the road coming down to the rim lies in a cut, its end
    /// short of its ground (ApproachOver past ApproachFill). No staircase is laid from the trench, and none reaches the landing
    /// from further back along the road: the road gets no way onto the landing, and the planner tries its other candidates.</summary>
    [Fact]
    public void NoStaircaseIntoAPitIsLaidFromATrenchItsRoadWouldStandIn()
    {
        var world = new PitBelowARim { RiseLength = 40f };
        PlacedLocation cave = CaveInThePit(world);
        var (entered, _, span, why) = ToTheRim(world, cave);

        Assert.False(entered, $"laid from {span?.FromPoint}");
        Assert.Null(span);
        Assert.Contains(RoadStairRuns.RidgeToFootRefusal + " in a trench", why);
        Assert.Equal(0, RoadStairRuns.FeetStartedLower);
    }

    /// <summary>The pit with the ground past its rim climbing 0.5 for 28 m. The end mover's prediction (the approach,
    /// ApproachUnder/Over, RoadPitches.ClimbToFoot) passed the road's end itself as a staircase's foot, but the road planned
    /// again to its ground there was still built in a trench (3.6 m for 34 m), and the staircase was refused at the point the
    /// mover had moved it to; its top, moved 24 m up the road, laid nothing either: nothing reached the cave. The mover judges a
    /// point with the road as it is built to it (RoadStairRuns.RidgeToFoot of the road planned there, the refusal's own test),
    /// the prediction only the pre-filter: past the end, 16 m up the road, the road built to it meets the staircase on its ground,
    /// and the staircase goes down from there into the pit.</summary>
    [Fact]
    public void AStaircaseIntoAPitIsNotMovedToAnEndItsBuiltRoadIsRefusedAtButOnToOneItIsNot()
    {
        var world = new PitBelowARim { RiseLength = 28f };
        PlacedLocation cave = CaveInThePit(world);
        int oldFoot = -1, count = 0;
        var (entered, planned, span, why) = ToTheRim(world, cave, path =>
        {
            count = path.Count;
            oldFoot = RoadStairRuns.EndOnItsGround(path, false, -1, RoadNetworkGenerator.GroundBeforeRoads(world), RoadNetworkGenerator.PlacedLocationReach,
                RoadStairRuns.StairEndKind.Foot, TestRecord.Current);
        });

        // The prediction alone passes the road's end itself.
        Assert.Equal(count - 1, oldFoot);
        Assert.True(entered, why);
        Assert.True(span != null, why);
        Assert.Equal(1, RoadStairRuns.FeetStartedLower);
        Vector2 end = planned.Path[planned.Path.Count - 1], from = span!.FromPoint;
        Assert.True(end.x > PitBelowARim.RimAt + RoadPathfinder.CellSize, $"the road ends at {end}");
        Assert.True(Vector2.Distance(end, from) <= RoadConstants.RoadWidth, $"the staircase starts at {from}, the road ends at {end}");
        Assert.Null(RoadStairRuns.RidgeToFoot(planned.Plans![planned.Plans.Count - 1].Points, planned.Plans[planned.Plans.Count - 1].Heights, false,
            RoadNetworkGenerator.GroundBeforeRoads(world), TestRecord.Current));
        var trench = TrenchToTheTop(planned.Plans!, cave.Ground);
        Assert.True(trench.length < RoadStairRuns.FootRidgeLength, FormattableString.Invariant(
            $"the road to the staircase at {from} lies under its ground and both sides for {trench.length:F1} m, {trench.under:F1} m at ({trench.at.x:F1}, {trench.at.y:F1})"));
        Assert.True(span.ToHeight < PitBelowARim.Rim - 10f, FormattableString.Invariant($"the staircase goes from {span.FromHeight:F1} to {span.ToHeight:F1}"));
    }
}
