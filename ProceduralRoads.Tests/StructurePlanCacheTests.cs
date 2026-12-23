using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

public sealed class StructurePlanCacheTests : IDisposable
{
    private readonly ValheimWorldScope scope = new();
    private readonly Func<StairRun, WorldGenerator, Func<int, int, float>, StairSupport.Shortfall, bool, List<StructurePiece>> dressing = StairStructures.Dressing;

    private sealed class Flat : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 40f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
    }

    public StructurePlanCacheTests()
    {
        scope.WithWorld(new Flat()).WithZoneSystem().WithZdos().WithScene().AsServer();
        RoadNetworkGenerator.Reset();
        NetworkCutoff.Forget();
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
    }

    public void Dispose()
    {
        StairStructures.Dressing = dressing;
        NetworkCutoff.Forget();
        RoadNetworkGenerator.Reset();
        scope.Dispose();
    }

    private static StairRun Run(float x)
    {
        var run = new StairRun { From = new Vector2(x, 0f), To = new Vector2(x, 2f), Width = 4f, Kit = StairKit.Stone };
        run.Pieces.Add(new StructurePiece { Prefab = "stone_floor_2x2", Kind = StructurePieceKind.StairFloor, Position = new Vector3(x, 40f, 0f) });
        run.Clearances.Add(new StairClearance(new Vector3(x, 41f, 0f), new Vector3(1f, 1f, 1f), 0f, 40f));
        return run;
    }

    private static void Answer(params StairRun[] expected)
    {
        HashSet<StairRun> cached = StructurePlans.BuildableStaircases();
        Assert.True(cached.SetEquals(expected), "cached buildable staircases differ from the current plans");
        Assert.Same(cached, StructurePlans.BuildableStaircases());
        // Rebuild through the owner, with all the same plan and protection inputs.
        StructurePlans.InvalidatePlans();
        Assert.True(cached.SetEquals(StructurePlans.BuildableStaircases()), "cached answer differs from a fresh rebuild");
        foreach (StairRun run in StairStructures.Runs)
        {
            bool hasWalk = StairStructures.WalkBoxes().Any(box => run.Clearances.Contains(box));
            Assert.Equal(expected.Contains(run), hasWalk);
            Assert.Equal(expected.Contains(run), StructurePlans.ClearancesNear(run.Clearances[0].Centre, 0f).Count > 0);
        }
    }

    [Fact]
    public void CachedStaircasesMatchFreshPlansAfterLayingRefusalUnknownGroundAndProtection()
    {
        var laid = Run(0f);
        var refused = Run(20f);
        var waiting = Run(100f);
        StairStructures.Dressing = (run, world, ground, shortfall, _) =>
        {
            if (ReferenceEquals(run, refused))
            {
                shortfall.Falling.Add(run.Pieces[0].Position);
                return new List<StructurePiece>();
            }
            return new List<StructurePiece>(run.Pieces);
        };
        Answer();
        StairStructures.Add(laid);
        Answer(laid);
        StairStructures.Add(refused);
        Answer(laid);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(waiting.From, 8f) });
        StairStructures.Add(waiting);
        // On ground not known: not laid (StructureGround.NotLaid), and nothing waits for it.
        Answer(laid);
        var home = ZoneSystem.GetZone(laid.Pieces[0].Position);
        var other = ZoneSystem.GetZone(waiting.Pieces[0].Position);
        NetworkCutoff.SnapshotWorld(new[] { home, other });
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing);
        NetworkCutoff.UseNewNetwork();
        Answer();
        NetworkCutoff.Admit(new[] { home });
        Answer(laid);
        NetworkCutoff.State saved = NetworkCutoff.Keep();
        NetworkCutoff.Readmit(new[] { home });
        Answer();
        NetworkCutoff.PutBack(saved);
        Answer(laid);
        NetworkCutoff.Forget();
        Answer(laid);
        RoadNetworkGenerator.Reset();
        Answer();
    }

    [Fact]
    public void ConcurrentReadersShareThePublishedAnswer()
    {
        StairStructures.Dressing = (run, world, ground, shortfall, _) => new List<StructurePiece>(run.Pieces);
        var laid = Run(0f);
        StairStructures.Add(laid);
        var answers = new HashSet<StairRun>[8];
        Parallel.For(0, answers.Length, i => answers[i] = StructurePlans.BuildableStaircases());
        Assert.All(answers, answer =>
        {
            Assert.Same(answers[0], answer);
            Assert.True(answer.SetEquals(new[] { laid }));
        });
    }

    /// <summary>The offline count of staircases refused at their first build (StairStructures.DressAll, through the one call,
    /// Dresser): a staircase its kit refuses is named, one it lays is not, and the same answer the plans give
    /// (StructurePlans.BuildableStaircases).</summary>
    [Fact]
    public void AStaircaseRefusedAtItsFirstBuildIsCountedOffline()
    {
        var laid = Run(0f);
        var refused = Run(20f);
        StairStructures.Dressing = (run, world, ground, shortfall, _) =>
        {
            if (!ReferenceEquals(run, refused)) return new List<StructurePiece>(run.Pieces);
            shortfall.Falling.Add(run.Pieces[0].Position);
            return new List<StructurePiece>();
        };
        StairStructures.Add(laid);
        StairStructures.Add(refused);
        var (dressed, lines) = StairStructures.DressAll(WorldGenerator.instance!);
        Assert.Equal(2, dressed);
        string line = Assert.Single(lines);
        Assert.Contains("(20.0, 0.0)", line);
        Assert.True(StructurePlans.BuildableStaircases().SetEquals(new[] { laid }));
    }

    /// <summary>A staircase an island hidden while it builds adds or swaps never touches the plans the game reads: they are
    /// not made again (the bake and zone spawns keep their answer) and hold none of it, until the island is shown
    /// (StructurePlans.IslandShown), when it enters the warm plans incrementally without a full rebuild.</summary>
    [Fact]
    public void AHiddenIslandsStaircaseEntersThePlansOnlyAtItsShow()
    {
        const int hidden = 3;
        try
        {
            StairRun a = Run(0f);
            StairStructures.Add(a);
            Assert.True(StructurePlans.BuildableStaircases().SetEquals(new[] { a }));
            int builds = StructurePlans.Builds;

            CrossIslandReads.Hide(hidden);
            StairRun b = Run(20f);
            CrossIslandReads.Current = hidden;
            try
            {
                StairStructures.Add(b);
                Assert.True(StairStructures.Swap(b, Run(20f)));
            }
            finally { CrossIslandReads.Current = 0; }
            Assert.True(StructurePlans.BuildableStaircases().SetEquals(new[] { a }));
            Assert.Equal(builds, StructurePlans.Builds);

            CrossIslandReads.Show(hidden);
            StructurePlans.IslandShown(hidden);
            Assert.Equal(2, StructurePlans.BuildableStaircases().Count);
            Assert.Equal(builds, StructurePlans.Builds);

            var incrementalZones = SnapshotPlans();
            StructurePlans.InvalidatePlans();
            var coldZones = SnapshotPlans();
            AssertPlansBitIdentical(coldZones, incrementalZones);
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); }
    }

    /// <summary>When structure plans are cold, StructurePlans.IslandShown leaves them cold without forcing a build.</summary>
    [Fact]
    public void IslandShownLeavesColdPlansCold()
    {
        const int hidden = 4;
        try
        {
            StructurePlans.InvalidatePlans();
            int builds = StructurePlans.Builds;

            CrossIslandReads.Hide(hidden);
            StairRun b = Run(40f);
            CrossIslandReads.On(hidden, () => { StairStructures.Add(b); return 0; });

            CrossIslandReads.Show(hidden);
            StructurePlans.IslandShown(hidden);
            Assert.Equal(builds, StructurePlans.Builds);

            Assert.Single(StructurePlans.BuildableStaircases());
            Assert.Equal(builds + 1, StructurePlans.Builds);
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); }
    }

    /// <summary>Pre-solving a hidden staged island's bridge and staircase on its worker thread (PrepareStagedPublish)
    /// and merging them on IslandShown performs zero structure solving and zero full rebuilds on the main thread,
    /// while producing bit-identical plans to a fresh cold rebuild.</summary>
    [Fact]
    public async Task StagedIslandWorkerPreSolveMergesWithZeroMainThreadSolvingAndMatchesColdRebuildBitForBit()
    {
        const int hidden = 5;
        int starterDressCalls = 0, hiddenDressCalls = 0;
        StairRun starterRun = Run(0f);
        StairRun hiddenRun = Run(256f);
        StairStructures.Dressing = (run, world, ground, shortfall, _) =>
        {
            if (ReferenceEquals(run, starterRun)) System.Threading.Interlocked.Increment(ref starterDressCalls);
            else if (ReferenceEquals(run, hiddenRun)) System.Threading.Interlocked.Increment(ref hiddenDressCalls);
            return new List<StructurePiece>(run.Pieces);
        };

        try
        {
            RoadCrossing starterCrossing = RoadCrossing.Between(
                new Vector2(-10f, 32f), new Vector2(10f, 32f), 28f, new Vector2(0f, 32f), 0f, CrossingKind.Bridge);
            starterCrossing.Kit = BridgeStructures.Kit.WoodRail;
            starterCrossing.Island = 0;
            RoadNetworkGenerator.CrossingRegistry.Add(starterCrossing);
            StairStructures.Add(starterRun);

            // Warm the structure plan cache on the starter island.
            Assert.True(StructurePlans.TotalPlannedPieces > 0);
            int buildsBefore = StructurePlans.Builds;
            int starterDressesAfterWarm = starterDressCalls;

            CrossIslandReads.Hide(hidden);
            RoadCrossing hiddenCrossing = RoadCrossing.Between(
                new Vector2(246f, 32f), new Vector2(266f, 32f), 28f, new Vector2(256f, 32f), 0f, CrossingKind.Bridge);
            hiddenCrossing.Kit = BridgeStructures.Kit.WoodRail;
            hiddenCrossing.Island = hidden;
            RoadNetworkGenerator.StagedPublishPrep prep = await Task.Run(() =>
            {
                CrossIslandReads.On(hidden, () =>
                {
                    RoadNetworkGenerator.CrossingRegistry.Add(hiddenCrossing);
                    StairStructures.Add(hiddenRun);
                    return 0;
                });
                return RoadNetworkGenerator.PrepareStagedPublish(RoadRules.OfNetwork, hidden);
            });

            Assert.NotNull(prep.BridgePieces);
            Assert.NotEmpty(prep.BridgePieces!);
            Assert.NotNull(prep.StairPieces);
            Assert.NotEmpty(prep.StairPieces!);
            Assert.NotEmpty(prep.Reach);
            Assert.Equal(starterDressesAfterWarm, starterDressCalls);
            Assert.Equal(1, hiddenDressCalls);

            // Show on the main thread and merge pre-solved pieces: zero solving, zero full rebuild.
            int bridgeSolvesBeforeShow = BridgeStructures.Solves;
            int hiddenDressesBeforeShow = hiddenDressCalls;
            CrossIslandReads.Show(hidden);
            StairStructures.SortCanonical();
            RoadNetworkGenerator.SortRecordsCanonical();
            StructurePlans.IslandShown(hidden, prep.PlannedWorld, prep.BridgePieces, prep.StairPieces);

            Assert.Equal(buildsBefore, StructurePlans.Builds);
            Assert.Equal(bridgeSolvesBeforeShow, BridgeStructures.Solves);
            Assert.Equal(starterDressesAfterWarm, starterDressCalls);
            Assert.Equal(hiddenDressesBeforeShow, hiddenDressCalls);
            Assert.Equal(2, StructurePlans.BuildableStaircases().Count);

            var incremental = SnapshotPlans();
            StructurePlans.InvalidatePlans();
            var cold = SnapshotPlans();
            AssertPlansBitIdentical(cold, incremental);
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); }
    }

    private static Dictionary<Vector2s, List<StructurePiece>> SnapshotPlans()
    {
        var snap = new Dictionary<Vector2s, List<StructurePiece>>();
        foreach (Vector2s zone in StructurePlans.PlannedZones)
            snap[zone] = new List<StructurePiece>(StructurePlans.PlanFor(zone)!);
        return snap;
    }

    private static void AssertPlansBitIdentical(
        Dictionary<Vector2s, List<StructurePiece>> expected,
        Dictionary<Vector2s, List<StructurePiece>> actual)
    {
        Assert.Equal(expected.Keys.OrderBy(z => z.x).ThenBy(z => z.y), actual.Keys.OrderBy(z => z.x).ThenBy(z => z.y));
        foreach (Vector2s zone in expected.Keys)
        {
            List<StructurePiece> exp = expected[zone];
            List<StructurePiece> act = actual[zone];
            Assert.Equal(exp.Count, act.Count);
            for (int i = 0; i < exp.Count; i++)
            {
                StructurePiece e = exp[i], a = act[i];
                Assert.Equal(e.Prefab, a.Prefab);
                Assert.Equal(e.Kind, a.Kind);
                Assert.Equal(FloatBitsOf(e.Position.x), FloatBitsOf(a.Position.x));
                Assert.Equal(FloatBitsOf(e.Position.y), FloatBitsOf(a.Position.y));
                Assert.Equal(FloatBitsOf(e.Position.z), FloatBitsOf(a.Position.z));
                Assert.Equal(FloatBitsOf(e.YawDegrees), FloatBitsOf(a.YawDegrees));
                Assert.Equal(FloatBitsOf(e.PitchDegrees), FloatBitsOf(a.PitchDegrees));
                Assert.Equal(FloatBitsOf(e.RollDegrees), FloatBitsOf(a.RollDegrees));
                Assert.Equal(FloatBitsOf(e.HealthFraction), FloatBitsOf(a.HealthFraction));
                Assert.Equal(FloatBitsOf(e.Scale), FloatBitsOf(a.Scale));
                Assert.Equal(e.Railing, a.Railing);
                Assert.Equal(e.Kit, a.Kit);
                Assert.Equal(
                    e.StructureZones?.OrderBy(z => z.x).ThenBy(z => z.y).ToArray(),
                    a.StructureZones?.OrderBy(z => z.x).ThenBy(z => z.y).ToArray());
            }
        }
    }

    private static int FloatBitsOf(float value) => BitConverter.ToInt32(BitConverter.GetBytes(value), 0);

    private sealed class RiverGorgeWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            float ax = Mathf.Abs(wx);
            if (ax < 14f) return 22f;
            if (ax < 18f) return Mathf.Lerp(22f, 36f, (ax - 14f) / 4f);
            return 36f;
        }
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0; width = 0; }
    }

    private static RoadStairSpan MakeSimpleStoneStairSpan(Vector2 from, Vector2 to, float baseY)
    {
        var plan = new StairPlan();
        Vector2 dir = (to - from).normalized;
        float yaw = Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg;
        float dist = Vector2.Distance(from, to);
        int steps = Math.Max(2, Mathf.RoundToInt(dist / StairLayout.PieceRun));
        for (int i = 0; i < steps; i++)
        {
            Vector2 p = from + dir * ((i + 0.5f) * StairLayout.PieceRun);
            float y = baseY + i * StairLayout.PieceRise;
            plan.Pieces.Add(new StairPiece
            {
                Kind = i == steps - 1 ? StairPieceKind.Landing : StairPieceKind.Stair,
                Prefab = i == steps - 1 ? "stone_floor_2x2" : "stone_stair",
                Position = new Vector3(p.x, y, p.y),
                YawDegrees = yaw,
            });
            plan.Clearances.Add(new StairClearance(new Vector3(p.x, y + 1.5f, p.y), new Vector3(1f, 1.5f, 1f), yaw, y));
        }
        return new RoadStairSpan
        {
            FromPoint = from,
            ToPoint = to,
            FromHeight = baseY,
            ToHeight = baseY + (steps - 1) * StairLayout.PieceRise,
            Kit = StairKit.Stone,
            Plan = plan,
        };
    }

    [Fact]
    public void BridgeAppendWithDeckFlightsUpdatesStructurePlansIncrementallyWithoutFullRebuild()
    {
        var rules = RoadRules.Plain with { BridgeEndsToWater = true };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        var gorge = new RiverGorgeWorld();
        scope.WithWorld(gorge).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();

        _ = StructurePlans.PlannedZoneCount;
        int buildsBefore = StructurePlans.Builds;
        int verBefore = RoadSpatialGrid.RoadNetworkVersion;

        var c = RoadCrossing.Between(new Vector2(-16f, 0f), new Vector2(16f, 0f), 22f, new Vector2(0f, 0f), 28f, CrossingKind.Bridge);
        c.EndsToWater = rules.BridgeEndsToWater;
        c.Kit = BridgeStructures.Kit.WoodRail;
        c.FromEnd = new StructureEnds.End(c.FromBank, c.Direction, 37.5f, 0);
        c.ToEnd = new StructureEnds.End(c.ToBank, -c.Direction, 37.5f, 0);
        var road = new List<Vector2>();
        for (float x = -56f; x <= -16f + StructureEnds.JoinOverlap + 0.01f; x += 1f) road.Add(new Vector2(x, 0f));
        var piece = new RoadSpatialGrid.PlannedPath(road, road.ConvertAll(_ => 36f), road.ConvertAll(_ => default(RoadPointDebugInfo)), 4f, 40f, false);

        RoadNetworkGenerator.AppendManualRoad(
            new[] { piece }, new List<RoadCrossing> { c }, Array.Empty<RoadStairSpan>(), road[0], verBefore, rules);

        Assert.Equal(buildsBefore, StructurePlans.Builds);
        List<StructurePiece>? bridgeZonePieces = StructurePlans.PlanFor(ZoneSystem.GetZone(Vector3.zero));
        Assert.NotNull(bridgeZonePieces);
        Assert.NotEmpty(bridgeZonePieces!);
    }

    [Fact]
    public void ColdCacheBridgeAppendDoesNotForceEnsurePlansDuringZonesWithWalks()
    {
        var rules = RoadRules.Plain with { BridgeEndsToWater = true };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        var gorge = new RiverGorgeWorld();
        scope.WithWorld(gorge).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();

        StructurePlans.InvalidatePlans();
        int buildsBefore = StructurePlans.Builds;
        int verBefore = RoadSpatialGrid.RoadNetworkVersion;
        var next = new Vector2s(1, 0);
        ZoneSystem.instance!.Generated.Add(next);
        VegetationClearing.MarkCleared(next, verBefore);
        VegetationClearing.TakeReached();

        var c = RoadCrossing.Between(new Vector2(-16f, 0f), new Vector2(16f, 0f), 22f, new Vector2(0f, 0f), 28f, CrossingKind.Bridge);
        c.EndsToWater = rules.BridgeEndsToWater;
        c.Kit = BridgeStructures.Kit.DvergrWood;
        c.FromEnd = new StructureEnds.End(c.FromBank, c.Direction, 36f, 0);
        c.ToEnd = new StructureEnds.End(c.ToBank, -c.Direction, 36f, 0);
        var road = new List<Vector2>();
        for (float x = -56f; x <= -16f + StructureEnds.JoinOverlap + 0.01f; x += 1f) road.Add(new Vector2(x, 0f));
        var piece = new RoadSpatialGrid.PlannedPath(road, road.ConvertAll(_ => 36f), road.ConvertAll(_ => default(RoadPointDebugInfo)), 4f, 40f, false);

        RoadNetworkGenerator.AppendManualRoad(
            new[] { piece }, new List<RoadCrossing> { c }, Array.Empty<RoadStairSpan>(), road[0], verBefore, rules);

        Assert.Equal(buildsBefore, StructurePlans.Builds);
        List<Vector2s>? reached = VegetationClearing.TakeReached();
        Assert.NotNull(reached);
        Assert.Contains(next, reached!);
    }

    [Fact]
    public void MeetsExistingStairUpdatesStructurePlansIncrementallyWithoutInvalidatePlans()
    {
        var rules = RoadRules.Plain;
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        RoadNetworkGenerator.MarkLocationsReady();
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();

        RoadStairSpan existingSpan = MakeSimpleStoneStairSpan(new Vector2(0f, 0f), new Vector2(0f, 6f), 40f);
        StairRun existingRun = RoadNetworkGenerator.RunOf(existingSpan.FromPoint, existingSpan.ToPoint, existingSpan.Plan, existingSpan.Kit, atLocation: false);
        StairStructures.Add(existingRun);

        Vector2s zone = ZoneSystem.GetZone(new Vector3(0f, 40f, 6f));
        List<StructurePiece>? beforePlan = StructurePlans.PlanFor(zone);
        Assert.NotNull(beforePlan);
        int existingPiecesBefore = beforePlan!.Count(p => ReferenceEquals(p.Staircase, existingRun));
        Assert.True(existingPiecesBefore > 0);
        int buildsBefore = StructurePlans.Builds;
        int verBefore = RoadSpatialGrid.RoadNetworkVersion;

        RoadStairSpan meetingSpan = MakeSimpleStoneStairSpan(new Vector2(0f, 6f), new Vector2(0f, 12f), 40f);
        var roadPts = new List<Vector2> { new(0f, 12f), new(0f, 16f), new(0f, 20f) };
        var path = new RoadSpatialGrid.PlannedPath(roadPts, roadPts.ConvertAll(_ => 40f), roadPts.ConvertAll(_ => default(RoadPointDebugInfo)), 4f, 8f, false);

        RoadNetworkGenerator.AppendManualRoad(
            new[] { path }, new List<RoadCrossing>(), new[] { meetingSpan }, roadPts[0], verBefore, rules);

        Assert.Equal(buildsBefore, StructurePlans.Builds);

        List<StructurePiece>? afterPlan = StructurePlans.PlanFor(zone);
        Assert.NotNull(afterPlan);
        StairRun newRun = StairStructures.Runs.First(r => !ReferenceEquals(r, existingRun));
        int existingPiecesAfter = afterPlan!.Count(p => ReferenceEquals(p.Staircase, existingRun));
        int newPiecesAfter = afterPlan!.Count(p => ReferenceEquals(p.Staircase, newRun));
        Assert.True(existingPiecesAfter > 0);
        Assert.True(newPiecesAfter > 0);
        Assert.True(existingPiecesAfter <= existingPiecesBefore + 4);
    }
}
