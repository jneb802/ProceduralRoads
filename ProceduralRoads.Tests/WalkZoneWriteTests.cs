using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A zone no road point reaches still gets a terrain write when a laid walking piece stands over its ground
/// (RoadTerrainModifier.OwesWrite, StructurePlans.HoldsLaidWalks): the middle of a long flight crosses zones with no cut and
/// no road, and its grass grew up through the steps there. Such a zone's write paints under the walks alone, changes no
/// height, is saved and stamped as a road zone's is (so every client and every later load sees it), and is the same on every
/// path that writes a zone: the zone spawn, a compiler coming alive (the bake's temporary and ghost compilers), the sweep,
/// the loaded zones' write and the server bake. A zone with neither roads nor walks is left untouched.
/// </summary>
public sealed class WalkZoneWriteTests : IDisposable
{
    private const int Width = 64;
    /// <summary>The flight's zone: no road point reaches it.</summary>
    private static readonly Vector2s Zone = new(0, 0);
    /// <summary>A zone with neither road nor walk.</summary>
    private static readonly Vector2s Empty = new(5, 5);

    private readonly ValheimWorldScope _scope = new ValheimWorldScope()
        .WithWorld(new FlightWorld()).WithZdos().WithZoneSystem().WithScene().AsServer();
    private readonly IDisposable _plain = PlainEarthworks.Apply();
    private readonly StairRun _run;

    /// <summary>A slope the flight climbs.</summary>
    private static float Ground(float x, float z) => 0.5f * z;

    private sealed class FlightWorld : SyntheticWorld
    {
        public override float GetHeight(float x, float z) => Ground(x, z);
    }

