using System.Collections.Generic;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Where a road arrives when the location it is going to stands at a height of
/// its own. The ramp does not blend toward the natural terrain under the road's
/// last point, which on a cliff-mouth cave is the cliff face, not the cave.
/// </summary>
public class EndpointPoiHeightTests
{
    private sealed class Flat : WorldGenerator
    {
        public float Height = 60f;
        public override float GetHeight(float wx, float wy) => Height;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
    }

    private static List<Vector2> Path(float toX)
    {
        var path = new List<Vector2>();
        for (float x = 0f; x <= toX; x += 8f) path.Add(new Vector2(x, 0f));
        return path;
    }

    private static float HeightAt(float x)
    {
        var near = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(x, 0f, 0f), 1.0f);
        Assert.True(near.Count > 0, $"no road point at x={x}");
        float best = near[0].h, bestD = Mathf.Abs(near[0].p.x - x);
        foreach (var rp in near)
        {
            float d = Mathf.Abs(rp.p.x - x);
            if (d < bestD) { bestD = d; best = rp.h; }
        }
        return best;
    }

    [Fact]
    public void TheRoadEndsAtTheLocationsGroundNotTheTerrainUnderIt()
    {
        var world = new Flat();
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadSpatialGrid.Clear();
        try
        {
            // Ground is 60 everywhere; the location stands on 64. Four metres
            // over the forty-metre ramp is 10%, well inside the cap.
            using (GradeCap.At(0.25f))
                Assert.True(RoadSpatialGrid.AddRoadPath(Path(240f), 4f, world, RoadRules.Plain, endGround: 64f));

            Assert.Equal(64f, HeightAt(240f), 2);
        }
        finally { RoadSpatialGrid.Clear(); }
    }

    [Fact]
    public void TheApproachIsGradualRatherThanAStepAtTheDoor()
    {
        var world = new Flat();
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadSpatialGrid.Clear();
        try
        {
            using (GradeCap.At(0.25f))
                Assert.True(RoadSpatialGrid.AddRoadPath(Path(240f), 4f, world, RoadRules.Plain, endGround: 64f));

            // Rising all the way in, never in one jump, and level again well
            // before the ramp's length is up.
            float atEnd = HeightAt(240f), tenIn = HeightAt(230f), thirtyIn = HeightAt(210f);
            Assert.True(atEnd > tenIn && tenIn > thirtyIn,
                $"not monotonic: {thirtyIn:F2} -> {tenIn:F2} -> {atEnd:F2}");
            Assert.True(Mathf.Abs(atEnd - tenIn) < 3f,
                $"{atEnd - tenIn:F2} m of the climb is in the last ten metres");
        }
        finally { RoadSpatialGrid.Clear(); }
    }

    [Fact]
    public void InlandOfTheRampTheLocationHeightChangesNothing()
    {
        var world = new Flat();
        using var scope = new ValheimWorldScope().WithWorld(world);
        try
        {
            RoadSpatialGrid.Clear();
            using (GradeCap.At(0.25f))
                Assert.True(RoadSpatialGrid.AddRoadPath(Path(240f), 4f, world, RoadRules.Plain, endGround: 64f));
            float withTarget = HeightAt(120f);

            RoadSpatialGrid.Clear();
            using (GradeCap.At(0.25f))
                Assert.True(RoadSpatialGrid.AddRoadPath(Path(240f), 4f, world, RoadRules.Plain));
            float without = HeightAt(120f);

            Assert.Equal(without, withTarget, 3);
            Assert.Equal(60f, without, 2);
        }
        finally { RoadSpatialGrid.Clear(); }
    }

    [Fact]
    public void ALocationTooFarAboveItsApproachIsRefused()
    {
        var world = new Flat();
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadSpatialGrid.Clear();
        try
        {
            // The frost cave case in miniature: the road ends 200 m from its
            // start and the cave mouth stands 200 m higher. No profile inside
            // the cap joins those, so there is no road - which is the point.
            using (GradeCap.At(0.25f))
                Assert.False(RoadSpatialGrid.AddRoadPath(Path(200f), 4f, world, RoadRules.Plain, endGround: 260f));
            Assert.Equal(0, RoadSpatialGrid.TotalRoadPoints);
        }
        finally { RoadSpatialGrid.Clear(); }
    }

    [Fact]
    public void BothEndsCanCarryTheirOwnLocationHeight()
    {
        var world = new Flat();
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadSpatialGrid.Clear();
        try
        {
            using (GradeCap.At(0.25f))
                Assert.True(RoadSpatialGrid.AddRoadPath(Path(400f), 4f, world, RoadRules.Plain, startGround: 57f, endGround: 64f));

            Assert.Equal(57f, HeightAt(0f), 2);
            Assert.Equal(64f, HeightAt(400f), 2);
            Assert.Equal(60f, HeightAt(200f), 2);
        }
        finally { RoadSpatialGrid.Clear(); }
    }

    [Fact]
    public void AHeightIsOfferedOnlyWhereTheLocationActuallyLevelsTheGround()
    {
        var world = new Flat();
        using var scope = new ValheimWorldScope().WithWorld(world);
        var centre = new Vector2(0f, 0f);
        using var overrides = StaticOverride.Keep(() => LocationLevelling.Source);
        // A cave that cuts its doorstep nine metres into the hillside.
        LocationLevelling.Source = _ => new List<LevelOp> { new(0f, 0f, -9f, 20f, square: false) };

        // The road ends inside that cut: meet the ground the cave leaves.
        Assert.Equal(51f, RoadNetworkGenerator.LocationGround(new Vector2(10f, 0f), centre, 32f)!.Value, 2);

        // The road stops at the exterior radius, outside the cut. Nothing
        // is offered, so the ramp meets the natural terrain under the
        // road's own end. Aiming at the middle of the location instead is what
        // built a rim around the doorstep.
        Assert.Null(RoadNetworkGenerator.LocationGround(new Vector2(32f, 0f), centre, 32f));

        // Not a location at all.
        Assert.Null(RoadNetworkGenerator.LocationGround(new Vector2(10f, 0f), centre, 0f));

        // Levelled below the waterline is not somewhere a road ends.
        LocationLevelling.Source = _ => new List<LevelOp> { new(0f, 0f, -31f, 20f, square: false) };
        Assert.Null(RoadNetworkGenerator.LocationGround(new Vector2(10f, 0f), centre, 32f));

        // A location that levels nothing offers nothing.
        LocationLevelling.Source = _ => new List<LevelOp>();
        Assert.Null(RoadNetworkGenerator.LocationGround(new Vector2(10f, 0f), centre, 32f));
    }

    [Fact]
    public void TheRoadEndIsNotLiftedToTheMiddleOfTheLocation()
    {
        // The case this pins: a road arriving on a hillside must not be given the
        // ground height from the location's CENTRE, ten metres uphill, for the
        // terrain pass to build the difference as a raised rim around the
        // entrance (at a MountainCave02 that would put the road end 2.8 m above
        // the ground it meets, 3.7 m above the ring around it).
        var world = new Slope();
        using var scope = new ValheimWorldScope().WithWorld(world);
        using var overrides = StaticOverride.Keep(() => LocationLevelling.Source);
        var centre = new Vector2(0f, 0f);          // ground 60 m
        var roadEnd = new Vector2(32f, 0f);        // ground 44 m, sixteen metres lower
        LocationLevelling.Source = _ => new List<LevelOp> { new(0f, 0f, 0f, 10f, square: false) };

        float? target = RoadNetworkGenerator.LocationGround(roadEnd, centre, 32f);
        Assert.True(!target.HasValue || Mathf.Abs(target.Value - world.GetHeight(roadEnd.x, roadEnd.y)) < 0.01f,
            $"road end aimed at {target:F1} m, but the ground it meets is {world.GetHeight(roadEnd.x, roadEnd.y):F1} m");
    }

    private sealed class Slope : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => 60f - 0.5f * wx;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
    }
}
