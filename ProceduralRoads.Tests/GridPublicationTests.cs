using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

public sealed class GridPublicationTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private sealed class FlatWorld : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 30f;
        public override int GetSeed() => 77;
    }

    public GridPublicationTests()
    {
        _scope.WithWorld(new FlatWorld());
        RoadNetworkGenerator.Reset(); RoadLocationProtection.Reset(); RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset(); RoadLocationProtection.Reset(); _scope.Dispose();
    }

    /// <summary>Whether there is any road is answered as the count of the cells with roads answers it, for the game and for every
    /// island's worker, with islands hidden or not.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhetherThereIsAnyRoadIsWhatTheCellCountSays(bool published)
    {
        void Same(params bool[] expected)
        {
            for (int me = 0; me < expected.Length; me++)
            {
                (bool any, int cells) = CrossIslandReads.On(me, () => (RoadSpatialGrid.AnyRoad, RoadSpatialGrid.GridCellsWithRoads));
                Assert.Equal((expected[me], expected[me]), (any, cells > 0));
            }
        }
        void Road(float z) => Assert.True(RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(0, z), new(400, z) }, 4, WorldGenerator.instance, RoadRules.Plain));
        Same(false, false, false);
        if (published) Road(0f);
        Same(published, published, published);
        CrossIslandReads.Hide(1);
        CrossIslandReads.Hide(2);
        try
        {
            CrossIslandReads.On(1, () => { Road(600f); return 0; });
            Same(published, true, published);
            RoadSpatialGrid.PointsCountedForTests = 0;
            Assert.True(CrossIslandReads.On(1, () => RoadSpatialGrid.AnyRoad));
            Assert.InRange(RoadSpatialGrid.PointsCountedForTests, 1, published ? RoadSpatialGrid.StoredPointRecords : 1);
        }
        finally { CrossIslandReads.EndStaging(); }
    }

    /// <summary>The committed length is <see cref="RoadSpatialGrid.Statistics"/>' and takes no look at any point, an island hidden or not.</summary>
    [Fact]
    public void TheCommittedLengthCountsNoPoint()
    {
        void Road(float z) => Assert.True(RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(0, z), new(400, z) }, 4, WorldGenerator.instance, RoadRules.Plain));
        Road(0f);
        CrossIslandReads.Hide(1);
        try
        {
            CrossIslandReads.On(1, () => { Road(600f); return 0; });
            RoadStatistics counted = RoadSpatialGrid.Statistics;
            RoadSpatialGrid.PointsCountedForTests = 0;
            Assert.Equal(counted.CommittedPathLengthMeters, RoadSpatialGrid.CommittedPathLengthMeters);
            Assert.Equal(counted.CommittedKilometres, RoadSpatialGrid.SnapshotTotalKilometres());
            Assert.Equal(0, RoadSpatialGrid.PointsCountedForTests);
        }
        finally { CrossIslandReads.EndStaging(); }
    }

    /// <summary>An island with no road of its own beside one with many: its searches look over the points once, not each, until a road of
    /// its own is stored, and find the paths they would each looking again.</summary>
    [Fact]
    public void AnIslandWithoutARoadLooksForOneOncePerNetwork()
    {
        CrossIslandReads.Hide(1);
        CrossIslandReads.Hide(2);
        try
        {
            CrossIslandReads.On(1, () => { RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(0, 600), new(400, 600) }, 4, WorldGenerator.instance, RoadRules.Plain); return 0; });
            long Counted(Action work) { RoadSpatialGrid.PointsCountedForTests = 0; work(); return RoadSpatialGrid.PointsCountedForTests; }
            var from = new Vector2(-400f, 100f);
            var world = new SyntheticWorld { HasRiver = true, HasMountain = true };
            CrossIslandReads.On(2, () =>
            {
                long all = Counted(() => Assert.False(RoadSpatialGrid.AnyRoad));
                Assert.True(all > 100);
                var finder = new RoadPathfinder(world, RoadRules.Plain);
                for (int i = 1; i <= 5; i++)
                {
                    var to = new Vector2(-100f, -340f + 40f * i);
                    List<Vector2>? path = null;
                    Assert.Equal(i == 1 ? all : 0, Counted(() => path = finder.FindPath(from, to)));
                    Assert.NotNull(path);
                    Assert.Equal(new RoadPathfinder(world, RoadRules.Plain).FindPath(from, to), path);
                }
                RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(-200, -300), new(100, -300) }, 4, WorldGenerator.instance, RoadRules.Plain);
                Assert.True(Counted(() => finder.FindPath(from, new Vector2(-100f, -340f))) > 0);
                Assert.Equal(new RoadPathfinder(world, RoadRules.Plain).FindPath(from, new Vector2(-100f, -340f)), finder.FindPath(from, new Vector2(-100f, -340f)));
                return 0;
            });
        }
        finally { CrossIslandReads.EndStaging(); }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void FirstPublishedPointsAreVisibleToSettlementBeforeAndAfterReload(bool cuts, bool ordinaryRoadFirst)
    {
        if (ordinaryRoadFirst)
            RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(300, 300), new(340, 300) }, 4, WorldGenerator.instance, RoadRules.Plain);
        if (cuts)
            RoadSpatialGrid.CommitCuts(new[] { new Vector3(0, 28, 0) }, StairLayout.CutRadius * 2f);
        else
            RoadSpatialGrid.CommitLevelled(new[] { new Vector2(0, 0) }, new[] { 28f }, 4);
        RoadSpatialGrid.FinalizeRoadNetwork();
        var zone = new Vector2s(0, 0);
        var before = RoadSpatialGrid.GetRoadPointsInZone(zone);
        float beforeGround = RoadTerrainModifier.FinishedGround((_, _) => 30, TestRecord.Current)(0, 0);
        bool initialized = RoadSpatialGrid.IsInitialized;
        int records = RoadSpatialGrid.StoredPointRecords, version = RoadSpatialGrid.RoadNetworkVersion;
        float? length = RoadSpatialGrid.CommittedPathLengthMeters;
        byte[] saved = RoadSpatialGrid.SerializeAllRoadPoints()!;
        RoadSpatialGrid.Clear();
        Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(saved));
        var after = RoadSpatialGrid.GetRoadPointsInZone(zone);
        float afterGround = RoadTerrainModifier.FinishedGround((_, _) => 30, TestRecord.Current)(0, 0);
        Assert.True(initialized, $"cuts={cuts}, roadFirst={ordinaryRoadFirst}: stored={records}, visible before/after={before.Count}/{after.Count}, finished ground={beforeGround:R}/{afterGround:R}");
        Assert.NotEmpty(before);
        Assert.All(before, p => Assert.Equal(cuts, p.cutOnly));
        Assert.Equal(before.Select(p => (p.p, p.w, p.h, p.paintOnly, p.cutOnly, p.unpainted, p.addition)),
            after.Select(p => (p.p, p.w, p.h, p.paintOnly, p.cutOnly, p.unpainted, p.addition)));
        Assert.True(afterGround < 30f);
        Assert.Equal(beforeGround, afterGround);
        if (cuts) Assert.Equal(28f, beforeGround);
        Assert.Equal(records, RoadSpatialGrid.StoredPointRecords);
        Assert.Equal(length, RoadSpatialGrid.CommittedPathLengthMeters);
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(saved, RoadSpatialGrid.SerializeAllRoadPoints());
        Assert.Empty(RoadSpatialGrid.GetRoadPointsInZone(new Vector2s(20, 20)));
    }

    /// <summary>The finished ground under a staircase's cuts is the lowest any cut of its zone asks for, at every vertex: the
    /// writer and its predictor read a row's nearby points alone (RoadTerrainModifier.NearRow), and that leaves none out.</summary>
    [Fact]
    public void TheGroundUnderManyCutsIsTheLowestAnyOfThemAsksFor()
    {
        var random = new System.Random(7);
        var cuts = new List<Vector3>();
        for (int i = 0; i < 160; i++)
            cuts.Add(new Vector3((float)random.NextDouble() * 60f - 30f, 22f + (float)random.NextDouble() * 9f, (float)random.NextDouble() * 60f - 30f));
        RoadSpatialGrid.CommitCuts(cuts, StairLayout.CutRadius * 2f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        var finished = RoadTerrainModifier.FinishedGround((_, _) => 30, TestRecord.Current);
        int lowered = 0;
        for (int x = -31; x <= 31; x++)
            for (int z = -31; z <= 31; z++)
            {
                float expected = RoadTerrainModifier.GroundAfterCuts(30f, cuts, x, z);
                Assert.Equal(expected, finished(x, z), 3);
                if (expected < 30f) lowered++;
            }
        Assert.InRange(lowered, 500, 63 * 63);
    }

    [Fact]
    public void EmptyAuxiliaryPublicationsDoNotInitializeOrChangeTheEmptyNetwork()
    {
        RoadSpatialGrid.FinalizeRoadNetwork();
        int version = RoadSpatialGrid.RoadNetworkVersion;
        byte[] saved = RoadSpatialGrid.SerializeAllRoadPoints()!;
        RoadSpatialGrid.CommitCuts(Array.Empty<Vector3>(), StairLayout.CutRadius * 2f);
        RoadSpatialGrid.CommitLevelled(Array.Empty<Vector2>(), Array.Empty<float>(), 4);
        RoadSpatialGrid.FinalizeRoadNetwork();
        Assert.False(RoadSpatialGrid.IsInitialized);
        Assert.Equal(0, RoadSpatialGrid.StoredPointRecords);
        Assert.Equal(0, RoadSpatialGrid.GridCellsWithRoads);
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(saved, RoadSpatialGrid.SerializeAllRoadPoints());
    }

    [Fact]
    public void ExplicitRoadCommitRetainsItsEmptyInitializationContract()
    {
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(new List<Vector2>(), new List<float>(),
            4, 0, false));
        Assert.True(RoadSpatialGrid.IsInitialized);
        Assert.Equal(0, RoadSpatialGrid.StoredPointRecords);
    }

    /// <summary>An island hidden while it builds (CrossIslandReads.Hide) is not in any read off a worker, whole-store walkers
    /// included: the zones with roads, the stored points' snapshot, the join targets and the ring reads equal the visible
    /// network's alone, while its worker commits a point into a published cell, stops outside the writer, and commits a
    /// cell of its own. Its own worker sees it throughout. Shown, every reader sees it once; a snapshot taken before the
    /// show keeps what it held. Discarded (forgotten by tag while hidden), nothing of it is left.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHiddenIslandsPointsAreInNoReadOffAWorkerUntilShown(bool show)
    {
        const int hidden = 5;
        Vector2 a = new(0f, 0f), shared = new(12f, 0f), own = new(520f, 520f);
        try
        {
            RoadSpatialGrid.CommitLevelled(new[] { a }, new[] { 30f }, 4f);
            var zonesA = RoadSpatialGrid.GetZonesWithRoadPoints();
            var pointsA = Positions(RoadSpatialGrid.SnapshotAllRoadPoints());
            var targetsA = RoadSpatialGrid.RoadTargets(_ => true);
            var zoneA = Positions(RoadSpatialGrid.GetRoadPointsInZone(new Vector2s(0, 0)));
            Assert.NotEmpty(zonesA);
            void ReadsAsA(string when)
            {
                Assert.True(zonesA.SetEquals(RoadSpatialGrid.GetZonesWithRoadPoints()), when);
                Assert.Equal(pointsA, Positions(RoadSpatialGrid.SnapshotAllRoadPoints()));
                Assert.Equal(targetsA, RoadSpatialGrid.RoadTargets(_ => true));
                Assert.Equal(zoneA, Positions(RoadSpatialGrid.GetRoadPointsInZone(new Vector2s(0, 0))));
                Assert.False(RoadSpatialGrid.TryGetRoadWithin(own, 10f, out _), when);
                Assert.Empty(RoadSpatialGrid.GetRoadPointsInZone(ZoneOf(own)));
                Assert.All(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(shared.x, 0f, shared.y), 2f), p => Assert.NotEqual(hidden, p.island));
            }

            CrossIslandReads.Hide(hidden);
            using var committedShared = new System.Threading.ManualResetEventSlim();
            using var goOn = new System.Threading.ManualResetEventSlim();
            bool sawOwnMidway = false, sawOwnAtEnd = false;
            var worker = new System.Threading.Thread(() =>
            {
                CrossIslandReads.Current = hidden;
                try
                {
                    RoadSpatialGrid.CommitLevelled(new[] { shared }, new[] { 31f }, 4f);
                    sawOwnMidway = RoadSpatialGrid.TryGetRoadWithin(shared, 1f, out _);
                    committedShared.Set();
                    Hang.For(goOn, "the test did not let the worker go on");   // parked outside the writer: the main thread reads meanwhile
                    RoadSpatialGrid.CommitLevelled(new[] { own }, new[] { 32f }, 4f);
                    sawOwnAtEnd = RoadSpatialGrid.TryGetRoadWithin(own, 1f, out _) && RoadSpatialGrid.TryGetRoadWithin(shared, 1f, out _);
                }
                finally { CrossIslandReads.Current = 0; committedShared.Set(); }
            });
            worker.Start();
            try
            {
                Hang.For(committedShared, "the worker did not commit");
                ReadsAsA("midway");
            }
            finally { goOn.Set(); Hang.Until(() => !worker.IsAlive, "the worker did not return"); }
            Assert.True(sawOwnMidway && sawOwnAtEnd, "its own worker sees what it committed");
            ReadsAsA("built, still hidden");
            Assert.True(CrossIslandReads.On(hidden, () => RoadSpatialGrid.TryGetRoadWithin(own, 1f, out _)));
            Assert.False(CrossIslandReads.On(hidden + 1, () => RoadSpatialGrid.TryGetRoadWithin(own, 1f, out _)));

            var heldBeforeShow = Positions(RoadSpatialGrid.SnapshotAllRoadPoints());
            if (show)
            {
                CrossIslandReads.Show(hidden);
                Assert.True(RoadSpatialGrid.TryGetRoadWithin(own, 1f, out _));
                Assert.Contains(ZoneOf(own), RoadSpatialGrid.GetZonesWithRoadPoints());
                var all = Positions(RoadSpatialGrid.SnapshotAllRoadPoints());
                Assert.Contains(own, all);
                Assert.Contains(shared, all);
                Assert.Single(RoadSpatialGrid.RoadTargets(_ => true), p => p == own);
                Assert.Equal(pointsA, heldBeforeShow);
            }
            else
            {
                RoadSpatialGrid.ForgetOn(tag => tag == hidden, _ => false, null);
                CrossIslandReads.Discard(hidden);
                ReadsAsA("discarded");
                Assert.False(CrossIslandReads.On(hidden, () => RoadSpatialGrid.TryGetRoadWithin(own, 1f, out _)));
            }
        }
        finally { CrossIslandReads.EndStaging(); }
    }

    /// <summary>A shown island joins the network as one append (RoadSpatialGrid.AppendIsland): the version changes once, the
    /// append chain grows by one, and what the appends since the version before owe (ZonesChangedSince, PendingPoints) is the
    /// island's points and the zones its structures reach alone, the published network's zones none of it. Hidden, it may not
    /// append; an island that laid no point appends nothing.</summary>
    [Fact]
    public void AShownIslandJoinsAsOneAppendOwingOnlyItsOwnZones()
    {
        const int island = 6;
        Vector2 a = new(0f, 0f), own = new(520f, 520f);
        Vector2s reach = new(30, 30);
        try
        {
            RoadSpatialGrid.CommitLevelled(new[] { a }, new[] { 30f }, 4f);
            RoadSpatialGrid.FinalizeRoadNetwork();
            CrossIslandReads.Hide(island);
            CrossIslandReads.On(island, () => { RoadSpatialGrid.CommitLevelled(new[] { own }, new[] { 32f }, 4f); return 0; });
            int before = RoadSpatialGrid.RoadNetworkVersion;
            Assert.Throws<InvalidOperationException>(() => RoadSpatialGrid.AppendIsland(island, new[] { reach }));
            CrossIslandReads.Show(island);

            Assert.True(RoadSpatialGrid.AppendIsland(island, new[] { reach }));

            Assert.NotEqual(before, RoadSpatialGrid.RoadNetworkVersion);
            Assert.Equal(1, RoadSpatialGrid.AppendCount);
            Assert.Equal(0, RoadSpatialGrid.AppendsCarriedBy(before));
            var owed = RoadSpatialGrid.ZonesChangedSince(before)!;
            Assert.Contains(ZoneOf(own), owed);
            Assert.Contains(reach, owed);
            Assert.DoesNotContain(ZoneOf(a), owed);
            Assert.Empty(RoadSpatialGrid.PendingPoints(RoadSpatialGrid.GetRoadPointsInZone(ZoneOf(a)), before));
            Assert.All(RoadSpatialGrid.PendingPoints(RoadSpatialGrid.GetRoadPointsInZone(ZoneOf(own)), before), p => Assert.Equal(1, p.addition));
            Assert.NotEmpty(RoadSpatialGrid.PendingPoints(RoadSpatialGrid.GetRoadPointsInZone(ZoneOf(own)), before));
            Assert.Empty(RoadSpatialGrid.ZonesChangedSince(RoadSpatialGrid.RoadNetworkVersion)!);
            int after = RoadSpatialGrid.RoadNetworkVersion;
            Assert.False(RoadSpatialGrid.AppendIsland(island + 1, new[] { reach }));
            Assert.Equal(after, RoadSpatialGrid.RoadNetworkVersion);
            Assert.Equal(1, RoadSpatialGrid.AppendCount);
        }
        finally { CrossIslandReads.EndStaging(); }
    }

    private static Vector2s ZoneOf(Vector2 p) => ZoneSystem.GetZone(new Vector3(p.x, 0f, p.y));

    private static List<Vector2> Positions(IEnumerable<RoadSpatialGrid.RoadPoint> points) =>
        points.Select(p => p.p).OrderBy(p => p.x).ThenBy(p => p.y).ToList();

    /// <summary>What a hidden island commits is not the published network's: its saved bytes, statistics, cells with roads
    /// and version are the visible network's alone, through a commit into a published cell, a cell of its own and its
    /// rollback, with a known and an unknown committed length. Its length waits for its show (FoldStaged). A hidden worker
    /// that would move a published point is refused.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void AHiddenIslandChangesNoSavedByteStatisticOrVersionOfThePublishedNetwork(bool lengthKnown, bool show)
    {
        const int hidden = 4;
        try
        {
            Assert.True(RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(0, 0), new(40, 0) }, 4, WorldGenerator.instance, RoadRules.Plain));
            if (!lengthKnown)
            {
                byte[] known = RoadSpatialGrid.SerializeAllRoadPoints()!;
                for (int i = known.Length - 5; i < known.Length; i++) known[i] = 0;   // [known-length 0][0f]: a length unknown
                RoadSpatialGrid.Clear();
                Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(known));
            }
            RoadSpatialGrid.FinalizeRoadNetwork();
            byte[] savedA = RoadSpatialGrid.SerializeAllRoadPoints()!;
            RoadStatistics statsA = RoadSpatialGrid.Statistics;
            int cellsA = RoadSpatialGrid.GridCellsWithRoads, versionA = RoadSpatialGrid.RoadNetworkVersion;
            RoadSpatialGrid.RoadPoint published = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(20, 0, 0), 3f).First(p => p.IsRoad);
            Assert.Equal(lengthKnown, statsA.CommittedPathLengthMeters.HasValue);
            void PublishedAsA(string when)
            {
                Assert.Equal(savedA, RoadSpatialGrid.SerializeAllRoadPoints());
                RoadStatistics now = RoadSpatialGrid.Statistics;
                Assert.Equal((statsA.StoredPointRecords, statsA.Cells, statsA.CommittedPathLengthMeters), (now.StoredPointRecords, now.Cells, now.CommittedPathLengthMeters));
                Assert.Equal(cellsA, RoadSpatialGrid.GridCellsWithRoads);
                RoadSpatialGrid.FinalizeRoadNetwork();
                Assert.True(versionA == RoadSpatialGrid.RoadNetworkVersion, when);
            }

            CrossIslandReads.Hide(hidden);
            CrossIslandReads.Current = hidden;
            try
            {
                Assert.True(RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(10, 20), new(30, 20) }, 4, WorldGenerator.instance, RoadRules.Plain));
                Assert.True(RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(600, 600), new(640, 600) }, 4, WorldGenerator.instance, RoadRules.Plain));
                Assert.Throws<InvalidOperationException>(() => RoadSpatialGrid.SetRoadHeights(new[] { (published, published.h + 1f) }));
            }
            finally { CrossIslandReads.Current = 0; }
            PublishedAsA("built, hidden");
            Assert.True(RoadSpatialGrid.StoredAt(new[] { published.p })![0].h == published.h, "the published point did not move");

            if (show)
            {
                RoadSpatialGrid.FoldStaged(hidden);
                CrossIslandReads.Show(hidden);
                RoadStatistics now = RoadSpatialGrid.Statistics;
                Assert.True(now.StoredPointRecords > statsA.StoredPointRecords && now.Cells > statsA.Cells);
                Assert.Equal(lengthKnown, now.CommittedPathLengthMeters.HasValue);
                if (lengthKnown) Assert.True(now.CommittedPathLengthMeters > statsA.CommittedPathLengthMeters + 50f);
                Assert.NotEqual(savedA, RoadSpatialGrid.SerializeAllRoadPoints());
                RoadSpatialGrid.FinalizeRoadNetwork();
                Assert.NotEqual(versionA, RoadSpatialGrid.RoadNetworkVersion);
            }
            else
            {
                RoadSpatialGrid.ForgetOn(tag => tag == hidden, _ => false, null);
                CrossIslandReads.Discard(hidden);
                PublishedAsA("discarded");
                RoadSpatialGrid.FoldStaged(hidden);   // nothing staged is left to fold
                PublishedAsA("discarded, folded");
            }
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); }
    }
}
