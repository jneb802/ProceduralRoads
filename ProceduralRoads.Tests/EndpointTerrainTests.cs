using System.Collections.Generic;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The terrain a road's ends leave on a slope. The ramp pins the stored
/// endpoint height to the natural ground; these tests check the ground the
/// terrain modifier actually writes there, at both ends of one road on a
/// plane slope (one end arrives uphill, the other downhill), and just beyond
/// each end, while mid-road the cross-section stays leveled.
/// </summary>
public class EndpointTerrainTests : System.IDisposable
{
    private readonly ValheimWorldScope _world = new ValheimWorldScope();
    private StaticOverride? _plain;

    private sealed class SlopeWorld : WorldGenerator
    {
        public float AlongX = 0.5f;   // metres of rise per metre east
        public float AcrossZ = 0f;    // metres of rise per metre north

        public override float GetHeight(float wx, float wy) => 60f + AlongX * wx + AcrossZ * wy;
    }

    private const int Width = 64;
    private const float RoadWidth = RoadConstants.RoadWidth;
    private const float EastEnd = 200f;
    private const float WestEnd = -200f;

    /// <summary>
    /// Lays the test road along x from <see cref="WestEnd"/> to <see cref="EastEnd"/>. The subject here is the terrain
    /// the ends leave behind, and the reproduction is a plane rising half a metre per metre, two and a half
    /// times the default cap, so there the planner refuses the road (RoadGradeRoadTests): the road is stored as the
    /// planner leaves a plane, on the natural ground at every point (EndpointRampTests) at the planner's own dense
    /// points, and the terrain writer is given exactly that. On a slope inside the cap (<paramref name="planned"/>) the road is planned
    /// and stored by AddRoadPath at the configured cap, the whole path the game takes.
    /// </summary>
    private (SlopeWorld world, List<Vector2> path) SetUp(float across = 0f, float along = 0.5f, bool planned = false)
    {
        // The fitted surface at the end, not the side-slope detail around it.
        _plain ??= PlainEarthworks.Apply();
        var world = new SlopeWorld { AlongX = along, AcrossZ = across };
        _world.WithWorld(world);
        RoadSpatialGrid.Clear();
        var path = new List<Vector2>();
        for (float x = WestEnd; x <= EastEnd; x += 8f)
            path.Add(new Vector2(x, 0f));
        if (planned)
            Assert.True(RoadSpatialGrid.AddRoadPath(path, RoadWidth, world, RoadRules.Plain));
        else
        {
            // The planner's own dense points for a straight line (RoadSpatialGrid.Densify at PlanRoadPathCore's quarter-width spacing).
            var points = RoadSpatialGrid.Densify(path, RoadWidth / 4f);
            RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(p => world.GetHeight(p.x, p.y)),
                points.ConvertAll(_ => default(RoadPointDebugInfo)), RoadWidth, EastEnd - WestEnd, false));
        }
        RoadSpatialGrid.FinalizeRoadNetwork();
        return (world, path);
    }

    private void TearDown()
    {
        _plain?.Dispose(); _plain = null;
        RoadSpatialGrid.Clear();
    }

    public void Dispose() { _plain?.Dispose(); _world.Dispose(); }

    /// <summary>Writes the road terrain of the zone containing world x and returns its compiler.</summary>
    private TerrainComp Apply(float worldX)
    {
        Vector2s zone = ZoneSystem.GetZone(new Vector3(worldX, 0f, 0f));
        Heightmap hm = _world.RegisterHeightmap(zone, Width);
        var points = RoadSpatialGrid.GetRoadPointsInZone(zone);
        Assert.True(points.Count > 0, $"no road points in zone {zone}");
        RoadTerrainModifier.ApplyRoadTerrainModsWithContext(zone, points, hm, hm.m_terrainComp!);
        return hm.m_terrainComp!;
    }

    /// <summary>Level delta at world (x, z) in the given compiler's zone (1 m vertices).</summary>
    private static float DeltaAt(TerrainComp tc, float worldX, float worldZ)
    {
        Vector3 origin = tc.m_hmap.transform.position;
        int vx = Mathf.RoundToInt(worldX - origin.x) + Width / 2;
        int vz = Mathf.RoundToInt(worldZ - origin.z) + Width / 2;
        return tc.m_levelDelta[vz * (Width + 1) + vx];
    }

    [Theory]
    [InlineData(EastEnd, 0.5f, false)]   // road arrives going uphill, on the 50 % plane
    [InlineData(WestEnd, 0.5f, false)]   // road arrives going downhill
    [InlineData(EastEnd, 0.2f, true)]    // the same ends planned at the configured cap, on a slope inside it
    [InlineData(WestEnd, 0.2f, true)]
    public void TerrainAtARoadEndStaysOnTheNaturalGround(float end, float along, bool planned)
    {
        SetUp(along: along, planned: planned);
        try
        {
            TerrainComp tc = Apply(end);
            float outward = end > 0f ? 1f : -1f;

            float atEnd = DeltaAt(tc, end, 0f);
            Assert.True(Mathf.Abs(atEnd) < 0.05f, $"terrain at the road end is off the ground by {atEnd:F3} m");

            // The blend margin reaches 4 m past the end: no shelf there either.
            for (int d = 1; d <= 4; d++)
            {
                float beyond = DeltaAt(tc, end + outward * d, 0f);
                Assert.True(Mathf.Abs(beyond) < 0.05f, $"terrain {d} m beyond the road end is off the ground by {beyond:F3} m");
            }

            // And the last metres of road sit on the ground the ramp put them on.
            for (int d = 1; d <= 4; d++)
            {
                float inside = DeltaAt(tc, end - outward * d, 0f);
                Assert.True(Mathf.Abs(inside) < 0.1f, $"terrain {d} m inside the road end is off the ground by {inside:F3} m");
            }
        }
        finally { TearDown(); }
    }

    /// <summary>
    /// Past a road's end the writer reads the road's own last stretch: points a metre apart on the 50 % plane,
    /// stored on the natural ground and none bunched at the end, leave the
    /// ground on the plane for the blend margin past both ends: 3 m past the end more than the end point's blend reaches
    /// the vertex, so the fit reads the road's whole gradient, not half of it (which would leave the terrain
    /// 0.75 m off the plane there).
    /// </summary>
    [Theory]
    [InlineData(EastEnd)]
    [InlineData(WestEnd)]
    public void PastARoadsEndTheGroundFollowsTheRoadsOwnLastStretch(float end)
    {
        _plain ??= PlainEarthworks.Apply();
        var world = new SlopeWorld { AlongX = 0.5f };
        _world.WithWorld(world);
        RoadSpatialGrid.Clear();
        var points = new List<Vector2>();
        for (float x = WestEnd; x <= EastEnd + 0.01f; x += 1f) points.Add(new Vector2(x, 0f));
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(p => world.GetHeight(p.x, p.y)),
            points.ConvertAll(_ => default(RoadPointDebugInfo)), RoadWidth, EastEnd - WestEnd, false));
        RoadSpatialGrid.FinalizeRoadNetwork();
        try
        {
            TerrainComp tc = Apply(end);
            float outward = end > 0f ? 1f : -1f;
            for (int d = 0; d <= 4; d++)
            {
                float beyond = DeltaAt(tc, end + outward * d, 0f);
                Assert.True(Mathf.Abs(beyond) < 0.05f, $"terrain {d} m beyond the road end is off the ground by {beyond:F3} m");
            }
            // Mid-road the fit is the blend-weighted line as before: on the plane.
            Assert.True(Mathf.Abs(DeltaAt(tc, end - outward * 10f, 0f)) < 0.05f);
        }
        finally { TearDown(); }
    }

    [Fact]
    public void RampOnABendStaysLevelAcrossTheRoad()
    {
        // Near a road end the ramp makes the lift grow with the square of
        // the distance from the end; on a bend the lateral offset of the
        // centreline grows the same way, and a free plane fit attributed
        // the one to the other: a tilt across the road of up to the clamp,
        // 1.5 m dips one metre off the centreline. The fit must follow the
        // road only: the leveled ground within the flat core stays at the
        // centreline height next to it.
        var world = new SlopeWorld { AlongX = 0f, AcrossZ = 0f };
        _world.WithWorld(world);
        RoadSpatialGrid.Clear();
        try
        {
            // A bend of radius 40 m through the zone centre, one point per metre,
            // lifted 0.01 m per metre squared from its start (0.64 m at 8 m).
            const float radius = 40f;
            var points = new List<RoadSpatialGrid.RoadPoint>();
            for (float sArc = 0f; sArc <= 30f; sArc += 1f)
            {
                float angle = sArc / radius;
                var pos = new Vector2(radius * Mathf.Sin(angle), radius * (1f - Mathf.Cos(angle)));
                float h = world.GetHeight(pos.x, pos.y) + 0.01f * sArc * sArc;
                points.Add(new RoadSpatialGrid.RoadPoint(pos, RoadWidth, h));
            }
            Vector2s zone = ZoneSystem.GetZone(Vector3.zero);
            Heightmap hm = _world.RegisterHeightmap(zone, Width);
            RoadTerrainModifier.ApplyRoadTerrainModsWithContext(zone, points, hm, hm.m_terrainComp!);
            TerrainComp tc = hm.m_terrainComp!;

            // Every grid vertex within 1 m of the arc (inside the 1.2 m flat
            // core) between 3 and 27 m along it must sit at the road height
            // there: natural plus the lift at that arc position.
            int checkedVertices = 0;
            float worst = 0f;
            for (int vx = 0; vx <= 32; vx++)
            {
                for (int vz = 0; vz <= 32; vz++)
                {
                    float dcx = vx, dcy = vz - radius;               // from the arc's centre (0, radius)
                    float lateral = Mathf.Sqrt(dcx * dcx + dcy * dcy) - radius;
                    if (Mathf.Abs(lateral) > 1f) continue;
                    float sArc = radius * (float)System.Math.Atan2(dcx, -dcy);     // arc position from the start
                    if (sArc < 3f || sArc > 27f) continue;
                    float expected = world.GetHeight(vx, vz) + 0.01f * sArc * sArc;
                    float ground = world.GetHeight(vx, vz) + DeltaAt(tc, vx, vz);
                    float off = ground - expected;
                    if (Mathf.Abs(off) > Mathf.Abs(worst)) worst = off;
                    checkedVertices++;
                }
            }
            Assert.True(checkedVertices >= 30, $"only {checkedVertices} vertices checked");
            Assert.True(Mathf.Abs(worst) < 0.15f, $"leveled ground in the flat core is off the road height by up to {worst:0.00} m");
        }
        finally { TearDown(); }
    }

    [Fact]
    public void MidRoadCrossSectionStaysLeveledAcrossASideSlope()
    {
        // With the ground rising 0.2 m per metre across the road, the flat
        // core (1.2 m half-width) either side of the centreline is brought to
        // the centreline height: -0.2 m uphill, +0.2 m downhill.
        SetUp(across: 0.2f);
        try
        {
            TerrainComp tc = Apply(0f);
            float centre = DeltaAt(tc, 0f, 0f);
            Assert.True(Mathf.Abs(centre) < 0.05f, $"centreline delta {centre:F3}");
            float uphill = DeltaAt(tc, 0f, 1f);
            float downhill = DeltaAt(tc, 0f, -1f);
            Assert.True(Mathf.Abs(uphill + 0.2f) < 0.03f, $"uphill core vertex delta {uphill:F3}, expected -0.200");
            Assert.True(Mathf.Abs(downhill - 0.2f) < 0.03f, $"downhill core vertex delta {downhill:F3}, expected +0.200");
        }
        finally { TearDown(); }
    }

    /// <summary>
    /// Where a levelled land road meets a paint-only waded ford, the land road's fill blend
    /// reaches past the bank onto the wade; reading the wade's paint-only points into the surface fit (never raising
    /// maxBlend or influencingPoints) tapers the land road smoothly down to the natural wade bed instead of ending in
    /// a step lip at the blend margin, while leaving the wade beyond the land road's reach completely untouched.
    /// </summary>
    [Fact]
    public void LevelledRoadMeetingAPaintedWadeLeavesNoStepLip()
    {
        // The profile of a swamp road meeting a paint-only wade, and a short 6 m U-shaped painted wade.
        var landAndWade = new List<RoadSpatialGrid.RoadPoint>
        {
            new(new Vector2(-8f, 0f), RoadWidth, 30.50f),
            new(new Vector2(-7f, 0f), RoadWidth, 30.50f),
            new(new Vector2(-6f, 0f), RoadWidth, 30.50f),
            new(new Vector2(-5f, 0f), RoadWidth, 30.50f),
            new(new Vector2(-4f, 0f), RoadWidth, 30.50f),
            new(new Vector2(-3f, 0f), RoadWidth, 30.54f),
            new(new Vector2(-2f, 0f), RoadWidth, 30.83f),
            new(new Vector2(-1f, 0f), RoadWidth, 30.70f),
            new(new Vector2( 0f, 0f), RoadWidth, 30.50f),
            new(new Vector2( 1f, 0f), RoadWidth, 30.40f, paintOnly: true),
            new(new Vector2( 2f, 0f), RoadWidth, 30.27f, paintOnly: true),
            new(new Vector2( 3f, 0f), RoadWidth, 30.16f, paintOnly: true),
            new(new Vector2( 4f, 0f), RoadWidth, 30.00f, paintOnly: true),
            new(new Vector2( 5f, 0f), RoadWidth, 29.87f, paintOnly: true),
            new(new Vector2( 6f, 0f), RoadWidth, 29.85f, paintOnly: true),
            new(new Vector2( 7f, 0f), RoadWidth, 29.85f, paintOnly: true),
            new(new Vector2( 8f, 0f), RoadWidth, 29.85f, paintOnly: true),
        };
        float prev = float.NaN;
        float worstStep = 0f;
        for (int i = 4; i < landAndWade.Count; i++)
        {
            var rp = landAndWade[i];
            float built = RoadTerrainModifier.ModelledHeight(landAndWade, rp.p, rp.h, null);
            if (!float.IsNaN(prev))
                worstStep = Mathf.Max(worstStep, Mathf.Abs(built - prev));
            prev = built;
            // Beyond the land road's blend margin (half width 2 m + widest margin ~2.6 m), the painted wade leaves the bed untouched.
            if (rp.p.x >= 5f)
                Assert.Equal(rp.h, built);
        }
        Assert.True(worstStep <= StairLayout.StepUp, $"seam step {worstStep:F3} m exceeds {StairLayout.StepUp:F2} m");

        // Short 6 m U-shaped painted wade between two dry banks held at 30.50 m.
        var shortWade = new List<RoadSpatialGrid.RoadPoint>();
        for (int x = -6; x <= 0; x++) shortWade.Add(new RoadSpatialGrid.RoadPoint(new Vector2(x, 0f), RoadWidth, 30.50f));
        float[] dip = { 30.30f, 30.10f, 29.90f, 29.90f, 30.10f, 30.30f };
        for (int k = 0; k < dip.Length; k++) shortWade.Add(new RoadSpatialGrid.RoadPoint(new Vector2(1f + k, 0f), RoadWidth, dip[k], paintOnly: true));
        for (int x = 7; x <= 13; x++) shortWade.Add(new RoadSpatialGrid.RoadPoint(new Vector2(x, 0f), RoadWidth, 30.50f));
        prev = float.NaN;
        float worstShortStep = 0f;
        for (int i = 4; i <= 15; i++)
        {
            var rp = shortWade[i];
            float built = RoadTerrainModifier.ModelledHeight(shortWade, rp.p, rp.h, null);
            if (!float.IsNaN(prev))
                worstShortStep = Mathf.Max(worstShortStep, Mathf.Abs(built - prev));
            prev = built;
        }
        Assert.True(worstShortStep <= StairLayout.StepUp, $"short-wade seam step {worstShortStep:F3} m exceeds {StairLayout.StepUp:F2} m");
    }
}