    public WalkZoneWriteTests()
    {
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        StairStructures.Reset();
        StructurePlans.Reset();
        RoadSpatialGrid.Clear();
        NetworkCutoff.Forget();
        NetworkCutoff.SnapshotWorld(Array.Empty<Vector2s>());
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing);
        NetworkCutoff.UseNewNetwork();
        // The network's one road lies ten zones away: no road point reaches the flight's zone.
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(624f, 0f), new(640f, 0f), new(656f, 0f) },
            new List<float> { 0f, 0f, 0f }, RoadConstants.RoadWidth);
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        StairPlan plan = StairLayout.Build(new Vector2(0f, -24f), new Vector2(0f, 24f), Ground);
        Assert.True(plan.Reached, plan.Reason);
        _run = StairRun.FromPlan(new Vector2(0f, -24f), new Vector2(0f, 24f), StairWidth.TwoStairsMetres, plan);
        StairStructures.Add(_run);
        Assert.Empty(RoadSpatialGrid.GetRoadPointsInZone(Zone));
    }

    public void Dispose()
    {
        RoadTerrainModifier.ResetForWorld();
        RoadNetworkGenerator.Reset();
        StairStructures.Reset();
        StructurePlans.Reset();
        RoadSpatialGrid.Clear();
        StructureGround.Rebuild();
        NetworkCutoff.Forget();
        _plain.Dispose();
        _scope.Dispose();
    }

    private static int Index(int x, int z) => (z + Width / 2) * (Width + 1) + (x + Width / 2);

    private static bool Inside(StairSupport.Walk walk, Vector2 p)
    {
        Vector2 off = p - walk.Back;
        float on = Vector2.Dot(off, walk.Dir), side = Vector2.Dot(off, walk.Right);
        return on >= 0f && on <= walk.Depth && Mathf.Abs(side) <= walk.Across / 2f;
    }

    /// <summary>The paths that write a zone, each run on a fresh compiler of <see cref="Zone"/>.</summary>
    public static IEnumerable<object[]> Paths() => new[] { "spawn", "compiler", "sweep", "loaded", "bake" }.Select(p => new object[] { p });

    private void Write(string path, Vector2s zone, Heightmap hm, TerrainComp tc)
    {
        switch (path)
        {
            case "spawn":
                bool spawned = true;
                ZoneSystem_Patch.ZoneSystem_SpawnZone_Patch.Postfix(ZoneSystem.instance!, zone, ZoneSystem.SpawnMode.Full, ref spawned);
                break;
            case "compiler": RoadTerrainModifier.OnTerrainCompilerReady(tc); break;
            case "sweep": RoadTerrainModifier.SweepUnstamped(); break;
            case "loaded": RoadTerrainModifier.ApplyToLoadedZones(); break;
            case "bake": RoadTerrainModifier.BakeRoadTerrain(zone, hm, tc); break;
            default: throw new ArgumentException(path);
        }
    }

    /// <summary>
    /// The flight's zone, no road point in it, is written on every path: every texel whose grass cell's middle lies inside a
    /// laid walking piece's footprint over ground within PaintBelow of its underside takes the clear-vegetation paint (natural
    /// paint, NaturalPaintTests), every other texel is left as
    /// it was, no height is changed, and the write is saved and stamped (the paint reaches the save and every client as a
    /// road's does). Every path paints the same texels.
    /// </summary>
    [Theory]
    [MemberData(nameof(Paths))]
    public void AFlightsZoneWithNoRoadIsPaintedUnderItsPiecesOnEveryPath(string path)
    {
        Assert.True(StructurePlans.HoldsLaidWalks(Zone));
        Assert.True(RoadTerrainModifier.OwesWrite(Zone, RoadSpatialGrid.GetRoadPointsInZone(Zone)));
        Assert.Contains(Zone, ServerBakePlanner.NetworkZones(out _));
        Heightmap hm = _scope.RegisterHeightmap(Zone, Width);
        TerrainComp tc = hm.m_terrainComp!;
        Write(path, Zone, hm, tc);

        Assert.True(RoadTerrainModifier.CarriesCurrentRoads(tc), $"{path}: not stamped");
        Assert.Equal(1, tc.SaveCount);
        Assert.NotNull(tc.m_nview.GetZDO().GetByteArray(ZDOVars.s_TCData));
        Assert.DoesNotContain(true, tc.m_modifiedHeight);
        List<StairSupport.Walk> walks = StructurePlans.LaidWalksNear(Zone);
        Vector3 origin = ZoneSystem.GetZonePos(Zone);
        int painted = 0;
        for (int z = -Width / 2 + 1; z < Width / 2; z++)
            for (int x = -Width / 2 + 1; x < Width / 2; x++)
            {
                float wx = origin.x + x, wz = origin.z + z;
                var middle = new Vector2(wx + 0.5f, wz + 0.5f);
                List<StairSupport.Walk> over = walks.Where(w => Inside(w, middle)).ToList();
                float ground = BiomeBlendedHeight.GetBlendedHeight(wx, wz, WorldGenerator.instance);
                if (over.Any(w => Mathf.Abs(ground - (w.Underside - RoadTerrainModifier.PaintBelow)) < 0.05f)) continue;
                bool want = over.Any(w => ground >= w.Underside - RoadTerrainModifier.PaintBelow);
                int i = Index(x, z);
                // Natural paint: the game's own clear-vegetation paint, never the road's paved paint.
                bool cleared = tc.m_modifiedPaint[i] && tc.m_paintMask[i] == Heightmap.m_paintMaskClearVegetation;
                if (want) { Assert.True(cleared, $"{path}: ({wx}, {wz}) under a piece painted {(tc.m_modifiedPaint[i] ? tc.m_paintMask[i].ToString() : "nothing")}"); painted++; }
                else Assert.False(tc.m_modifiedPaint[i], $"{path}: ({wx}, {wz}) painted {tc.m_paintMask[i]} off the walks");
            }
        Assert.True(painted > 40, $"{path}: only {painted} texels painted under the flight");

        // The second write on the same network finds the zone carrying it and writes nothing.
        if (path != "loaded")
        {
            Write(path, Zone, hm, tc);
            Assert.Equal(1, tc.SaveCount);
        }
    }

    /// <summary>A zone with neither road nor laid walk is not written on any path: no save, no stamp, no paint.</summary>
    [Theory]
    [MemberData(nameof(Paths))]
    public void AZoneWithNeitherRoadNorWalkIsLeftUntouched(string path)
    {
        Assert.False(StructurePlans.HoldsLaidWalks(Empty));
        Assert.False(RoadTerrainModifier.OwesWrite(Empty, RoadSpatialGrid.GetRoadPointsInZone(Empty)));
        Heightmap hm = _scope.RegisterHeightmap(Empty, Width);
        TerrainComp tc = hm.m_terrainComp!;
        Write(path, Empty, hm, tc);
        Assert.Equal(0, tc.SaveCount);
        Assert.Equal(0, tc.m_nview.GetZDO().GetInt(RoadTerrainModifier.AppliedVersionHash, 0));
        Assert.DoesNotContain(true, tc.m_modifiedPaint);
        Assert.DoesNotContain(true, tc.m_modifiedHeight);
    }

    /// <summary>A walks-only zone's stamp is final for its network and for an append that owes the zone nothing; another
    /// network's stamp is stale, so a regenerated network paints its own walks there.</summary>
    [Fact]
    public void AWalksOnlyZoneStampedByAnotherNetworkIsWrittenAgain()
    {
        int version = RoadSpatialGrid.RoadNetworkVersion;
        Assert.True(RoadTerrainModifier.CarriesCurrentRoads(Zone, version));
        Assert.False(RoadTerrainModifier.CarriesCurrentRoads(Zone, version + 1));
        Assert.False(RoadTerrainModifier.CarriesCurrentRoads(Zone, 0));
        // A zone owing nothing carries any stamp.
        Assert.True(RoadTerrainModifier.CarriesCurrentRoads(Empty, version + 1));
    }

    /// <summary>Every zone holding a laid walk is one whose <see cref="StructurePlans.LaidWalksNear"/> walks reach its
    /// square, and the flight's own zones are among them; the zones round it it does not reach are not.</summary>
    [Fact]
    public void TheZonesHoldingLaidWalksAreThoseTheirWalksReach()
    {
        HashSet<Vector2s> zones = StructurePlans.ZonesWithLaidWalks();
        Assert.Contains(Zone, zones);
        foreach (Vector2s zone in zones)
            Assert.Contains(StructurePlans.LaidWalksNear(zone), w => RoadTerrainModifier.WalkReaches(ZoneSystem.GetZonePos(zone), w));
        // The flight runs along x = 0 well inside zone (0, *): the zones beside it across x hold none.
        Assert.DoesNotContain(new Vector2s(1, 0), zones);
        Assert.DoesNotContain(new Vector2s(-1, 0), zones);
    }
}
