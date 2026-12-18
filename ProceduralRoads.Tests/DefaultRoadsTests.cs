using System.Collections.Generic;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The mod's default route and shape settings, held together: the values
/// that were chosen by walking generated worlds, and roads built with all of
/// them on at once.
/// </summary>
public class DefaultRoadsTests
{
    [Fact]
    public void TheDefaultsAreTheChosenOnes()
    {
        RoadRules r = RoadRules.Default;
        Assert.Equal(150f, r.SlopePrice);
        Assert.Equal(0.5f, r.ReuseFactor);
        Assert.Equal(100f, r.TurnLimit);
        Assert.Equal(4f, r.TurnWeight);
        Assert.Equal(3f, r.MeanderWeight);
        Assert.Equal(1.5f, r.JunctionStep);
        Assert.True(r.QuadVariance);
        Assert.True(r.Viaducts);
        Assert.Equal(24f, r.BendRadius);
        Assert.Equal(6f, r.JunctionLanding);
        Assert.Equal(RoadSwitchbacks.DefaultMinBendRadius, RoadSwitchbacks.JunctionRadius(r));
        Assert.Equal(5f, r.PullTolerance);
        Assert.Equal(10f, r.Sway);
        Assert.Equal(6f, r.RoadSnap);
        Assert.Equal(14f, r.CorridorSnap);
        Assert.Equal(8f, r.EarthworkCap);
        Assert.Equal(0.5f, r.ViaductRaiseShare);
        Assert.True(r.Pitches && r.StairTurns && r.SwitchbackFallback && r.TightSwitchbacks && r.FollowGround && r.JunctionMatch && r.CurveChecks && r.Pull);
        Assert.True(r.BridgeEndsToWater);
        Assert.True(r.DeclineTallClimbs);
    }

    private static List<Vector2> Straight(float x0, float x1, float step = 8f)
    {
        var path = new List<Vector2>();
        for (float x = x0; x <= x1; x += step) path.Add(new Vector2(x, 0f));
        return path;
    }

    [Fact]
    public void ARoadIsBuiltWithEveryDefaultOnAndSwaysOffTheStraight()
    {
        var world = new SyntheticWorld { HasRiver = false, HasMountain = false };
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadSpatialGrid.Clear();
        try
        {
            {
                var plan = RoadSpatialGrid.PlanRoadPath(Straight(-200f, 200f), 4f, world, RoadRules.Default);
                Assert.NotNull(plan);
                float furthest = 0f;
                foreach (var p in plan!.Points) furthest = Mathf.Max(furthest, Mathf.Abs(p.y));
                Assert.True(furthest > 1f, $"the road stayed within {furthest:F2} m of the straight line");
                Assert.True(furthest <= RoadRules.Default.Sway + 0.01f, $"the road swayed {furthest:F2} m");
                Assert.True(RoadSpatialGrid.AddRoadPath(Straight(-200f, 200f), 4f, world, RoadRules.Default));
                Assert.True(RoadSpatialGrid.TotalRoadPoints > 0);
            }
        }
        finally { RoadSpatialGrid.Clear(); }
    }
}
