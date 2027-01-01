using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

public class TraversalPerfCacheTests
{
    [Fact]
    public void CustomPointsWithoutForceDoNotPolluteBorderPaintWithStaleSeed()
    {
        using var scope = new ValheimWorldScope();
        using var overrides = StaticOverride.Keep(() => RoadRules.AmbientForTests);
        var plane = new PlaneTerrain(64f, 0f, 0f);
        try
        {
            scope.WithTerrain(plane).WithZdos();
            RoadTerrainModifier.ResetForWorld();
            RoadSpatialGrid.Clear();
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadRules.AmbientForTests = RoadRules.Ambient with { FaceNoise = 0f, FillSpread = 0f, BatterPerMetre = 0f };
            var points = new List<RoadSpatialGrid.RoadPoint>();
            for (int x = 16; x <= 48; x++) points.Add(new RoadSpatialGrid.RoadPoint(new Vector2(x, 0f), 4f, 67f));
            var hm = scope.RegisterHeightmap(new Vector2s(0, 0));
            hm.AuthoredHeight = plane.GetHeight;
            var tc = hm.m_terrainComp!;
            hm.RebuildTerrain();
            RoadTerrainModifier.ApplyRoadTerrainMods(new Vector2s(0, 0), points);
            Assert.Equal(67f, hm.LastRenderedHeights![32 * 65 + 64], 3);
        }
        finally { RoadTerrainModifier.ResetForWorld(); RoadSpatialGrid.Clear(); }
    }

    [Fact]
    public void TheUnloadedWorldsScratchIsLetGoOf()
    {
        WeakReference weak = WarmNaturalGround();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(weak.IsAlive, "the main thread's scratch still holds the unloaded world");
    }

    private sealed class FlatWorld : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 40f;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference WarmNaturalGround()
    {
        using var scope = new ValheimWorldScope();
        scope.WithZoneSystem();
        var world = new FlatWorld();
        float h = NaturalGround.UnderTheWriter(10f, 20f, world);
        Assert.Equal(40f, h, 3);
        RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance!);
        return new WeakReference(world);
    }

    [Fact]
    public void AZonesOwnPiecesAndAnAppendsAreToldApart()
    {
        using var scope = new ValheimWorldScope();
        scope.WithZdos();
        var zone = new Vector2s(3, 4);
        Vector3 pos = ZoneSystem.GetZonePos(zone);

        int markerHash = StructurePlans.MarkerHash;

        // A non-bridge ZDO carrying AppendKeyHash without MarkerHash == 1 must be ignored.
        ZDO stray = ZDOMan.instance.CreateNewZDO(pos, 111);
        stray.Set(StructurePlans.AppendKeyHash, "stray-key");

        // A real appended bridge ZDO (MarkerHash == 1 + AppendKeyHash).
        ZDO appended = ZDOMan.instance.CreateNewZDO(pos, 222);
        appended.Set(markerHash, 1);
        appended.Set(StructurePlans.AppendKeyHash, "real-append-key");

        // A real plan piece ZDO (MarkerHash == 1, no AppendKeyHash).
        ZDO planPiece = ZDOMan.instance.CreateNewZDO(pos, 333);
        planPiece.Set(markerHash, 1);

        var (plan, keys) = StructurePlans.Standing(zone);
        Assert.True(plan);
        Assert.Equal(new[] { "real-append-key" }, keys);
        Assert.True(StructurePlans.ZoneHasLivePieces(zone, laidByPlan: true));

        // The plan's piece condemned: the append's alone stands, and is not the plan's.
        var condemned = new HashSet<ZDOID> { planPiece.m_uid };
        (plan, keys) = StructurePlans.Standing(zone, condemned);
        Assert.False(plan);
        Assert.Equal(new[] { "real-append-key" }, keys);
        Assert.False(StructurePlans.ZoneHasLivePieces(zone, condemned, laidByPlan: true));
        Assert.True(StructurePlans.ZoneHasLivePieces(zone, condemned));
    }
}
