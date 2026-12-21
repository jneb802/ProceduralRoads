using System;
using System.Collections.Generic;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The bridge-end solver's pinned-point rule: an end within its landing reach of the point its road is pinned to
/// (the road's start) is judged to it, the road from that point to the end planned by the road's own planner
/// and measured against the earthwork cap, in the one end rule: the build (StructureEnds.MeetEnds) and the search's check
/// (its exact gate at the pinned point, StructureEnds.PinnedGates) refuse or meet it alike. The case: a river bridge whose end the landing meets, eased to the
/// ground and left, while the road on to its pinned start 24 m off would have to fill a dip past the cap (the road lost): here a
/// gully across the road between the end and the start.
/// </summary>
public sealed class EndFixedTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public void Dispose()
    {
        StructureEnds.RoadFixed = null;
        _scope.Dispose();
    }

    /// <summary>A channel across x from -30 to 30, its bed at 26 m; the ground either side at 58 m (the deck's height), and west
    /// of the channel a gully across the road north of the bridge's line (z <see cref="GullyFrom"/> to <see cref="GullyTo"/>),
    /// <see cref="GullyFloor"/> deep at its floor.</summary>
    private sealed class GullyBank : WorldGenerator
    {
        public float GullyFrom = 20f, GullyTo = 30f, GullyFloor = 48f;
        public bool Gully = true;
        public override float GetHeight(float x, float z)
        {
            if (x > -30f && x < 30f) return 26f;
            if (Gully && x <= -30f && z >= GullyFrom && z <= GullyTo) return GullyFloor;
            return 58f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            weight = Mathf.Abs(x) < 30f ? 1f : 0f;
            width = 60f;
        }
        public override int GetSeed() => 65;
    }

    private static readonly Vector2 Start = new(-42f, 31f);

    /// <summary>The road built over the bridge, its points pinned to (<paramref name="pinned"/>) or none: without the pinned point.</summary>
    private (bool met, StructureEnds.End? near) Build(GullyBank world, bool pinned)
    {
        _scope.WithWorld(world);
        var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 26f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
        c.Kit = BridgeStructures.Kit.WoodRail;
        c.FromIndex = 2;
        c.ToIndex = 3;
        var path = new List<Vector2> { Start, new(-42f, 0f), new(-30f, 0f), new(30f, 0f), new(60f, 0f), new(90f, 0f) };
        StructureEnds.RoadFixed = pinned ? new StructureEnds.FixedEnds(path[0], null, path[path.Count - 1], null, default) : null;
        try { return (StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null) == null, c.FromEnd); }
        finally { StructureEnds.RoadFixed = null; }
    }

    private bool Site(GullyBank world)
    {
        _scope.WithWorld(world);
        var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 26f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
        c.Kit = BridgeStructures.Kit.WoodRail;
        StructureEnds.CrossingGates gates = StructureEnds.Gates(c, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain);
        return StructureEnds.PinnedGates(gates, c, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, new[] { Start }, Array.Empty<Vector2>(), default).Meets;
    }

    /// <summary>Without the rule the end is met, its landing eased to the ground short of the gully; with it the road on to the
    /// start, which must fill the gully, is past the cap: the end is not met, at the build and at the search alike.</summary>
    [Fact]
    public void AnEndWhoseRoadToItsPinnedStartIsPastTheCapIsNotMet()
    {
        var world = new GullyBank();
        Assert.True(Build(world, pinned: false).met, "without the pinned point the end's landing meets it");
        Assert.False(Build(world, pinned: true).met, "with the pinned point the road on to the start fills the gully past the cap");
        Assert.False(Site(world), "the search's check refuses it as the build does");
    }

    /// <summary>No gully: the road to the start is within the cap, and the end is met with the rule as without it, the same way.</summary>
    [Fact]
    public void AnEndWhoseRoadToItsPinnedStartFitsIsMetAsBefore()
    {
        var world = new GullyBank { Gully = false };
        var off = Build(world, pinned: false);
        var on = Build(world, pinned: true);
        Assert.True(off.met);
        Assert.Equal(off.met, on.met);
        Assert.Equal(off.near?.Steps, on.near?.Steps);
        Assert.True(Site(world));
    }

    /// <summary>A pinned point beyond the end's landing reach leaves the end's gates as they are.</summary>
    [Fact]
    public void APinnedPointOutOfReachIsNotJudged()
    {
        var world = new GullyBank();
        _scope.WithWorld(world);
        var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 26f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
        c.Kit = BridgeStructures.Kit.WoodRail;
        StructureEnds.CrossingGates gates = StructureEnds.Gates(c, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain);
        Assert.Same(gates, StructureEnds.PinnedGates(gates, c, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, new[] { new Vector2(-120f, 60f) }, Array.Empty<Vector2>(), default));
    }

    /// <summary>An island with a river 32 m wide across it (x from -16 to 16), its bed at 26 m, dry ground at 33 m either side (as
    /// CrossingHeadingTests' gully).</summary>
    private sealed class River : WorldGenerator
    {
        public override float GetHeight(float x, float z) => Mathf.Abs(x) > 400f || Mathf.Abs(z) > 400f ? 20f : Mathf.Abs(x) < 16f ? 26f : 33f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            weight = Mathf.Clamp01(1f - Mathf.Abs(x) / 32f);
            width = weight > 0f ? 64f : 0f;
        }
        public override int GetSeed() => 66;
    }

    /// <summary>A search start (or goal) inside a bridge end's zone, within its landing reach, is that side's exact
    /// and only gate: the road the search finds runs from the start straight to the near bank (from the far bank straight to the
    /// goal), the road the end rule judged with that point fixed. Without it the start's own cell is no gate, and the road had to
    /// leave the zone to a search cell's gate and come back along that gate road to the bank.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APinnedPointInsideAnEndsZoneIsThatSidesExactGate(bool atStart)
    {
        var world = new River();
        _scope.WithWorld(world);
        StructureEnds.ForgetGates();
        try
        {
            Vector2 from = atStart ? new Vector2(-26f, 3f) : new Vector2(-72f, 0f), to = atStart ? new Vector2(72f, 0f) : new Vector2(26f, -3f);
            List<Vector2>? path = new RoadPathfinder(world, RoadRules.Plain) { Bridges = true, Fords = false }.FindPath(from, to);
            Assert.NotNull(path);
            RoadCrossing c = Assert.Single(RoadCrossingDetector.Detect(path!, world, RoadRules.Plain, bridges: true, fords: false));
            string road = string.Join(" ", path!);
            if (atStart) Assert.True(c.FromIndex == 1, "the road runs from the start straight to the near bank: " + road);
            else Assert.True(c.ToIndex == path!.Count - 2, "the road runs from the far bank straight to the goal: " + road);
        }
        finally
        {
            StructureEnds.ForgetGates();
        }
    }

    [Fact]
    public void PinnedGateCacheReusesExactResultAndInvalidatesOnNetworkChangeOrForget()
    {
        var world = new GullyBank { Gully = false };
        _scope.WithWorld(world);
        StructureEnds.ForgetGates();
        try
        {
            var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 26f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
            c.Kit = BridgeStructures.Kit.WoodRail;
            StructureEnds.CrossingGates gates = StructureEnds.Gates(c, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain);
            int beforeFirst = StructureEnds.FixedJudged;
            StructureEnds.CrossingGates first = StructureEnds.PinnedGates(gates, c, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, new[] { Start }, Array.Empty<Vector2>(), default);
            int afterFirst = StructureEnds.FixedJudged;
            Assert.True(first.Meets);
            Assert.True(afterFirst > beforeFirst, "first PinnedGates call judges ToFixed");

            StructureEnds.CrossingGates second = StructureEnds.PinnedGates(gates, c, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, new[] { Start }, Array.Empty<Vector2>(), default);
            Assert.True(second.Meets);
            Assert.Equal(afterFirst, StructureEnds.FixedJudged);
            Assert.Equal(first.Near[0].Ways.Best?.Price, second.Near[0].Ways.Best?.Price);

            RoadNetworkGenerator.IslandNetworkChanged();
            StructureEnds.CrossingGates third = StructureEnds.PinnedGates(gates, c, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, new[] { Start }, Array.Empty<Vector2>(), default);
            Assert.True(third.Meets);
            Assert.True(StructureEnds.FixedJudged > afterFirst, "IslandNetworkChanged invalidates cached pinned gates");
        }
        finally
        {
            StructureEnds.ForgetGates();
        }
    }
}
