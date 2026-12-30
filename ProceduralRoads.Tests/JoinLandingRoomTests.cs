using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;
using Xunit.Abstractions;
namespace ProceduralRoads.Tests;

/// <summary>The join search offers a junction only where the road has room for its junction landing before the stretch it
/// shares with the road it meets (RoadPathfinder.ArrivesLevel, RoadSpatialGrid.RoomToLandBefore), as the planner lays it
/// (RoadPitches.AcceptLanding).</summary>
[Collection("RoadStatics")]
public class JoinLandingRoomTests : System.IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly ITestOutputHelper _output;
    public JoinLandingRoomTests(ITestOutputHelper output) { _output = output; RoadSpatialGrid.Clear(); }
    public void Dispose() { RoadSpatialGrid.Clear(); _scope.Dispose(); }

    /// <summary>A plane climbing 20 % along z; water past 200 m.</summary>
    private sealed class Slope : WorldGenerator
    {
        public float BermTo = float.NegativeInfinity;
        public override float GetHeight(float x, float z) => Mathf.Abs(x) > 200f || Mathf.Abs(z) > 200f ? 0f
            : 60f + 0.2f * z + (x > 4f && x < 12f && z < BermTo ? 8f : 0f);
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 7;
    }

    /// <summary>A trunk up the 20 % plane along z = x * 0: its points 1 m apart at the ground's height.</summary>
    private static void Trunk()
    {
        var road = new List<Vector2>(); var heights = new List<float>();
        for (int z = -150; z <= 150; z++) { road.Add(new Vector2(0f, z)); heights.Add(60f + 0.2f * z); }
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(road, heights, 4f, 300f, false));
        RoadSpatialGrid.FinalizeRoadNetwork();
    }

    /// <summary>On the 20 % trunk a way in converging at a shallow angle has its landing beside the trunk, held up its climb:
    /// no room. A square way in lands level on the plane's contour.</summary>
    [Fact]
    public void AShallowMergeOntoASteepTrunkHasNoRoomToLandAndASquareOneHas()
    {
        {
            _scope.WithWorld(new Slope());
            Trunk();
            // From the junction outward: along the trunk's side, 3 m off it, then away.
            Assert.False(RoadSpatialGrid.RoomToLandBefore(new List<Vector2> { new(0f, 0f), new(3f, -8f), new(6f, -16f), new(10f, -24f) }, 4f, RoadRules.Default));
            Assert.True(RoadSpatialGrid.RoomToLandBefore(new List<Vector2> { new(0f, 0f), new(8f, 0f), new(16f, 0f), new(24f, 0f) }, 4f, RoadRules.Default));
        }
    }

    /// <summary>The production join (RoadPathfinder.FindPathToNetwork, then the planner on the road it found): a road from
    /// behind an 8 m berm beside a 20 % trunk (x 4..12, up to z = -20). The cheapest junction, straight over the berm onto the
    /// trunk at a slant, has no room for its landing where it leaves the trunk and is not offered (the planner refused the
    /// road to it as held to the trunk over the grade cap); the search goes round the berm's end and arrives square, and the
    /// road planned on it is built.</summary>
    [Fact]
    public void AJoinOntoASteepTrunkIsOfferedOnlyWhereItCanLand()
    {
        var rules = RoadRules.Default;   // the mod's defaults
        {
            var world = new Slope { BermTo = -20f };
            _scope.WithWorld(world);
            RoadSpatialGrid.Clear();
            Trunk();
            var from = new Vector2(16f, -56f);
            // The slanting way in over the berm, junction outward: no room.
            Assert.False(RoadSpatialGrid.RoomToLandBefore(new List<Vector2> { new(0f, -64f), new(8f, -60f), from }, 4f, RoadRules.Default));
            var finder = new RoadPathfinder(world, RoadRules.Default with { Sway = 0f }) { Stairs = false, TerrainVarianceThreshold = 1000f, Meander = 0f };
            var path = finder.FindPathToNetwork(from, RoadPathfinder.CellSize, () => RoadNetworkGenerator.Reached(from, null, RoadRules.Default));
            Assert.NotNull(path);
            _output.WriteLine("path: " + string.Join(" ", path!.Select(p => $"({p.x:F1},{p.y:F1})")));
            var way = new List<Vector2>(path); way.Reverse();
            Assert.True(RoadSpatialGrid.RoomToLandBefore(way, 4f, RoadRules.Default), "the junction offered has no room to land");
            Assert.True(path[path.Count - 1].y >= -20f, $"it joins at {path[path.Count - 1]}, beside the berm");
            var plan = RoadSpatialGrid.PlanRoadPath(path, 4f, world, rules);
            Assert.True(plan != null, $"the road to it is refused: {RoadSpatialGrid.LastRefusal}");
        }
    }

    /// <summary>A road up the 20 % plane that ends loose at the middle of the world.</summary>
    private static void EndsAtTheMiddle(System.Func<int, float> height)
    {
        RoadSpatialGrid.Clear();
        var road = new List<Vector2>(); var heights = new List<float>();
        for (int z = -60; z <= 0; z++) { road.Add(new Vector2(0f, z)); heights.Add(height(z)); }
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(road, heights, 4f, 60f, false));
        RoadSpatialGrid.FinalizeRoadNetwork();
    }

    private static readonly RoadRules s_generated = RoadRules.Default with { Sway = 0f };

    /// <summary>The climb of a road planned along these points over its first six metres, or its last, a metre of road.</summary>
    private static float FirstClimb(RoadRules rules, bool fromEnd, params Vector2[] way)
    {
        if (fromEnd) System.Array.Reverse(way);
        var plan = RoadSpatialGrid.PlanRoadPath(way.ToList(), 4f, new Slope(), rules);
        Assert.True(plan != null, RoadSpatialGrid.LastRefusal);
        int n = plan!.Heights.Count, at = 1;
        while (Vector2.Distance(plan.Points[fromEnd ? n - 1 - at : at], new Vector2(0f, 0f)) < 6f) at++;
        return (plan.Heights[fromEnd ? n - 1 - at : at] - plan.Heights[fromEnd ? n - 1 : 0]) / 6f;
    }

    /// <summary>A road laid by hand that goes on from another's loose end runs on at its slope, whichever end it is planned from. A generated road there, one
    /// that joins the other's side and one that turns back as a switchback start level.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARoadOnFromALooseEndRunsOnAtItsSlope(bool fromEnd)
    {
        _scope.WithWorld(new Slope());
        EndsAtTheMiddle(z => 60f + 0.2f * z);
        RoadRules byHand = s_generated.OfAManualRoad();
        Vector2 o = new(0f, 0f);
        Assert.InRange(FirstClimb(byHand, fromEnd, o, new(0f, 30f), new(0f, 60f)), 0.15f, 0.25f);
        Assert.InRange(FirstClimb(byHand, fromEnd, o, new(20f, 20f), new(40f, 40f)), 0.1f, 0.2f);
        // A level stretch has no room beside the climb that ends there.
        Assert.Null(RoadSpatialGrid.PlanRoadPath(new List<Vector2> { o, new(0f, 30f), new(0f, 60f) }, 4f, new Slope(), s_generated));
        Assert.InRange(FirstClimb(s_generated, fromEnd, o, new(30f, 5f), new(60f, 10f)), 0f, 0.07f);
        var pts = new List<Vector2> { o, new(-10f, -20f), new(-20f, -40f) };
        Assert.False(RoadSpatialGrid.GoesOn(pts, atStart: true, byHand, out _));
        // Another road past the end: it is loose no more.
        var on = new List<Vector2>(); for (int z = 1; z <= 20; z++) on.Add(new Vector2(0f, z));
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(on, on.Select(p => 60f + 0.2f * p.y).ToList(), 4f, 20f, false));
        RoadSpatialGrid.FinalizeRoadNetwork();
        Assert.False(RoadSpatialGrid.GoesOn(new List<Vector2> { o, new(20f, 0f) }, atStart: true, byHand, out _));
    }

    /// <summary>The climb through the joint rests as one road's does: the metres climbed without a rest before it count for the first rest after it.</summary>
    [Theory]
    [InlineData(5, false)]
    [InlineData(20, false)]
    [InlineData(24, false)]
    [InlineData(5, true)]
    [InlineData(20, true)]
    [InlineData(24, true)]
    public void TheClimbThroughAJointRestsAsOneRoads(int climbed, bool fromEnd)
    {
        _scope.WithWorld(new Slope());
        EndsAtTheMiddle(z => 60f + (z > -climbed ? 0.2f * z : z > -climbed - 6 ? -0.2f * climbed : -0.2f * climbed + 0.2f * (z + climbed + 6)));
        RoadRules rules = s_generated.OfAManualRoad();
        var way = new List<Vector2> { new(0f, 0f), new(0f, 40f), new(0f, 80f) };
        Assert.True(RoadSpatialGrid.GoesOn(way, atStart: true, rules, out float before));
        Assert.InRange(before, climbed - 2f, climbed + 2f);
        if (fromEnd) way.Reverse();
        var plan = RoadSpatialGrid.PlanRoadPath(way, 4f, new Slope(), rules);
        Assert.True(plan != null, RoadSpatialGrid.LastRefusal);
        float after = RoadPitches.Unrested(plan!.Points, plan.Heights, fromStart: !fromEnd);
        _output.WriteLine($"{before} then {after}");
        Assert.True(before + after <= rules.EaseEveryMax + rules.EaseMax + rules.EaseEveryMin / 2f, $"{before} then {after}");
        Assert.True(RoadGrade.SteepestStep(plan.Points, plan.Heights) <= RoadGrade.Configured + 1e-3f);
    }

    /// <summary>A client knows neither the structures nor the locations a road goes on to: which ends are loose the server tells it, and both then say the
    /// same of a road that goes on from there.</summary>
    [Theory]
    [InlineData("loose")]
    [InlineData("bridge")]
    [InlineData("location")]
    public void ASurveyKnowsTheLooseEndsTheServerDoes(string end)
    {
        _scope.WithWorld(new Slope());
        var crossings = (List<RoadCrossing>)typeof(RoadNetworkGenerator).GetField("m_roadCrossings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        RoadRules rules = s_generated.OfAManualRoad();
        try
        {
            EndsAtTheMiddle(z => 60f + 0.2f * z);
            var road = new List<Vector2>(); for (int z = -60; z <= 0; z++) road.Add(new Vector2(0f, z));
            RoadSpatialGrid.RecordLaid(new[] { new RoadSpatialGrid.PlannedPath(road, road.Select(p => 60f + 0.2f * p.y).ToList(), 4f, 60f, false) });
            if (end == "bridge") crossings.Add(new RoadCrossing { FromBank = new Vector2(0f, 1f), ToBank = new Vector2(0f, 20f), Width = 4f, WaterLevel = 60f });
            if (end == "location") RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 6f), 6f) });
            var way = new List<Vector2> { new(0f, 0f), new(20f, 20f), new(40f, 40f) };
            bool server = RoadSpatialGrid.GoesOn(way, atStart: true, rules, out _);
            Assert.Equal(end == "loose", server);
            PlayerRoadSnapshot sent = PlayerRoadSnapshot.Deserialize(PlayerRoadSnapshot.Build(PlayerRoadSettings.Default, 1, "island", true, false, new Vector2(0f, 20f), 200f,
                RoadLocationProtection.FootprintsNear(default, 100f), crossings, new List<StairRun>(), new List<SnapshotSpan>(), new List<Vector2s>(), new List<AnonymousWardCircle>()).Serialize());
            Assert.Equal(sent.LooseEnds, RoadSpatialGrid.LooseEndsNear(new Vector2(0f, 20f), 100f, 10));
            Assert.Empty(RoadSpatialGrid.LooseEndsNear(new Vector2(0f, 300f), 100f, 10));
            if (end == "location")
            {
                // Asked before the locations were known, no answer stands for later.
                RoadLocationProtection.Reset();
                System.Func<IEnumerable<RoadLocationProtection.Footprint>?>? source = RoadLocationProtection.Source;
                RoadLocationProtection.Source = () => null;
                try { Assert.Empty(RoadSpatialGrid.LooseEndsNear(new Vector2(0f, 20f), 50f, 10)); }
                finally { RoadLocationProtection.Source = source; }
                RoadLocationProtection.Set(System.Array.Empty<RoadLocationProtection.Footprint>());
                Assert.Single(RoadSpatialGrid.LooseEndsNear(new Vector2(0f, 20f), 50f, 10));
                RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 6f), 6f) });
                Assert.Empty(RoadSpatialGrid.LooseEndsNear(new Vector2(0f, 20f), 50f, 10));
            }
            // The client: the same roads and nothing else.
            crossings.Clear();
            RoadLocationProtection.Reset();
            using (RoadSpatialGrid.UseLooseEnds(sent.LooseEnds)) Assert.Equal(server, RoadSpatialGrid.GoesOn(way, atStart: true, rules, out _));
        }
        finally { crossings.Clear(); RoadLocationProtection.Reset(); }
    }
}
