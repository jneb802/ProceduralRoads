using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Which islands road_regen_islands may build again (IslandRegenPlan.Classify: an island with any manual road is kept whatever
/// its zones; unexplored islands only, an explored one always refused).
/// </summary>
public class IslandRegenPlanTests : System.IDisposable
{
    private readonly ValheimWorldScope _world = new ValheimWorldScope();

    public void Dispose()
    {
        RoadSpatialGrid.Clear();
        _world.Dispose();
    }

    /// <summary>An island of 8 m cells over x 0..248, z 0..120 (four zones across, two along).</summary>
    private static Island Land()
    {
        var island = new Island { Id = 7, CellSize = 8f, WorldOffset = 0f, Min = new Vector2(0f, 0f), Max = new Vector2(248f, 120f) };
        for (int x = 0; x <= 31; x++)
            for (int z = 0; z <= 15; z++)
                island.Cells.Add(new Vector2Int(x, z));
        return island;
    }

    private static RoadSpatialGrid.LaidRoadRead Road(bool manual, params (float x, float z)[] points) =>
        new(0, manual ? "Manual road 1" : null, new[] { points.Select(p => new Vector3(p.x, 40f, p.z)).ToArray() }, manual);

    private static Vector2s Zone(float x, float z) => ZoneSystem.GetZone(new Vector3(x, 0f, z));

    [Fact]
    public void AnIslandWithNoZoneGeneratedIsUnexploredAndNotKept()
    {
        IslandRegenPlan.IslandClass c = IslandRegenPlan.Classify(new[] { Land() }, new HashSet<Vector2s>(), new[] { Road(false, (8f, 60f), (108f, 60f)) }).Single();
        Assert.Equal(IslandRegenPlan.Explored.None, c.Explored);
        Assert.False(c.Kept);
        Assert.Null(c.WhyKept);
        Assert.Equal(0.1f, c.Km, 3);
        Assert.Equal(Land().Zones().Count, c.Zones);
    }

    [Fact]
    public void OneGeneratedZoneOffItsRoadsMakesItPartlyExploredAndKept()
    {
        var generated = new HashSet<Vector2s> { Zone(240f, 8f) };
        IslandRegenPlan.IslandClass c = IslandRegenPlan.Classify(new[] { Land() }, generated, new[] { Road(false, (8f, 60f), (108f, 60f)) }).Single();
        Assert.Equal(IslandRegenPlan.Explored.Partly, c.Explored);
        Assert.Equal(1, c.Generated);
        Assert.True(c.Kept);
        Assert.Contains("explored", c.WhyKept);
    }

    [Fact]
    public void EveryZoneItsRoadsReachGeneratedMakesItFullyExplored()
    {
        var generated = new HashSet<Vector2s>();
        for (float x = 8f; x <= 108f; x += 4f) generated.Add(Zone(x, 60f));
        IslandRegenPlan.IslandClass c = IslandRegenPlan.Classify(new[] { Land() }, generated, new[] { Road(false, (8f, 60f), (108f, 60f)) }).Single();
        Assert.Equal(IslandRegenPlan.Explored.Fully, c.Explored);
        Assert.True(c.Kept);
    }

    /// <summary>An island with any manual road counts as kept, whatever its zones.</summary>
    [Fact]
    public void AnUnexploredIslandWithAManualRoadIsKept()
    {
        IslandRegenPlan.IslandClass c = IslandRegenPlan.Classify(new[] { Land() }, new HashSet<Vector2s>(),
            new[] { Road(false, (8f, 60f), (108f, 60f)), Road(true, (120f, 20f), (120f, 100f)) }).Single();
        Assert.Equal(IslandRegenPlan.Explored.None, c.Explored);
        Assert.Equal(1, c.ManualRoads);
        Assert.True(c.Kept);
        Assert.Contains("manual", c.WhyKept);
    }

    [Fact]
    public void AManualRoadOnAnotherIslandKeepsOnlyThatOne()
    {
        Island far = Land();
        far.Id = 8;
        far.Min += new Vector2(1000f, 0f);
        far.Max += new Vector2(1000f, 0f);
        far.Cells = far.Cells.Select(c => new Vector2Int(c.x + 125, c.y)).ToList();
        List<IslandRegenPlan.IslandClass> classes = IslandRegenPlan.Classify(new[] { Land(), far }, new HashSet<Vector2s>(), new[] { Road(true, (1120f, 20f), (1120f, 100f)) });
        Assert.False(classes[0].Kept);
        Assert.True(classes[1].Kept);
    }

    /// <summary>The laid record says which roads are manual (format 2), and a save and load keep it.</summary>
    [Fact]
    public void TheLaidRecordKeepsWhetherARoadIsManual()
    {
        RoadSpatialGrid.Clear();
        RoadSpatialGrid.PlannedPath Line(float z)
        {
            var points = new List<Vector2> { new(0f, z), new(8f, z), new(16f, z) };
            return new RoadSpatialGrid.PlannedPath(points, new List<float> { 40f, 40f, 40f }, points.ConvertAll(_ => default(RoadPointDebugInfo)),
                RoadConstants.RoadWidth, 16f, false);
        }
        RoadSpatialGrid.RecordLaid(new[] { Line(0f) }, "generated");
        RoadSpatialGrid.RecordLaid(new[] { Line(40f) }, "Manual road 1", manual: true);
        byte[] saved = RoadSpatialGrid.SerializeLaid();
        RoadSpatialGrid.Clear();
        RoadSpatialGrid.LoadLaid(saved);
        List<RoadSpatialGrid.LaidRoadRead> read = RoadSpatialGrid.ReadLaidRoads();
        Assert.Equal(new[] { false, true }, read.Select(r => r.Manual));
    }
}
