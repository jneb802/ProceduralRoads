using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>A planned road, an admin's or a player's, joins the network by one commit (ManualRoads.Commit) and goes out into the loaded
/// zones by one owner, a zone a frame (ManualRoadApplication).</summary>
[Collection("RoadStatics")]
public sealed class ManualRoadApplicationTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new ValheimWorldScope().WithWorld(new Flat()).WithZdos().WithZoneSystem().WithScene().WithNetwork(server: true);
    private readonly List<Vector2s> _cleared = new();

    private sealed class Flat : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 40f;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override int GetSeed() => 79;
    }

    public ManualRoadApplicationTests()
    {
        RoadNetworkGenerator.Reset(); RoadTerrainModifier.ResetForWorld(); ManualRoadApplication.Reset();
        RoadNetworkGenerator.MarkLocationsReady(); RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        ManualRoadApplication.ClearZone = _cleared.Add;
    }

    public void Dispose()
    {
        ManualRoadApplication.ClearZone = null;
        ManualRoadApplication.Reset(); RoadNetworkGenerator.Reset(); RoadTerrainModifier.ResetForWorld();
        _scope.Dispose();
    }

    private static Island Group()
    {
        var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-512, -512), Max = new Vector2(512, 512) };
        for (int x = -64; x <= 64; x++) for (int z = -64; z <= 64; z++) island.Cells.Add(new Vector2Int(x, z));
        return island;
    }

    private static ManualRoads.Plan Planned(params Vector2[] through) => ManualRoads.Prepare(RoadRules.Plain, through, false, new[] { Group() });

    [Theory]
    [InlineData(null)]
    [InlineData("steam:builder")]
    public void ACommittedRoadGoesOutAZoneAFrameWhoeverBuiltIt(string? creator)
    {
        ManualRoads.Commit(Planned(new Vector2(-200, -200), new Vector2(-120, -200)), RoadRules.Plain);
        for (int i = 0; i < 8; i++) ManualRoadApplication.Tick();
        Assert.False(ManualRoadApplication.Active);
        Vector2s[] zones = { new(0, 0), new(1, 0), new(2, 0) };
        var compilers = zones.Select(zone => _scope.RegisterHeightmap(zone).m_terrainComp!).ToList();
        Vector2s apart = new(0, 5);
        TerrainSnapshot untouched = TerrainSnapshot.Of(_scope.RegisterHeightmap(apart).m_terrainComp!);

        int told = 0;
        ManualRoads.Commit(Planned(new Vector2(0, 0), new Vector2(130, 0)), RoadRules.Plain, creator, creator == null ? null : "ext-1", commit =>
        {
            Assert.True(ManualRoads.Busy);
            told = commit;
        });
        Assert.NotEqual(0, told);
        Assert.False(ManualRoads.Busy);
        int Carrying() => compilers.Count(RoadTerrainModifier.CarriesCurrentRoads);
        Assert.Equal(0, Carrying()); // nothing in the commit's own frame
        Assert.Equal((0, 3), ManualRoadApplication.Terrain);
        for (int frame = 1; frame <= 3; frame++)
        {
            ManualRoadApplication.Tick();
            Assert.Equal(frame, Carrying());
            Assert.Equal((frame, 3), ManualRoadApplication.Terrain);
        }
        Assert.False(ManualRoadApplication.Active);
        Assert.Equal(zones.OrderBy(z => z.x), _cleared.Where(z => z.y == 0 && z.x >= 0).OrderBy(z => z.x));
        TerrainAssert.Unchanged(untouched, TerrainComp.FindTerrainCompiler(ZoneSystem.GetZonePos(apart))!, "a zone the road does not reach");
    }

    /// <summary>The version a road makes the network is worked out with its plan, and is the one worked out as it is added; another road's,
    /// or a road changed since, is worked out as it is added.</summary>
    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 0)]
    [InlineData(true, true, 1)]
    public void TheNetworksVersionIsWorkedOutAheadForTheSameRoadAlone(bool ahead, bool changedSince, int workedOutAsAdded)
    {
        int Added(bool worked, bool changed, out int asAdded)
        {
            RoadNetworkGenerator.Reset();
            RoadNetworkGenerator.MarkLocationsReady();
            ManualRoads.Commit(Planned(new Vector2(-200, -200), new Vector2(-120, -200)), RoadRules.Plain);
            ManualRoads.Plan plan = Planned(new Vector2(0, 0), new Vector2(130, 0));
            if (worked)
                RoadNetworkGenerator.SolveAhead(plan.Append!, plan.Paths, plan.Crossings, RoadSpatialGrid.RoadNetworkVersion, RoadRules.Plain, WorldGenerator.instance);
            if (changed) plan.Append!.StairCuts.Add(new Vector3(20f, 39f, 0f));
            int counted = 0;
            RoadSpatialGrid.BeforeVersionCalculation = () => counted++;
            try { ManualRoads.Commit(plan, RoadRules.Plain); }
            finally { RoadSpatialGrid.BeforeVersionCalculation = null; }
            asAdded = counted;
            return RoadSpatialGrid.RoadNetworkVersion;
        }
        int usual = Added(false, changedSince, out _);
        Assert.Equal(usual, Added(ahead, changedSince, out int count));
        Assert.Equal(workedOutAsAdded, count);
    }

    /// <summary>A piece that cannot go out stays owed, and holds up neither the road just built nor its builder's next one.</summary>
    [Fact]
    public void APieceNoZoneCanPutOutHoldsUpNoOne()
    {
        ManualRoads.Commit(Planned(new Vector2(-200, -200), new Vector2(-120, -200)), RoadRules.Plain);
        for (int i = 0; i < 8; i++) ManualRoadApplication.Tick();
        var stuck = new StructurePiece { Kind = StructurePieceKind.Post, Prefab = "no_such_prefab", Position = new Vector3(5f, 40f, 5f), HealthFraction = 1f };
        StructureAppendQueue.Enqueue(StructureAppendQueue.Prepare(new[] { stuck }));
        Assert.Equal(1, StructureAppendQueue.TotalPendingPieces());
        ManualRoads.Commit(Planned(new Vector2(0, 0), new Vector2(40, 0)), RoadRules.Plain, "steam:builder", "ext-1", _ => { });
        Assert.True(ManualRoadApplication.Active);
        for (int i = 0; i < 8; i++) ManualRoadApplication.Tick();
        Assert.False(ManualRoadApplication.Active);
        Assert.Equal(1, StructureAppendQueue.TotalPendingPieces());
    }
}
