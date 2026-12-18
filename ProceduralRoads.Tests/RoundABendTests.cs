using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Round a bend (docs/OWNERS.md, Jobs): one bend owner, RoadSwitchbacks.Shape, for every bend of the finished road: inside a
/// piece, at a seam between pieces (road, raised ford, wade: the road's line shaped once across them,
/// RoadNetworkGenerator.PlanPieces), and on a waded ford's bed. A line it gives no turns for keeps its corners but rounds them
/// through their waypoints (RoadSwitchbacks.RoundKeptCorners), or is its legs where that would enter a Location's clearance.
/// </summary>
[Collection("RoadStatics")]
public sealed class RoundABendTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new ValheimWorldScope().WithNetwork(server: true);

    public void Dispose() { RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); RoadNetworkPersistence.Reset(); _scope.Dispose(); }

    private sealed class Flat : WorldGenerator
    {
        public float Height = 34f;
        public override float GetHeight(float x, float z) => Height;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override void GetRiverWeight(float x, float z, out float w, out float width) { w = 0f; width = 0f; }
    }

    /// <summary>Water everywhere inside a right-angle corner at (14, 0) but on its two legs: any arc round it is in the water.</summary>
    private sealed class WetInside : WorldGenerator
    {
        public override float GetHeight(float x, float z) => z > 0.3f && x < 13.7f ? 20f : 40f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float w, out float width) { w = 0f; width = 0f; }
    }

    private static float FromLegs(IEnumerable<Vector2> points, IReadOnlyList<Vector2> legs) => points.Max(q =>
    {
        float best = float.PositiveInfinity;
        for (int i = 1; i < legs.Count; i++)
        {
            Vector2 a = legs[i - 1], d = legs[i] - a;
            float t = Mathf.Clamp01(Vector2.Dot(q - a, d) / d.sqrMagnitude);
            best = Mathf.Min(best, Vector2.Distance(q, a + d * t));
        }
        return best;
    });

    /// <summary>The "corners" stage keeps the corner but rounds it: a corner whose full and least arcs both run into water is
    /// laid through its waypoint on a curve with no hard vertex, swinging outside the corner, never into the water inside it.</summary>
    [Fact]
    public void AKeptCornerIsRoundedThroughItsWaypoint()
    {
        var rules = RoadRules.Plain with { BendRadius = 24f, SwitchbackFallback = true };
        var world = new WetInside();
        _scope.WithWorld(world);
        var path = new List<Vector2> { new(-20f, 0f), new(14f, 0f), new(14f, 34f) };
        using var wiggle = StaticOverride.Set(() => RoadSpatialGrid.SuppressWiggle, true);
        RoadSpatialGrid.BendFallbacks.Clear();
        var plan = RoadSpatialGrid.PlanRoadPath(path, 4f, world, rules);
        Assert.True(plan != null, RoadSpatialGrid.LastRefusal);
        Assert.Contains(RoadSpatialGrid.BendFallbacks, kv => kv.Key.Item1 == RoadSpatialGrid.BendStage.Corners);
        Assert.Contains(plan!.Points, q => Vector2.Distance(q, path[1]) < 1e-3f);
        Assert.True(CornerFilletTests.SharpestVertex(plan.Points) < 45f, $"sharpest {CornerFilletTests.SharpestVertex(plan.Points):F1} deg");
        Assert.True(FromLegs(plan.Points, path) > 0.1f, "laid on its legs");
        Assert.DoesNotContain(plan.Points, q => q.x < 13.9f && q.y > 0.1f);
    }

    /// <summary>A waded ford's bed (followTerrain) is rounded by the bend owner as any piece is, its heights the bed's own: a right
    /// angle between 40 m legs is one arc of the full bend radius, tangent to both legs.</summary>
    [Fact]
    public void AWadedBedIsRoundedByTheBendOwner()
    {
        var rules = RoadRules.Plain with { BendRadius = 24f };
        var world = new Flat { Height = 29.6f };
        _scope.WithWorld(world);
        var path = new List<Vector2> { new(0f, 0f), new(40f, 0f), new(40f, 40f) };
        var plan = RoadSpatialGrid.PlanRoadPath(path, 4f, world, rules, followTerrain: true);
        Assert.True(plan != null, RoadSpatialGrid.LastRefusal);
        Assert.True(plan!.FollowTerrain);
        Assert.InRange(CornerFilletTests.TightestRadius(plan.Points), 24f * 0.95f, 24f * 1.1f);
        Assert.True(plan.Points.Min(q => Vector2.Distance(q, path[1])) > 9f, "the corner is cut by the arc");
        Assert.All(plan.Heights, h => Assert.Equal(29.6f, h, 3));
    }

    /// <summary>
    /// Live numbers (a generated world, the guard tower door at (-8187, -1734)): the way onto the landing at (-8201.00, -1738.00) round the tower
    /// turns 80 degrees at (-8198.70, -1762.19), a vertex of its lead-round line, and the crossing detector cuts the line into two
    /// raised-ford pieces there, (-8199.27, -1756.14) to the vertex and the vertex to (-8193.30, -1762.66). Two points each, the
    /// bend owner would round neither and the seam would be a bare 80 degree corner. Shaped once across its pieces, the road turns
    /// there on an arc, and its pieces still meet end to end.
    /// </summary>
    [Fact]
    public void TheSeamBetweenTwoRaisedFordPiecesIsRounded() => SeamIsRounded(new Flat { Height = 31.3f }, 29.6f);

    /// <summary>The same seam standing in its pool, as a raised ford does: the arc's points are over water, under the ford's floor.
    /// A raised ford's arcs are judged by its raise's own rule (fill over water at the ford's floor within the earthwork cap,
    /// RoadWater.BuiltDryOrFilled), not as dry land's, so the seam is still rounded, not laid as a corner.</summary>
    [Fact]
    public void TheSeamOfTwoRaisedFordsInTheirPoolIsRoundedByTheRaisesRule() => SeamIsRounded(new PoolAt(new Vector2(-8198.70f, -1762.19f), 5f), 30.4f);

    /// <summary>Dry ground at 30.85 m but within <c>radius</c> of <c>centre</c>, a pool whose bed is 30.4 m, under the shallow line
    /// (RoadWater.BuiltDry refuses it). Under half a metre between them: the seam and the bend after it (119 degrees together) make
    /// no climbing switchback (RoadSwitchbacks.Shape marks one only where the ground spans more), so the arcs are what is judged.</summary>
    private sealed class PoolAt : WorldGenerator
    {
        private readonly Vector2 _centre; private readonly float _radius;
        public PoolAt(Vector2 centre, float radius) { _centre = centre; _radius = radius; }
        public override float GetHeight(float x, float z) => Vector2.Distance(new Vector2(x, z), _centre) < _radius ? 30.4f : 30.85f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override void GetRiverWeight(float x, float z, out float w, out float width) { w = 0f; width = 0f; }
    }

    private void SeamIsRounded(WorldGenerator world, float bed)
    {
        var rules = RoadRules.Plain with { BendRadius = 24f };
        _scope.WithWorld(world);
        var path = new List<Vector2>
        {
            new(-8201.00f, -1738.00f), new(-8199.27f, -1756.14f), new(-8198.70f, -1762.19f), new(-8193.30f, -1762.66f),
            new(-8181.02f, -1763.73f), new(-8166.73f, -1753.94f),
        };
        RoadCrossing Raise(int from, int to)
        {
            var c = RoadCrossing.Between(path[from], path[to], bed, (path[from] + path[to]) * 0.5f, 4f, CrossingKind.Ford, FordStyle.Raise);
            c.Shallow = true;
            c.FromIndex = from; c.ToIndex = to;
            return c;
        }
        var crossings = new List<RoadCrossing> { Raise(1, 2), Raise(2, 3) };
        using var wiggle = StaticOverride.Set(() => RoadSpatialGrid.SuppressWiggle, true);
        var plans = RoadNetworkGenerator.PlanRoadPathWithCrossings(path, crossings, 4f, rules, null, null);
        Assert.True(plans != null, RoadSpatialGrid.LastRefusal);
        Assert.True(plans!.Count >= 3, $"{plans.Count} piece(s)");
        var line = new List<Vector2>();
        foreach (var p in plans)
        {
            if (line.Count > 0) Assert.True(Vector2.Distance(line[line.Count - 1], p.Points[0]) < 1e-3f, "two pieces do not meet end to end");
            line.AddRange(line.Count > 0 ? p.Points.Skip(1) : p.Points);
        }
        Vector2 corner = path[2];
        Assert.True(line.Min(q => Vector2.Distance(q, corner)) > 0.5f, "the seam is still a corner on the line");
        Assert.True(CornerFilletTests.SharpestVertex(line) < 20f, $"sharpest {CornerFilletTests.SharpestVertex(line):F1} deg");
    }

    /// <summary>Two roads' ends joined as one road's bend (RoadSwitchbacks.JoinBend): a turn the bend owner rounds gives its curve at
    /// the road's bend radius; a hairpin on a climb, which the owner lays as a switchback's turn with no curve of its own, gives
    /// none, so the join is left to the junction fill.</summary>
    [Fact]
    public void AJoinBendIsTheOwnersCurveAndNeverASwitchbacksTurn()
    {
        var rules = RoadRules.Plain with { BendRadius = 24f };
        _scope.WithWorld(new Flat());
        var square = new List<Vector2> { new(0f, 0f), new(40f, 0f), new(40f, 40f) };
        List<Vector2>? shaped = RoadSwitchbacks.JoinBend(square, RoadConstants.RoadWidth, rules, _ => 34f, least: false, out List<bool>? curve, out EndTurn turn);
        Assert.NotNull(shaped);
        Assert.NotNull(curve);
        Assert.Equal(24f, turn.Radius, 2);
        Assert.InRange(CornerFilletTests.TightestRadius(shaped!), 24f * 0.9f, 24f * 1.1f);

        var hairpin = new List<Vector2> { new(0f, 0f), new(100f, 0f), new(10f, 30f) };
        Assert.Null(RoadSwitchbacks.JoinBend(hairpin, RoadConstants.RoadWidth, rules, q => 34f + q.x * 0.1f, least: false, out _, out EndTurn hairpinTurn));
        Assert.False(hairpinTurn.Clipped);
        Assert.Null(hairpinTurn.Why);
        Assert.True(float.IsPositiveInfinity(hairpinTurn.Radius), $"radius {hairpinTurn.Radius}");
        Assert.Null(RoadSwitchbacks.JoinBend(hairpin, RoadConstants.RoadWidth, rules, q => 34f + q.x * 0.1f, least: true, out _, out _));
    }
}
