using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The bridge-end solver's gates: the search and the build ask the one end rule the same
/// question. The search buys a crossing at the gates of its ends (StructureEnds.Gates: the end rule on the road a searched road
/// arriving straight along each search heading would be); the road it then hands the build runs along a near gate road and a far
/// gate road, and the build meets each end by the way the search bought (StructureEnds.PlannedAt, never chosen again). Parity
/// (BRIEF rule 13): every gate pair the search would buy is met by the build on that road with the same ways; a heading the
/// search has no gate on is not met by the build either.
/// </summary>
public sealed class EndGateTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public EndGateTests()
    {
        StructureEnds.ForgetGates();
    }

    public void Dispose()
    {
        StructureEnds.ForgetGates();
        _scope.Dispose();
    }

    /// <summary>West banks: level, a step under the deck, at the deck, a cliff, a deep valley, a wet strip before dry ground, and
    /// a dry hole under the end with the ground back past it (a viaduct end over a hole, as the GT2 site has it), and a dry
    /// cliff 7 m down just past the bank.</summary>
    private static readonly Func<float, float>[] Banks =
    {
        _ => 34f, _ => 37f, _ => 38f, _ => 20f, _ => 8f, x => x > -40f ? RoadWater.ShallowLine - 1.5f : 36f, x => x > -36f ? RoadWater.Surface + 1.5f : 37.5f, x => x > -34f ? 37.5f : RoadWater.Surface + 0.5f,
    };

    private static RoadCrossing Crossing()
    {
        var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 26f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
        c.Kit = BridgeStructures.Kit.WoodRail;
        return c;
    }

    /// <summary>The road the search hands the build for a crossing bought from <paramref name="near"/> to <paramref name="far"/> (<paramref name="turned"/>: the road turns square at each gate):
    /// the near gate road from its gate in to the bank, the far one out to its gate, and a cell more on each side (the road carries
    /// on, here straight); the crossing between the banks.</summary>
    private static (List<Vector2> path, RoadCrossing c) Searched(StructureEnds.EndGate near, StructureEnds.EndGate far, bool turned = false)
    {
        var path = new List<Vector2>();
        Vector2Int dn = RoadPathfinder.Directions[near.Heading], df = RoadPathfinder.Directions[far.Heading];
        // Past the gates the road goes on straight, or turned square off its gate road (the end rule reads nothing there).
        if (turned) { dn = new Vector2Int(-dn.y, dn.x); df = new Vector2Int(df.y, -df.x); }
        for (int k = 3; k >= 1; k--) path.Add(near.Gate + new Vector2(dn.x, dn.y) * (k * RoadPathfinder.CellSize));
        for (int k = near.Road.Length - 1; k >= 0; k--) path.Add(near.Road[k]);
        int from = path.Count - 1;
        foreach (Vector2 p in far.Road) path.Add(p);
        for (int k = 1; k <= 3; k++) path.Add(far.Gate + new Vector2(df.x, df.y) * (k * RoadPathfinder.CellSize));
        var c = Crossing();
        c.FromIndex = from;
        c.ToIndex = from + 1;
        return (path, c);
    }

    [Fact]
    public void EveryGatePairTheSearchBuysTheBuildMeetsByTheSameWays()
    {
        int pairs = 0;
        foreach (var west in Banks)
        {
            var world = new StructureEndTests.WestBank { West = west };
            _scope.WithWorld(world);
            var gates = StructureEnds.Gates(Crossing(), world, RoadConstants.TerrainDeltaMax, RoadRules.Plain);
            if (!gates.Meets) continue;
            foreach (var near in gates.Near)
                foreach (var far in gates.Far)
                foreach (bool turned in new[] { false, true })
                {
                    var (path, c) = Searched(near, far, turned);
                    var plan = StructureEnds.PlannedAt(path, c, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain);
                    Assert.True(plan.HasValue, $"the build finds no plan on the searched road (near heading {near.Heading}, far {far.Heading})");
                    var (pn, pf) = StructureEnds.Choose(near, far);
                    RoadCrossing? unmet = StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null);
                    Assert.True(unmet == null, $"bank {west(-40f)}: the search bought near heading {near.Heading}, far {far.Heading} (turned {turned}); the build left it unmet");
                    Assert.Equal(pn.Steps, c.FromEnd!.Value.WaySteps);
                    Assert.Equal(pf.Steps, c.ToEnd!.Value.WaySteps);
                    Assert.Equal(pn.Pad, c.FromPad);
                    Assert.Equal(pf.Pad, c.ToPad);
                    pairs++;
                }
        }
        Assert.True(pairs > 20, $"{pairs} gate pairs");
    }

    /// <summary>A heading out of the near end the search has no gate on: the build on that road does not meet the end either (the
    /// same end rule on the same road).</summary>
    [Fact]
    public void AHeadingWithNoGateIsNotMetAtTheBuildEither()
    {
        int asked = 0;
        // Not the wet strip before dry ground: there the build's detector makes another crossing
        // there (no gate at the search, StructureEnds.Gates), which MeetEnds alone does not model.
        foreach (var west in Banks.Where(w => !(RoadWater.Wet(w(-34f)) && !RoadWater.Wet(w(-60f)))))
        {
            var world = new StructureEndTests.WestBank { West = west };
            _scope.WithWorld(world);
            var c0 = Crossing();
            var gates = StructureEnds.Gates(c0, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain);
            var natural = StructureEnds.Natural(c0, world, TestRecord.Current).near;
            // The far end's road straight east (its bank is level there).
            var farNatural = StructureEnds.Natural(c0, world, TestRecord.Current).far;
            List<Vector2> straightFar = StructureEnds.GateRoad(farNatural, c0.ToBank, 0, RoadConstants.TerrainDeltaMax);
            for (int h = 0; h < RoadPathfinder.Directions.Length; h++)
            {
                Vector2Int d = RoadPathfinder.Directions[h];
                if (Vector2.Dot(new Vector2(d.x, d.y), -natural.Up) <= 0f || gates.Near.Any(g => g.Heading == h)) continue;
                List<Vector2> road = StructureEnds.GateRoad(natural, c0.FromBank, h, RoadConstants.TerrainDeltaMax);
                var path = new List<Vector2>();
                for (int k = road.Count - 1; k >= 0; k--) path.Add(road[k]);
                int from = path.Count - 1;
                foreach (Vector2 p in straightFar) path.Add(p);
                var c = Crossing();
                c.FromIndex = from;
                c.ToIndex = from + 1;
                RoadCrossing? unmet = StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null);
                Assert.True(unmet != null, $"bank {west(-40f)}, heading {h}: no gate at the search, met at the build");
                asked++;
            }
        }
        Assert.True(asked > 0, "no heading without a gate was asked");
    }

    /// <summary>The hole under the end (the GT2 shape: the ground falls away under the deck's end and comes back past it): the
    /// search has a gate past the hole, met flush on fill as the build meets it, so the crossing is entered from ground the road
    /// stands on, never from a stair step bought down into the hole.</summary>
    [Fact]
    public void AnEndOverAHoleHasAGatePastIt()
    {
        var world = new StructureEndTests.WestBank { West = x => x > -36f ? RoadWater.Surface + 1.5f : 37.5f };
        _scope.WithWorld(world);
        var gates = StructureEnds.Gates(Crossing(), world, RoadConstants.TerrainDeltaMax, RoadRules.Plain);
        Assert.True(gates.Meets);
        var straight = gates.Near.FirstOrDefault(g => g.Heading == 1);
        Assert.NotNull(straight);
        Assert.True(straight!.Gate.x < -36f, $"the gate at {straight.Gate} is not past the hole");
    }

    /// <summary>A second river across the road west of the bridge (x -66 to -60): the gate road straight west would cross it, and
    /// the build finds another crossing there, inside the end's zone, bounding the end's road at its bank (MeetEnds). The gate
    /// road is read so: the end rule asked bounded at that bank, the gate on the road before it (StructureEnds.WaterOnGateRoad),
    /// never past it; with the bank dry the straight heading keeps its gate.</summary>
    private sealed class TwoRivers : WorldGenerator
    {
        public override float GetHeight(float x, float z) => x > -66f && x < -60f ? 26f : x <= -30f ? 34f : x < 30f ? 26f : 38f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            weight = Mathf.Abs(x) < 30f || (x > -66f && x < -60f) ? 1f : 0f;
            width = 60f;
        }
        public override int GetSeed() => 64;
    }

    [Fact]
    public void AGateRoadAcrossAnotherRiverEndsBeforeItsBank()
    {
        var wet = new TwoRivers();
        _scope.WithWorld(wet);
        Assert.All(StructureEnds.Gates(Crossing(), wet, RoadConstants.TerrainDeltaMax, RoadRules.Plain).Near.Where(g => g.Heading == 1),
            g => Assert.True(g.Gate.x > -60f, $"the gate at {g.Gate} is past the other river's bank"));
        Assert.Contains(StructureEnds.Gates(Crossing(), wet, RoadConstants.TerrainDeltaMax, RoadRules.Plain).Near, g => g.Heading == 1);
        var dry = new StructureEndTests.WestBank { West = _ => 34f };
        _scope.WithWorld(dry);
        Assert.Contains(StructureEnds.Gates(Crossing(), dry, RoadConstants.TerrainDeltaMax, RoadRules.Plain).Near, g => g.Heading == 1);
    }

    /// <summary>Standing water on the gate road straight west: the search refuses a gate for water only where the
    /// crossing detector makes a crossing of it, as the build's detector does on that road. A puddle shorter than
    /// RoadCrossingDetector.ShallowMinLength is no crossing at either (the dry-land floor raises it; the gate stands); a pool at
    /// least that long is a crossing at both (no gate). The pool starts 3 m past the bank, inside the end's zone (the dry gate is
    /// past it).</summary>
    [Theory]
    [InlineData(-2f, true)]
    [InlineData(2f, false)]
    public void TheSearchsGateAndTheBuildsDetectorAgreeOnStandingWater(float pastShortest, bool gated)
    {
        float length = RoadCrossingDetector.ShallowMinLength + pastShortest;
        const float from = -33f;
        int west = Array.FindIndex(RoadPathfinder.Directions, d => d.x == -1 && d.y == 0);
        var dry = new StructureEndTests.WestBank { West = _ => RoadWater.Surface + 1f };
        _scope.WithWorld(dry);
        StructureEnds.EndGate? dryGate = StructureEnds.Gates(Crossing(), dry, RoadConstants.TerrainDeltaMax, RoadRules.Plain).Near.FirstOrDefault(g => g.Heading == west);
        Assert.True(dryGate != null && dryGate.Gate.x < from - length, $"the dry gate {dryGate?.Gate} is not past the pool");
        StructureEnds.ForgetGates();

        var wet = new StructureEndTests.WestBank { West = x => x < from && x > from - length ? RoadWater.Surface - 0.3f : RoadWater.Surface + 1f };
        _scope.WithWorld(wet);
        RoadCrossing c = Crossing();
        StructureEnds.EndGate? searched = StructureEnds.Gates(c, wet, RoadConstants.TerrainDeltaMax, RoadRules.Plain).Near.FirstOrDefault(g => g.Heading == west);
        // The build's detector (RoadCrossingDetector.Detect, as the build runs it) on the road the search's straight west gate road is:
        // in from the west through the cell centres to the bank, the crossing, then the road on east.
        List<Vector2> road = StructureEnds.GateRoad(StructureEnds.Natural(c, wet, TestRecord.Current).near, c.FromBank, west, RoadConstants.TerrainDeltaMax);
        var path = new List<Vector2>();
        for (int k = road.Count - 1; k >= 0; k--) path.Add(road[k]);
        path.Add(c.ToBank);
        path.Add(new Vector2(60f, 0f));
        path.Add(new Vector2(90f, 0f));
        List<RoadCrossing> built = RoadCrossingDetector.Detect(path, wet, RoadRules.Plain, bridges: true, fords: true).FindAll(x => x.Center.x < c.FromBank.x);
        Assert.Equal(gated, searched != null);
        Assert.Equal(!gated, built.Count > 0);
    }

    /// <summary>A river whose water ends 3 m inside the search cell next to each dry bank cell (|x| under 27 m): the search's jump
    /// runs cell centre to cell centre (x -32 to 32), the detector's bridge water's edge to water's edge (x -27 to 27).</summary>
    private sealed class NarrowRiver : WorldGenerator
    {
        public override float GetHeight(float x, float z) => Mathf.Abs(x) < 27f ? 26f : 34f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            weight = Mathf.Abs(x) < 27f ? 1f : 0f;
            width = 54f;
        }
        public override int GetSeed() => 64;
    }

    /// <summary>The gates of the crossing the pathfinder's last TryGetRiverCrossing found (its m_lastGated), worked out as the search
    /// works them out once it reaches the bridge's price (RoadPathfinder.WorkedOut).</summary>
    private static StructureEnds.CrossingGates GatesOf(RoadPathfinder finder, object gated) =>
        (StructureEnds.CrossingGates)typeof(RoadPathfinder).GetMethod("WorkedOut", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(finder, new[] { gated })!;

    /// <summary>Parity of the crossing a bridge jump makes (S5 ungated crossings): the search gates the bridge the build's detector
    /// makes of its jump (its banks at the water's edge), not a stand-in between the jump's dry cell centres. For every gate pair the
    /// search buys, the build's detector makes that same bridge on the road the search hands it, plans it at those gates
    /// (StructureEnds.PlannedAt) and meets both ends by the ways the search bought. With the stand-in, the gate roads started a cell
    /// further out than the build's banks' and the build found no plan.</summary>
    [Fact]
    public void TheSearchGatesTheBridgeTheBuildsDetectorMakesOfItsJump()
    {
        using var cap1 = StaticOverride.Set(() => RoadRules.AmbientForTests, RoadRules.Ambient with { EarthworkCap = RoadNetworkGenerator.DefaultEarthworkCap });
        var world = new NarrowRiver();
        _scope.WithWorld(world);
        var finder = new RoadPathfinder(world, RoadRules.Ambient) { Fords = true, Bridges = true };
        var args = new object?[] { new Vector2i(-4, 0), null, new Vector2Int(1, 0), null, null };
        Assert.True((bool)typeof(RoadPathfinder).GetMethod("TryGetRiverCrossing", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(finder, args)!);
        object? gated = typeof(RoadPathfinder).GetField("m_lastGated", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(finder);
        Assert.NotNull(gated);
        var gates = GatesOf(finder, gated!);
        Assert.True(gates.Meets);
        int pairs = 0;
        foreach (var near in gates.Near)
            foreach (var far in gates.Far)
            {
                var path = new List<Vector2>();
                for (int k = near.Road.Length - 1; k >= 0; k--) path.Add(near.Road[k]);
                foreach (Vector2 p in far.Road) path.Add(p);
                List<RoadCrossing> built = RoadNetworkGenerator.DetectCrossings(null, path, TestRecord.Current);
                RoadCrossing c = Assert.Single(built);
                Assert.True(StructureEnds.PlannedAt(path, c, world, RoadRules.Ambient.EarthworkLimit, RoadRules.Ambient).HasValue,
                    $"the build finds no plan for {c} (near heading {near.Heading} from {near.Road[0]}, far {far.Heading} from {far.Road[0]})");
                var (pn, pf) = StructureEnds.Choose(near, far);
                Assert.Null(StructureEnds.MeetEnds(path, built, world, RoadRules.Ambient.EarthworkLimit, RoadRules.Ambient, null));
                Assert.Equal(pn.Steps, c.FromEnd!.Value.Steps);
                Assert.Equal(pf.Steps, c.ToEnd!.Value.Steps);
                pairs++;
            }
        Assert.True(pairs > 0);
    }

    /// <summary>A river with an islet in it and a second, shallow run behind the islet (as at a test world's river at (-8408,-1664)): the near
    /// bank slopes from 35 down to the water's edge at x -27; river (bed 27) to x -2; an islet above the jump split's waterline, from
    /// x -2; shallow river (bed 29.4: a ford's depth); the far shore rising to 35 within a metre. River weight over the water and the
    /// islet only. <see cref="Awash"/>: the islet is awash (29.8: land to the split, water to the detector, as at that site), 12 m
    /// long, a ford span of its own, and the far top lies past a bank-top climb's reach from the first channel's far bank: only the
    /// bridge the first channel and the islet's span join into (JoinSharedBanks) climbs to it. Otherwise the islet is dry (30.5,
    /// under the landing floor) and 9 m long, and the first channel's bridge climbs to the far top itself.</summary>
    private sealed class IsletRiver : WorldGenerator
    {
        public bool Awash;
        private float IsletEnd => Awash ? 10f : 6.9f;
        private float ShoreFrom => Awash ? 13f : 9f;
        public override float GetHeight(float x, float z) =>
            x <= -36f ? 35f
            : x <= -27f ? 35f - 3.5f * (x + 36f) / 9f
            : x < -2f ? 27f
            : x < IsletEnd ? (Awash ? 29.8f : 30.5f)
            : x < ShoreFrom ? 29.4f
            : x < ShoreFrom + 1f ? 31.5f + 3.5f * (x - ShoreFrom)
            : 35f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            weight = x > -27f && x < ShoreFrom ? 1f : 0f;
            width = 36f;
        }
        public override int GetSeed() => 65;
    }

    /// <summary>A crossing is its banks and the path interval it consumes (S5 ungated crossings, G2's tail): where the bridge the detector
    /// makes of a jump climbs to its bank tops over a second wet run (the islet splits the jump, RoadCrossingDetector.SplitAtLand, and the
    /// far top lies past the shallow run behind it), the build makes that one bridge of the road the search hands it, and no crossing
    /// inside it: no ford of the shallow run under the bridge's own deck, against which the build would meet the bridge's far end,
    /// find no way and give up a bridge the search had bought at its gates. The same where the bridge that climbs is the one the first channel and an awash islet's span are joined into
    /// (RoadCrossingDetector.JoinSharedBanks).</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ABridgeClimbingToItsBankTopsOverASecondRunIsTheOnlyCrossingTheBuildMakesThere(bool fromTheFarShore, bool awash)
    {
        using var cap2 = StaticOverride.Set(() => RoadRules.AmbientForTests, RoadRules.Ambient with { EarthworkCap = RoadNetworkGenerator.DefaultEarthworkCap });
        // The jump split at the islet, as the mod lays bridge ends (rules.BridgeEndsToWater).
        var rules = RoadRules.Ambient with { BridgeEndsToWater = true, WadeWeight = 0f, RaiseWeight = 0f, SpanWeight = 1f };
        // Fords spanned where a span fits (the awash islet), raised where none does (the shallow run).
        var world = new IsletRiver { Awash = awash };
        _scope.WithWorld(world);
        var finder = new RoadPathfinder(world, rules) { Fords = true, Bridges = true };
        // Across from the near shore (the shallow run under the far top), or back from the far shore (under the near top).
        var args = fromTheFarShore
            ? new object?[] { new Vector2i(2, 0), null, new Vector2Int(-1, 0), null, null }
            : new object?[] { new Vector2i(-4, 0), null, new Vector2Int(1, 0), null, null };
        Assert.True((bool)typeof(RoadPathfinder).GetMethod("TryGetRiverCrossing", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(finder, args)!);
        object? gated = typeof(RoadPathfinder).GetField("m_lastGated", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(finder);
        Assert.NotNull(gated);
        var gates = GatesOf(finder, gated!);
        Assert.True(gates.Meets);
        int pairs = 0;
        foreach (var near in gates.Near)
            foreach (var far in gates.Far)
            {
                var path = new List<Vector2>();
                for (int k = near.Road.Length - 1; k >= 0; k--) path.Add(near.Road[k]);
                foreach (Vector2 p in far.Road) path.Add(p);
                List<RoadCrossing> built = RoadNetworkGenerator.DetectCrossings(null, path, TestRecord.Current);
                Assert.True(built.Count == 1, $"the build makes {string.Join(" | ", built.Select(x => $"{x} [{x.FromIndex}..{x.ToIndex}]"))} (near heading {near.Heading}, far {far.Heading})");
                RoadCrossing c = built[0];
                Assert.Equal(CrossingKind.Bridge, c.Kind);
                // The bridge the search gated, from one shore's top to the other's, past the shallow run behind the islet.
                Assert.Equal(near.Road[0], c.FromBank);
                Assert.Equal(far.Road[0], c.ToBank);
                Assert.True(Mathf.Max(c.FromBank.x, c.ToBank.x) >= 9f, $"banks {c.FromBank} {c.ToBank}");
                Assert.True(StructureEnds.PlannedAt(path, c, world, RoadRules.Ambient.EarthworkLimit, rules).HasValue,
                    $"the build finds no plan for {c} (near heading {near.Heading} from {near.Road[0]}, far {far.Heading} from {far.Road[0]})");
                Assert.Null(StructureEnds.MeetEnds(path, built, world, RoadRules.Ambient.EarthworkLimit, rules, null));
                pairs++;
            }
        Assert.True(pairs > 0);
    }

    /// <summary>D11: an end the build does not meet is a backstop use, counted, and a planned one (bought at its gates) is counted
    /// as a defect with why.</summary>
    [Fact]
    public void ABackstopUseIsCounted()
    {
        var world = new StructureEndTests.WestBank { West = _ => 8f };
        _scope.WithWorld(world);
        StructureEnds.ResetGateCounters();
        var c = Crossing();
        var path = new List<Vector2> { new(-90f, 0f), new(-60f, 0f), new(-30f, 0f), new(30f, 0f), new(60f, 0f), new(90f, 0f) };
        c.FromIndex = 2;
        c.ToIndex = 3;
        RoadCrossing? unmet = StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null);
        Assert.NotNull(unmet);
        StructureEnds.Backstop(unmet!, TestRecord.Current);
        Assert.Equal(1, StructureEnds.BackstopUnplanned);
        Assert.Equal(0, StructureEnds.BackstopPlanned);
    }

    /// <summary>Log only: a planned crossing the build tries more than once (a raised deck, then at grade) is given up with
    /// every try's reason in the order tried, the last the one it was given up on, not only the first (a viaduct can read
    /// "far: landing refused" from its raised try while its final at-grade try fails at the near end).</summary>
    [Fact]
    public void APlannedBackstopGivesEveryTrysReasonTheLastLast()
    {
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        void Set(string field, int value) => typeof(StructureEnds).GetField(field, any)!.SetValue(null, value);
        void Missed(string which) => typeof(StructureEnds).GetMethod("PlanMissed", any)!.Invoke(null, new object[] { which });
        StructureEnds.ForgetPlanWhy();
        try
        {
            Set("t_waysOffered", 0);
            Missed("far");
            Missed("far");
            Set("t_waysOffered", 2);
            Set("t_waysUnderFloor", 2);
            Missed("near");
            Assert.Equal("far: way not offered; then near: under the floor", typeof(StructureEnds).GetField("t_planWhy", any)!.GetValue(null));
        }
        finally
        {
            Set("t_waysOffered", 0);
            Set("t_waysUnderFloor", 0);
            StructureEnds.ForgetPlanWhy();
        }
    }

    /// <summary>A river 80 m wide (bed 20) from x = -40 to 40, dry ground (31.5) west of it, and east of it a broken shore
    /// (<see cref="Shore"/>, 4 m strips from the east bank out): pools, deep holes and banks of several heights, where the
    /// detector reads a gate road's water one way and not the other (a shore found by a search over random ones: 7 of 400 did).</summary>
    private sealed class BrokenShore : WorldGenerator
    {
        public static readonly float[] Shore =
        {
            30.28f, 32.73f, 26.37f, 24.90f, 30.14f, 29.38f, 26.22f, 26.51f, 26.96f, 29.07f,
            36.22f, 29.94f, 21.84f, 25.62f, 21.34f, 23.79f, 31.45f, 34.76f, 32.26f, 25.78f,
        };
        public override float GetHeight(float x, float z)
        {
            if (x < 40f) return x > -40f ? 20f : 31.5f;
            int i = (int)((x - 40f) / 4f);
            return i < Shore.Length ? Shore[i] : 31.5f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Swamp;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 5;
    }

    /// <summary>
    /// A far end's gate road is read in the build's direction whenever it is asked (StructureEnds.WaterOnGateRoad: out of
    /// the far bank): asked later, when a search reaches a near gate (the release path), its gates are the far
    /// gates asked at once out of the far bank (StructureEnds.FarGatesForTests), never a far end read as a near end, in to its
    /// bank. Both ways across the broken shore and every west bank; the far end is read on most of them.
    /// </summary>
    [Fact]
    public void AFarEndAskedLaterReadsItsGateRoadOutOfItsBankAsAskedAtOnce()
    {
        float cap = RoadConstants.TerrainDeltaMax;
        string Side(StructureEnds.EndGate[] gates) => string.Join(";", gates.Select(x => $"{x.Heading}:{x.Gate}:{x.Ways.Best?.Steps}:{x.Ways.Best?.Price}"));
        var sites = new List<(WorldGenerator world, RoadCrossing east, RoadCrossing west)>
        {
            (new BrokenShore(),
             RoadCrossing.Between(new Vector2(-40f, 0f), new Vector2(40f, 0f), 20f, new Vector2(0f, 0f), 80f, CrossingKind.Bridge),
             RoadCrossing.Between(new Vector2(40f, 0f), new Vector2(-40f, 0f), 20f, new Vector2(0f, 0f), 80f, CrossingKind.Bridge)),
        };
        foreach (Func<float, float> west in Banks)
            sites.Add((new StructureEndTests.WestBank { West = west },
                RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 26f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge),
                RoadCrossing.Between(new Vector2(30f, 0f), new Vector2(-30f, 0f), 26f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge)));
        int read = 0;
        foreach (var (world, eastward, westward) in sites)
        {
            _scope.WithWorld(world);
            foreach (RoadCrossing c in new[] { eastward, westward })
            {
                c.Kit = BridgeStructures.Kit.WoodRail;
                string outOfBank = Side(StructureEnds.FarGatesForTests(c, world, cap, RoadRules.Plain));
                StructureEnds.ForgetGates();
                StructureEnds.CrossingGates later = StructureEnds.Gates(c, world, cap, RoadRules.Plain);
                // A crossing with no near gate never asks its far end.
                Assert.Equal(later.Near.Length > 0 ? outOfBank : "", Side(later.Far));
                if (later.Near.Length > 0 && outOfBank.Length > 0) read++;
            }
        }
        // The far end is read on most of these sites: the guard compares gates, not two empty sides.
        Assert.True(read >= 8, $"far gates read on {read} sites");
    }


    /// <summary>
    /// Probe when reached: a crossing's far end is asked only when its gates' far side is first read (a search
    /// reaching a near gate, the build planning the ends). On every west bank: no far end is asked by working out the gates, one is
    /// asked by the first read and none by the second, which reads the same far gates; a crossing with no near gate never asks its
    /// far end.
    /// </summary>
    [Fact]
    public void AFarEndIsAskedOnlyWhenReadAndOnce()
    {
        float cap = RoadConstants.TerrainDeltaMax;
        string Far(StructureEnds.CrossingGates g) => string.Join(";", g.Far.Select(x => $"{x.Heading}:{x.Gate}:{x.Ways.Best?.Steps}:{x.Ways.Best?.Price}"));
        foreach (Func<float, float> west in Banks)
        {
            var world = new StructureEndTests.WestBank { West = west };
            _scope.WithWorld(world);
            StructureEnds.ForgetGates();
            long before = StructureEnds.FarAsked;
            StructureEnds.CrossingGates lazy = StructureEnds.Gates(Crossing(), world, cap, RoadRules.Plain);
            Assert.Equal(before, StructureEnds.FarAsked);
            string far = Far(lazy);
            Assert.Equal(before + (lazy.Near.Length > 0 ? 1 : 0), StructureEnds.FarAsked);
            Assert.Equal(far, Far(lazy));
            Assert.Equal(before + (lazy.Near.Length > 0 ? 1 : 0), StructureEnds.FarAsked);
            if (lazy.Near.Length == 0) Assert.Equal("", far);
        }
    }

    /// <summary>Both banks a ridge 10 m wide along the crossing's line at 44 m (the deck's height; each end one step down to a
    /// landing at 43 m a step's run out), a dry valley floor at 34 m either side of it (over the water line), and the river (bed 26)
    /// between: the shape of a test world's viaduct's far end (-6936,3360), where the end's landing stands 5-6 m over a road laid
    /// along the valley through its foot.</summary>
    private sealed class RidgeBanks : WorldGenerator
    {
        public override float GetHeight(float x, float z) => Mathf.Abs(x) >= 30f ? (Mathf.Abs(z) <= 5f ? 44f : 34f) : 26f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            weight = Mathf.Abs(x) < 30f ? 1f : 0f;
            width = 60f;
        }
        public override int GetSeed() => 66;
    }

    /// <summary>
    /// A crossing's gates read the roads stored where an end's landing would raise them (RoadStairRuns.RaiseOnTheGround), as the
    /// build's landing does, so a gate kept for the generation is served only while those roads are stored as they were
    /// (StructureEnds.CrossingGates.Unchanged): a gate worked out before a later road is laid along the valley through the far
    /// foot is not served, or the search would keep buying an end the build refuses ("other roads raised past the cap"). Here
    /// the bridge's far end is met on the bare ground; an
    /// older road is then laid along the valley floor across its landing, which the landing (43 m) would have to raise past the cap
    /// over the floor (34 m). At the search (the gates kept per world, and a pathfinder's own) and at the build
    /// (StructureEnds.PlannedAt, StructureEnds.MeetEnds) the far end then has no gate, as gates worked out afresh on that network
    /// have it.
    /// </summary>
    [Fact]
    public void ARoadLaidAcrossAnEndsLandingAfterItsGatesWereKeptTurnsThoseGatesOffAtTheSearchAndTheBuild()
    {
        using var cap3 = StaticOverride.Set(() => RoadRules.AmbientForTests, RoadRules.Ambient with { EarthworkCap = RoadNetworkGenerator.DefaultEarthworkCap });
        float cap = RoadRules.Ambient.EarthworkLimit;
        int east = Array.FindIndex(RoadPathfinder.Directions, d => d.x == 1 && d.y == 0);
        int west = Array.FindIndex(RoadPathfinder.Directions, d => d.x == -1 && d.y == 0);
        var world = new RidgeBanks();
        _scope.WithWorld(world);
        RoadSpatialGrid.Clear();
        StructureEnds.CrossingGates? Bought(RoadPathfinder finder)
        {
            // The pathfinder's river crossing from the west bank's cell east (its gates kept with its crossing facts).
            var args = new object?[] { new Vector2i(-4, 0), null, new Vector2Int(1, 0), null, null };
            bool found = (bool)typeof(RoadPathfinder).GetMethod("TryGetRiverCrossing", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(finder, args)!;
            object? gated = typeof(RoadPathfinder).GetField("m_lastGated", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(finder);
            // Bought where it meets at both ends: a crossing entered at a near gate whose far end has none lands no state (RoadPathfinder.Offer).
            return found && gated != null && GatesOf(finder, gated) is StructureEnds.CrossingGates { Meets: true } g ? g : null;
        }
        string Headings(StructureEnds.CrossingGates? g) => g == null ? "not bought" : $"near {string.Join(",", g.Near.Select(x => x.Heading))} far {string.Join(",", g.Far.Select(x => x.Heading))}";
        try
        {
            // Kept on the bare ground: the gates per world, and a pathfinder's own.
            StructureEnds.CrossingGates kept = StructureEnds.Gates(Crossing(), world, cap, RoadRules.Ambient);
            StructureEnds.EndGate? near = kept.Near.FirstOrDefault(g => g.Heading == west), far = kept.Far.FirstOrDefault(g => g.Heading == east);
            Assert.True(near != null && far != null, $"no gates straight on at both ends on the bare ground: {Headings(kept)}");
            // No road stands anywhere: each end's questions of the roads, none answered, are kept as one box, not one by one.
            const System.Reflection.BindingFlags Own = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            foreach (string end in new[] { "m_read", "m_farRead" })
            {
                var read = (RoadSpatialGrid.CellsRead)typeof(StructureEnds.CrossingGates).GetField(end, Own)!.GetValue(kept)!;
                Assert.True(read.Count > 0);
                Assert.Empty((Array)typeof(RoadSpatialGrid.CellsRead).GetField("m_asked", Own)!.GetValue(read)!);
            }
            var finder = new RoadPathfinder(world, RoadRules.Ambient) { Fords = true, Bridges = true };
            StructureEnds.CrossingGates? searchedBefore = Bought(finder);
            Assert.True(searchedBefore != null && searchedBefore.Far.Any(g => g.Heading == east), $"the search does not buy the bridge on the bare ground: {Headings(searchedBefore)}");
            var (path, c) = Searched(near!, far!);
            Assert.True(StructureEnds.PlannedAt(path, c, world, cap, RoadRules.Ambient).HasValue, "the build finds no plan on the bare ground");

            // A road laid within the landing's reach but off its ground (along the valley 14 m past the foot, 30 m and more off the end's line: the landings of its ways up, met at a flight's top floor, reach further along it) changes nothing the
            // gates read: they are served as kept, not worked out again.
            var beside = new List<Vector2>();
            for (float z = -60f; z <= -30f + 0.01f; z += 2f) beside.Add(new Vector2(46f, z));
            RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(beside, beside.Select(p => world.GetHeight(p.x, p.y)).ToList(),
                beside.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 48f, false));
            Assert.Same(kept, StructureEnds.Gates(Crossing(), world, cap, RoadRules.Ambient));

            // The older road, along the valley floor and over the ridge through the far end's landing, at the ground's height.
            var older = new List<Vector2>();
            for (float z = -60f; z <= 60f + 0.01f; z += 2f) older.Add(new Vector2(33f, z));
            RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(older, older.Select(p => world.GetHeight(p.x, p.y)).ToList(),
                older.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 120f, false));

            // Served after the road was laid, and the build on the road the search bought before it.
            StructureEnds.CrossingGates served = StructureEnds.Gates(Crossing(), world, cap, RoadRules.Ambient);
            StructureEnds.CrossingGates? searched = Bought(finder);
            bool planned = StructureEnds.PlannedAt(path, c, world, cap, RoadRules.Ambient).HasValue;
            RoadCrossing? unmet = StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, cap, RoadRules.Ambient, null);

            // Worked out afresh on this network: the far end has no gate (its landing would raise the older road past the cap).
            StructureEnds.ForgetGates();
            StructureEnds.CrossingGates fresh = StructureEnds.Gates(Crossing(), world, cap, RoadRules.Ambient);
            StructureEnds.CrossingGates? searchedFresh = Bought(new RoadPathfinder(world, RoadRules.Ambient) { Fords = true, Bridges = true });
            Assert.Empty(fresh.Far);
            Assert.False(fresh.Meets);

            Assert.Equal(Headings(fresh), Headings(served));
            Assert.Equal(Headings(searchedFresh), Headings(searched));
            Assert.True(searched == null, $"the search still buys the bridge: {Headings(searched)}");
            Assert.False(planned, "the build still plans the far end the search bought before the road was laid");
            Assert.Same(c, unmet);
        }
        finally { RoadSpatialGrid.Clear(); }
    }

    /// <summary>
    /// A crossing's gates are kept per island asking (StructureEnds.Gates' key holds CrossIslandReads.Me): the stored roads its end
    /// rule reads are those its island sees, so gates worked out on one island worker are never served to another. Here the same
    /// crossing on the same world is asked by island 1, island 2 and off any island: each gets gates worked out for it, and island 1
    /// asking again is served its own.
    /// </summary>
    [Fact]
    public void ACrossingsGatesAreKeptPerIslandAsking()
    {
        var world = new StructureEndTests.WestBank { West = Banks[0] };
        _scope.WithWorld(world);
        float cap = RoadConstants.TerrainDeltaMax;
        IslandMemos.Begin(1);
        IslandMemos.Begin(2);
        StructureEnds.CrossingGates one = CrossIslandReads.On(1, () => StructureEnds.Gates(Crossing(), world, cap, RoadRules.Plain));
        Assert.True(one.Meets, "the level bank's crossing has no gates to keep");
        Assert.Same(one, CrossIslandReads.On(1, () => StructureEnds.Gates(Crossing(), world, cap, RoadRules.Plain)));
        StructureEnds.CrossingGates two = CrossIslandReads.On(2, () => StructureEnds.Gates(Crossing(), world, cap, RoadRules.Plain));
        Assert.NotSame(one, two);
        Assert.NotSame(one, StructureEnds.Gates(Crossing(), world, cap, RoadRules.Plain));
        Assert.Same(two, CrossIslandReads.On(2, () => StructureEnds.Gates(Crossing(), world, cap, RoadRules.Plain)));
    }

    /// <summary>
    /// A short end's way is priced against its deck's model alone (StructureEnds.PriceOf): with none, against no bodies, never the
    /// decks of the road the thread is planning (StairKeepOut.RoadCrossings), which neither the price's key nor
    /// the gates' holds: priced inside a road, a way would read "blocked: a bridge's post" (its own deck) where outside one it
    /// is open, and the crossing's gates would keep whichever was asked first, so a gate evicted and worked out again would
    /// change the network. Here each way is priced, and the gates worked out, outside a road and
    /// inside one carrying the crossing: the same, and forgetting the gates changes nothing.
    /// </summary>
    [Fact]
    public void AWaysPriceAndAnEndsGatesDoNotDependOnTheRoadTheThreadIsPlanning()
    {
        float cap = RoadConstants.TerrainDeltaMax;
        string Said(StructureEnds.CrossingGates g)
        {
            static string One(StructureEnds.EndGate[] gs) => string.Join(",", gs.Select(e =>
                $"{e.Heading}/{e.Road.Length}/{e.Ways.Flush?.Price:F3}/{e.Ways.Down?.Price:F3}/{e.Ways.Up?.Price:F3}"));
            return g.IsRoad ? "road" : One(g.Near) + " | " + One(g.Far);
        }
        try
        {
            int priced = 0;
            foreach (var west in Banks)
            {
                var world = new StructureEndTests.WestBank { West = west };
                _scope.WithWorld(world);
                RoadCrossing c = Crossing();
                var (near, far) = StructureEnds.Natural(c, world, TestRecord.Current);
                if (!near.IsSet) continue;
                StairKit kit = StructureEnds.FlightKit(c, world, TestRecord.Current);
                int most = StructureEnds.MostSteps(c, world);
                foreach (StructureEnds.End end in new[] { near, far })
                    for (int steps = -most; steps <= most; steps++)
                    {
                        if (steps == 0) continue;
                        StairKeepOut.RoadCrossings = null;
                        StructureEnds.PricedWay outside = StructureEnds.PriceOf(end, steps, world, kit, null, most, TestRecord.Current);
                        StairKeepOut.RoadCrossings = new[] { c };
                        StructureEnds.PricedWay inside;
                        try { inside = StructureEnds.PriceOf(end, steps, world, kit, null, most, TestRecord.Current); }
                        finally { StairKeepOut.RoadCrossings = null; }
                        Assert.Equal(outside, inside);
                        priced++;
                    }
                StructureEnds.ForgetGates();
                StairKeepOut.RoadCrossings = new[] { c };
                string inRoad;
                try { inRoad = Said(StructureEnds.Gates(c, world, cap, RoadRules.Plain)); }
                finally { StairKeepOut.RoadCrossings = null; }
                StructureEnds.ForgetGates();
                Assert.Equal(Said(StructureEnds.Gates(c, world, cap, RoadRules.Plain)), inRoad);
            }
            Assert.True(priced > 0, "no way priced");
        }
        finally
        {
            StairKeepOut.RoadCrossings = null;
        }
    }

    /// <summary>A Mistlands valley across the road at x = 40 (flats at 60 m, a floor 14 m down for |x - 40| under 8 m, its sides at
    /// 120 %).</summary>
    private sealed class ValleyAhead : WorldGenerator
    {
        public float At = 40f;
        public override float GetHeight(float x, float z) => 60f - Mathf.Clamp(14f - (Mathf.Abs(x - At) - 8f) * 1.2f, 0f, 14f);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 82;
    }

    /// <summary>A gate road that runs into a dry valley the search would jump on a viaduct ends at it, as the build bounds an end's
    /// road at the next crossing's bank (StructureEnds.ValleyOnGateRoad: the search's valley scan, judged by the viaduct's own rule,
    /// DvergrViaduct.ValleyCrossing): the first point past the rim (x = 16, the last flat one; the ground at 24 is 4.4 m down),
    /// so the gate stops before it. A valley past the gate road's last point, or no valley, bounds nothing.</summary>
    [Fact]
    public void AGateRoadIntoADryValleyEndsAtTheViaductsBank()
    {
        var road = new List<Vector2> { new(1f, 0f) };
        for (int k = 1; k <= 6; k++) road.Add(new Vector2(8f * k, 0f));
        _scope.WithWorld(new ValleyAhead());
        Assert.Equal(3, StructureEnds.ValleyOnGateRoad(road, road.Count - 1, new ValleyAhead(), RoadRules.Default));
        Assert.Equal(-1, StructureEnds.ValleyOnGateRoad(road, 2, new ValleyAhead(), RoadRules.Default));
        _scope.WithWorld(new ValleyAhead { At = 1000f });
        Assert.Equal(-1, StructureEnds.ValleyOnGateRoad(road, road.Count - 1, new ValleyAhead { At = 1000f }, RoadRules.Default));
    }

    /// <summary>West banks with a standing pool across the gate road (bed 0.3 m under the water line, sides at 25 %) centred
    /// at <paramref name="centre"/>, dry ground at 31 m between it and the bank, and its west shore rising at
    /// <paramref name="shore"/> from the water line to 31 m.</summary>
    private static Func<float, float> PoolOnTheGateRoad(float centre, float shore) => x =>
    {
        float d = x - centre;
        if (d > 0f) return Mathf.Min(31f, RoadWater.Surface - 0.3f + 0.25f * Mathf.Max(0f, d - 4f));
        float e = -d;
        if (e < 5.2f) return Mathf.Min(RoadWater.Surface, RoadWater.Surface - 0.3f + 0.25f * Mathf.Max(0f, e - 4f));
        return Mathf.Min(31f, RoadWater.Surface + shore * (e - 5.2f));
    };

    /// <summary>The crossings the build's detector makes between the bank and gate road point <paramref name="gate"/> on the road
    /// the search hands it: in to that point from three cells along <paramref name="from"/>, the gate road to the bank, the
    /// crossing, then on east.</summary>
    private static string BuiltOnGateRoad(List<Vector2> road, int gate, Vector2 from, RoadCrossing c, WorldGenerator world)
    {
        var path = new List<Vector2>();
        for (int k = 3; k >= 1; k--) path.Add(road[gate] + from * (k * RoadPathfinder.CellSize));
        for (int k = gate; k >= 0; k--) path.Add(road[k]);
        path.Add(c.ToBank);
        path.Add(new Vector2(60f, 0f));
        path.Add(new Vector2(90f, 0f));
        return string.Join(" ", RoadCrossingDetector.Detect(path, world, RoadRules.Default, bridges: true, fords: true)
            .Where(x => x.Center.x < c.FromBank.x && x.Center.x > road[gate].x)
            .Select(x => FormattableString.Invariant($"{x.Kind}/{x.Style} ({x.FromBank.x:F1}, {x.ToBank.x:F1})")));
    }

    /// <summary>A ford that is road on a gate road is treated by what the detector reads of the road past its banks (its bank
    /// tops, RoadConstants.HighBankReach along the road): a gate inside that read leaves the treatment to the road the search takes
    /// on from the gate. Pools across the gate road straight west: at some gate road points the build's detector makes a wade of
    /// the pool on the road running on straight and a ford's span (a structure, which bounds the end's road) where the road turns
    /// square there, so a gate there would be met at the search and refused at the build. Every gate the search keeps is past
    /// that read: the build's detector makes the same crossings on its gate road however the road goes on from it.</summary>
    [Fact]
    public void AGateIsPastWhatTheDetectorReadsOfARoadFordBeforeIt()
    {
        int west = Array.FindIndex(RoadPathfinder.Directions, d => d.x == -1 && d.y == 0);
        Vector2[] onFrom = { new(-1f, 0f), new(0f, 1f), new(0f, -1f) };
        int turnedSpans = 0, kept = 0;
        for (float centre = -40f; centre >= -72f; centre -= 2f)
            foreach (float shore in new[] { 0.05f, 0.03f })
            {
                var world = new StructureEndTests.WestBank { West = PoolOnTheGateRoad(centre, shore) };
                _scope.WithWorld(world);
                StructureEnds.ForgetGates();
                RoadCrossing c = Crossing();
                List<Vector2> road = StructureEnds.GateRoad(StructureEnds.Natural(c, world, RoadRules.Default).near, c.FromBank, west, RoadConstants.TerrainDeltaMax);
                // The hazard is real: at some gate road point the road on straight wades the pool, the road turned there spans it.
                for (int i = 1; i < road.Count; i++)
                    if (BuiltOnGateRoad(road, i, onFrom[0], c, world).Contains("Ford/Wade")
                        && BuiltOnGateRoad(road, i, onFrom[1], c, world).Contains("Ford/Span"))
                        turnedSpans++;
                StructureEnds.EndGate? gate = StructureEnds.Gates(c, world, RoadConstants.TerrainDeltaMax, RoadRules.Default).Near.FirstOrDefault(g => g.Heading == west);
                if (gate == null) continue;
                int at = gate.Road.Length - 1;
                string straight = BuiltOnGateRoad(road, at, onFrom[0], c, world);
                foreach (Vector2 from in onFrom)
                {
                    string built = BuiltOnGateRoad(road, at, from, c, world);
                    Assert.True(straight == built, FormattableString.Invariant(
                        $"pool at {centre}, shore {shore}: gate at x {gate.Gate.x}: on straight '{straight}', in from ({from.x}, {from.y}) '{built}'"));
                }
                kept++;
            }
        Assert.True(turnedSpans > 0, "no gate road point where the road's turn changes the pool's treatment");
        Assert.True(kept > 3, $"{kept} gates kept");
    }

    /// <summary>Port 2 (AnotherCrossingOnGateRoad): a second channel just behind the bought bank (a narrow spit shorter than
    /// a stub) causes the build's detector on the straight west gate road to join them into a longer bridge spanning both
    /// channels (!RoadCrossing.SameBanks). That heading has no gate on the bought crossing.</summary>
    private sealed class SplitChannelRiver : WorldGenerator
    {
        public override float GetHeight(float x, float z) =>
            (x > -44f && x < -33f) ? 26f : x <= -30f ? 34f : x < 30f ? 26f : 38f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            weight = Mathf.Abs(x) < 30f || (x > -44f && x < -33f) ? 1f : 0f;
            width = 60f;
        }
        public override int GetSeed() => 65;
    }

    [Fact]
    public void AGateRoadWhereTheDetectorMakesALongerCrossingHasNoGate()
    {
        int west = Array.FindIndex(RoadPathfinder.Directions, d => d.x == -1 && d.y == 0);
        var world = new SplitChannelRiver();
        _scope.WithWorld(world);
        StructureEnds.ForgetGates();
        RoadCrossing c = Crossing();
        var natural = StructureEnds.Natural(c, world, RoadRules.Plain).near;
        List<Vector2> road = StructureEnds.GateRoad(natural, c.FromBank, west, RoadConstants.TerrainDeltaMax, StructureEnds.MostSteps(c, world));
        int water = StructureEnds.WaterOnGateRoad(c, true, c.ToBank, road, road.Count - 1, world, RoadRules.Plain, out _);
        Assert.Equal(StructureEnds.AnotherCrossingOnGateRoad, water);
        Assert.DoesNotContain(StructureEnds.Gates(c, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain).Near, g => g.Heading == west);
    }
}
