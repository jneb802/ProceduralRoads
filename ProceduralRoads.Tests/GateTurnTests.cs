using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A turn the search takes onto or off a crossing's gate road is judged by the bend owner (RoadSwitchbacks.Shape) as it lays
/// it, not by an angle of the search's own: Shape reports the turn it laid at each end or asked gate vertex of the line
/// (RoadSwitchbacks.LastEnds), and a turn it clips as a snap spur, or rounds tighter than its least bend, is refused
/// (RoadSwitchbacks.EndsRounded), so the search takes another way. One verdict for both ends: the start's is the end's on the
/// line reversed.
/// </summary>
[Collection("RoadStatics")]
public sealed class GateTurnTests : IDisposable
{
    private static readonly RoadRules Rules = RoadRules.Plain with { BendRadius = 24f };
    private const float Width = RoadConstants.RoadWidth;
    private static float Flat(Vector2 _) => 40f;

    private readonly ValheimWorldScope _scope = new();

    public GateTurnTests()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        RoadSpatialGrid.ClearLaid();
        StructureEnds.ForgetGates();
        RoadLocationProtection.Reset();
        RoadLocationProtection.Source = null;
    }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        RoadSpatialGrid.ClearLaid();
        StructureEnds.ForgetGates();
        RoadLocationProtection.Reset();
        RoadLocationProtection.Source = null;
        _scope.Dispose();
    }

    private static string? AtEnd(List<Vector2> line, Vector2? gate = null) =>
        RoadSwitchbacks.EndsRounded(line, Width, Rules, Flat, start: false, end: true, endAt: gate);

    private static string? AtStart(List<Vector2> line, Vector2? gate = null)
    {
        var reversed = new List<Vector2>(line);
        reversed.Reverse();
        return RoadSwitchbacks.EndsRounded(reversed, Width, Rules, Flat, start: true, end: false, startAt: gate);
    }

    /// <summary>A road arriving east, turning back 135 degrees onto a 6 m last leg to its bank: Shape drops that leg as a snap spur
    /// (ClipEnd) and would lay the road straight to the bank across ground the search never judged. The turn is refused for it,
    /// at either end of the line.</summary>
    [Fact]
    public void ATurnClippedAsASpurIsRefused()
    {
        var line = new List<Vector2> { new(-40f, 16f), new(-24f, 0f), new(0f, 0f), new Vector2(-1f, 1f).normalized * 6f };
        Assert.Equal(SwitchbackRefusal.SpurClipped, AtEnd(line));
        Assert.Equal(SwitchbackRefusal.SpurClipped, AtStart(line));
        Assert.Equal(SwitchbackRefusal.SpurClipped, AtEnd(line, new Vector2(0f, 0f)));
        Assert.Equal(SwitchbackRefusal.SpurClipped, AtStart(line, new Vector2(0f, 0f)));
        Assert.True(RoadSwitchbacks.Shape(line, Width, out _, out _, Rules, Flat));
        Assert.True(RoadSwitchbacks.LastEnds.end.Clipped);
    }

    /// <summary>The same turn onto a long gate road (24 m) is no spur: Shape rounds it, wide enough, and it is taken.</summary>
    [Fact]
    public void TheSameTurnOntoALongGateRoadIsRounded()
    {
        var line = new List<Vector2> { new(-40f, 16f), new(-24f, 0f), new(0f, 0f), new Vector2(-1f, 1f).normalized * 24f };
        Assert.Null(AtEnd(line));
        Assert.Null(AtStart(line));
    }

    /// <summary>A square turn between an 8 m leg it shares with the turn before it and a 3 m gate road: the room on its legs
    /// rounds it on 2.7 m, under the least bend (RoadSwitchbacks.MinBendRadius) and no fillet reaches it; refused. With the leg
    /// before it its own (no turn behind) and a 5 m gate road it is rounded on 4.5 m and taken.</summary>
    [Fact]
    public void ATurnRoundedTighterThanTheLeastBendIsRefused()
    {
        var tight = new List<Vector2> { new(-16f, 16f), new(-8f, 8f), new(0f, 8f), new(0f, 5f) };
        Assert.Equal(SwitchbackRefusal.BelowLeastRadius, AtEnd(tight));
        Assert.Equal(SwitchbackRefusal.BelowLeastRadius, AtStart(tight));
        var room = new List<Vector2> { new(-24f, 8f), new(0f, 8f), new(0f, 3f) };
        Assert.Null(AtEnd(room));
        Assert.Null(AtStart(room));
    }

    /// <summary>A river crossing's bank rarely lies on the 4 m search grid, so its gate road bends gently at its last grid cell
    /// before the bank. Asking Shape at the gate vertex still judges the turn at the gate itself, not the bank jog: a reversal
    /// or tight turn at the gate is refused, and a straight arrival through the gate is taken, at either end.</summary>
    [Fact]
    public void AnOffGridBankJogStillJudgesTheTurnAtTheGate()
    {
        var gate = new Vector2(12f, 0f);
        var reversal = new List<Vector2> { new(0f, 0f), new(8f, 0f), gate, new(8f, 0f), new(4f, 0f), new(0f, 1.5f) };
        Assert.Equal(SwitchbackRefusal.BelowLeastRadius, AtEnd(reversal, gate));
        Assert.Equal(SwitchbackRefusal.BelowLeastRadius, AtStart(reversal, gate));

        var tight = new List<Vector2> { new(4f, 8f), new(12f, 8f), gate, new(8f, 0f), new(4f, 0f), new(0f, 1.5f) };
        Assert.Null(AtEnd(tight, gate));
        Assert.Null(AtStart(tight, gate));

        var straight = new List<Vector2> { new(28f, 0f), new(20f, 0f), gate, new(8f, 0f), new(4f, 0f), new(0f, 1.5f) };
        Assert.Null(AtEnd(straight, gate));
        Assert.Null(AtStart(straight, gate));
    }

    /// <summary>Asking leaves the planner's reading of the last Shape and its switches on this thread as they were, and still
    /// judges under full arcs even when a retry switch was set on the thread.</summary>
    [Fact]
    public void AskingLeavesTheLastShapeAsItWas()
    {
        var planned = new List<Vector2> { new(0f, 0f), new(30f, 0f), new(30f, 30f) };
        Assert.True(RoadSwitchbacks.Shape(planned, Width, out _, out _, Rules));
        var (refusal, refusalAt, curve, widths, filleted, shapes, ends) = (
            RoadSwitchbacks.LastRefusal, RoadSwitchbacks.LastRefusalAt, RoadSwitchbacks.LastCurve,
            RoadSwitchbacks.LastWidths, RoadSwitchbacks.LastFilleted, RoadSwitchbacks.Shapes, RoadSwitchbacks.LastEnds);
        bool oldBends = RoadSwitchbacks.SuppressBends, oldFillets = RoadSwitchbacks.SuppressFillets,
            oldLeast = RoadSwitchbacks.LeastBends, oldSwitchbacks = RoadSwitchbacks.SuppressSwitchbacks;
        try
        {
            RoadSwitchbacks.SuppressBends = true;
            RoadSwitchbacks.SuppressFillets = true;
            RoadSwitchbacks.LeastBends = true;
            RoadSwitchbacks.SuppressSwitchbacks = true;
            var tight = new List<Vector2> { new(-16f, 16f), new(-8f, 8f), new(0f, 8f), new(0f, 5f) };
            Assert.Equal(SwitchbackRefusal.BelowLeastRadius, AtEnd(tight));
            Assert.True(RoadSwitchbacks.SuppressBends);
            Assert.True(RoadSwitchbacks.SuppressFillets);
            Assert.True(RoadSwitchbacks.LeastBends);
            Assert.True(RoadSwitchbacks.SuppressSwitchbacks);
        }
        finally
        {
            RoadSwitchbacks.SuppressBends = oldBends;
            RoadSwitchbacks.SuppressFillets = oldFillets;
            RoadSwitchbacks.LeastBends = oldLeast;
            RoadSwitchbacks.SuppressSwitchbacks = oldSwitchbacks;
        }
        Assert.Equal(refusal, RoadSwitchbacks.LastRefusal);
        Assert.Equal(refusalAt, RoadSwitchbacks.LastRefusalAt);
        Assert.Same(curve, RoadSwitchbacks.LastCurve);
        Assert.Same(widths, RoadSwitchbacks.LastWidths);
        Assert.Equal(filleted, RoadSwitchbacks.LastFilleted);
        Assert.Equal(shapes, RoadSwitchbacks.Shapes);
        Assert.Equal(ends, RoadSwitchbacks.LastEnds);
    }

    /// <summary>A flat Meadows world split by a north-south river narrow enough to bridge inside |z| &lt;= 12 (|x| &lt; 27, span
    /// 54 m, wide enough for RoadRidges along z = 0); off |z| &lt;= 12 the water widens past MaxBridgeSpan on one side
    /// (<see cref="WideEast"/> or west), leaving the other bank dry everywhere.</summary>
    private sealed class FlatRiver : WorldGenerator
    {
        public bool WideEast = true;

        private bool Wet(float x, float z) => Mathf.Abs(z) <= 12f
            ? Mathf.Abs(x) < 27f
            : WideEast ? x > -27f && x < 1000f : x < 27f && x > -1000f;

        public override float GetHeight(float x, float z) => Wet(x, z) ? 26f : 34f;

        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            Heightmap.Biome.Meadows;

        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            weight = Wet(x, z) ? 1f : 0f;
            width = Mathf.Abs(z) <= 12f ? 54f : 1027f;
        }

        public override int GetSeed() => 66;
    }

    private static (StructureEnds.EndGate near, StructureEnds.EndGate far) StraightGates(WorldGenerator world, RoadRules rules)
    {
        var crossing = RoadCrossingDetector.Detect(new List<Vector2> { new(-64f, 0f), new(64f, 0f) }, world, rules, bridges: true, fords: false).Single();
        var gates = StructureEnds.Gates(crossing, world, rules.EarthworkLimit, rules);
        Assert.True(gates.Meets);
        int west = Array.FindIndex(RoadPathfinder.Directions, d => d.x == -1 && d.y == 0);
        int east = Array.FindIndex(RoadPathfinder.Directions, d => d.x == 1 && d.y == 0);
        return (gates.Near.Single(g => g.Heading == west), gates.Far.Single(g => g.Heading == east));
    }

    /// <summary>Arrival onto a near gate road: footprints leave only a NE diagonal corridor into the straight west gate (a
    /// 135-degree turn onto the gate road, past the search's 100-degree TurnLimit), while letting the search reach the bank cell
    /// to discover the bridge. FindPath takes the 135-degree turn onto the gate road because Shape rounds it above MinBendRadius.</summary>
    [Fact]
    public void SearchTakesARoundedSharpTurnOntoANearGateRoad()
    {
        var rules = RoadRules.Ambient with { TurnLimit = 100f, TurnWeight = 4f, BendRadius = 24f, SqueezeCorridor = 0f };
        using var cap = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        var world = new FlatRiver { WideEast = true };
        _scope.WithWorld(world);
        var (near, _) = StraightGates(world, rules);
        Vector2 gate = near.Gate;
        // Start outside the end's landing reach (so WithPins does not pin directly to start), approaching `gate` down the NE diagonal.
        Vector2 start = new Vector2(gate.x + 24f, 112f);
        Assert.True(start.x <= -32f, $"near gate {gate} too close to bank for NE corridor");
        // Block every approach to `gate` except the NE diagonal from `start`, block diagonal gate roads and off-axis
        // bridges at z = +-8, while leaving x = -32 open so the search discovers the bridge at (-32, 0) and offers it from `gate`.
        RoadLocationProtection.Set(new[]
        {
            new RoadLocationProtection.Footprint(new Vector2(gate.x - 12f, 0f), 6f),
            new RoadLocationProtection.Footprint(new Vector2(gate.x - 4f, 14f), 6f),
            new RoadLocationProtection.Footprint(new Vector2(gate.x, -14f), 8f),
            new RoadLocationProtection.Footprint(new Vector2(-44f, 34f), 4f),
            new RoadLocationProtection.Footprint(new Vector2(-32f, -14f), 4f),
            new RoadLocationProtection.Footprint(new Vector2(-40f, 10f), 3f),
            new RoadLocationProtection.Footprint(new Vector2(-40f, -10f), 3f),
            new RoadLocationProtection.Footprint(new Vector2(-17f, 18f), 9f),
            new RoadLocationProtection.Footprint(new Vector2(-17f, 36f), 9f),
            new RoadLocationProtection.Footprint(new Vector2(-17f, -18f), 9f),
            new RoadLocationProtection.Footprint(new Vector2(27f, 13f), 5f),
            new RoadLocationProtection.Footprint(new Vector2(27f, -13f), 5f),
            new RoadLocationProtection.Footprint(new Vector2(56f, 16f), 8f),
            new RoadLocationProtection.Footprint(new Vector2(56f, -16f), 8f),
            new RoadLocationProtection.Footprint(new Vector2(88f, 16f), 8f),
            new RoadLocationProtection.Footprint(new Vector2(88f, -16f), 8f),
        });
        StructureEnds.ForgetGates();
        var finder = new RoadPathfinder(world, rules)
            { Fords = false, Bridges = true, Stairs = false, Meander = 0f, TerrainVariancePenalty = 0f, BridgeCostFixed = 50f, BridgeCostPerMeter = 2f };
        List<Vector2>? path = finder.FindPath(start, new Vector2(120f, 0f));
        Assert.NotNull(path);
        Assert.True(path!.Any(p => Vector2.Distance(p, gate) < 0.5f), $"expected near gate {gate} in {string.Join(" -> ", path!)}");
        Assert.Contains(path!, p => p.x > 60f);
    }

    /// <summary>Departure off a far gate road (the mirror): (a) footprints force a 135-degree turn NW off the straight east far
    /// gate road onto a long diagonal exit (past TurnLimit 100): taken because Shape rounds it; (b) a 180-degree reversal straight
    /// back along the far gate road is refused; (c) leaving straight past the far gate and making an ordinary 90-degree turn north
    /// down the road is taken.</summary>
    [Fact]
    public void SearchJudgesDepartureOffAFarGateRoadByTheBendOwner()
    {
        var rules = RoadRules.Ambient with { TurnLimit = 100f, TurnWeight = 4f, BendRadius = 24f, SqueezeCorridor = 0f };
        using var cap = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        var world = new FlatRiver { WideEast = false };
        _scope.WithWorld(world);
        var (_, far) = StraightGates(world, rules);
        Vector2 gate = far.Gate;

        // (a) 135-degree turn NW off the east-heading far gate along a diagonal corridor, goal outside landing reach.
        Vector2 goalSharp = new Vector2(gate.x - 24f, 112f);
        Assert.True(goalSharp.x >= 32f, $"far gate {gate} too close to bank for NW corridor");
        RoadLocationProtection.Set(new[]
        {
            new RoadLocationProtection.Footprint(new Vector2(gate.x + 12f, 0f), 6f),
            new RoadLocationProtection.Footprint(new Vector2(gate.x + 4f, 14f), 6f),
            new RoadLocationProtection.Footprint(new Vector2(gate.x, -14f), 8f),
            new RoadLocationProtection.Footprint(new Vector2(32f, 14f), 4f),
            new RoadLocationProtection.Footprint(new Vector2(32f, -14f), 4f),
            new RoadLocationProtection.Footprint(new Vector2(40f, 10f), 3f),
            new RoadLocationProtection.Footprint(new Vector2(40f, -10f), 3f),
            new RoadLocationProtection.Footprint(new Vector2(-27f, 13f), 5f),
            new RoadLocationProtection.Footprint(new Vector2(-27f, -13f), 5f),
            new RoadLocationProtection.Footprint(new Vector2(-56f, 16f), 8f),
            new RoadLocationProtection.Footprint(new Vector2(-56f, -16f), 8f),
            new RoadLocationProtection.Footprint(new Vector2(-88f, 16f), 8f),
            new RoadLocationProtection.Footprint(new Vector2(-88f, -16f), 8f),
        });
        StructureEnds.ForgetGates();
        var sharpFinder = new RoadPathfinder(world, rules)
            { Fords = false, Bridges = true, Stairs = false, Meander = 0f, TerrainVariancePenalty = 0f, BridgeCostFixed = 50f, BridgeCostPerMeter = 2f };
        List<Vector2>? sharpPath = sharpFinder.FindPath(new Vector2(-120f, 0f), goalSharp);
        Assert.NotNull(sharpPath);
        Assert.True(sharpPath!.Any(p => Vector2.Distance(p, gate) < 0.5f), $"expected far gate {gate} in {string.Join(" -> ", sharpPath!)}");

        // (b) 180-degree reversal straight back west off the east-heading far gate into a walled corridor back to (32, 72):
        // every other exit from `gate` is walled off, so only a 180-degree reversal can leave it; refused by Shape.
        Vector2 goalBack = new Vector2(32f, 112f);
        RoadLocationProtection.Set(new[]
        {
            new RoadLocationProtection.Footprint(new Vector2(gate.x + 12f, 0f), 6f),
            new RoadLocationProtection.Footprint(new Vector2(gate.x - 4f, 12f), 6f),
            new RoadLocationProtection.Footprint(new Vector2(gate.x - 4f, -12f), 6f),
            new RoadLocationProtection.Footprint(new Vector2(27f, 24f), 14f),
            new RoadLocationProtection.Footprint(new Vector2(27f, -24f), 14f),
            new RoadLocationProtection.Footprint(new Vector2(32f, 14f), 4f),
            new RoadLocationProtection.Footprint(new Vector2(32f, -14f), 4f),
            new RoadLocationProtection.Footprint(new Vector2(40f, 10f), 3f),
            new RoadLocationProtection.Footprint(new Vector2(40f, -10f), 3f),
            new RoadLocationProtection.Footprint(new Vector2(-27f, 13f), 5f),
            new RoadLocationProtection.Footprint(new Vector2(-27f, -13f), 5f),
            new RoadLocationProtection.Footprint(new Vector2(-56f, 16f), 8f),
            new RoadLocationProtection.Footprint(new Vector2(-56f, -16f), 8f),
            new RoadLocationProtection.Footprint(new Vector2(-88f, 16f), 8f),
            new RoadLocationProtection.Footprint(new Vector2(-88f, -16f), 8f),
        });
        StructureEnds.ForgetGates();
        var reverseFinder = new RoadPathfinder(world, rules)
            { Fords = false, Bridges = true, Stairs = false, Meander = 0f, TerrainVariancePenalty = 0f, BridgeCostFixed = 50f, BridgeCostPerMeter = 2f };
        Assert.Null(reverseFinder.FindPath(new Vector2(-120f, 0f), goalBack));

        // (c) Straight exit past the far gate followed by an ordinary 90-degree turn north down the road.
        Vector2 turnAt = gate + new Vector2(16f, 0f);
        Vector2 goalTurn = turnAt + new Vector2(0f, 64f);
        RoadLocationProtection.Set(new[]
        {
            new RoadLocationProtection.Footprint(new Vector2(turnAt.x + 12f, 0f), 6f),
            new RoadLocationProtection.Footprint(new Vector2(turnAt.x - 11f, 11f), 6f),
            new RoadLocationProtection.Footprint(new Vector2(turnAt.x, -14f), 8f),
            new RoadLocationProtection.Footprint(new Vector2(32f, 14f), 4f),
            new RoadLocationProtection.Footprint(new Vector2(32f, -14f), 4f),
            new RoadLocationProtection.Footprint(new Vector2(40f, 10f), 3f),
            new RoadLocationProtection.Footprint(new Vector2(40f, -10f), 3f),
            new RoadLocationProtection.Footprint(new Vector2(-27f, 13f), 5f),
            new RoadLocationProtection.Footprint(new Vector2(-27f, -13f), 5f),
            new RoadLocationProtection.Footprint(new Vector2(-56f, 16f), 8f),
            new RoadLocationProtection.Footprint(new Vector2(-56f, -16f), 8f),
            new RoadLocationProtection.Footprint(new Vector2(-88f, 16f), 8f),
            new RoadLocationProtection.Footprint(new Vector2(-88f, -16f), 8f),
        });
        StructureEnds.ForgetGates();
        var turnFinder = new RoadPathfinder(world, rules)
            { Fords = false, Bridges = true, Stairs = false, Meander = 0f, TerrainVariancePenalty = 0f, BridgeCostFixed = 50f, BridgeCostPerMeter = 2f };
        List<Vector2>? turnPath = turnFinder.FindPath(new Vector2(-120f, 0f), goalTurn);
        Assert.NotNull(turnPath);
        Assert.True(turnPath!.Any(p => Vector2.Distance(p, turnAt) < 0.5f), $"expected turn {turnAt} in {string.Join(" -> ", turnPath!)}");
    }

    [Fact]
    public void EndsOnlyMatchesFullShapeLastEnds()
    {
        RoadRules rules = RoadRules.Default;
        var cases = new (List<Vector2> line, Func<Vector2, float>? heightAt, Vector2? startAt, Vector2? endAt)[]
        {
            // Straight line
            (new List<Vector2> { new(0f, 0f), new(16f, 0f), new(32f, 0f) }, null, null, null),
            // 135-degree spur clipped at end
            (new List<Vector2> { new(0f, 0f), new(24f, 0f), new(48f, 0f), new(42.34f, 5.66f) }, null, null, new Vector2(48f, 0f)),
            // 135-degree long gate road rounded
            (new List<Vector2> { new(0f, 0f), new(24f, 0f), new(48f, 0f), new(36.69f, 11.31f) }, null, null, new Vector2(48f, 0f)),
            // 135-degree below least radius
            (new List<Vector2> { new(0f, 0f), new(24f, 0f), new(48f, 0f), new(41.64f, 6.36f) }, null, null, new Vector2(48f, 0f)),
            // 180-degree hairpin reversal
            (new List<Vector2> { new(0f, 0f), new(24f, 0f), new(48f, 0f), new(32f, 0f) }, null, null, new Vector2(48f, 0f)),
            // Off-grid bank jog at end
            (new List<Vector2> { new(0f, 0f), new(24f, 0f), new(48f, 0f), new(40f, 8f), new(35f, 15f) }, null, null, new Vector2(48f, 0f)),
            // Climbing switchback (height difference > 0.5 m)
            (new List<Vector2> { new(0f, 0f), new(24f, 0f), new(24f, 12f), new(0f, 12f) }, q => q.y * 0.2f, null, null),
            // Short kink filleted across two vertices
            (new List<Vector2> { new(0f, 0f), new(24f, 0f), new(28f, 4f), new(28f, 28f) }, null, null, null),
        };

        foreach (var (line, heightAt, startAt, endAt) in cases)
        {
            bool fullOk = RoadSwitchbacks.Shape(line, RoadConstants.RoadWidth, out _, out _, rules, heightAt,
                startTurn: startAt, endTurn: endAt, endsOnly: false);
            var fullEnds = RoadSwitchbacks.LastEnds;

            bool fastOk = RoadSwitchbacks.Shape(line, RoadConstants.RoadWidth, out _, out _, rules, heightAt,
                startTurn: startAt, endTurn: endAt, endsOnly: true);
            var fastEnds = RoadSwitchbacks.LastEnds;

            Assert.Equal(fullOk, fastOk);
            Assert.Equal(fullEnds, fastEnds);
        }
    }
}
