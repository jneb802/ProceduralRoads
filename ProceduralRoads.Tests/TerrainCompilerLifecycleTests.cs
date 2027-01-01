using System.Collections.Generic;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// One terrain compiler per zone. A zone spawn writes the roads through the
/// zone's live compiler, creating one only when the zone has none, saved or
/// alive; a saved compiler that is not alive yet gets its roads when it comes
/// alive (OnTerrainCompilerReady), which also claims an unowned one and leaves
/// another peer's alone.
/// </summary>
public class TerrainCompilerLifecycleTests : System.IDisposable
{
    private readonly ValheimWorldScope _world = new ValheimWorldScope();

    private static readonly Vector2s Zone = new(0, 0);

    private (SyntheticWorld world, List<RoadSpatialGrid.RoadPoint> points) SetUp()
    {
        var world = new SyntheticWorld { HasRiver = false, HasMountain = false };
        _world.WithWorld(world).WithZdos();
        RoadSpatialGrid.Clear();
        var path = new List<Vector2>();
        for (float x = -40f; x <= 40f; x += 8f)
            path.Add(new Vector2(x, 0f));
        RoadSpatialGrid.AddRoadPath(path, 4f, world, RoadRules.Plain);
        RoadSpatialGrid.FinalizeRoadNetwork();
        var points = RoadSpatialGrid.GetRoadPointsInZone(Zone);
        Assert.True(points.Count > 0);
        return (world, points);
    }

    private static void TearDown()
    {
        RoadSpatialGrid.Clear();
    }

    public void Dispose() => _world.Dispose();

    private static int Compilers() => ZDOMan.instance!.CountWithPrefab(TerrainComp.PrefabName);

    [Fact]
    public void FreshZoneSpawnCreatesTheOneCompilerAndWritesTheRoads()
    {
        var (_, points) = SetUp();
        try
        {
            Heightmap hm = _world.RegisterHeightmap(Zone, 64, withCompiler: false);
            Assert.Equal(0, Compilers());

            RoadTerrainModifier.OnZoneSpawned(Zone, points);

            Assert.NotNull(hm.m_terrainComp);
            Assert.Equal(1, Compilers());
            Assert.Equal(1, hm.m_terrainComp!.SaveCount);
            Assert.True(RoadTerrainModifier.CarriesCurrentRoads(hm.m_terrainComp));
        }
        finally { TearDown(); }
    }

    [Fact]
    public void ZoneWithASavedCompilerNotAliveYetGetsNoSecondOne()
    {
        var (_, points) = SetUp();
        try
        {
            // The save holds this zone's compiler; the game brings it to life
            // after the zone is loaded, i.e. after the spawn hook has run.
            ZDO saved = ZDOMan.instance!.CreateNewZDO(ZoneSystem.GetZonePos(Zone), TerrainComp.PrefabName.GetStableHashCode());
            Heightmap hm = _world.RegisterHeightmap(Zone, 64, withCompiler: false);
            Assert.True(RoadTerrainModifier.HasSavedTerrainCompiler(Zone));

            RoadTerrainModifier.OnZoneSpawned(Zone, points);

            Assert.Null(hm.m_terrainComp);
            Assert.Equal(1, Compilers());
            Assert.Equal(0, saved.GetInt("ProceduralRoads_AppliedVersion".GetStableHashCode(), 0));
        }
        finally { TearDown(); }
    }

    [Fact]
    public void LiveCompilerIsWrittenOnceWhenItComesAliveAndOnceOnly()
    {
        var (_, _) = SetUp();
        try
        {
            Heightmap hm = _world.RegisterHeightmap(Zone, 64);
            TerrainComp tc = hm.m_terrainComp!;

            RoadTerrainModifier.OnTerrainCompilerReady(tc);
            Assert.Equal(1, tc.SaveCount);
            Assert.True(RoadTerrainModifier.CarriesCurrentRoads(tc));

            RoadTerrainModifier.OnTerrainCompilerReady(tc);
            Assert.Equal(1, tc.SaveCount);

            // A zone spawn after the compiler is alive and stamped writes nothing either.
            RoadTerrainModifier.OnZoneSpawned(Zone, RoadSpatialGrid.GetRoadPointsInZone(Zone));
            Assert.Equal(1, tc.SaveCount);
            Assert.Equal(1, Compilers());
        }
        finally { TearDown(); }
    }

    [Fact]
    public void UnownedCompilerIsClaimedAndWrittenAnotherPeersIsLeftAlone()
    {
        SetUp();
        try
        {
            Heightmap hm = _world.RegisterHeightmap(Zone, 64);
            TerrainComp tc = hm.m_terrainComp!;

            tc.m_nview.GetZDO().SetOwner(0);
            RoadTerrainModifier.OnTerrainCompilerReady(tc);
            Assert.True(tc.m_nview.IsOwner(), "unowned compiler in our area was not claimed");
            Assert.Equal(1, tc.SaveCount);

            Heightmap other = _world.RegisterHeightmap(Zone, 64);
            TerrainComp theirs = other.m_terrainComp!;
            theirs.m_nview.GetZDO().SetOwner(2);
            RoadTerrainModifier.OnTerrainCompilerReady(theirs);
            Assert.Equal(0, theirs.SaveCount);
            Assert.Equal(2, theirs.m_nview.GetZDO().GetOwner());
        }
        finally { TearDown(); }
    }

