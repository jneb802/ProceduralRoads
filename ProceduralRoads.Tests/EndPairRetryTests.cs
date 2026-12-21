using System;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A pair's choice is a preference, not a rule: where the road planner refuses a road with
/// a structure's two ends met as their pair chose (StructureEnds.Pair: ends not met alike pay StructureEnds.OneSidedPrice), the
/// road is planned again with the pair's next combination in price order, and the next, until one plans or none is left
/// (StructureEnds.PairRanks, RoadNetworkGenerator.PlanCandidate), and the crossing is kept where one plans.
/// A bridge over a 14 m channel (bed at 28.5 m, within MaxBridgePierHeight), its deck at 46 m. West of it the bank stands at the deck for a metre and an
/// apron (StructureEnds.ApronLength), so the near end is flush, then 1.5 m over it on a shelf 13 m long, and then climbs west at
/// <see cref="Bank.Grade"/> for 40 m; east of it the bank is a metre under the deck, the far end low, a step down. Walled beside
/// the road (300 %). Alone, the near end takes a step up for looks (the road arriving off the shelf over its deck) and the far
/// end its step down; as a pair, one up and one down are not alike, so both are met by a step down (the near end's for looks),
/// the road cut down off the shelf to the near foot. The rests are made tighter (6 m every 8 m), as in
/// StructureEndLastResortTests, so on the 30 % climb that road is too steep for its rests, and on the 24 % one it is not.
/// </summary>
[Collection("RoadStatics")]
public sealed class EndPairRetryTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new ValheimWorldScope().WithNetwork(server: true);
    private readonly IDisposable _grade = GradeCap.At(0.35f);

    private sealed class Bank : WorldGenerator
    {
        public float Grade;
        public override float GetHeight(float x, float z)
        {
            if (Mathf.Abs(x) > 400f || Mathf.Abs(z) > 400f) return 0f;
            float wall = 3f * Mathf.Max(0f, Mathf.Abs(z) - 10f);
            if (Mathf.Abs(x) < 7f) return 28.5f;
            if (x >= 7f) return 45f + wall;
            if (x > -8f - StructureEnds.ApronLength) return 46f + wall;
            return 47.5f + Grade * Mathf.Clamp(-28f - x, 0f, 40f) + wall;
        }
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = Mathf.Abs(x) < 7f ? 1f : 0f; width = 14f; }
        public override int GetSeed() => 80;
    }

    public EndPairRetryTests()
    {
        RoadNetworkGenerator.Reset();
        RoadPitches.ResetCounters();
        RoadNetworkGenerator.ConfigureFinders(f => { f.Stairs = false; f.Viaducts = false; f.TerrainVarianceThreshold = 1000f; f.Meander = 0f; });
    }

    public void Dispose()
    {
        RoadNetworkGenerator.ConfigureFinders(null);
        RoadNetworkGenerator.Reset();
        RoadPitches.ResetCounters();
        _grade.Dispose();
        _scope.Dispose();
    }

    /// <summary>The road from the plateau west of the bridge to the low ground east of it as generation plans it (captured): the
    /// road, the bridge's two ends' steps as met, and how many roads were planned again with each end's own cheapest way, and
    /// planned so.</summary>
    private (RoadNetworkGenerator.PlannedRoad? road, int? near, int? far, int retried, int planned) Road(float grade) => Road(grade, out _);

    private (RoadNetworkGenerator.PlannedRoad? road, int? near, int? far, int retried, int planned) Road(float grade, out RoadNetworkGenerator.RoadCapture captured)
    {
        var capture = new RoadNetworkGenerator.RoadCapture();
        captured = capture;
        var world = new Bank { Grade = grade };
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        (RoadNetworkGenerator.PlannedRoad? road, int? near, int? far, int retried, int planned) said = default;
        {
            RoadRules? config = RoadRules.AmbientForTests;
            RoadRules.AmbientForTests = RoadRules.Default with { EaseEveryMin = 8f, EaseEveryMax = 8f, EaseMin = 6f, EaseMax = 6f, PitchLength = 30f };
            try
            {
                int retried = StructureEnds.PairRetried, planned = StructureEnds.PairRetryPlanned, plans = StructureEnds.PairRetryPlans;
                using (RoadNetworkGenerator.PlanningWith(RoadNetworkGenerator.NewFinder(world, RoadLocationProtection.Clearance(4f), RoadRules.Ambient), capture))
                    RoadNetworkGenerator.GenerateRoad(new Vector3(-87f, 0f, 0f), 0f, new Vector3(60f, 0f, 0f), 0f, 4f, TestRecord.Current, "to the bridge");
                RoadCrossing? bridge = capture.Road?.Crossings.FirstOrDefault(c => c.Kind == CrossingKind.Bridge);
                said = (capture.Road, bridge?.FromEnd?.WaySteps, bridge?.ToEnd?.WaySteps,
                    StructureEnds.PairRetried - retried, StructureEnds.PairRetryPlanned - planned);
            }
            finally
            {
                RoadRules.AmbientForTests = config;
            }
        }
        return said;
    }

    /// <summary>On the 30 % climb the pair's choice (a step down at each end) is refused for its rests; planned again with its
    /// next combination in price order (the near end's step up, the far end's step down), the road is built with its bridge. Its
    /// near end's step up is met by the one deck flight route (StructureEnds.ShortFlight): a
    /// flight up off the deck and its top floor, in the Meadows bridge's own wooden stair kit (StairKit.Wood), which the road meets level, so the one finished-ground judge
    /// (RoadNetworkGenerator.FinishedRefusal) walks it onto its road (a bare top step would stand 0.34 m over the finished road
    /// the cut under it left, and the road would be refused). Without the retry the bridge's crossing is dropped and the road refused.</summary>
    [Fact]
    public void APairsChoiceThePlannerRefusesIsPlannedAgainWithItsNextCombination()
    {
        var (road, near, far, retried, planned) = Road(0.30f, out RoadNetworkGenerator.RoadCapture captured);
        Assert.True(road != null, "the road was refused: " + string.Join("; ", captured.Refusals.Select(r => r.why)));
        Assert.True(near is < 0 and >= -StructureEnds.LowSteps && far == 1, $"met by ({near}, {far})");
        Assert.Equal((1, 1), (retried, planned));
    }

    /// <summary>On the 24 % climb the pair met alike plans: the road is built with both ends met by a step down, never planned
    /// again.</summary>
    [Fact]
    public void APairMetAlikeThatPlansIsKept()
    {
        var (road, near, far, retried, _) = Road(0.24f);
        Assert.True(road != null, "the road was refused");
        Assert.Equal((1, 1), (near, far));
        Assert.Equal(0, retried);
    }
}
