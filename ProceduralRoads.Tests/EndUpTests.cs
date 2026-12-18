using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Steps up (the bridge-end solver: the mirror of the steps
/// down, within the same most): an end none of whose look's ways fits, where the deck's edge stands on its bank and the bank
/// rises past the cap beyond, is met by steps up off the deck (StructureEnds.Flex, End.Steps under 0), laid as a
/// deck flight (StructureEnds.ShortFlight); no way down or flush meets the same end.
/// </summary>
public sealed class EndUpTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public EndUpTests()
    {
        RoadRules.AmbientForTests = RoadRules.Ambient with { DeepWaterLanes = false };
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        RoadRules.AmbientForTests = RoadRules.Ambient with { DeepWaterLanes = true };
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        _scope.Dispose();
    }

    /// <summary>The bank beyond a deck's far edge: level with the deck for an apron and a bit (7 m), then a wall rising 2 in 1
    /// to 10 m over it. Met flush, the road's ease up the wall is past the earthwork cap; steps up off the deck bring it within.</summary>
    private static float Wall(float beyond) => Mathf.Clamp(2f * (beyond - 7f), 0f, 10f);

    /// <summary>Whether the road come straight in along the end's line meets <paramref name="natural"/>, and how: the end rule on
    /// its line gate (StructureEnds.OnItsLine, the gate road along the search heading nearest its line, as StructureEnds.Gates asks
    /// it).</summary>
    private static StructureEnds.SiteEnd? Site(RoadCrossing c, StructureEnds.End natural, Vector2 bank, WorldGenerator world, int most) =>
        StructureEnds.OnItsLineAlone(c, world, natural, bank, RoadNetworkGenerator.GroundBeforeRoads(world), RoadConstants.TerrainDeltaMax, most, TestRecord.Current);

    /// <summary>Whether the one owner meets <paramref name="c"/> (StructureEnds.MeetEnds) with its far end
    /// <paramref name="far"/> and no other, on its line or from its pad, its near end <paramref name="near"/> (null: as the
    /// bank takes it): as a crossing shared with the road that laid it, whose ends are kept, never chosen among ways. What says
    /// a way alone fits.</summary>
    private static bool Takes(RoadCrossing c, WorldGenerator world, StructureEnds.End far, float width = RoadConstants.RoadWidth,
        StructureEnds.End? near = null)
    {
        c.FromEnd = near ?? StructureEnds.Natural(c, world, TestRecord.Current).near;
        c.ToEnd = far;
        c.Shared = true;
        c.FromIndex = 1; c.ToIndex = 2;
        var path = new List<Vector2> { new(-90f, 0f), c.FromBank, c.ToBank, new(90f, 0f) };
        return StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null, width) == null;
    }

    private static StructureEnds.End With(StructureEnds.End end, int steps) => new(end.Edge, end.Up, end.Height, steps);

    /// <summary>
    /// A short end met by steps up through the one deck flight route (StructureEnds.ShortFlight):
    /// the end is the flight's (its way's steps up, StructureEnds.End.WaySteps, 1 to <paramref name="most"/>), a staircase in
    /// <paramref name="kit"/> the deck's width straight off the deck's edge, that many rises, and a top floor (RoadStairRuns.TopLandings)
    /// the road meets level, a stair's run past the top step; the structure lays no step of its own past that end (<paramref name="pieces"/>,
    /// its solve): the staircase owners lay them. Its top is met by its way as laid
    /// (a short way's end is met by its way, up as down; no top finish is laid past it).
    /// </summary>
    private static void AssertShortFlight(List<StructurePiece> pieces, string prefab, StructureEnds.End end, int most, StairKit kit)
    {
        Assert.True(end.Flight is DeckFlight { Climbs: true }, $"the end met with {end.Steps} steps and no flight up");
        DeckFlight flight = end.Flight!;
        int n = -end.WaySteps;
        Assert.Equal(flight.Short, n);
        Assert.InRange(n, 1, most);
        Assert.Equal(kit.Name, flight.Plan.Kit);
        int lanes = StairLayout.Lanes(BridgeLayout.EndStairsWidth);
        Assert.Equal(lanes * n, flight.Plan.Pieces.Count(p => p.Kind == StairPieceKind.Stair));
        Assert.Equal(n * StairLayout.PieceRise, flight.Plan.Rise, 3);
        Assert.Equal(end.Height + n * StairLayout.PieceRise, end.MeetHeight, 3);
        Assert.Equal((n + RoadStairRuns.TopLandings) * StairLayout.PieceRun, Vector2.Distance(end.Edge, end.Meet), 3);
        Assert.False(end.MeetsAtALowEdge, "the road meets a flight up's top floor at a walking edge");
        Assert.DoesNotContain(pieces, p => p.Prefab == prefab && Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - end.Edge, -end.Up) > 0f);
    }

    /// <summary>No way down or flush meets <paramref name="natural"/>: every row down to
    /// <paramref name="most"/>, all the rule could offer (StructureEnds.Ways, Flex), and flush, none of which fits alone
    /// (<see cref="Takes"/>); a way up does.</summary>
    private static void NoWayDownOrFlush(StructureEnds.End natural, int most, WorldGenerator world, Func<RoadCrossing> crossing)
    {
        var earth = RoadNetworkGenerator.GroundBeforeRoads(world);
        Assert.All(StructureEnds.Ways(natural, earth).Concat(StructureEnds.Flex(natural, earth, false, false, most)), w => Assert.InRange(w.end.Steps, -most, most));
        for (int steps = 0; steps <= most; steps++)
            Assert.False(Takes(crossing(), world, With(natural, steps)), $"met by {steps} steps down");
        Assert.Contains(Enumerable.Range(1, most), up => Takes(crossing(), world, With(natural, -up)));
    }

    // ------------------------------------------------------------------ the viaduct (black marble)

    /// <summary>A Mistlands world whose ground is <see cref="Height"/>; sea past |x|, |z| = 200.</summary>
    private sealed class Valley : WorldGenerator
    {
        public Func<float, float, float> Height = (_, _) => 60f;
        public override float GetHeight(float wx, float wy) => Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f ? 0f : Height(wx, wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 91;
    }

    private const float Top = 60f, Depth = 16f, Cliff = 10f;

    private static float Down(float top, float inward) => Mathf.Max(Top - Depth, top - Mathf.Clamp(inward, 0f, 100f) * Cliff);

    /// <summary>The deck's two end edges (x) of the valley jump from -24 to 24 along z = 0.</summary>
    private (float near, float far) Edges()
    {
        var probe = new Valley { Height = (x, _) => Mathf.Abs(x) > 20f ? Top : Top - Depth };
        _scope.WithWorld(probe);
        RoadCrossing c = DvergrViaduct.ValleyCrossing(new Vector2(-24f, 0f), new Vector2(24f, 0f), probe, out string why, TestRecord.Current)
            ?? throw new InvalidOperationException(why);
        var (near, far) = DvergrViaduct.EdgesOf(c, probe);
        return (near.x, far.x);
    }

    /// <summary>
    /// A viaduct over a valley whose far bank is level with its deck for 7 m (the deck at grade, its end met flush as the bank
    /// takes it) and then rises 2 in 1 to 10 m over it. Off, the far end is not met: flush, the road eased up the wall is cut
    /// past the cap, and steps down only cut deeper. With steps up, it is met by steps up off the deck within the viaduct's
    /// most (3), the road that many rises over the deck, by the one deck flight route (a black marble flight off the deck and its top
    /// floor, the staircase owners' to lay; the viaduct lays no step there), its top met by its way as laid, with
    /// no top case rows laid on past it.
    /// </summary>
    [Fact]
    public void AViaductEndUnderARisingBankIsMetByStepsUpInBlackMarble()
    {
        var (ne, fe) = Edges();
        float nearRim = ne + 2.5f, farRim = fe - 2.5f;
        var world = new Valley { Height = (x, _) => x < 0f ? Down(Top, x - nearRim) : x < fe ? Down(Top, farRim - x) : Top + Wall(x - fe) };
        _scope.WithWorld(world);
        RoadCrossing probe = DvergrViaduct.ValleyCrossing(new Vector2(-24f, 0f), new Vector2(24f, 0f), world, out string why, TestRecord.Current)
            ?? throw new InvalidOperationException(why);
        var natural = DvergrViaduct.Ends(probe, world, TestRecord.Current).far;
        int most = StructureEnds.MostSteps(probe, world);
        Assert.Equal(0, natural.Steps);
        Assert.Equal(RoadConstants.EndStepsMost, most);

        // No way down or flush meets it: none of them, the retry's rows down to the most included, fits alone; the steps up do.
        NoWayDownOrFlush(natural, most, world, () => DvergrViaduct.ValleyCrossing(new Vector2(-24f, 0f), new Vector2(24f, 0f), world, out _, TestRecord.Current)!);

        Assert.True(Site(probe, natural, probe.ToBank, world, most) is { End.WaySteps: < 0 }, "the site's straight road does not meet the end by steps up");
        RoadCrossing c = DvergrViaduct.ValleyCrossing(new Vector2(-24f, 0f), new Vector2(24f, 0f), world, out why, TestRecord.Current)
            ?? throw new InvalidOperationException(why);
        c.FromIndex = 1; c.ToIndex = 2;
        var path = new List<Vector2> { new(-90f, 0f), c.FromBank, c.ToBank, new(90f, 0f) };
        Assert.Null(StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null));
        var (near, far) = BridgeStructures.Ends(c, world, TestRecord.Current);
        Assert.Equal(0, near.Steps);
        AssertShortFlight(DvergrViaduct.Solve(c, world, 1, TestRecord.Current), DvergrViaduct.StepPrefab, far, most, StairKit.BlackMarble);
    }

    // ------------------------------------------------------------------ the stone kit

    /// <summary>A Black Forest world, no river: the stone reference's bed (StoneBridgeTests) under a 20 m deck along +x, and past
    /// the deck's ends (|x| over 9.5) the ground <see cref="Bank"/> gives.</summary>
    private sealed class StoneWorld : WorldGenerator
    {
        public Func<float, float> Bank = _ => 33.7f;
        /// <summary>The ground is no higher than this.</summary>
        public Func<float, float, float> Beside = (_, _) => float.PositiveInfinity;
        public override float GetHeight(float wx, float wy) => Mathf.Min(Along(wx), Beside(wx, wy));
        private float Along(float wx)
        {
            float a = Mathf.Abs(wx);
            if (a > 9.5f) return Bank(wx);
            if (a <= 7f) return 28f;
            if (a < 8f) return Mathf.Lerp(28f, 31f, a - 7f);
            return 31f;
        }
        public Heightmap.Biome Biome = Heightmap.Biome.BlackForest;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome;
        public override int GetSeed() => 76;
    }

    private const float StoneDeck = 34.83f;

    private RoadCrossing StoneBridge(StoneWorld world)
    {
        _scope.WithWorld(world);
        var c = RoadCrossing.Between(new Vector2(-10f, 0f), new Vector2(10f, 0f), 28f, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
        c.WaterLevel = StoneDeck - BridgeLayout.DeckFreeboard;
        c.Kit = BridgeStructures.Kit.Stone;
        return c;
    }

    /// <summary>
    /// A stone bridge whose far bank stands level with its deck for 7 m and then rises 2 in 1 to 10 m over it (the near bank a
    /// metre under the deck, met by its step). Off, the far end is not met. With steps up it is met by steps up off the deck
    /// (within the one cap, StructureEnds.MostEndSteps) through the one deck flight route: a stone flight off the deck and its top
    /// floor, the staircase owners' to lay (the bridge lays no stone_stair there), its top met by its way as laid, with
    /// no top case rows laid on past it.
    /// </summary>
    [Fact]
    public void AStoneBridgeEndUnderARisingBankIsMetByStepsUpInStone()
    {
        var world = new StoneWorld { Bank = x => x < 0f ? StoneDeck - 1f : StoneDeck + Wall(x - 10f) };
        RoadCrossing probe = StoneBridge(world);
        var natural = StructureEnds.Natural(probe, world, TestRecord.Current).far;
        int most = StructureEnds.MostSteps(probe, world);
        Assert.Equal(RoadConstants.EndStepsMost, most);

        // No way down or flush meets it: none of them, the retry's rows down to the most included, fits alone; the steps up do.
        NoWayDownOrFlush(natural, most, world, () => StoneBridge(world));

        Assert.True(Site(probe, natural, probe.ToBank, world, most) is { End.WaySteps: < 0 }, "the site's straight road does not meet the end by steps up");
        RoadCrossing c = StoneBridge(world);
        c.FromIndex = 1; c.ToIndex = 2;
        var path = new List<Vector2> { new(-90f, 0f), c.FromBank, c.ToBank, new(90f, 0f) };
        Assert.Null(StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null));
        var (near, far) = BridgeStructures.Ends(c, world, TestRecord.Current);
        Assert.True(near.WaySteps >= 1, $"the near end met with {near.WaySteps} steps");
        AssertShortFlight(BridgeLayout.SolveStoneComplete(c, world, 1, TestRecord.Current), BridgeLayout.StoneStairPrefab, far, most, StairKit.Stone);
    }

    /// <summary>
    /// An end way whose steps, down or up, lie on a stored road is refused (reject, never
    /// protect; StructureEnds.StepsOnARoad: a stored road runs across the steps, beyond their width on both sides). A stone bridge's far
    /// end met by its step down (its far bank a metre under the deck), or by steps up (the rising bank of
    /// <see cref="AStoneBridgeEndUnderARisingBankIsMetByStepsUpInStone"/>), on the bare ground; a road then stored across its first
    /// step, at the ground's height, and that way is refused.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEndsStepsOnAStoredRoadAreRefusedDownAsUp(bool up)
    {
        var world = new StoneWorld { Bank = x => x < 0f ? StoneDeck - 1f : up ? StoneDeck + Wall(x - 10f) : StoneDeck - 1f };
        RoadCrossing probe = StoneBridge(world);
        var natural = StructureEnds.Natural(probe, world, TestRecord.Current).far;
        // The way the bare ground meets it by.
        RoadCrossing c = StoneBridge(world);
        c.FromIndex = 1; c.ToIndex = 2;
        var path = new List<Vector2> { new(-90f, 0f), c.FromBank, c.ToBank, new(90f, 0f) };
        Assert.Null(StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null));
        StructureEnds.End met = c.ToEnd!.Value;
        Assert.True(up ? met.WaySteps < 0 : met.WaySteps >= 1, $"met by {met.WaySteps} steps on the bare ground: the world does not set the case");
        RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StructureEnds.ForgetRememberedEnds();
        Assert.True(Takes(StoneBridge(world), world, met), "the way alone does not meet the end on the bare ground");
        // A road across its first step, at the ground's height.
        Vector2 step = StructureEnds.StepCentre(met.Edge, met.Up, 0);
        var road = new List<Vector2>();
        for (float z = -30f; z <= 30f + 0.01f; z += 1f) road.Add(new Vector2(step.x, z));
        try
        {
            RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StructureEnds.ForgetRememberedEnds();
            RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(road, road.Select(p => world.GetHeight(p.x, p.y)).ToList(),
                road.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 60f, false));
            Assert.True(StructureEnds.StepsOnARoad(met), "the stored road is not read across the steps");
            Assert.False(Takes(StoneBridge(world), world, met), $"the end is still met by its {met.WaySteps} steps on the stored road");
        }
        finally { RoadSpatialGrid.Clear(); }
    }

    // ------------------------------------------------------------------ the mirrored rows

    /// <summary>The rows a low end and an end at grade take (StructureEnds.Ways), mirrored: at a deck sunk under the road (low the
    /// other way) the rows up off its edge to LowSteps, and at an end at grade in reach of the road over it one row up for
    /// looks; none where the deck's edge stands over its ground; the retry (Flex) carries on past them.</summary>
    [Fact]
    public void TheLowAndLookRowsAreMirroredUp()
    {
        var natural = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(-1f, 0f), 50f, 0);
        static float OnIt(Vector2 _) => 50f;
        static float UnderIt(Vector2 _) => 48f;
        int[] Up(IEnumerable<(StructureEnds.End end, bool pad)> ways) => ways.Where(w => w.end.Climbs).Select(w => w.end.Steps).ToArray();

        Assert.Empty(Up(StructureEnds.Ways(natural, OnIt)));
        Assert.Equal(new[] { -1, -1, -2, -2 }, Up(StructureEnds.Ways(natural, OnIt, lowUp: true)));
        Assert.Equal(new[] { -1, -1 }, Up(StructureEnds.Ways(natural, OnIt, lookUp: true)));
        Assert.Empty(Up(StructureEnds.Ways(natural, UnderIt, lowUp: true)));
        Assert.Equal(-3, StructureEnds.Flex(natural, OnIt, false, false, 3, lowUp: true).First(w => w.end.Climbs).end.Steps);
        Assert.Equal(-2, StructureEnds.Flex(natural, OnIt, false, false, 3, lookUp: true).First(w => w.end.Climbs).end.Steps);
        Assert.Equal(-1, StructureEnds.Flex(natural, OnIt, false, false, 3).First(w => w.end.Climbs).end.Steps);
        // The down side: a low end's rows down, the look's step down.
        Assert.Equal(new[] { 1, 1 }, StructureEnds.Ways(natural, OnIt, look: true).Where(w => w.end.Steps > 0).Select(w => w.end.Steps).ToArray());
    }

    /// <summary>The ways down and flush of an end (StructureEnds.Ways, then Flex to 4 steps), in their order, which breaks ties:
    /// one loop of rows serves down and up (StructureEnds.RowsPast), and those down are the same as with no steps up. Each
    /// step count is one way along the line, then one from the pad. Where the ground stands over the run's foot
    /// (<paramref name="sunk"/>), no row past it is offered.</summary>
    [Theory]
    [InlineData(0, false, false, false, "0", "1 2 3 4")]
    [InlineData(0, false, true, false, "0 1", "2 3 4")]
    [InlineData(0, false, true, true, "0", "")]
    [InlineData(1, false, false, false, "1 0", "2 3 4")]
    [InlineData(1, true, false, false, "1 2 0", "3 4")]
    [InlineData(1, true, false, true, "1 0", "")]
    [InlineData(2, true, false, false, "2 1 0", "3 4")]
    [InlineData(3, true, false, false, "3 2 1 0", "4")]
    [InlineData(3, false, false, true, "3 2 1 0", "")]
    [InlineData(6, false, false, false, "6 5 4 3 2 1 0", "")]
    public void TheWaysDownAndFlushComeInTheirOrder(int steps, bool low, bool look, bool sunk, string ways, string flex)
    {
        var natural = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(-1f, 0f), 50f, steps);
        float Ground(Vector2 _) => natural.MeetHeight + (sunk ? 0.6f : 0.4f);
        static string Down(IEnumerable<(StructureEnds.End end, bool pad)> taken)
        {
            var list = taken.Where(w => !w.end.Climbs).ToList();
            for (int i = 0; i < list.Count; i += 2) Assert.Equal((list[i].end, false, true), (list[i + 1].end, list[i].pad, list[i + 1].pad));
            return string.Join(" ", list.Where(w => !w.pad).Select(w => w.end.Steps));
        }
        Assert.Equal(ways, Down(StructureEnds.Ways(natural, Ground, low, look)));
        Assert.Equal(flex, Down(StructureEnds.Flex(natural, Ground, low, look, 4)));
    }

    /// <summary>The stone bridge of <paramref name="world"/>, its two ends met by the one owner (MeetEnds) from a road along
    /// its line; null where one is not.</summary>
    private (StructureEnds.End near, StructureEnds.End far)? StoneEnds(StoneWorld world)
    {
        RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StructureEnds.ForgetRememberedEnds();
        RoadCrossing c = StoneBridge(world);
        c.FromIndex = 1; c.ToIndex = 2;
        var path = new List<Vector2> { new(-90f, 0f), c.FromBank, c.ToBank, new(90f, 0f) };
        return StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null) == null ? BridgeStructures.Ends(c, world, TestRecord.Current) : null;
    }

    /// <summary>A bank that stands at the stone deck at its edge and 1.5 m over it a metre on.</summary>
    private static float Sunk(float beyond) => beyond < 1f ? StoneDeck - 0.3f : StoneDeck + 1.5f;

    /// <summary>
    /// A stone bridge whose banks both stand at its deck at the edge and 1.5 m over it a metre on (the deck taken from the bank
    /// points, the road arriving over it): each end low the other way (StructureEnds.Low with climb), its first two
    /// steps up cost nothing and meeting it flush LowFlushPrice, as a low deck's steps down. Both are met by one or two up, though
    /// each fits flush too: by the low end's rows and prices, not as the last resort (StructureEnds.Flex).
    /// </summary>
    [Fact]
    public void ADeckSunkUnderItsBankIsMetByAStepOrTwoUp()
    {
        var world = new StoneWorld { Bank = x => Sunk(Mathf.Abs(x) - 10f) };
        var on = StoneEnds(world);
        Assert.True(on is { near.WaySteps: < 0, far.WaySteps: < 0 }, $"met by {on?.near.WaySteps} and {on?.far.WaySteps}");
        Assert.InRange(-on!.Value.far.WaySteps, 1, StructureEnds.LowSteps);
        Assert.InRange(-on.Value.near.WaySteps, 1, StructureEnds.LowSteps);
        RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StructureEnds.ForgetRememberedEnds();
        Assert.True(Takes(StoneBridge(world), world, With(on.Value.far, 0), near: on.Value.near), "flush does not fit: the steps up are the last resort's, not the low end's");
    }

    /// <summary>
    /// A short end met by steps up is met by the one deck flight route
    /// (StructureEnds.ShortFlight), whatever the crossing's kind (the end rule, StructureEnds.AtSite, reads none): the deck sunk under
    /// its banks of <see cref="ADeckSunkUnderItsBankIsMetByAStepOrTwoUp"/>, both ends met by a stone flight of one or two steps up and
    /// its top floor, which the road meets level at its far edge, a walking edge; the bridge lays no step there.
    /// </summary>
    [Fact]
    public void AStepUpEndIsMetByAFlightUpAndItsTopFloor()
    {
        var world = new StoneWorld { Bank = x => Sunk(Mathf.Abs(x) - 10f) };
        RoadCrossing c = StoneBridge(world);
        c.FromIndex = 1; c.ToIndex = 2;
        var path = new List<Vector2> { new(-90f, 0f), c.FromBank, c.ToBank, new(90f, 0f) };
        Assert.Null(StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null));
        var (near, far) = BridgeStructures.Ends(c, world, TestRecord.Current);
        var pieces = BridgeLayout.SolveStoneComplete(c, world, 1, TestRecord.Current);
        AssertShortFlight(pieces, BridgeLayout.StoneStairPrefab, near, StructureEnds.LowSteps, StairKit.Stone);
        AssertShortFlight(pieces, BridgeLayout.StoneStairPrefab, far, StructureEnds.LowSteps, StairKit.Stone);
    }

    /// <summary>Whether <paramref name="p"/> is a stone or black marble piece (a staircase kit's: StairKit.Stone, StairKit.BlackMarble).</summary>
    private static bool StoneOrMarble(StructurePiece p) =>
        p.Prefab.StartsWith("stone_", StringComparison.Ordinal) || p.Prefab.StartsWith("blackmarble_", StringComparison.Ordinal);

    /// <summary>
    /// A wooden kit's ends up are flights in its own stair kit (
    /// StructureEnds.FlightKit, BridgeStructures.StairKitOf): the deck sunk under its banks of
    /// <see cref="ADeckSunkUnderItsBankIsMetByAStepOrTwoUp"/>, the crossing drawn in each wooden kit (the railed kits; the Dvergr wood
    /// kit in the Mistlands). Both ends are met by the one deck flight route (StructureEnds.ShortFlight): a straight flight up within
    /// the one cap (StructureEnds.MostEndSteps) and its top floors, laid in the kit's own stair kit, the railed kits' StairKit.Wood
    /// (wood_stair, a wood_floor top floor, railed) and the Dvergr wood kit's StairKit.DvergrWood (dvergrprops_wood_stair, its deck's
    /// planks as the top floor, no railing); the bridge lays no step there, and no stone or black marble piece stands in the bridge or
    /// the dressed flight.
    /// </summary>
    [Theory]
    [InlineData((int)BridgeStructures.Kit.WoodRail)]
    [InlineData((int)BridgeStructures.Kit.WoodBraced)]
    [InlineData((int)BridgeStructures.Kit.DvergrWood)]
    public void AWoodenKitsEndUpIsAStraightFlightInItsOwnStairKit(int kit)
    {
        var k = (BridgeStructures.Kit)kit;
        bool dvergr = k == BridgeStructures.Kit.DvergrWood;
        StairKit stairs = dvergr ? StairKit.DvergrWood : StairKit.Wood;
        Assert.Same(stairs, BridgeStructures.StairKitOf(k));
        var world = new StoneWorld { Bank = x => Sunk(Mathf.Abs(x) - 10f), Biome = dvergr ? Heightmap.Biome.Mistlands : Heightmap.Biome.BlackForest };
        RoadCrossing c = StoneBridge(world);
        c.Kit = k;
        Assert.True(BridgeStructures.IsWood(BridgeStructures.Drawn(c, world, TestRecord.Current)));
        Assert.Same(stairs, StructureEnds.FlightKit(c, world, TestRecord.Current));
        c.FromIndex = 1; c.ToIndex = 2;
        var path = new List<Vector2> { new(-90f, 0f), c.FromBank, c.ToBank, new(90f, 0f) };
        Assert.Null(StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null));
        var (near, far) = BridgeStructures.Ends(c, world, TestRecord.Current);
        var pieces = dvergr ? BridgeStructures.Solve(c, world, 1, TestRecord.Current) : BridgeLayout.SolveRailedComplete(c, world, 1, BridgeStructures.RailedKitOf(k)!, TestRecord.Current);
        Assert.DoesNotContain(pieces, StoneOrMarble);
        // Dressed a metre over the ground, so its floors are not buried and its posts are laid.
        float Ground(int x, int z) => world.GetHeight(x, z) - 1f;
        foreach (StructureEnds.End end in new[] { near, far })
        {
            AssertShortFlight(pieces, stairs.Stair, end, StructureEnds.MostEndSteps, stairs);
            DeckFlight flight = end.Flight!;
            Assert.Same(stairs, flight.Kit);
            Assert.Equal(0, flight.Plan.Turns);
            Assert.All(flight.Plan.Pieces.Where(p => p.Kind is StairPieceKind.Stair or StairPieceKind.Landing),
                p => Assert.Equal(p.Kind == StairPieceKind.Stair ? stairs.Stair : stairs.Floor, p.Prefab));
            StairRun run = StairRun.FromPlan(end.Edge, flight.Foot, flight.Plan.Width, flight.Plan, flight.Kit);
            var held = new StairSupport.Shortfall();
            var dressed = stairs.Dress(run, (x, z) => world.GetHeight(x, z) - 1f, Ground, false, held);
            Assert.True(dressed.Count > 0, $"refused: falling {string.Join(" ", held.Falling)} unheld {string.Join(" ", held.Unheld)} fell {string.Join(" ", held.Fell)}; pieces {string.Join(" ", run.Pieces.Select(p => p.Prefab + p.Position))}");
            Assert.DoesNotContain(dressed, StoneOrMarble);
            Assert.Contains(dressed, p => p.Kind == StructurePieceKind.StairStep && p.Prefab == stairs.Stair);
            List<StructurePiece> floors = dressed.FindAll(p => p.Kind == StructurePieceKind.StairFloor);
            Assert.NotEmpty(floors);
            Assert.All(floors, p => Assert.Equal(stairs.Floor, p.Prefab));
            bool railed = dressed.Exists(p => p.Kind is not (StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller or StructurePieceKind.StairSupport));
            Assert.Equal(!dvergr, railed);
            if (dvergr)
            {
                // Its deck's planks: two a 2 m row, across the way (their length along the flight's side), at the row's middle.
                int rows = flight.Plan.Pieces.Count(p => p.Kind == StairPieceKind.Landing) / StairLayout.Lanes(BridgeLayout.EndStairsWidth);
                Assert.Equal(2 * rows, floors.Count);
                Vector2 across = new(-end.Up.y, end.Up.x);
                Assert.All(floors, p => Assert.True(Mathf.Abs(Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - end.Edge, across)) < 0.01f,
                    "a plank off the row's middle"));
            }
        }
    }

    /// <summary>
    /// A wooden stair kit's pieces over the ground are held by its own posts (StairKit.Post, StairSupport's posts: the column its
    /// bridge carries its end steps on, BridgeLayout.EmitColumn): a straight flight of four stairs standing 3 m over flat ground, its
    /// pieces' undersides 3 to 6 m up, a column of the kit's post under each stair's middle down to the ground, the Dvergr wood kit's
    /// under every second stair only (its piles, as its bridge's bents stand). Taller than the
    /// wood support ceiling (BridgeLayout.RailedMaxColumn), a piece is not held.
    /// </summary>
    [Theory]
    [InlineData("wooden", 4)]
    [InlineData("dvergrwood", 2)]
    public void AWoodenStairKitsStairsAreHeldByItsOwnPosts(string name, int columns)
    {
        StairKit kit = StairKit.Named(name)!;
        var walking = new List<StructurePiece>();
        for (int k = 0; k < 4; k++)
            walking.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = kit.Stair, Position = new Vector3(0f, 3f + k, -2f * k), YawDegrees = 0f });
        float Flat(float x, float z) => 0f;
        float Finished(int x, int z) => 0f;
        List<StructurePiece> supports = StairSupport.Lay(kit, walking, Flat, Finished);
        Assert.All(supports, p => Assert.Equal(kit.Post, p.Prefab));
        Assert.Equal(columns, supports.Select(p => (Mathf.RoundToInt(p.Position.x), Mathf.RoundToInt(p.Position.z))).Distinct().Count());
        foreach (StructurePiece stair in walking)
        {
            StairSupport.Walk w = StairSupport.StairWalk(stair);
            Assert.False(StairSupport.Choose(kit, w, Flat).Refused);
        }
        StairSupport.Walk high = StairSupport.StairWalk(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = kit.Stair,
            Position = new Vector3(0f, BridgeLayout.RailedMaxColumn + 1f, 0f) });
        Assert.True(StairSupport.Choose(kit, high, Flat).Refused);
    }

    /// <summary>
    /// A crossing is drawn among the kits whose stairs are its ends' flights' kit (
    /// BridgeStructures.Draw, StructureEnds.EndFlightKit): the stone bridge of <see cref="AStepUpEndIsMetByAFlightUpAndItsTopFloor"/>,
    /// its ends met by stone flights, read again in the Meadows (where only the wooden kits fit), its kit not chosen yet: built in no
    /// kit, never a wooden kit with a stone flight at its end. The same crossing with its ends' flights in the railed kits' own stair
    /// kit (StairKit.Wood) is drawn in a railed kit.
    /// </summary>
    [Fact]
    public void ACrossingIsDrawnInAKitWhoseStairsAreItsEndsFlights()
    {
        var world = new StoneWorld { Bank = x => Sunk(Mathf.Abs(x) - 10f) };
        RoadCrossing c = StoneBridge(world);
        c.FromIndex = 1; c.ToIndex = 2;
        var path = new List<Vector2> { new(-90f, 0f), c.FromBank, c.ToBank, new(90f, 0f) };
        Assert.Null(StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null));
        Assert.Same(StairKit.Stone, StructureEnds.EndFlightKit(c));
        var meadows = new StoneWorld { Bank = world.Bank, Biome = Heightmap.Biome.Meadows };
        _scope.WithWorld(meadows);
        c.Kit = BridgeStructures.Kit.Undecided;
        Assert.Null(BridgeStructures.KitFor(c, meadows, TestRecord.Current));
        Assert.Null(BridgeStructures.Drawn(c, meadows, TestRecord.Current));
        StructureEnds.End WoodFlight(StructureEnds.End e)
        {
            DeckFlight f = e.Flight!;
            return new StructureEnds.End(e.Edge, e.Up, e.Height, 0, flight: new DeckFlight(f.Foot, f.FootUp, f.FootHeight, f.Plan, StairKit.Wood, f.Climbs));
        }
        c.FromEnd = WoodFlight(c.FromEnd!.Value);
        c.ToEnd = WoodFlight(c.ToEnd!.Value);
        Assert.Same(StairKit.Wood, StructureEnds.EndFlightKit(c));
        Assert.Same(StairKit.Wood, BridgeStructures.StairKitOf(BridgeStructures.Drawn(c, meadows, TestRecord.Current)));
    }

    /// <summary>
    /// A low structure's pair price (StructureEnds.PairCost): on top of
    /// StructureEnds.OneSidedPrice where its ends are not met alike, StructureEnds.StepDifferencePrice (0.5) for each step one end
    /// lays more than the other (the same count at both ends), up as down. Ends met alike by the same count pay nothing.
    /// </summary>
    [Fact]
    public void ALowStructuresPairPaysPerStepOfDifference()
    {
        Assert.Equal(0.5f, StructureEnds.StepDifferencePrice);
        static StructureEnds.End E(int steps) => new(new Vector2(0f, 0f), new Vector2(1f, 0f), StoneDeck, steps);
        Assert.Equal(0f, StructureEnds.PairCost(E(0), E(0)));
        Assert.Equal(0f, StructureEnds.PairCost(E(-2), E(-2)));
        Assert.Equal(0f, StructureEnds.PairCost(E(1), E(1)));
        Assert.Equal(0.5f, StructureEnds.PairCost(E(-1), E(-2)));
        Assert.Equal(0.5f, StructureEnds.PairCost(E(2), E(1)));
        Assert.Equal(StructureEnds.OneSidedPrice, StructureEnds.PairCost(E(1), E(-1)));
        Assert.Equal(StructureEnds.OneSidedPrice + 1f, StructureEnds.PairCost(E(2), E(0)));
        Assert.Equal(StructureEnds.OneSidedPrice + 1.5f, StructureEnds.PairCost(E(0), E(-3)));
    }

    /// <summary>
    /// A low stone bridge whose near bank stands a metre under its deck (met by its step down) and whose far bank is sunk over it
    /// (<see cref="Sunk"/>): met alone, the far end takes its free steps up. As a pair, one
    /// end down and the other up is not met alike and pays StructureEnds.OneSidedPrice, so the far end is not met by steps up.
    /// Its bank at the edge stands within half a rise under the deck, so the bank takes it flush (StructureEnds.Decide:
    /// no step buried in a level bank) and it is met flush: no step down offered into a bank
    /// over the deck past it.
    /// </summary>
    [Fact]
    public void ALowStructureIsMetAlikeNotDownAtOneEndAndUpAtTheOther()
    {
        var world = new StoneWorld { Bank = x => x < 0f ? StoneDeck - 1f : Sunk(x - 10f) };
        RoadCrossing probe = StoneBridge(world);
        Assert.True(Site(probe, StructureEnds.Natural(probe, world, TestRecord.Current).far, probe.ToBank, world, StructureEnds.MostSteps(probe, world)) is { End.WaySteps: < 0 },
            "the far end alone is not met by steps up: the world does not set the case");
        var on = StoneEnds(world);
        // Met alike (a strong preference): both flush, paying the low flush price once
        // (StructureEnds.Pair): at both low ends the low flush price is paid once, so both flush beats near down 1, far up 1.
        Assert.True(on is { near.WaySteps: 0, far.WaySteps: 0 }, $"met by {on?.near.WaySteps} and {on?.far.WaySteps}");
    }

    /// <summary>
    /// The low flush price only where a step up lands. A stone
    /// bridge's far end at grade (met flush as the bank takes it), its bank at the deck for a metre and a half, 0.6 m under it
    /// to 6 m, then up to 1.5 m over it by 9 m, where the road arrives: low the other way, and rows up are offered (its edge
    /// stands on its ground). A pit beside the road's edges 9 to 11 m out, 7 m under the deck, puts every way up past the
    /// earthwork cap (their road levelled a rise or two over the deck there), while flush and one step down for looks fit.
    /// No step up lands, so flush is priced as at an end that is not low and the end is met flush.
    /// </summary>
    [Fact]
    public void AnEndNoStepUpLandsAtPaysNoLowFlushPrice()
    {
        var world = new StoneWorld
        {
            Bank = x => x < 0f ? StoneDeck : Bluff(x - 10f),
            Beside = (x, z) => x >= 16f && x <= 18f && Mathf.Abs(z) >= 1.6f && Mathf.Abs(z) <= 2.4f ? StoneDeck - 7f : float.PositiveInfinity,
        };
        RoadCrossing probe = StoneBridge(world);
        var natural = With(StructureEnds.Natural(probe, world, TestRecord.Current).far, 0);
        Assert.Contains(StructureEnds.Ways(natural, RoadNetworkGenerator.GroundBeforeRoads(world), lowUp: true), w => w.end.Climbs);
        foreach (int steps in new[] { 0, 1, -1, -2 })
        {
            RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StructureEnds.ForgetRememberedEnds();
            Assert.True(steps >= 0 == Takes(StoneBridge(world), world, With(natural, steps)), $"{steps} steps: the world does not set the case");
        }
        Assert.Equal(0, Site(probe, natural, probe.ToBank, world, StructureEnds.MostSteps(probe, world))?.End.WaySteps);
    }

    /// <summary>
    /// The low flush price only where a step of the end's low way lands, down as up (the
    /// mirror of <see cref="AnEndNoStepUpLandsAtPaysNoLowFlushPrice"/>). A stone bridge's far bank a metre under its deck: low
    /// the down way, met by its step down. The case is set through the limit the end rule is asked with, not the ground: asked
    /// with no step allowed (its most steps 0), no way down is tried, while flush fits. No step down lands, so flush is priced
    /// as at an end that is not low, under LowFlushPrice. (On the rendered ground any block over the step's run lies inside the
    /// natural end's own apron and moves it, so the case is set through the limit.)
    /// </summary>
    [Fact]
    public void AnEndNoStepDownLandsAtPaysNoLowFlushPrice()
    {
        var bed = new StoneWorld { Bank = _ => float.PositiveInfinity };
        StructureEnds.SiteEnd? Far(bool stepless)
        {
            RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StructureEnds.ForgetRememberedEnds();
            var world = new Ground { Height = (x, z) => Mathf.Abs(x) <= 9.5f ? bed.GetHeight(x, z) : x < 0f ? StoneDeck : StoneDeck - 1f };
            _scope.WithWorld(world);
            var c = RoadCrossing.Between(new Vector2(-10f, 0f), new Vector2(10f, 0f), 28f, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
            c.WaterLevel = StoneDeck - BridgeLayout.DeckFreeboard;
            c.Kit = BridgeStructures.Kit.Stone;
            var natural = StructureEnds.Natural(c, world, TestRecord.Current).far;
            Assert.Equal(1, natural.Steps);
            return Site(c, natural, c.ToBank, world, stepless ? 0 : StructureEnds.MostSteps(c, world));
        }
        Assert.Equal(1, Far(stepless: false)?.End.WaySteps);
        var met = Far(stepless: true);
        Assert.True(met is { End.WaySteps: 0 }, $"met by {met?.End.WaySteps}: the world does not set the case");
        Assert.True(met!.Value.Price < StructureEnds.LowFlushPrice, $"flush priced {met.Value.Price}, the low flush price kept");
    }

    /// <summary>A bank by a deck's edge: under it by less than half a rise for a metre and a half, more than half a rise under
    /// it to 6 m, then up 2.1 m to 1.5 m over it by 9 m.</summary>
    private static float Bluff(float beyond) =>
        beyond < 1.5f ? StoneDeck : beyond < 6f ? StoneDeck - 0.6f : Mathf.Lerp(StoneDeck - 0.6f, StoneDeck + 1.5f, Mathf.Clamp01((beyond - 6f) / 3f));

    // ------------------------------------------------------------------ no row up offered

    /// <summary>The captured ground (Fixtures/ends-no-row-up.txt): the mesh between its vertices; 40 m past them.</summary>
    private sealed class Captured : WorldGenerator
    {
        private readonly Dictionary<(int, int), float> _at = new();
        public Captured()
        {
            foreach (string raw in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ends-no-row-up.txt")))
            {
                if (raw.StartsWith("#", StringComparison.Ordinal)) continue;
                string[] f = raw.TrimEnd('\r').Split(' ');
                int z = int.Parse(f[0], CultureInfo.InvariantCulture), x = int.Parse(f[1], CultureInfo.InvariantCulture);
                for (int i = 2; i < f.Length; i++) _at[(x + i - 2, z)] = float.Parse(f[i], CultureInfo.InvariantCulture);
            }
        }
        private float At(int x, int z) => _at.TryGetValue((x, z), out float h) ? h : 40f;
        public override float GetHeight(float wx, float wy)
        {
            int x = Mathf.FloorToInt(wx), z = Mathf.FloorToInt(wy);
            return BuriedPieces.BetweenVertices(wx - x, wy - z, At(x, z), At(x + 1, z), At(x, z + 1), At(x + 1, z + 1));
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 92285445;
    }

    /// <summary>The two ends <paramref name="c"/> is met by from its road, <paramref name="before"/> its near bank and
    /// <paramref name="after"/> its far one.</summary>
    private static (int near, int far) MetFrom(RoadCrossing c, WorldGenerator world, float width, Vector2[] before, Vector2[] after)
    {
        var path = new List<Vector2>(before) { c.FromBank, c.ToBank };
        path.AddRange(after);
        (c.FromIndex, c.ToIndex) = (before.Length, before.Length + 1);
        Assert.Null(StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null, width));
        return (c.FromEnd!.Value.Steps, c.ToEnd!.Value.Steps);
    }

    /// <summary>
    /// A valley viaduct's near end on a generated world: its deck (51 m) stands 2.5 m over the ground at its edge (48.5 m), the
    /// road arriving a metre over the deck. No row up is offered there (StructureEnds.RowsOffered), so the end is not low the
    /// other way: it is met flush (its far end within the one cap), with no LowFlushPrice and no OneSidedPrice.
    /// </summary>
    [Fact]
    public void AViaductEndOverItsGroundUnderTheRoadIsMetFlush()
    {
        // Its deck drawn a rise up, with its far end's natural steps past the most (bought), as the world had it.
        var world = new Captured();
        _scope.WithWorld(world);
        RoadCrossing c = DvergrViaduct.ValleyCrossing(new Vector2(-5080f, 5712f), new Vector2(-5136f, 5656f), world, out string why, RoadRules.Default)
            ?? throw new InvalidOperationException(why);
        var natural = StructureEnds.Natural(c, world, RoadRules.Default).near;
        Assert.Equal(51f, natural.Height, 1);
        Assert.Equal(48.5f, world.GetHeight(natural.Edge.x, natural.Edge.y), 1);
        Assert.Empty(StructureEnds.Ways(natural, RoadNetworkGenerator.GroundBeforeRoads(world), lowUp: true, lookUp: true).Where(w => w.end.Climbs));
        var (nearMet, farMet) = MetFrom(c, world, RoadConstants.RoadWidth,
            new[] { new Vector2(-5040f, 5784f), new(-5048f, 5776f), new(-5056f, 5768f), new(-5072f, 5760f), new(-5080f, 5744f), new(-5088f, 5728f) },
            new[] { new Vector2(-5144f, 5656f), new(-5152f, 5656f), new(-5168f, 5664f), new(-5184f, 5672f), new(-5200f, 5680f) });
        // The far end within the one cap (RoadConstants.EndStepsMost).
        Assert.Equal(0, nearMet);
        Assert.InRange(farMet, 0, RoadConstants.EndStepsMost);
    }

    /// <summary>
    /// A Dvergr wood bridge on the same world, its deck at 31.5 m: the ground at its near edge (30.9 m) and its far one
    /// (29.1 m) is under the 31 m a row up is offered from, the road arriving 1.6 m over the deck at the near end. Both ends
    /// are met flush, the near end's flush way paying no LowFlushPrice.
    /// </summary>
    [Fact]
    public void ABridgeWithBothEndsOverTheirGroundIsMetFlushAtBoth()
    {
        var world = new Captured();
        _scope.WithWorld(world);
        var c = RoadCrossing.Between(new Vector2(-2526.69f, 6834.08f), new Vector2(-2488.13f, 6818.11f), 20.4f, new Vector2(-2507.41f, 6826.10f), 0f, CrossingKind.Bridge);
        c.Kit = BridgeStructures.Kit.DvergrWood;
        var (near, far) = StructureEnds.Natural(c, world, RoadRules.Default);
        Assert.Equal(31.5f, near.Height, 2);
        Assert.Equal(30.9f, world.GetHeight(near.Edge.x, near.Edge.y), 1);
        Assert.Equal(29.1f, world.GetHeight(far.Edge.x, far.Edge.y), 1);
        foreach (var end in new[] { near, far })
            Assert.Empty(StructureEnds.Ways(end, RoadNetworkGenerator.GroundBeforeRoads(world), lowUp: true).Where(w => w.end.Climbs));
        Assert.Equal((0, 0), MetFrom(c, world, RoadConstants.RoadWidth, new[] { new Vector2(-2544f, 6856f) },
            new[] { new Vector2(-2488f, 6800f), new(-2488f, 6792f), new(-2480f, 6776f), new(-2472f, 6760f), new(-2472f, 6752f) }));
    }

    // ------------------------------------------------------------------ the cut under end steps

    /// <summary>A block of ground <paramref name="height"/> high over the first metre and a half out from the deck's far edge
    /// (<paramref name="fe"/>), beside the steps (1.5 to 2.5 m either side of their line): under the first step's two
    /// lanes, clear of the line the bank's look is read along and of the road the end lands.</summary>
    private static float Block(float x, float z, float fe, float height) =>
        x >= fe + 0.6f && x <= fe + 1.4f && Mathf.Abs(z) >= 1.5f && Mathf.Abs(z) <= 2.5f ? height : float.NegativeInfinity;

    /// <summary>The valley of <see cref="Met"/>, its far bank <paramref name="under"/> metres under its deck, with
    /// <paramref name="more"/> ground (the higher of the two) past its far edge, x and z from that edge.</summary>
    private Valley Under(float under, Func<float, float, float>? more = null)
    {
        var (ne, fe) = Edges();
        float nearRim = ne + 2.5f, farRim = fe - 2.5f;
        return new Valley
        {
            Height = (x, z) => x < 0f ? Down(Top, x - nearRim) : x < fe ? Down(Top - under, farRim - x)
                : Mathf.Max(Top - under, more?.Invoke(x - fe, z) ?? float.NegativeInfinity),
        };
    }

    private RoadCrossing Viaduct(WorldGenerator world)
    {
        _scope.WithWorld(world);
        return DvergrViaduct.ValleyCrossing(new Vector2(-24f, 0f), new Vector2(24f, 0f), world, out string why, TestRecord.Current) ?? throw new InvalidOperationException(why);
    }

    /// <summary>
    /// Steps down: a viaduct whose far bank stands 2 m under its deck is met by its two steps down; with a block of ground
    /// 15 m over their walk beside their first step, the cut under any step is past the cap: every row of steps is refused.
    /// The end is met flush by a road 2 m wide, which runs clear of the block; a road 4 m wide flush is cut into it past the cap
    /// too, and the end is not met. The steps' cut is as wide for both.
    /// </summary>
    [Theory]
    [InlineData(4f, null)]
    public void StepsDownCutPastTheCapAreRefused(float width, int? met)
    {
        Valley clear = Under(2f), blocked = Under(2f, (x, z) => Block(x, z, 0f, Top + 12f));
        Assert.Equal(2, Met(clear, width)?.far.WaySteps);
        RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StructureEnds.ForgetRememberedEnds();
        var natural = StructureEnds.Natural(Viaduct(blocked), blocked, TestRecord.Current).far;
        for (int steps = 1; steps <= 3; steps++)
            Assert.False(Takes(Viaduct(blocked), blocked, With(natural, steps), width), $"{steps} steps cut past the cap were laid");
        Assert.Equal(met, Met(blocked, width)?.far.WaySteps);
    }

    /// <summary>
    /// Steps up: the viaduct met by steps up (<see cref="AViaductEndUnderARisingBankIsMetByStepsUpInBlackMarble"/>) with a block
    /// of ground 12 m over the deck beside their first step: the cut through it is past the cap, and the end is not met.
    /// </summary>
    [Fact]
    public void StepsUpCutPastTheCapAreRefused()
    {
        const float width = 4f;
        Assert.True(Met(Under(0f, (x, _) => Top + Wall(x)), width) is { far.WaySteps: < 0 });
        RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StructureEnds.ForgetRememberedEnds();
        Assert.Null(Met(Under(0f, (x, z) => Mathf.Max(Top + Wall(x), Block(x, z, 0f, Top + 12f))), width));
    }

    /// <summary>
    /// A step cut at its edges alone: a gully 10 m under the deck runs under the steps' middle, and beside the first step the
    /// ground stands 4 m over the deck. The cut made there is 5 m deep at most, within the cap: the two steps fit (the cut is measured from
    /// the ground at the steps' edges, not the gully's floor).
    /// </summary>
    [Fact]
    public void AStepCutAtItsEdgesAloneIsJudgedAtItsOwnDepth()
    {
        Valley world = Under(2f, (x, z) => Block(x, z, 0f, Top + 4f));
        Func<float, float, float> ground = world.Height;
        var (_, fe) = Edges();
        world.Height = (x, z) => x >= fe + 0.4f && x <= fe + 2.6f && Mathf.Abs(z) <= 1.1f ? Top - 10f : ground(x, z);
        var end = With(StructureEnds.Natural(Viaduct(world), world, TestRecord.Current).far, 2);
        Assert.True(Takes(Viaduct(world), world, end), "the steps cut 5 m at their edges were refused");
    }

    /// <summary>
    /// A cut point over low ground is judged too: the guard near a step's ends stores it whatever is under it, and the writer
    /// cuts the higher ground beside it. Two steps down whose outermost cut points (1.75 m out) are over the flat, with ground
    /// 12 m over the deck from 1.9 m out: the vertices 2 m out are cut past the cap, so the steps are refused. With that ground
    /// 5 m over the deck it is within the cap and they fit: low ground under a point is never counted as fill.
    /// </summary>
    [Theory]
    [InlineData(12f, false)]
    [InlineData(5f, true)]
    public void AStepCutPointOverLowGroundIsJudgedForTheGroundBesideIt(float over, bool fits)
    {
        Valley world = Under(2f, (x, z) => x >= 0.4f && x <= 2.6f && Mathf.Abs(z) >= 1.9f && Mathf.Abs(z) <= 2.5f ? Top + over : float.NegativeInfinity);
        Assert.Equal(fits, Takes(Viaduct(world), world, With(StructureEnds.Natural(Viaduct(world), world, TestRecord.Current).far, 2), 2f));
    }

    /// <summary>
    /// Steps cut into a trench are refused (StructureEnds' check through RoadRidges, the one judge of it): three steps and the
    /// road they meet through a bank 4.5 m over that road on both sides, all within the cap. With the bank gone on one side (a
    /// shelf) they are taken. Down and up, on a road 2 m and 4 m wide, outside the Mistlands (no biome's own values).
    /// </summary>
    [Theory]
    [InlineData(4f, 3)]
    [InlineData(4f, -3)]
    public void StepsCutIntoATrenchAreRefused(float width, int steps)
    {
        float meet = StoneDeck - steps;
        bool Fits(bool shelf)
        {
            RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StructureEnds.ForgetRememberedEnds();
            var world = new StoneWorld { Bank = x => x < 0f ? StoneDeck - 1f : meet + 4.5f, Beside = (x, z) => shelf && x > 9.5f && z > 4f ? meet : float.PositiveInfinity };
            RoadCrossing c = StoneBridge(world);
            var (near, far) = StructureEnds.Natural(c, world, TestRecord.Current);
            return Takes(c, world, new StructureEnds.End(far.Edge, far.Up, StoneDeck, steps), width, new StructureEnds.End(near.Edge, near.Up, StoneDeck, 1));
        }
        Assert.True(Fits(shelf: true), "the steps on a shelf do not fit: the world does not set the case");
        Assert.False(Fits(shelf: false), "the steps cut into a trench were taken");
    }

    /// <summary>
    /// The steps' trench is judged by the rule their road's is (RoadRules.Mistlands' trench
    /// values): a trench 4.5 m deep and shorter than RoadRidges.TrenchMinLength through three steps and the road they meet. The end
    /// has no viaduct context, as at the search. Outside the Mistlands it is refused; in the Mistlands it is taken; and one that
    /// runs on past that length is refused in both. On a road 2 m and 4 m wide, down and up.
    /// </summary>
    [Theory]
    [InlineData(4f, 3)]
    [InlineData(4f, -3)]
    public void StepsCutIntoAShortTrenchAreTakenOnlyInTheMistlands(float width, int steps)
    {
        float meet = StoneDeck - steps;
        bool Fits(Heightmap.Biome biome, float until)
        {
            RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StructureEnds.ForgetRememberedEnds();
            float bankOver = steps > 0 ? 5.5f : 4.5f;
            var world = new StoneWorld { Biome = biome, Bank = x => x < 0f ? StoneDeck - 1f : meet + bankOver, Beside = (x, z) => x > until ? meet : float.PositiveInfinity };
            RoadCrossing c = StoneBridge(world);
            var (near, far) = StructureEnds.Natural(c, world, TestRecord.Current);
            return Takes(c, world, new StructureEnds.End(far.Edge, far.Up, StoneDeck, steps), width, new StructureEnds.End(near.Edge, near.Up, StoneDeck, 1));
        }
        Assert.False(Fits(Heightmap.Biome.BlackForest, until: 27f), "a short trench was taken outside the Mistlands");
        Assert.True(Fits(Heightmap.Biome.Mistlands, until: 27f), "a short trench was refused in the Mistlands");
        Assert.False(Fits(Heightmap.Biome.Mistlands, until: 60f), "a long trench was taken in the Mistlands");
    }

    // ------------------------------------------------------------------ a shared landing

    /// <summary>
    /// Two viaducts face each other, too near for each facing end's own run-up, on a flat 2 m under both decks: they share a
    /// landing (StructureEnds.Share). Each facing end is met two steps down alone, one shared: both viaducts met alike, their
    /// outer ends one step down, the pair price paid across both (StructureEnds.WithNear). With a block of ground 15 m over the first step's walk beside
    /// one of the two facing ends, that end's steps are refused as they are on its own (<paramref name="second"/>: the first
    /// viaduct's far end, or the second's near one): the same verdict alone and shared (met flush by a road 2 m wide, clear of
    /// the block; not met by one 4 m wide).
    /// </summary>
    [Theory]
    [InlineData(4f, false, null)]
    [InlineData(4f, true, null)]
    public void AnEndsStepsCutIsJudgedAlikeAloneAndOnASharedLanding(float width, bool second, int? met)
    {
        (int steps, bool shared)? Meet(bool block, bool alone) =>
            Facing(width, second, alone, 14f, (x, z, mine) => block && mine ? Block(x, z, 0f, Top + 12f) : float.NegativeInfinity);
        Assert.Equal((2, false), Meet(block: false, alone: true));
        Assert.Equal((1, true), Meet(block: false, alone: false));
        Assert.Equal(met, Meet(block: true, alone: true)?.steps);
        Assert.Equal(met, Meet(block: true, alone: false)?.steps);
    }

    /// <summary>A Black Forest world, no river, whose ground <see cref="Height"/> gives.</summary>
    private sealed class Ground : WorldGenerator
    {
        public Func<float, float, float> Height = (_, _) => 0f;
        public override float GetHeight(float wx, float wy) => Height(wx, wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.BlackForest;
        public override int GetSeed() => 77;
    }

    /// <summary>
    /// A shared landing offers the ways a lone end does, steps up too: two stone bridges
    /// along one line, each over the stone reference's bed, their facing deck edges 15 m apart (room on the landing for both ends'
    /// flights up and their top floors, StructureEnds.ShortFlight), every bank at the deck for a
    /// metre and two rises over it past that. Each end is low the other way. One facing end
    /// (<paramref name="second"/>: the first bridge's far end, or the second's near one) met alone, the other bridge's bed
    /// filled with bank, is met by its two free steps up; on the landing it shares with the other, by the same steps up.
    /// </summary>
    [Theory]
    [InlineData(4f, false)]
    [InlineData(4f, true)]
    public void ASunkEndIsMetByStepsUpAlikeAloneAndOnASharedLanding(float width, bool second)
    {
        const float gap = 15f, shift = 20f + gap;
        var bed = new StoneWorld { Bank = _ => float.PositiveInfinity };
        static float Bank(float beyond) => beyond < 1f ? StoneDeck - 0.3f : StoneDeck + 2f;
        (int steps, bool shared)? Meet(bool alone)
        {
            RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StructureEnds.ForgetRememberedEnds();
            bool first = !alone || !second, last = !alone || second;
            // Each bridge's bed (alone, only the one asked of), the banks round them.
            float Height(float x, float z) =>
                first && Mathf.Abs(x) <= 9.5f ? bed.GetHeight(x, z) : last && Mathf.Abs(x - shift) <= 9.5f ? bed.GetHeight(x - shift, z)
                : Bank(Mathf.Min(Mathf.Abs(x), Mathf.Abs(x - shift)) - 10f);
            var world = new Ground { Height = Height };
            _scope.WithWorld(world);
            RoadCrossing Bridge(float centre)
            {
                var c = RoadCrossing.Between(new Vector2(centre - 10f, 0f), new Vector2(centre + 10f, 0f), 28f, new Vector2(centre, 0f), 0f, CrossingKind.Bridge);
                c.WaterLevel = StoneDeck - BridgeLayout.DeckFreeboard;
                c.Kit = BridgeStructures.Kit.Stone;
                return c;
            }
            var crossings = new List<RoadCrossing>();
            if (first) crossings.Add(Bridge(0f));
            if (last) crossings.Add(Bridge(shift));
            var path = new List<Vector2> { new(-90f, 0f) };
            foreach (RoadCrossing c in crossings)
            {
                (c.FromIndex, c.ToIndex) = (path.Count, path.Count + 1);
                path.Add(c.FromBank);
                path.Add(c.ToBank);
            }
            path.Add(new Vector2(shift + 90f, 0f));
            if (StructureEnds.MeetEnds(path, crossings, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null, width) != null) return null;
            RoadCrossing of = second ? crossings[crossings.Count - 1] : crossings[0];
            return second ? (of.FromEnd!.Value.WaySteps, of.FromShared) : (of.ToEnd!.Value.WaySteps, of.ToShared);
        }
        var alone = Meet(alone: true);
        var shared = Meet(alone: false);
        Assert.True(alone is { steps: -2, shared: false }, $"alone: {alone}, shared: {shared}");
        Assert.Equal((alone!.Value.steps, true), shared);
    }

    /// <summary>
    /// One cap for every kit (RoadConstants.EndStepsMost 4): a structure's end is met by at most
    /// that many steps, a bridge's and a viaduct's alike (StructureEnds.MostSteps), up as down, and a flight off its deck is sought only
    /// past it (StructureEnds.PastTheEndStairs).
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(RoadConstants.EndStepsMost)]
    [InlineData(RoadConstants.EndStepsMost + 1)]
    public void OneCapOfEndStepsForEveryKitUpAsDown(int rises)
    {
        Assert.Equal(4, RoadConstants.EndStepsMost);
        Assert.Equal(RoadConstants.EndStepsMost, StructureEnds.MostEndSteps);
        Assert.Equal(rises > RoadConstants.EndStepsMost, StructureEnds.PastTheEndStairs(rises * StairLayout.PieceRise));
        Assert.Equal(rises > RoadConstants.EndStepsMost, DvergrViaduct.EndStairsPastMost(rises * StairLayout.PieceRise));
    }

    /// <summary>
    /// One or two steps are an end's sweet spot (StructureEnds.StairPrice): each step past
    /// StructureEnds.LowSteps costs twice StructureEnds.StepPrice. An end not low pays 1, 2, 4 and 6 for one to four steps; a low end,
    /// its first two free, 0, 0, 2 and 4, and LowFlushPrice met flush.
    /// </summary>
    [Fact]
    public void StepsPastTheSweetSpotCostTwice()
    {
        Assert.Equal(new[] { 0f, 1f, 2f, 4f, 6f }, Enumerable.Range(0, 5).Select(n => StructureEnds.StairPrice(n, low: false)));
        Assert.Equal(new[] { StructureEnds.LowFlushPrice, 0f, 0f, 2f, 4f }, Enumerable.Range(0, 5).Select(n => StructureEnds.StairPrice(n, low: true)));
    }

    /// <summary>
    /// An end on a shared landing is low its way only where a step that way lands, down as up, by the one rule an end met alone
    /// reads (StructureEnds.LowLands). Two stone bridges along one line, their facing deck
    /// edges 12 m apart over a landing a metre under the decks: both facing ends low the down way, met by their step down each,
    /// and both low. With the edges 5 m apart (the case set through the landing's own length, the limit the shared landing is
    /// asked with, not a wall in the ground) no pair with a step down fits between them, while the two met flush fit: neither
    /// end is low then, its flush priced as at an end that is not low.
    /// </summary>
    [Fact]
    public void ASharedLandingsEndIsLowOnlyWhereAStepItsWayLands()
    {
        var bed = new StoneWorld { Bank = _ => float.PositiveInfinity };
        StructureEnds.SharedLanding? Landing(bool block)
        {
            float shift = block ? 25f : 32f;
            RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StructureEnds.ForgetRememberedEnds();
            var world = new Ground
            {
                Height = (x, z) => Mathf.Abs(x) <= 9.5f ? bed.GetHeight(x, z) : Mathf.Abs(x - shift) <= 9.5f ? bed.GetHeight(x - shift, z)
                    : x > 9.5f && x < shift - 9.5f ? StoneDeck - 1f : StoneDeck,
            };
            _scope.WithWorld(world);
            RoadCrossing Bridge(float centre)
            {
                var c = RoadCrossing.Between(new Vector2(centre - 10f, 0f), new Vector2(centre + 10f, 0f), 28f, new Vector2(centre, 0f), 0f, CrossingKind.Bridge);
                c.WaterLevel = StoneDeck - BridgeLayout.DeckFreeboard;
                c.Kit = BridgeStructures.Kit.Stone;
                return c;
            }
            RoadCrossing first = Bridge(0f), second = Bridge(shift);
            var far = StructureEnds.Natural(first, world, TestRecord.Current).far;
            var near = StructureEnds.Natural(second, world, TestRecord.Current).near;
            Assert.True(far.Steps == 1 && near.Steps == 1, $"natural steps {far.Steps}, {near.Steps}: the world does not set the case");
            var path = new List<Vector2> { new(-90f, 0f), first.FromBank, first.ToBank, second.FromBank, second.ToBank, new(shift + 90f, 0f) };
            var earth = RoadNetworkGenerator.GroundBeforeRoads(world);
            return StructureEnds.Share(path, 2, 3, far, near, earth, RoadConstants.TerrainDeltaMax, null, RoadConstants.RoadWidth, earth, TestRecord.Current, (first, second, world));
        }
        var open = Landing(block: false);
        Assert.True(open is not null && open.Near.Low && open.FarLow && open.Near.Stepped is { End.WaySteps: 1 },
            $"open: low {open?.Near.Low}/{open?.FarLow}, stepped {open?.Near.Stepped?.End.WaySteps}");
        var blocked = Landing(block: true);
        Assert.True(blocked is not null && blocked.Near.Flush is not null && blocked.Near.Stepped is null,
            $"blocked: flush {blocked?.Near.Flush?.Price}, stepped {blocked?.Near.Stepped?.End.WaySteps}: the world does not set the case");
        Assert.False(blocked!.Near.Low, "the near end kept low with no step down landed");
        Assert.False(blocked.FarLow, "the far end kept low with no step down landed");
    }

    /// <summary>
    /// A shared landing pays the one pair price as a lone pair does (StructureEnds.PairCost):
    /// the two stone bridges of <see cref="ASunkEndIsMetByStepsUpAlikeAloneAndOnASharedLanding"/>, every bank sunk at the deck
    /// for a metre and two rises over it past that, but the second bridge's far bank a metre under its deck (its far end low,
    /// met by its step down). Its near end alone, the first bridge's bed filled with bank, would take its free steps up; as a
    /// pair with its far end's step down that is one-sided; its bank at the edge within half a rise under the deck, the bank
    /// takes it flush (StructureEnds.Decide), so no step down is offered and it is met flush,
    /// and the far end with it (met alike, the low flush price paid once), not by its step down. On
    /// the landing its near end shares with the first bridge's far end, the first bridge's near end up and the second's far end down leave one of
    /// the two pairs one-sided whichever way the landing is met (no floor past a short way's top, so an up/up landing fits):
    /// the pair price then holds across both bridges: at most one pair one-sided, and the chosen pair prices together no higher than
    /// the landing met flush with the second bridge met as alone.
    /// </summary>
    [Fact]
    public void ASharedLandingPaysThePairPriceAsALonePairDoes()
    {
        const float width = 4f;
        const float gap = 12f, shift = 20f + gap;
        var bed = new StoneWorld { Bank = _ => float.PositiveInfinity };
        static float Bank(float beyond) => beyond < 1f ? StoneDeck - 0.3f : StoneDeck + 2f;
        (int near, int far, bool shared, int firstNear, int firstFar)? Second(bool alone)
        {
            RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StructureEnds.ForgetRememberedEnds();
            float Height(float x, float z) =>
                !alone && Mathf.Abs(x) <= 9.5f ? bed.GetHeight(x, z) : Mathf.Abs(x - shift) <= 9.5f ? bed.GetHeight(x - shift, z)
                : x > shift ? StoneDeck - 1f : Bank(Mathf.Min(Mathf.Abs(x), Mathf.Abs(x - shift)) - 10f);
            var world = new Ground { Height = Height };
            _scope.WithWorld(world);
            RoadCrossing Bridge(float centre)
            {
                var c = RoadCrossing.Between(new Vector2(centre - 10f, 0f), new Vector2(centre + 10f, 0f), 28f, new Vector2(centre, 0f), 0f, CrossingKind.Bridge);
                c.WaterLevel = StoneDeck - BridgeLayout.DeckFreeboard;
                c.Kit = BridgeStructures.Kit.Stone;
                return c;
            }
            var crossings = new List<RoadCrossing>();
            if (!alone) crossings.Add(Bridge(0f));
            crossings.Add(Bridge(shift));
            var path = new List<Vector2> { new(-90f, 0f) };
            foreach (RoadCrossing c in crossings)
            {
                (c.FromIndex, c.ToIndex) = (path.Count, path.Count + 1);
                path.Add(c.FromBank);
                path.Add(c.ToBank);
            }
            path.Add(new Vector2(shift + 90f, 0f));
            if (StructureEnds.MeetEnds(path, crossings, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null, width) != null) return null;
            RoadCrossing of = crossings[crossings.Count - 1];
            RoadCrossing first = crossings[0];
            return (of.FromEnd!.Value.WaySteps, of.ToEnd!.Value.WaySteps, of.FromShared, first.FromEnd!.Value.WaySteps, first.ToEnd!.Value.WaySteps);
        }
        var alone = Second(alone: true);
        var shared = Second(alone: false);
        // Alone, met alike (a strong preference): both flush, paying the low flush price once
        // (StructureEnds.Pair): both flush beats near up 2 (its flight) beside the far end's step down.
        Assert.True(alone is { near: 0, far: 0, shared: false }, $"alone: {alone}, shared: {shared}");
        Assert.True(shared is { shared: true }, $"alone: {alone}, shared: {shared}");
        // On the shared landing, the pair price across both bridges (StructureEnds.PairCost, the one pair price).
        static StructureEnds.End E(int steps) => new(new Vector2(0f, 0f), new Vector2(0f, 1f), 0f, steps);
        static float Price(int near, int far) => StructureEnds.PairCost(E(near), E(far));
        static bool OneSided(int near, int far) => Math.Sign(near) != Math.Sign(far);
        var (n2, f2, _, n1, f1) = shared!.Value;
        Assert.True((OneSided(n1, f1) ? 1 : 0) + (OneSided(n2, f2) ? 1 : 0) <= 1, $"more than one pair one-sided: first ({n1}, {f1}), second ({n2}, {f2})");
        float chosen = Price(n1, f1) + Price(n2, f2), flush = Price(n1, 0) + Price(alone!.Value.near, alone.Value.far);
        Assert.True(chosen <= flush + 1e-4f, $"chosen first ({n1}, {f1}) second ({n2}, {f2}) prices {chosen}, the landing flush {flush}");
    }

    /// <summary>
    /// A shared landing's choice pays both bridges' pair prices (StructureEnds.Share, StructureEnds.PairCost through the one pair
    /// price): the two stone bridges of
    /// <see cref="ASharedLandingPaysThePairPriceAsALonePairDoes"/>, the first bridge's near bank and the second's far bank a metre
    /// under their decks (each low, met by its step down), mirror cases, and the banks between them sunk at the deck for a
    /// metre and two rises over it past that. Priced with the second bridge's pair alone, the landing took steps up, leaving
    /// the first bridge one end down and one up and the second one end up and one down; with the first bridge's own pair price
    /// in the landing's choice, both bridges are met alike.
    /// </summary>
    [Fact]
    public void ASharedLandingPaysBothBridgesPairPrices()
    {
        const float width = 4f;
        const float gap = 12f, shift = 20f + gap;
        var bed = new StoneWorld { Bank = _ => float.PositiveInfinity };
        static float Bank(float beyond) => beyond < 1f ? StoneDeck - 0.3f : StoneDeck + 2f;
        RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StructureEnds.ForgetRememberedEnds();
        float Height(float x, float z) =>
            Mathf.Abs(x) <= 9.5f ? bed.GetHeight(x, z) : Mathf.Abs(x - shift) <= 9.5f ? bed.GetHeight(x - shift, z)
            : x > shift || x < 0f ? StoneDeck - 1f : Bank(Mathf.Min(x, shift - x) - 10f);
        var world = new Ground { Height = Height };
        _scope.WithWorld(world);
        RoadCrossing Bridge(float centre)
        {
            var c = RoadCrossing.Between(new Vector2(centre - 10f, 0f), new Vector2(centre + 10f, 0f), 28f, new Vector2(centre, 0f), 0f, CrossingKind.Bridge);
            c.WaterLevel = StoneDeck - BridgeLayout.DeckFreeboard;
            c.Kit = BridgeStructures.Kit.Stone;
            return c;
        }
        var crossings = new List<RoadCrossing> { Bridge(0f), Bridge(shift) };
        var path = new List<Vector2> { new(-90f, 0f) };
        foreach (RoadCrossing c in crossings)
        {
            (c.FromIndex, c.ToIndex) = (path.Count, path.Count + 1);
            path.Add(c.FromBank);
            path.Add(c.ToBank);
        }
        path.Add(new Vector2(shift + 90f, 0f));
        Assert.Null(StructureEnds.MeetEnds(path, crossings, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null, width));
        RoadCrossing first = crossings[0], second = crossings[1];
        var (n1, f1, n2, f2) = (first.FromEnd!.Value.WaySteps, first.ToEnd!.Value.WaySteps, second.FromEnd!.Value.WaySteps, second.ToEnd!.Value.WaySteps);
        string met = $"first ({n1}, {f1}), second ({n2}, {f2})";
        Assert.True(second.FromShared, $"the landing not shared: {met}");
        Assert.True(Math.Sign(n1) == Math.Sign(f1) && Math.Sign(n2) == Math.Sign(f2), $"a bridge met one-sided: {met}");
    }

    /// <summary>
    /// How the one owner (MeetEnds) meets one of two viaducts' facing ends (<paramref name="second"/>: the first viaduct's far
    /// end, or the second's near one) and whether on a landing it shares with the other, null where a crossing is not met: their
    /// decks <paramref name="gap"/> metres apart or just over, on a flat 2 m under both. <paramref name="more"/> is more ground
    /// (the higher of the two) over the flat, by how far past the edge of the nearer deck, z, and whether that is the end
    /// asked of. The second valley is the first mirrored across the middle of the flat between them. Met
    /// <paramref name="alone"/>, the flat runs on where the other valley would be.
    /// </summary>
    private (int steps, bool shared)? Facing(float width, bool second, bool alone, float gap, Func<float, float, bool, float> more)
    {
        var (ne, fe) = Edges();
        float shift = Mathf.CeilToInt(2f * fe + gap), middle = shift * 0.5f;
        RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StructureEnds.ForgetRememberedEnds();
        float Flat(float x, float z, bool mine) => Mathf.Max(Top - 2f, more(x - fe, z, mine));
        float One(float x, float z, bool mine) => x < 0f ? Down(Top, x - (ne + 2.5f)) : x < fe ? Down(Top - 2f, fe - 2.5f - x) : Flat(x, z, mine);
        // Alone, what lies over the flat past the other deck's edge is left out: the flat runs on there.
        float Side(float x, float z, bool mine) => !alone || mine ? One(x, z, mine) : x < fe ? Top - 2f : Flat(x, z, false);
        var world = new Valley { Height = (x, z) => x <= middle ? Side(x, z, !second) : Side(shift - x, z, second) };
        _scope.WithWorld(world);
        RoadCrossing Jump(float from, float to) => DvergrViaduct.ValleyCrossing(new Vector2(from, 0f), new Vector2(to, 0f), world, out string why, TestRecord.Current)
            ?? throw new InvalidOperationException(why);
        var crossings = new List<RoadCrossing>();
        if (!alone || !second) crossings.Add(Jump(-24f, 24f));
        if (!alone || second) crossings.Add(Jump(shift - 24f, shift + 24f));
        var path = new List<Vector2> { new(-90f, 0f) };
        foreach (RoadCrossing c in crossings)
        {
            (c.FromIndex, c.ToIndex) = (path.Count, path.Count + 1);
            path.Add(c.FromBank);
            path.Add(c.ToBank);
        }
        path.Add(new Vector2(shift + 90f, 0f));
        if (StructureEnds.MeetEnds(path, crossings, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null, width) != null) return null;
        RoadCrossing of = second ? crossings[crossings.Count - 1] : crossings[0];
        return second ? (of.FromEnd!.Value.WaySteps, of.FromShared) : (of.ToEnd!.Value.WaySteps, of.ToShared);
    }

    /// <summary>The viaduct across <paramref name="world"/> from -24 to 24 along z = 0, its ends met by the one owner (MeetEnds):
    /// its two ends as met, or null where one is not.</summary>
    private (StructureEnds.End near, StructureEnds.End far)? Met(Valley world, float width = RoadConstants.RoadWidth)
    {
        RoadCrossing c = Viaduct(world);
        c.FromIndex = 1; c.ToIndex = 2;
        var path = new List<Vector2> { new(-90f, 0f), c.FromBank, c.ToBank, new(90f, 0f) };
        if (StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null, width) != null) return null;
        return BridgeStructures.Ends(c, world, TestRecord.Current);
    }

    // ------------------------------------------------------------------ the railed wooden kits

    // ------------------------------------------------------------------ the Dvergr wood kit

    /// <summary>
    /// The rows past an end start where their joint stands on its ground, read at that one point both ways (StructureEnds.RowsOffered),
    /// not the bank over the apron the end's low test reads (StructureEnds.Bank). Up: a ford span's far end, its deck (10 m) over the
    /// bed at its edge (6 m), the bank rising past the water (16 m): the end is low up by its bank, but no step up starts over the
    /// bed, so no row up is offered (and the end is priced as not low, no step up landing: LowLands). The edge on its bank, the rows
    /// up are offered. Down, the mirror: a run's foot buried in the bank by more than half a rise offers no row past it.
    /// </summary>
    [Fact]
    public void TheRowsPastAnEndStartOnlyWhereTheirJointStandsOnItsGround()
    {
        // Deck at 10 m, its edge at the origin, the road side toward -x.
        var natural = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(1f, 0f), 10f, 0);
        float OverTheBed(Vector2 p) => p.x < -0.5f ? 16f : 6f;
        Assert.True(StructureEnds.Low(natural, 10f, OverTheBed, climb: true));
        Assert.DoesNotContain(StructureEnds.Ways(natural, OverTheBed, lowUp: true), w => w.end.Climbs);
        float OnItsBank(Vector2 p) => p.x < 0.5f ? 16f : 6f;
        Assert.Contains(StructureEnds.Ways(natural, OnItsBank, lowUp: true), w => w.end.Climbs);
        // Down: one step (its foot 2 m out, at 9 m); the ground there 0.4 m over the foot offers the rows past it, 0.6 m does not.
        var down = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(1f, 0f), 10f, 1);
        Assert.Contains(StructureEnds.Ways(down, _ => 9.4f, low: true), w => w.end.Steps == 2);
        Assert.DoesNotContain(StructureEnds.Ways(down, _ => 9.6f, low: true), w => w.end.Steps == 2);
    }

    /// <summary>
    /// An end's look reads the same inputs both ways (mirror audit B3, StructureEnds.Looks): down the lower and up the higher of the
    /// road arriving and the bank under the end, which an end met alone has clamped to the dry floor (RoadWater.AtLeastDryFloor). A
    /// deck at the dry floor whose bank falls into the water past its edge, the road arriving under it: the bank read is the floor, so
    /// the deck stands in reach of it up and a step up for looks is offered, as the low test up reads it (the look up reads the
    /// bank clamped too). Whether its rows are offered is RowsPast's one test (StructureEnds.RowsOffered),
    /// not the look's: the edge over the water offers none, whatever the look says.
    /// </summary>
    [Fact]
    public void AnEndsLookReadsTheSameBankUpAsDown()
    {
        float floor = RoadWater.DryFloor;
        var natural = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(1f, 0f), floor, 0);
        float OnItsBank(Vector2 p) => p.x > -0.5f ? floor : floor - 2f;
        float bank = RoadWater.AtLeastDryFloor(StructureEnds.Arrival(natural.Edge, -natural.Up, OnItsBank));
        Assert.Equal(floor, bank);
        var (_, _, _, lookUp) = StructureEnds.Looks(natural, floor - 3f, bank, OnItsBank);
        Assert.True(lookUp);
        Assert.Contains(StructureEnds.Ways(natural, OnItsBank, lookUp: lookUp), w => w.end.Climbs);
        float OverTheWater(Vector2 p) => floor - 2f;
        var (_, _, _, lookUpOverWater) = StructureEnds.Looks(natural, floor - 3f, bank, OverTheWater);
        Assert.True(lookUpOverWater);
        Assert.DoesNotContain(StructureEnds.Ways(natural, OverTheWater, lookUp: lookUpOverWater), w => w.end.Climbs);
    }

    /// <summary>
    /// Where an end's variety comes from (a bridge end level with its bank is met flush; some
    /// flush, some by steps, steps only where needed): no rule of its own. The bank takes a level end flush
    /// (StructureEnds.Decide), and that end's look (StructureEnds.Looks) still offers it one step for looks either way where the
    /// deck stands in reach of the road arriving or its bank (StructureEnds.InReach): down where the road arrives under the deck, up where
    /// it arrives over it, flush first (StructureEnds.Ways). Which is taken is the one price's (StructureEnds.AtSite): flush
    /// alone, the step where flush does not fit or a low other end pairs it (StructureEnds.Pair; the east end of
    /// StructureEndTests.AnEndIsLandedOnWhereItsFillFitsAndElseTheRoadIsRefused). Out of reach under it, no step down for looks.
    /// </summary>
    [Fact]
    public void ALevelBanksFlushEndKeepsItsStepForLooksEitherWay()
    {
        const float deck = 38f;
        float Level(Vector2 p) => deck;
        StructureEnds.End natural = StructureEnds.Decide(new Vector2(-30f, 0f), new Vector2(1f, 0f), deck, Level);
        Assert.Equal(0, natural.Steps);

        var (low, look, lowUp, lookUp) = StructureEnds.Looks(natural, deck - 1f, deck, Level);
        Assert.False(low || lowUp, "a level end is low");
        Assert.True(look, "no step down for looks with the road arriving a metre under the deck");
        var down = StructureEnds.Ways(natural, Level, low, look, lowUp, lookUp).ToList();
        Assert.Equal(0, down[0].end.Steps);
        Assert.Contains(down, w => w.end.Steps == 1);

        (low, look, lowUp, lookUp) = StructureEnds.Looks(natural, deck + 1f, deck, Level);
        Assert.False(low || lowUp, "a level end is low");
        Assert.True(lookUp, "no step up for looks with the road arriving a metre over the deck");
        var up = StructureEnds.Ways(natural, Level, low, look, lowUp, lookUp).ToList();
        Assert.Equal(0, up[0].end.Steps);
        Assert.Contains(up, w => w.end.Steps == -1);

        (_, look, _, _) = StructureEnds.Looks(natural, deck - StructureEnds.LowDeckRise - 0.5f, deck, Level);
        Assert.False(look, "a step down for looks with the road arriving out of the deck's reach under it");
    }

}