    [Fact]
    public void CompilerWithoutRoadsInItsZoneIsUntouched()
    {
        SetUp();
        try
        {
            Heightmap hm = _world.RegisterHeightmap(new Vector2s(5, 5), 64);
            RoadTerrainModifier.OnTerrainCompilerReady(hm.m_terrainComp!);
            Assert.Equal(0, hm.m_terrainComp!.SaveCount);
        }
        finally { TearDown(); }
    }

    // A zone's write was queued while its compiler was ours, the game
    // released the compiler before the heightmap rebuilt (outside the active
    // area, e.g. at the ring's edge or after a teleport), and the rebuild
    // dropped the write as "not owner". Nothing asked again, so the road
    // ended in a cliff at the zone edge.
    [Fact]
    public void AWriteSurvivesTheCompilerBeingReleasedBeforeItsRebuild()
    {
        var (_, points) = SetUp();
        try
        {
            RoadTerrainModifier.ResetForWorld();
            Heightmap hm = Heightmap.CreateForZone(Zone, 64, withCompiler: false);
            hm.AutoRebuild = false;
            Heightmap.Registered = hm;
            RoadTerrainModifier.OnZoneSpawned(Zone, points);
            TerrainComp tc = hm.m_terrainComp!;
            Assert.Equal(0, tc.SaveCount);

            tc.m_nview.GetZDO().SetOwner(0);   // released by the game
            hm.RebuildTerrain();

            Assert.Equal(1, tc.SaveCount);
            Assert.True(tc.m_nview.IsOwner(), "released compiler was not claimed back");
            Assert.True(RoadTerrainModifier.CarriesCurrentRoads(tc));
        }
        finally { RoadTerrainModifier.ResetForWorld(); TearDown(); }
    }

    [Fact]
    public void AnotherPeersCompilerIsLeftAloneAndTheSweepWritesItWhenItIsOursAgain()
    {
        var (_, points) = SetUp();
        try
        {
            RoadTerrainModifier.ResetForWorld();
            Heightmap hm = Heightmap.CreateForZone(Zone, 64, withCompiler: false);
            hm.AutoRebuild = false;
            Heightmap.Registered = hm;
            RoadTerrainModifier.OnZoneSpawned(Zone, points);
            TerrainComp tc = hm.m_terrainComp!;

            tc.m_nview.GetZDO().SetOwner(2);   // another peer's now
            hm.RebuildTerrain();
            Assert.Equal(0, tc.SaveCount);
            Assert.Equal(2, tc.m_nview.GetZDO().GetOwner());
            Assert.Equal(0, RoadTerrainModifier.PendingWriteCount);

            tc.m_nview.GetZDO().SetOwner(0);   // released again, back in our area
            hm.AutoRebuild = true;
            Assert.Equal(1, RoadTerrainModifier.SweepUnstamped());
            Assert.Equal(1, tc.SaveCount);
            Assert.True(RoadTerrainModifier.CarriesCurrentRoads(tc));
        }
        finally { RoadTerrainModifier.ResetForWorld(); TearDown(); }
    }

    [Fact]
    public void ApplyingToLoadedZonesCreatesNoSecondCompilerForASavedOneNotAliveYet()
    {
        var (_, _) = SetUp();
        try
        {
            RoadSpatialGrid.Clear();
            RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(-8, 0), new(8, 0) }, 4, WorldGenerator.instance, RoadRules.Plain);
            RoadSpatialGrid.FinalizeRoadNetwork();
            ZDOMan.instance!.CreateNewZDO(ZoneSystem.GetZonePos(Zone), TerrainComp.PrefabName.GetStableHashCode());
            Heightmap hm = _world.RegisterHeightmap(Zone, 64, withCompiler: false);
            Assert.True(RoadTerrainModifier.HasSavedTerrainCompiler(Zone));

            RoadTerrainModifier.ApplyToLoadedZones();
            Assert.Equal(1, Compilers());
            Assert.Null(hm.m_terrainComp);

            // The saved compiler comes alive already stamped with the current
            // version (as after a reload with an unchanged network): the
            // explicit request made above is still honoured, once.
            TerrainComp saved = hm.GetAndCreateTerrainCompiler();
            saved.m_nview.GetZDO().Set("ProceduralRoads_AppliedVersion".GetStableHashCode(), RoadSpatialGrid.RoadNetworkVersion);
            RoadTerrainModifier.OnTerrainCompilerReady(saved);
            Assert.Equal(1, saved.SaveCount);
            RoadTerrainModifier.OnTerrainCompilerReady(saved);
            Assert.Equal(1, saved.SaveCount);
        }
        finally { RoadTerrainModifier.ResetForWorld(); TearDown(); }
    }
}
