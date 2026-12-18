using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// A valley viaduct's end with no plain gate on any heading (StructureEnds.Gates) is met by the road's own staircase off its
/// deck's end row (a stair gate): the search leaves or reaches the bank cell by its ordinary stair steps; the build meets the
/// end flush at the deck's edge (RoadCrossing.FromRowStairs / ToRowStairs, no end stairs, no apron) and lays that stretch from
/// the deck's end row as the road's own staircase in the crossing's flight kit (StairKit.BlackMarbleParapet on viaducts), with
/// height-aware road-headroom keep-out during layout search so flights steer clear of the road past their foot (while still
/// permitting high pass-overs with full player headroom).
/// </summary>
public class StairGateTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    /// <summary>A Mistlands valley along z: a flat at 120 m for x under -20, a floor at 106 m within 8 m of x = 0 (faces of 1.2),
    /// the far rim at 120 m from x = 20 to 24, then a cliff falling 2 m a metre to a flat at 90 m from x = 39 (30 m under the
    /// deck): too deep for the end's own stairs, too steep for road, so the far end has no plain gate.</summary>
    private sealed class FarCliffValley : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            float valley = Mathf.Min(120f, 106f + Mathf.Max(0f, Mathf.Abs(wx) - 8f) * 1.2f);
            return wx <= 24f ? valley : Mathf.Max(90f, 120f - 2f * (wx - 24f));
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 95;
    }

    /// <summary>A Mistlands valley whose far rim at x = 24 rises steeply at 2 m a metre up to a 150 m plateau from x = 39
    /// (30 m above the 120 m deck, mirror of <see cref="FarCliffValley"/>): too tall for end stairs and too steep for road, so
    /// the far end has no plain gate and its flight climbs UP off the deck.</summary>
    private sealed class FarRisingCliffValley : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            float valley = Mathf.Min(120f, 106f + Mathf.Max(0f, Mathf.Abs(wx) - 8f) * 1.2f);
            return wx <= 24f ? valley : Mathf.Min(150f, 120f + 2f * (wx - 24f));
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 96;
    }

    public StairGateTests()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    private (RoadCrossing c, List<RoadStairSpan>? spans, RoadStairRuns.LayRefusal said) LeftByAStairGate(WorldGenerator world, Vector2 onward)
    {
        RoadCrossing c = DvergrViaduct.ValleyCrossing(new Vector2(-24f, 0f), new Vector2(24f, 0f), world, out string why, RoadRules.Plain)
            ?? throw new InvalidOperationException(why);
        c.FromIndex = 1; c.ToIndex = 2;
        Assert.Empty(StructureEnds.Gates(c, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain).Far);
        Vector2 cell = new(32f, 0f), bottom = new(40f, 0f);
        var steps = new List<(Vector2 from, Vector2 to)> { (c.ToBank, cell), (cell, bottom) };
        bool IsStep(Vector2 a, Vector2 b) => steps.Any(s => (s.from == a && s.to == b) || (s.from == b && s.to == a));
        var path = new List<Vector2> { new(-90f, 0f), c.FromBank, c.ToBank, cell, bottom };
        for (int k = 1; k <= 8; k++) path.Add(bottom + onward * k);
        var bought = path.ToList();
        var crossings = new List<RoadCrossing> { c };

        Assert.Null(StructureEnds.MeetEnds(path, crossings, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, IsStep));
        Assert.True(c.ToRowStairs);
        Assert.False(c.FromRowStairs);
        Assert.Equal(0, c.ToEnd!.Value.Steps);
        Assert.Null(c.ToEnd.Value.Flight);
        Assert.Equal(bought.Skip(2), path.Skip(c.ToIndex));
        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, crossings, world, RoadRules.Plain, out RoadStairRuns.LayRefusal said);
        return (c, spans, said);
    }

    /// <summary>The road continues along the cliff foot: the long flight off the deck's row is laid in the viaduct's stepped
    /// black marble parapet kit, top on the deck, foot on the road below (> 4 m drop), DeckTop recorded for NoWayOff.</summary>
    [Fact]
    public void AGatelessEndLeftByStairStepsIsMetFlushAndItsStaircaseIsLaidOffTheDecksRow()
    {
        var world = new FarCliffValley();
        _scope.WithWorld(world);
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        try
        {
            var (c, spans, said) = LeftByAStairGate(world, new Vector2(0f, -8f));
            Assert.True(spans != null, $"not laid: {RoadStairRuns.Said(said.Why)}");
            RoadStairSpan span = Assert.Single(spans!);
            StructureEnds.End end = c.ToEnd!.Value;
            Assert.Equal(c.ToIndex, span.FromIndex);
            Assert.Same(StairKit.BlackMarble, span.Kit);
            Assert.True(span.Plan.BuiltDown);
            Assert.True(span.TopMet);
            Assert.NotNull(span.DeckTop);
            Assert.True(StructureEnds.OnTheDeck(span.Plan, end));
            Assert.True(span.ToHeight < end.Height - StructureEnds.MostEndRise);
        }
        finally { RoadLocationProtection.Reset(); }
    }

    /// <summary>Search == build on road-past-foot headroom: when the road continues straight away from the deck past the cliff
    /// foot, RoadClearance keeps the deck-row flight search out of player headroom over that road so it steers clear (or passes
    /// high overhead with full headroom) and succeeds on the first layout instead of refusing as "on its road".</summary>
    [Fact]
    public void ADeckRowFlightSteersClearOfTheRoadPastItsFoot()
    {
        var world = new FarCliffValley();
        _scope.WithWorld(world);
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        try
        {
            var (c, spans, said) = LeftByAStairGate(world, new Vector2(8f, 0f));
            Assert.True(spans != null, $"not laid: {RoadStairRuns.Said(said.Why)}");
            RoadStairSpan span = Assert.Single(spans!);
            StructureEnds.End end = c.ToEnd!.Value;
            Assert.Same(StairKit.BlackMarble, span.Kit);
            Assert.True(span.TopMet);
            Assert.NotNull(span.DeckTop);
            Assert.True(StructureEnds.OnTheDeck(span.Plan, end));
            Assert.True(span.ToHeight < end.Height - StructureEnds.MostEndRise);
        }
        finally { RoadLocationProtection.Reset(); }
    }

    /// <summary>The mirror at the near end: the road climbs up the cliff to a gateless near end by a bought stair step and
    /// crosses west; the staircase is laid off the deck's row in BlackMarbleParapet, foot on the road below, top on the deck.</summary>
    [Fact]
    public void AGatelessNearEndReachedByStairStepsIsMetFlushAndItsStaircaseIsLaidOffTheDecksRow()
    {
        var world = new FarCliffValley();
        _scope.WithWorld(world);
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        try
        {
            RoadCrossing c = DvergrViaduct.ValleyCrossing(new Vector2(24f, 0f), new Vector2(-24f, 0f), world, out string why, RoadRules.Plain)
                ?? throw new InvalidOperationException(why);
            Assert.Empty(StructureEnds.Gates(c, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain).Near);
            Vector2 cell = new(32f, 0f), bottom = new(40f, 0f);
            var steps = new List<(Vector2 from, Vector2 to)> { (bottom, cell) };
            bool IsStep(Vector2 a, Vector2 b) => steps.Any(s => (s.from == a && s.to == b) || (s.from == b && s.to == a));
            var path = new List<Vector2>();
            for (int k = 8; k >= 1; k--) path.Add(bottom + new Vector2(0f, -8f * k));
            path.AddRange(new[] { bottom, cell, c.FromBank, c.ToBank, new Vector2(-90f, 0f) });
            c.FromIndex = 10; c.ToIndex = 11;
            var bought = path.ToList();
            var crossings = new List<RoadCrossing> { c };

            Assert.Null(StructureEnds.MeetEnds(path, crossings, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, IsStep));
            Assert.True(c.FromRowStairs);
            Assert.False(c.ToRowStairs);
            StructureEnds.End end = c.FromEnd!.Value;
            Assert.Equal(0, end.Steps);
            Assert.Null(end.Flight);
            Assert.Equal(bought.Take(11), path.Take(c.FromIndex + 1));

            List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, crossings, world, RoadRules.Plain, out RoadStairRuns.LayRefusal said);
            Assert.True(spans != null, $"not laid: {RoadStairRuns.Said(said.Why)}");
            RoadStairSpan span = Assert.Single(spans!);
            Assert.Equal(c.FromIndex, span.ToIndex);
            Assert.Same(StairKit.BlackMarble, span.Kit);
            Assert.False(span.Plan.Reversed);
            Assert.True(span.TopMet);
            Assert.NotNull(span.DeckTop);
            Assert.True(StructureEnds.OnTheDeck(span.Plan, end));
            Assert.True(span.FromHeight < end.Height - StructureEnds.MostEndRise);
        }
        finally { RoadLocationProtection.Reset(); }
    }

    /// <summary>Climbing UP off a low deck: a gateless far end below a steep rising cliff is met flush and its staircase climbs
    /// off the deck's row to the plateau above in BlackMarbleParapet, foot on the deck, top finished onto the road above.</summary>
    [Fact]
    public void AGatelessEndClimbingUpOffALowDeckIsLaidOffTheDecksRow()
    {
        var world = new FarRisingCliffValley();
        _scope.WithWorld(world);
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        try
        {
            var (c, spans, said) = LeftByAStairGate(world, new Vector2(0f, -8f));
            Assert.True(spans != null, $"not laid: {RoadStairRuns.Said(said.Why)}");
            RoadStairSpan span = Assert.Single(spans!);
            StructureEnds.End end = c.ToEnd!.Value;
            Assert.Equal(c.ToIndex, span.FromIndex);
            Assert.Same(StairKit.BlackMarble, span.Kit);
            Assert.False(span.Plan.Reversed);
            Assert.False(span.TopMet);
            Assert.NotNull(span.DeckTop);
            Assert.True(StructureEnds.OnTheDeck(span.Plan, end));
            Assert.True(span.ToHeight > end.Height + StructureEnds.MostEndRise);
        }
        finally { RoadLocationProtection.Reset(); }
    }

    /// <summary>Height-aware road-past-foot keep-out: blocks pieces violating player headroom (RockClearances.Top) over the road
    /// past the foot, allows pieces passing high overhead with full player headroom, and exempts the joining step at the foot.</summary>
    [Fact]
    public void RoadClearanceAllowsHighHeadroomPassOverAndBlocksLowHeadroom()
    {
        var path = new List<Vector2> { new(0f, 0f), new(16f, 0f), new(24f, 0f), new(32f, 0f), new(48f, 0f) };
        float Ground(float x, float z) => 90f;
        RoadStairRuns.RoadClearance clear = RoadStairRuns.RoadClearance.Of(path, 0, 2, path[2], 90f, BridgeLayout.EndStairsWidth, StairKit.Stone, null, Ground);

        // Away from the foot, directly over the onward road segment (24,0) -> (48,0) at height 90 m:
        Vector2 overRoad = new(36f, 0f);
        float headroom = RockClearances.Top(0f);
        // Low underside inside headroom: refused.
        Assert.False(clear.Clear(overRoad, 90f + headroom - 0.5f, 90f + headroom + 0.5f, 90f));
        // High underside clearing player headroom (kit can hang clear): allowed.
        Assert.True(clear.Clear(overRoad, 90f + headroom + 0.5f, 90f + headroom + 1.5f, 90f));
        // Joining step at the foot (24,0) at road height: allowed.
        Assert.True(clear.Clear(new Vector2(25f, 0f), 89.5f, 90.5f, 90f));

        // Wide black-marble row (walls inside lanes straight down): high piece over road is also kept clear so dressing supports
        // do not drop onto the road, while the joining step at the foot remains allowed.
        RoadStairRuns.RoadClearance bmClear = RoadStairRuns.RoadClearance.Of(path, 0, 2, path[2], 90f, BridgeLayout.EndStairsWidth, StairKit.BlackMarble, null, Ground);
        Assert.False(bmClear.Clear(overRoad, 90f + headroom + 5f, 90f + headroom + 6f, 90f));
        Assert.True(bmClear.Clear(new Vector2(25f, 0f), 89.5f, 90.5f, 90f));
    }

    /// <summary>Lazy far-end gate evaluation inside the last try (t_flights = true) must never re-enter Flight -> NoGateAt ->
    /// Gates.Far -> EndGates -> AtSite -> Flight (stack overflow guard).</summary>
    [Fact]
    public void LazyFarGateProbeInsideFlightLastTryDoesNotRecurse()
    {
        var world = new FarCliffValley();
        _scope.WithWorld(world);
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        try
        {
            StructureEnds.ForgetGates();
            RoadCrossing c = DvergrViaduct.ValleyCrossing(new Vector2(24f, 0f), new Vector2(-24f, 0f), world, out string why, RoadRules.Plain)
                ?? throw new InvalidOperationException(why);
            // Do NOT pre-query Gates(c).Far — let MeetEnds' last try trigger NoGateAt -> Gates(c).Far lazily while t_flights is true.
            Vector2 cell = new(32f, 0f), bottom = new(40f, 0f);
            var steps = new List<(Vector2 from, Vector2 to)> { (bottom, cell), (cell, c.FromBank) };
            bool IsStep(Vector2 a, Vector2 b) => steps.Any(s => (s.from == a && s.to == b) || (s.from == b && s.to == a));
            var path = new List<Vector2>();
            for (int k = 8; k >= 1; k--) path.Add(bottom + new Vector2(0f, -8f * k));
            path.AddRange(new[] { bottom, cell, c.FromBank, c.ToBank, new Vector2(-90f, 0f) });
            c.FromIndex = 10; c.ToIndex = 11;
            var crossings = new List<RoadCrossing> { c };

            Assert.Null(StructureEnds.MeetEnds(path, crossings, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, IsStep));
            Assert.True(c.FromRowStairs);
            Assert.False(c.ToRowStairs);
        }
        finally { RoadLocationProtection.Reset(); }
    }

    /// <summary>A laid deck-row staircase passes StairKeepOut.WalkRefusal (exempting its own viaduct's leaving joint through the
    /// one ForWalk owner), anchors its span's deck end exactly to end.Edge/end.Height, and marks end.RowStairs so
    /// DvergrViaduct.BankParapet omits the arch across the flight's exit.</summary>
    [Fact]
    public void DeckRowStaircasePassesWalkRefusalAndOmitsEndArch()
    {
        var world = new FarCliffValley();
        _scope.WithWorld(world);
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        try
        {
            var (c, spans, said) = LeftByAStairGate(world, new Vector2(0f, -8f));
            Assert.True(spans != null, $"not laid: {RoadStairRuns.Said(said.Why)}");
            RoadStairSpan span = Assert.Single(spans!);
            StructureEnds.End end = c.ToEnd!.Value;
            Assert.True(end.RowStairs);
            Assert.True(span.TopMet);
            Assert.True(Vector2.Distance(span.FromPoint, end.Edge) <= 0.01f);
            Assert.Equal(end.Height, span.FromHeight, 3);

            string? walkRefusal = StairKeepOut.WalkRefusal(spans!, new[] { c }, world, out _, RoadRules.Plain);
            Assert.Null(walkRefusal);

            List<List<StructurePiece>> parapets = DvergrViaduct.BankParapet(end, p => world.GetHeight(p.x, p.y), c.Direction, new Vector2(-c.Direction.y, c.Direction.x), 0f, BridgeLayout.YawDegrees(c.Direction));
            Assert.DoesNotContain(parapets.SelectMany(side => side), p => p.Prefab == "blackmarble_arch");
        }
        finally { RoadLocationProtection.Reset(); }
    }

    /// <summary>RoadStairRuns.Find must not merge two same-way stair stretches across a crossing between them (e.g. a steep
    /// viaduct under SteepGapReach = 80 m with stair steps on both sides).</summary>
    [Fact]
    public void FindDoesNotMergeStairStretchesAcrossACrossing()
    {
        var path = new List<Vector2> { new(0f, 0f), new(8f, 0f), new(56f, 0f), new(64f, 0f) };
        var steps = new List<(Vector2 from, Vector2 to)> { (path[0], path[1]), (path[2], path[3]) };
        var crossing = new RoadCrossing { FromIndex = 1, ToIndex = 2, FromBank = path[1], ToBank = path[2] };
        float H(Vector2 p) => 100f - p.x; // steep drop across the 48 m crossing (< SteepGapReach)

        List<(int from, int to)> stretches = RoadStairRuns.Find(path, steps, H, new[] { crossing });
        Assert.Equal(2, stretches.Count);
        Assert.Equal((0, 1), stretches[0]);
        Assert.Equal((2, 3), stretches[1]);
    }
}
