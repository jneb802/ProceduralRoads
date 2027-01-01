using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The zones the finished-ground readers share on the game's main thread (RoadTerrainModifier.LiveZoneCache): a later reader
/// takes them only while everything they were made from is the same, so it always reads what one with nothing shared reads.
/// Each test names this thread the main thread, reads the ground beside a road, changes one thing, and reads again.
/// </summary>
[Collection("RoadStatics")]
public sealed class LiveZoneCacheTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly IDisposable _rules = StaticOverride.Keep(() => RoadRules.AmbientForTests);

    private static readonly RoadRules Smooth = RoadRules.Plain with { FaceNoise = 0f, FillSpread = 1f, BatterPerMetre = 0f, EarthworkCap = 8f };

    public LiveZoneCacheTests()
    {
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        RoadSpatialGrid.Clear();
        RoadTerrainModifier.ResetForWorld();
        RoadRules.AmbientForTests = Smooth;
        AnyThreadLog.ResetForTests();
        AnyThreadLog.MainThreadIsThis();
    }

    public void Dispose()
    {
        AnyThreadLog.ResetForTests();
        CrossIslandReads.EndStaging();
        RoadTerrainModifier.ResetForWorld();
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        PlacedLocations.Reset();
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.Reset();
        _rules.Dispose();
        _scope.Dispose();
    }

    private sealed class Ground : WorldGenerator
    {
        private readonly Func<float, float, float> _h;
        public Ground(Func<float, float, float> h) { _h = h; }
        public override float GetHeight(float x, float z) => _h(x, z);
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 7;
    }

    private void Begin(Func<float, float, float> h)
    {
        _scope.WithWorld(new Ground(h)).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
    }

    /// <summary>A road along z at <paramref name="x"/>, one point a metre, stored, the network finished with it.</summary>
    private static void Lay(float x, float height, float from = -20f, float to = 20f)
    {
        Store(x, height, from, to);
        RoadSpatialGrid.FinalizeRoadNetwork();
    }

    /// <summary>A road stored by island <paramref name="island"/>'s own worker thread, the island hidden from the game.</summary>
    private static void LayHidden(int island, float x, float height)
    {
        CrossIslandReads.Hide(island);
        var worker = new System.Threading.Thread(() => CrossIslandReads.On(island, () => { Store(x, height); return true; }));
        worker.Start();
        worker.Join();
    }

    private static void Store(float x, float height, float from = -20f, float to = 20f)
    {
        var points = new List<Vector2>();
        for (float z = from; z <= to; z++) points.Add(new Vector2(x, z));
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(points, points.Select(_ => height).ToList(),
            4f, to - from, false));
    }

    /// <summary>The finished ground across the road at z = 0, over level ground at <paramref name="natural"/>.</summary>
    private static float[] Read(RoadRules rules, float natural = 40f)
    {
        var finished = RoadTerrainModifier.FinishedGround((_, _) => natural, rules);
        return Enumerable.Range(11, 20).Select(x => finished(x, 0)).ToArray();
    }

    /// <summary>The same with nothing kept from any earlier reader.</summary>
    private static float[] ReadAlone(RoadRules rules, float natural = 40f)
    {
        RoadTerrainModifier.ResetForWorld();
        RoadNetworkGenerator.GenerationScratch.ReleaseAll();
        AnyThreadLog.ResetForTests();
        try { return Read(rules, natural); }
        finally { AnyThreadLog.MainThreadIsThis(); }
    }

    /// <summary>Reads, changes, reads again: the second read is a lone reader's, and the change shows in it.</summary>
    private static void FollowsA(Action change, RoadRules before, RoadRules after, float natural = 40f)
    {
        float[] first = Read(before, natural);
        Assert.True(RoadTerrainModifier.LiveZonesHeld > 0, "the read shared no zone");
        Assert.Equal(first, Read(before, natural));
        change();
        float[] second = Read(after, natural);
        Assert.Equal(ReadAlone(after, natural), second);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void ARoadAddedToTheNetworkIsRead()
    {
        Begin((_, _) => 40f);
        Lay(15f, 43f);
        FollowsA(() => Lay(27f, 44f), Smooth, Smooth);
    }

    [Fact]
    public void AnIslandsRoadIsReadOnceItIsShown()
    {
        Begin((_, _) => 40f);
        Lay(15f, 43f);
        LayHidden(5, 27f, 44f);
        int version = RoadSpatialGrid.RoadNetworkVersion;
        FollowsA(() => CrossIslandReads.Show(5), Smooth, Smooth);
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
    }

    [Fact]
    public void ARoadReadBeforeItsIslandWasHiddenIsReadOnceNothingIs()
    {
        Begin((_, _) => 40f);
        Lay(15f, 43f);
        FollowsA(() => { LayHidden(5, 27f, 44f); CrossIslandReads.EndStaging(); }, Smooth, Smooth);
    }

    [Fact]
    public void AnIslandForgottenAfterItsShowIsReadNoMore()
    {
        // Its publish failed before it joined the network: its points go, the network's version stays.
        Begin((_, _) => 40f);
        Lay(15f, 43f);
        LayHidden(5, 27f, 44f);
        CrossIslandReads.Show(5);
        int version = RoadSpatialGrid.RoadNetworkVersion;
        FollowsA(() => Assert.True(RoadSpatialGrid.ForgetOn(tag => tag == 5, _ => false, null) > 0), Smooth, Smooth);
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
    }

    [Fact]
    public void AnIslandsWorkerReadsItsOwnRoads()
    {
        Begin((_, _) => 40f);
        Lay(15f, 43f);
        LayHidden(5, 27f, 44f);
        float[] game = Read(Smooth);
        float[] island = CrossIslandReads.On(5, () => Read(Smooth));
        Assert.NotEqual(game, island);
        Assert.Equal(game, Read(Smooth));
    }

    [Fact]
    public void AnotherWorldsGroundIsRead()
    {
        Begin((_, _) => 40f);
        Lay(15f, 43f);
        FollowsA(() => _scope.WithWorld(new Ground((_, _) => 43f)), Smooth, Smooth);
    }

    [Fact]
    public void AFootprintBesideTheRoadIsRead()
    {
        // The fill's slope widens on flat ground only, and the ground in a Location's footprint is not known until it is published.
        Begin((_, _) => 40f);
        Lay(15f, 43f);
        FollowsA(() => RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 0f), 10f) }), Smooth, Smooth);
    }

    [Fact]
    public void ALocationsGroundIsReadOnceItIsPublished()
    {
        Begin((_, _) => 40f);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 0f), 10f) });
        Lay(15f, 43f);
        FollowsA(() => PlacedLocations.Preload(new Vector2(0f, 0f), (_, _) => 40f), Smooth, Smooth);
    }

    [Fact]
    public void TheNetworksOwnRecordIsRead()
    {
        Begin((_, _) => 40f);
        Lay(15f, 43f);
        FollowsA(() => RoadRules.AmbientForTests = Smooth with { FillSpread = 0.25f }, Smooth, Smooth);
    }

    [Fact]
    public void TheCallersEarthworkLimitIsRead()
    {
        // Shallows beside a Location are built out only within the earthwork limit of the record the reader is given.
        Begin((x, _) => x > 20f ? 29.5f : 31f);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 0f), 10f) });
        Lay(15f, 33f);
        FollowsA(() => { }, Smooth, Smooth with { EarthworkCap = 0.5f }, natural: 31f);
    }

    [Fact]
    public void AnotherThreadSharesNothing()
    {
        Begin((_, _) => 40f);
        Lay(15f, 43f);
        float[]? there = null;
        var thread = new System.Threading.Thread(() => there = Read(Smooth));
        thread.Start();
        thread.Join();
        Assert.Equal(0, RoadTerrainModifier.LiveZonesHeld);
        Assert.Equal(Read(Smooth), there);
    }

    [Fact]
    public void ALongRoadKeepsABoundedNumberOfZones()
    {
        Begin((_, _) => 40f);
        Lay(15f, 43f, -1500f, 1500f);
        var shared = RoadTerrainModifier.FinishedGround((_, _) => 40f, Smooth);
        float[] walked = Enumerable.Range(-23, 47).Select(k => shared(18, k * 64)).ToArray();
        Assert.Equal(32, RoadTerrainModifier.LiveZonesHeld);
        RoadTerrainModifier.ResetForWorld();
        Assert.Equal(0, RoadTerrainModifier.LiveZonesHeld);
        AnyThreadLog.ResetForTests();
        var alone = RoadTerrainModifier.FinishedGround((_, _) => 40f, Smooth);
        Assert.Equal(Enumerable.Range(-23, 47).Select(k => alone(18, k * 64)).ToArray(), walked);
    }

    /// <summary>A zone just written is kept for its neighbours' readers as they would build it: its road, a staircase's cuts, a
    /// neighbouring zone's points reaching in and the shallows filled beside a Location.</summary>
    [Fact]
    public void AWrittenZoneIsKeptAsAReaderWouldBuildIt()
    {
        Begin((x, _) => x > 20f ? 29.5f : 31f);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 0f), 10f) });
        RoadSpatialGrid.CommitCuts(new[] { new Vector3(28f, 30f, 4f), new Vector3(28f, 30f, 6f) }, StairLayout.CutWidth);
        Store(33f, 33f);
        Lay(15f, 33f, -40f, 40f);
        Write(new Vector2s(0, 0), 31f);
        var (kept, built) = RoadTerrainModifier.LiveZoneForTests(new Vector2s(0, 0), Smooth);
        Assert.NotNull(kept);
        Assert.Equal(built, kept);
        Assert.Contains((float[])built[1], fill => fill > 0f);
        Assert.NotEmpty((List<RoadSpatialGrid.RoadPoint>)built[3]);
    }

    /// <summary>A zone written from points gathered before the stored ones changed is not kept.</summary>
    [Fact]
    public void AZoneWrittenFromPointsSinceChangedIsNotKept()
    {
        Begin((_, _) => 40f);
        Lay(15f, 43f);
        LayHidden(5, 27f, 44f);
        Write(new Vector2s(0, 0), 40f, beforeItIsWritten: () => CrossIslandReads.Show(5));
        Assert.Null(RoadTerrainModifier.LiveZoneForTests(new Vector2s(0, 0), Smooth).kept);
    }

    private Heightmap Write(Vector2s zone, float natural, Action? beforeItIsWritten = null)
    {
        var hm = _scope.RegisterHeightmap(zone);
        hm.AuthoredHeight = (_, _) => natural;
        hm.RebuildTerrain();
        hm.AutoRebuild = false;
        RoadTerrainModifier.OnZoneSpawnedFromGrid(zone, RoadSpatialGrid.GetRoadPointsInZone(zone));
        beforeItIsWritten?.Invoke();
        hm.RebuildTerrain();
        Assert.Contains(hm.LastRenderedHeights!, h => h != natural);
        return hm;
    }

    /// <summary>Neighbouring zones written one after the other, sharing what they read of each other, come out as each does
    /// written with nothing shared: heights and paint.</summary>
    [Fact]
    public void NeighbouringZonesAreWrittenAsEachAlone()
    {
        Begin((_, _) => 40f);
        Lay(31f, 43f, -60f, 60f);
        var zones = new[] { new Vector2s(0, 0), new Vector2s(1, 0), new Vector2s(0, 1), new Vector2s(1, 1) };
        (float[] heights, Color[] paint)[] WriteAll(bool share)
        {
            RoadTerrainModifier.ResetForWorld();
            AnyThreadLog.ResetForTests();
            var written = new List<(float[], Color[])>();
            foreach (Vector2s zone in zones)
            {
                if (share) AnyThreadLog.MainThreadIsThis(); else RoadTerrainModifier.ResetForWorld();
                var hm = Write(zone, 40f);
                written.Add((hm.LastRenderedHeights!.ToArray(), (Color[])hm.m_terrainComp!.m_paintMask.Clone()));
            }
            Assert.Equal(share, RoadTerrainModifier.LiveZonesHeld > 0);
            return written.ToArray();
        }
        var alone = WriteAll(share: false);
        var shared = WriteAll(share: true);
        for (int i = 0; i < zones.Length; i++)
        {
            Assert.Equal(alone[i].heights, shared[i].heights);
            Assert.Equal(alone[i].paint, shared[i].paint);
        }
    }
}
