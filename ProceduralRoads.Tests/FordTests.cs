using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Fords. With fords off
/// nothing changes. With fords on the pathfinder jumps a knee-deep river,
/// the crossing is detected on the finished road and painted in its style,
/// later roads share an earlier road's crossing, and the crossings survive
/// a save and load.
/// </summary>
public class FordTests
{
    // ---- worlds ----

    /// <summary>A knee-deep gully: bed at Bed for |x| &lt; HalfWidth, banks at
    /// 33 (+EastRise on the east). River core under it, so it is a crossing,
    /// not a puddle; wider than a knight move, so no cell-to-cell step clears
    /// it. Sea beyond |x|, |y| = 100.</summary>
    private sealed class GullyWorld : WorldGenerator
    {
        public float Bed = 29.5f;
        public float HalfWidth = 12f;
        public float EastRise = 0f;
        /// <summary>Banks rising over this many metres (0: a wall).</summary>
        public float Ramp = 0f;
        public Heightmap.Biome Land = Heightmap.Biome.Meadows;
        /// <summary>A ledge in the bed: this much higher east of BumpAt, rising over BumpHalf.</summary>
        public float Bump = 0f, BumpAt = 0f, BumpHalf = 0.2f;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 100f || Mathf.Abs(wy) > 100f) return 20f;
            if (Mathf.Abs(wx) < HalfWidth) return Bed + Bump * Mathf.Clamp01((wx - BumpAt) / BumpHalf + 0.5f);
            float top = wx > 0f ? 33f + EastRise : 33f;
            return Ramp > 0f ? Mathf.Lerp(Bed, top, Mathf.Clamp01((Mathf.Abs(wx) - HalfWidth) / Ramp)) : top;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Land;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Clamp01(1f - Mathf.Abs(wx) / (HalfWidth * 2f));
            width = weight > 0f ? HalfWidth * 4f : 0f;
        }
    }

    /// <summary>A knee-deep band with no river under it.</summary>
    private sealed class BandWorld : WorldGenerator
    {
        public Heightmap.Biome Land = Heightmap.Biome.Meadows;
        public float HalfWidth = 14f;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 100f || Mathf.Abs(wy) > 100f) return 20f;
            return Mathf.Abs(wx) < HalfWidth ? 29.5f : 33f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Land;
    }

    /// <summary>
    /// A pathfinder that may ford but never bridge. These tests are about what
    /// a ford can and cannot do, so a river too deep or too wide to ford has to
    /// stay impassable here; bridges, which now ship on, would otherwise carry
    /// the road across and hide what is being measured. BridgeTests covers them.
    /// </summary>
    private static RoadPathfinder Pathfinder(WorldGenerator world, bool fords, RoadRules? rules = null) =>
        new RoadPathfinder(world, rules ?? RoadRules.Plain) { Fords = fords, Bridges = false };

    /// <summary>The one long segment of a path whose middle lies over river core.</summary>
    private static (Vector2 a, Vector2 b)? FindJump(List<Vector2> path, WorldGenerator world)
    {
        for (int i = 1; i < path.Count; i++)
        {
            if (Vector2.Distance(path[i - 1], path[i]) <= RoadPathfinder.CellSize * 1.5f) continue;
            Vector2 mid = (path[i - 1] + path[i]) * 0.5f;
            world.GetRiverWeight(mid.x, mid.y, out float w, out _);
            if (w > RoadConstants.RiverImpassableThreshold) return (path[i - 1], path[i]);
        }
        return null;
    }

    private static void SetPathfinder(RoadPathfinder? pathfinder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, pathfinder);

    // The ford style weights are the search's record's (RoadRules), so nothing is left behind for a later class.
    private static void TearDownGeneration()
    {
        SetPathfinder(null);
        RoadNetworkGenerator.Reset();
    }

    /// <summary>The ford style weights' defaults are the game's, equal odds, the span's included (RoadRules.Default and
    /// Plain alike).</summary>
    [Fact]
    public void EveryFordStyleWeightDefaultsToEqualOdds()
    {
        foreach (RoadRules rules in new[] { RoadRules.Default, RoadRules.Plain })
        {
            Assert.Equal(RoadConstants.DefaultFordStyleWeight, rules.WadeWeight);
            Assert.Equal(RoadConstants.DefaultFordStyleWeight, rules.RaiseWeight);
            Assert.Equal(RoadConstants.DefaultFordStyleWeight, rules.SpanWeight);
        }
    }

    // ---- pathfinder ----

    [Fact]
    public void WithFordsOffRiversBlockAsBeforeAndDryRoadsAreUnchanged()
    {
        Assert.Null(Pathfinder(new GullyWorld(), false).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f)));

        var dry = new SyntheticWorld { HasRiver = false, HasMountain = false };
        using var scope = new ValheimWorldScope().WithWorld(dry);
        try
        {
            byte[]? Generate(bool fords)
            {
                RoadNetworkGenerator.Reset();
                SetPathfinder(Pathfinder(dry, fords));
                Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, -100f), 0f, new Vector2(200f, 150f), 0f, 4f, TestRecord.Current, "Dry"));
                Assert.Empty(RoadNetworkGenerator.GetRoadCrossings());
                return RoadSpatialGrid.SerializeAllRoadPoints();
            }
            byte[]? on = Generate(true);
            Assert.NotNull(on);
            Assert.Equal(on, Generate(false));
        }
        finally { TearDownGeneration(); }
    }

    [Fact]
    public void AKneeDeepRiverIsFordedButDeeperOrWiderWaterStillBlocks()
    {
        var world = new GullyWorld();
        var path = Pathfinder(world, true).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f));
        Assert.NotNull(path);
        var jump = FindJump(path!, world);
        Assert.True(jump.HasValue, "Expected one jump across the gully");
        Assert.InRange(Vector2.Distance(jump!.Value.a, jump.Value.b), RoadPathfinder.CellSize * 2f, RoadConstants.MaxRiverCrossingCells * RoadPathfinder.CellSize);
        foreach (Vector2 p in path!)
        {
            world.GetRiverWeight(p.x, p.y, out float weight, out _);
            Assert.True(weight <= RoadConstants.RiverImpassableThreshold, $"Waypoint {p} sits in the river core");
            Assert.True(world.GetHeight(p.x, p.y) >= RoadConstants.ShallowWaterHeight, $"Waypoint {p} is in the water");
        }

        // Deeper than wading: no ford, and no other way across.
        Assert.Null(Pathfinder(new GullyWorld { Bed = 28.5f }, true).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f)));
        // Wider than the ford cap.
        Assert.Null(Pathfinder(new GullyWorld { HalfWidth = 30f }, true).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f)));
        // Standing water now reaches the crossing choice outside swamps too.
        Assert.NotNull(Pathfinder(new BandWorld(), true).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f)));
    }

    [Fact]
    public void BanksMustBeNearLevel()
    {
        Assert.NotNull(Pathfinder(new GullyWorld { EastRise = RoadConstants.MaxFordBankDelta - 1f }, true).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f)));
        Assert.Null(Pathfinder(new GullyWorld { EastRise = RoadConstants.MaxFordBankDelta + 1f }, true).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f)));
    }

    [Fact]
    public void StandingWaterMayBeFordedInEveryBiomeWithFordsOn()
    {
        var swamp = new BandWorld { Land = Heightmap.Biome.Swamp };
        Assert.NotNull(Pathfinder(swamp, true).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f)));
        Assert.Null(Pathfinder(swamp, false).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f)));
        Assert.NotNull(Pathfinder(new BandWorld { Land = Heightmap.Biome.Meadows }, true).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f)));
    }

    /// <summary>A standing-water crossing is bought as one jump and banned by that move, so retries go round it.</summary>
    [Fact]
    public void AStandingFordIsBannedAsTheSearchCrossedIt()
    {
        var swamp = new BandWorld { Land = Heightmap.Biome.Swamp, HalfWidth = 14f };
        var finder = Pathfinder(swamp, true);
        var path = finder.FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f))!;
        Assert.NotNull(path);
        var c = Assert.Single(RoadCrossingDetector.Detect(path, swamp, RoadRules.Plain));
        var moves = RoadNetworkGenerator.SearchedMoves(path, c);
        Assert.Single(moves);
        foreach (var (from, to) in moves) finder.BanJump(from, to);
        var round = finder.FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f));
        Assert.NotNull(round);
        Assert.NotEqual(path, round);
        for (int i = 1; i < round!.Count; i++)
            Assert.DoesNotContain(moves, m => (Vector2.Distance(m.from, round[i - 1]) <= RoadPathfinder.CellSize && Vector2.Distance(m.to, round[i]) <= RoadPathfinder.CellSize)
                || (Vector2.Distance(m.from, round[i]) <= RoadPathfinder.CellSize && Vector2.Distance(m.to, round[i - 1]) <= RoadPathfinder.CellSize));
    }

    // ---- detection and painting ----

    [Fact]
    public void TheCrossingHasDryBanksOnTheJumpAndAStyle()
    {
        var world = new GullyWorld();
        var path = Pathfinder(world, true).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f))!;
        var crossing = Assert.Single(RoadCrossingDetector.Detect(path, world, RoadRules.Plain));
        Assert.Equal(CrossingKind.Ford, crossing.Kind);
        Assert.NotEqual(FordStyle.None, crossing.Style);
        Assert.Equal(crossing.FromIndex + 1, crossing.ToIndex);
        Assert.True(RoadCrossingDetector.IsRoadGround(crossing.FromBank, world), "FromBank is not road ground");
        Assert.True(RoadCrossingDetector.IsRoadGround(crossing.ToBank, world), "ToBank is not road ground");
        Assert.InRange(crossing.Width, 22f, 36f); // straight or diagonal jump
        Assert.Equal(world.Bed, crossing.RiverbedHeight, 2);
        Assert.Equal(0f, crossing.FairwayWidth);
        Assert.Equal(RoadConstants.SeaLevel, crossing.WaterLevel);
        Assert.InRange(crossing.Direction.magnitude, 0.99f, 1.01f);

        // The banks lie on the jump segment, so the crossing lies on the road.
        Vector2 a = path[crossing.FromIndex], b = path[crossing.ToIndex];
        Vector2 dir = (b - a).normalized;
        foreach (Vector2 bank in new[] { crossing.FromBank, crossing.ToBank })
        {
            Vector2 rel = bank - a;
            Assert.True(Mathf.Abs(rel.x * dir.y - rel.y * dir.x) < 0.1f, $"Bank {bank} is off the jump");
        }

        // Deterministic.
        var again = Assert.Single(RoadCrossingDetector.Detect(new List<Vector2>(path), world, RoadRules.Plain));
        Assert.Equal(crossing.FromBank, again.FromBank);
        Assert.Equal(crossing.Style, again.Style);

        // A dry road has none.
        var dry = new SyntheticWorld { HasRiver = false, HasMountain = false };
        Assert.Empty(RoadCrossingDetector.Detect(Pathfinder(dry, true).FindPath(new Vector2(-300f, -100f), new Vector2(200f, 150f))!, dry, RoadRules.Plain));
    }

    /// <summary>
    /// The rule the 22.5 degree build rotation forces on planning: a crossing
    /// that leaves PIECES behind is turned onto a heading the vanilla hammer
    /// can build on, and one that is only terrain keeps the road's own line.
    /// </summary>
    [Fact]
    public void PiecesStandOnAPlaceableHeading_WhileTerrainKeepsTheRoadsOwnBearing()
    {
        var world = new GullyWorld { Ramp = 12f };
        // 63.43 degrees: deliberately between two of the sixteen headings.
        var path = new List<Vector2> { new(-20f, -10f), new(20f, 10f) };
        float bearing = BridgeLayout.YawDegrees((path[1] - path[0]).normalized);
        Assert.False(BridgeLayout.HeadingIsPlaceable(bearing), $"the fixture bearing {bearing:F2} is supposed to be off the grid");

        var wades = RoadRules.Plain.Fords(1f, 0f, 0f);
        // Waded: the road drives through the water, nothing is placed.
        var ford = Assert.Single(RoadCrossingDetector.Detect(path, world, wades, bridges: false, fords: true));
        Assert.Equal(FordStyle.Wade, ford.Style);
        Assert.InRange(BridgeLayout.YawDegrees(ford.Direction), bearing - 0.01f, bearing + 0.01f);

        // The same water with fords off is a bridge, and a bridge is pieces.
        var bridge = Assert.Single(RoadCrossingDetector.Detect(path, world, wades, bridges: true, fords: false));
        Assert.Equal(CrossingKind.Bridge, bridge.Kind);
        float heading = BridgeLayout.YawDegrees(bridge.Direction);
        Assert.True(BridgeLayout.HeadingIsPlaceable(heading),
            $"a bridge stands at {heading:F2}, which no hammer can match");
        Assert.Equal(StairLayout.SnapHeading(bearing), StairLayout.SnapHeading(heading));

        // Every piece it lays out inherits that heading.
        foreach (var piece in BridgeStructures.SolveComplete(bridge, world, 11, TestRecord.Current)
                     .Where(x => x.Kind != StructurePieceKind.Debris))
            Assert.True(BridgeLayout.HeadingIsPlaceable(piece.YawDegrees, 0.06f),
                $"{piece.Prefab} at yaw {piece.YawDegrees:F2}");
    }

    /// <summary>A road wading the gully that passes planning but is refused at its commit on the finished ground (here a stored
    /// cut in the bed at the first crossing leaves a finished-ground drop past the grade/walk cap): the ford is
    /// given its next treatment, as a crossing that fails its plan is: a river's
    /// ford is searched round, and the road is built, not lost.</summary>
    [Fact]
    public void AWadeRefusedAtItsCommitOnItsBankIsSearchedRoundNotLost()
    {
        var world = new GullyWorld { Ramp = 12f };
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true, RoadRules.Plain.Fords(1f, 0f, RoadConstants.DefaultFordStyleWeight)));
        try
        {
            // A cut-only earthwork on the first wade's line (invisible to planning's GroundBeforeRoads, applied by FinishedGround
            // at commit) forces a finished-ground refusal on the waded ford so the search-round path runs.
            RoadSpatialGrid.CommitCuts(new[] { new Vector3(0f, 28f, 0f) }, 4f);
            RoadSpatialGrid.FinalizeRoadNetwork();
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(80f, 0f), 0f, 4f, TestRecord.Current, "ford"), RoadSpatialGrid.LastRefusal);
            Assert.True(RoadNetworkGenerator.FordEdgeSearchedRound >= 1, "no wade refused at its commit was searched round");
        }
        finally { TearDownGeneration(); }
    }

    [Theory]
    [InlineData(FordStyle.Wade)]
    [InlineData(FordStyle.Raise)]
    public void EachFordStyleTreatsTheShallowsItsOwnWay(FordStyle style)
    {
        var world = new GullyWorld { Ramp = 12f };
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true, RoadRules.Plain.Fords(style == FordStyle.Wade ? 1f : 0f, style == FordStyle.Raise ? 1f : 0f,
            RoadConstants.DefaultFordStyleWeight)));
        try
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(80f, 0f), 0f, 4f, TestRecord.Current, "ford"));
            var crossing = Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
            Assert.Equal(style, crossing.Style);

            var middle = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(crossing.Center.x, 0f, crossing.Center.y), 3f);
            Assert.NotEmpty(middle);
            if (style == FordStyle.Wade)
                Assert.All(middle, p => Assert.InRange(p.h, world.Bed - 0.01f, world.Bed + 0.01f));
            else
                Assert.All(middle, p => Assert.True(p.h >= RoadWater.LandingFloor - 0.01f, $"raised ford point at {p.h:F2}"));

            // Both banks are served by road on the land side too.
            foreach (Vector2 bank in new[] { crossing.FromBank, crossing.ToBank })
                Assert.True(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(bank.x, 0f, bank.y), 6f).Count > 0, $"No road within 6 m of the bank at {bank}");
            // And the ford meets the road on land within a step at each bank (a raised ford stood 1 m above the road on land,
            // held at its own floor; BRIEF-RULES 17): no two stored road points within 1.5 m rise more than a step
            // (StairLayout.StepUp) past the grade cap over their run.
            var road = RoadSpatialGrid.SnapshotAllRoadPoints().Where(q => q.IsRoad).ToList();
            foreach (var a in road)
                foreach (var b in road)
                {
                    float run = Vector2.Distance(a.p, b.p);
                    if (run > 1.5f || b.h <= a.h) continue;
                    Assert.True(b.h - a.h <= RoadGrade.Configured * run + StairLayout.StepUp + 1e-3f,
                        $"a step of {b.h - a.h:F2} m over {run:F2} m at ({a.p.x:F1}, {a.p.y:F1})");
                }
        }
        finally { TearDownGeneration(); }
    }

    /// <summary>A ford's end seam (RoadNetworkGenerator.PiecesMeet, PlanPieces) meets within the cap over its gap or within a
    /// step, each rule on its own: a 1.1 m gap with a 0.585 m rise (a ramp at the cap and a 0.2 m step on top) is refused:
    /// the two allowances are never summed.</summary>
    [Fact]
    public void AFordsEndSeamMeetsWithinTheCapOrAStepNeverTheTwoSummed()
    {
        float cap = RoadGrade.Configured;
        Assert.False(RoadNetworkGenerator.PiecesMeet(cap * 1.1f + StairLayout.StepUp, 1.1f));
        Assert.False(RoadNetworkGenerator.PiecesMeet(StairLayout.StepUp + 0.01f, 0.1f));
        Assert.True(RoadNetworkGenerator.PiecesMeet(cap * 1.1f, 1.1f));
        Assert.True(RoadNetworkGenerator.PiecesMeet(StairLayout.StepUp, 0.1f));
    }

    /// <summary>A waded ford's profile as planned, every route point between its banks, meets the cap through the one grade
    /// judge (RoadSpatialGrid.WorstOverLimit), or it is not waded and the crossing gets its next treatment:
    /// a ledge 0.48 m high in the bed, under the cap over the bank-to-bank chord's 2 m samples, is never painted as a road
    /// climbing past the cap between the road's own points: a waded piece is grade-checked, not only its chord.</summary>
    [Theory]
    [InlineData(0.3f)]
    [InlineData(1.3f)]
    [InlineData(-0.7f)]
    public void AWadeWhoseBedClimbsPastTheCapBetweenTheChordsSamplesIsNotWaded(float bumpAt)
    {
        var world = new GullyWorld { HalfWidth = 9f, Ramp = 12f, Bump = 0.48f, BumpAt = bumpAt };
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true, RoadRules.Plain.Fords(1f, 0f, 0f)));
        try
        {
            RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(80f, 0f), 0f, 4f, TestRecord.Current, "ford");
            var wade = RoadSpatialGrid.SnapshotAllRoadPoints().Where(q => q.paintOnly).OrderBy(q => q.p.x).ToList();
            for (int i = 1; i < wade.Count; i++)
            {
                int j = i;
                while (j > 0 && Vector2.Distance(wade[i].p, wade[j].p) < 1f) j--;
                float run = Vector2.Distance(wade[i].p, wade[j].p);
                if (run < 0.5f) continue;
                Assert.True(Mathf.Abs(wade[i].h - wade[j].h) <= RoadGrade.Configured * run + 1e-3f,
                    $"a wade climbs {Mathf.Abs(wade[i].h - wade[j].h) / run:P0} at x = {wade[i].p.x:F1}");
            }
        }
        finally { TearDownGeneration(); }
    }

    /// <summary>A wade is painted on the ground as it is: a bank steeper than the grade cap (1.8 m down over 2.3 m) is not
    /// waded. Where a deck fits it is a short bridge instead.</summary>
    [Fact]
    public void AFordWhoseBanksAreTooSteepToWalkIsNotWaded()
    {
        var path = new List<Vector2> { new(-30f, 0f), new(30f, 0f) };
        var steep = new GullyWorld { HalfWidth = 9f, Ramp = 2.3f };
        Assert.False(RoadCrossingDetector.WadeBanksWithinGrade(new Vector2(-11.3f, 0f), new Vector2(11.3f, 0f), steep, TestRecord.Current));
        var c = Assert.Single(RoadCrossingDetector.Detect(path, steep, RoadRules.Plain.Fords(1f, 0f, 0f), bridges: true, fords: true));
        Assert.True(c.Kind == CrossingKind.Bridge || c.Style == FordStyle.Span, $"{c.Kind} {c.Style}");
        var gentle = new GullyWorld { HalfWidth = 9f, Ramp = 12f };
        Assert.True(RoadCrossingDetector.WadeBanksWithinGrade(new Vector2(-21f, 0f), new Vector2(21f, 0f), gentle, TestRecord.Current));
    }

    /// <summary>A wade is met at each bank by the road on land as it is built there, no lower than the dry-land floor
    /// (RoadConstants.DryRoadFloor): where the bed at the bank lies more than a step (StairLayout.StepUp) under that road,
    /// the walked surface drops off the bank's road and it is not a wade (BRIEF-RULES 17); the pool takes the next
    /// treatment. Read on a generated network: a waded bed 0.47 m and 0.91 m under the road at its bank.</summary>
    [Fact]
    public void AWadeWhoseBedDropsOffTheBanksRoadByMoreThanAStepIsNotAWade()
    {
        var gentle = new GullyWorld { HalfWidth = 9f, Ramp = 12f };
        Assert.True(RoadConstants.DryRoadFloor - gentle.GetHeight(-9.5f, 0f) > StairLayout.StepUp);
        Assert.False(RoadCrossingDetector.WadeBanksWithinGrade(new Vector2(-9.5f, 0f), new Vector2(9.5f, 0f), gentle, TestRecord.Current));
        Assert.Equal(WadeVerdict.BanksTooSteep, RoadCrossingDetector.WadeEligibility(RoadConstants.FordWadeMaxDepth, false, new Vector2(-9.5f, 0f), new Vector2(9.5f, 0f), gentle, TestRecord.Current));
        Assert.True(RoadConstants.DryRoadFloor - gentle.GetHeight(-12f, 0f) <= StairLayout.StepUp);
        Assert.True(RoadCrossingDetector.WadeBanksWithinGrade(new Vector2(-12f, 0f), new Vector2(12f, 0f), gentle, TestRecord.Current));
    }

    /// <summary>Every wade paints the natural bed; rivers retain their swamp depth allowance.</summary>
    [Fact]
    public void AWadeTakesItsNaturalBedAndWalkableBanks()
    {
        var steep = new GullyWorld { HalfWidth = 9f, Ramp = 2.3f };
        Vector2 from = new(-11.3f, 0f), to = new(11.3f, 0f);
        float knee = RoadConstants.FordWadeMaxDepth;
        Assert.Equal(WadeVerdict.TooDeep, RoadCrossingDetector.WadeEligibility(1f, false, from, to, steep, TestRecord.Current));
        Assert.Equal(WadeVerdict.BanksTooSteep, RoadCrossingDetector.WadeEligibility(knee, false, from, to, steep, TestRecord.Current));
        Assert.Equal(WadeVerdict.BanksTooSteep, RoadCrossingDetector.WadeEligibility(1f, true, from, to, steep, TestRecord.Current));
        var gentle = new GullyWorld { HalfWidth = 9f, Ramp = 12f };
        Assert.Equal(WadeVerdict.Eligible, RoadCrossingDetector.WadeEligibility(knee, false, new Vector2(-21f, 0f), new Vector2(21f, 0f), gentle, TestRecord.Current));
        Assert.Equal((true, float.NegativeInfinity), RoadCrossingDetector.WadeSurface());
    }

    [Fact]
    public void FordStylesFollowTheWeights()
    {
        var eligible = new List<FordStyle> { FordStyle.Raise, FordStyle.Wade };
        float span = RoadConstants.DefaultFordStyleWeight;
        Assert.Equal(FordStyle.Raise, RoadCrossingDetector.PickFordStyle(eligible, 12345, RoadRules.Plain.Fords(0f, 0f, span)));
        var evenOdds = RoadRules.Plain.Fords(1f, 1f, span);
        var even = Enumerable.Range(0, 200).Select(h => RoadCrossingDetector.PickFordStyle(eligible, h * 7919, evenOdds)).ToList();
        Assert.Contains(FordStyle.Wade, even);
        Assert.Contains(FordStyle.Raise, even);
        var wades = RoadRules.Plain.Fords(5f, 0f, span);
        Assert.All(Enumerable.Range(0, 200), h => Assert.Equal(FordStyle.Wade, RoadCrossingDetector.PickFordStyle(eligible, h * 7919, wades)));
        // Wading is offered only where the water is ankle deep; a deeper gully raises.
        var deeper = new GullyWorld { Bed = RoadConstants.SeaLevel - RoadConstants.FordWadeMaxDepth - 0.1f };
        var path = Pathfinder(deeper, true).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f))!;
        Assert.Equal(FordStyle.Raise, Assert.Single(RoadCrossingDetector.Detect(path, deeper, RoadRules.Plain)).Style);
    }

    /// <summary>The search's own price (RoadPathfinder.RoadStepCost) of one grid step from cell (<paramref name="fromX"/>,
    /// <paramref name="y"/>) to its neighbour <paramref name="dx"/> cells along x.</summary>
    private static float StepPrice(RoadPathfinder finder, int fromX, int dx, int y)
    {
        return finder.RoadStepCost(new Vector2i(fromX, y), new Vector2i(fromX + dx, y), dx > 0 ? 0 : 1, 0, out _, out _, out _, null, null);
    }

    private static float WaterPrice(RoadPathfinder finder, WorldGenerator world, int x, int y)
    {
        Vector2 at = new(x * RoadPathfinder.CellSize, y * RoadPathfinder.CellSize);
        world.GetRiverWeight(at.x, at.y, out float weight, out _);
        Assert.True(weight > 0f && !RoadWater.InCourse(weight), $"the cell at x={at.x:F0} is a river bank, not its core (weight {weight:F2})");
        return finder.WaterPenalty * weight;
    }

    /// <summary>Every cell pays its water price, whatever flat price it also takes: a river-bank cell rough by the terrain
    /// variance, steeper than the steep-slope threshold or than its biome's steep ground still pays the river's weight there.
    /// Skipped, a gully's crossing cost about a thirtieth near the sea edge, where the bank is rough, and every road across it
    /// detoured there to cross.</summary>
    [Fact]
    public void ARoughOrSteepRiverBankCellPaysItsWaterPrice()
    {
        // Rough: the west bank cell near the sea edge (|y| = 88 m), its variance over the threshold; the same step mid-gully.
        var gully = new GullyWorld { Ramp = 12f };
        using var scope = new ValheimWorldScope().WithWorld(gully);
        var finder = Pathfinder(gully, true);
        float water = WaterPrice(finder, gully, -2, 11);
        float edge = StepPrice(finder, -3, 1, 11), middle = StepPrice(finder, -3, 1, 0);
        Assert.True(edge >= finder.TerrainVariancePenalty + water, $"the rough bank step costs {edge:F0}, under its water price {water:F0}");
        Assert.True(middle >= water, $"the bank step mid-gully costs {middle:F0}, under its water price {water:F0}");

        // Steep: the east bank cell under a bank rising 10 m more, past the steep-slope threshold (cap off, so it is priced).
        var steep = new GullyWorld { Ramp = 12f, EastRise = 10f };
        scope.WithWorld(steep);
        finder = new RoadPathfinder(steep, RoadRules.Plain) { Fords = true, Bridges = false, MaxGrade = 0f, TerrainVariancePenalty = 0f };
        water = WaterPrice(finder, steep, 2, 0);
        float price = StepPrice(finder, 3, -1, 0);
        Assert.True(price >= finder.SteepSlopePenalty + water, $"the steep bank step costs {price:F0}, under its water price {water:F0}");

        // The biome's steep ground (the Mountains), refused at the water's price, pays the bank's on top.
        var mountain = new GullyWorld { Ramp = 12f, EastRise = 2.5f, Land = Heightmap.Biome.Mountain };
        scope.WithWorld(mountain);
        finder = new RoadPathfinder(mountain, RoadRules.Plain) { Fords = true, Bridges = false, MaxGrade = 0f, TerrainVariancePenalty = 0f };
        water = WaterPrice(finder, mountain, 2, 0);
        price = StepPrice(finder, 3, -1, 0);
        Assert.True(price >= finder.WaterPenalty + water, $"the steep Mountain bank step costs {price:F0}, under the refusal plus its water price {water:F0}");
    }

    [Fact]
    public void ALaterRoadJoinsTheFirstFordInsteadOfCrossingBesideIt()
    {
        var world = new GullyWorld { Ramp = 12f };
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        try
        {
            var alone = Pathfinder(world, true).FindPath(new Vector2(-80f, 40f), new Vector2(80f, 40f));
            Assert.NotNull(alone);
            var aloneJump = FindJump(alone!, world)!.Value;

            SetPathfinder(Pathfinder(world, true));
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(80f, 0f), 0f, 4f, TestRecord.Current, "first"));
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 40f), 0f, new Vector2(80f, 40f), 0f, 4f, TestRecord.Current, "second"));

            // The second road crosses on the first's ford: one crossing, the first road's (RoadRide: a road riding another
            // builds no crossing of its own there), and none of its own anywhere else.
            var crossings = RoadNetworkGenerator.GetRoadCrossings();
            Assert.Single(crossings);
            Assert.True(Mathf.Abs(aloneJump.a.y - crossings[0].FromBank.y) > RoadCrossing.SharedBankRadius,
                $"the lone second road already crossed where the first does (y={aloneJump.a.y:F0})");

            // Sharing saves half the crossing price: a third road from twice as
            // far away still comes to the first crossing rather than pay for its own.
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, -80f), 0f, new Vector2(80f, -80f), 0f, 4f, TestRecord.Current, "third"));
            Assert.Single(crossings);
        }
        finally { TearDownGeneration(); }
    }

    // ---- edge cases ----

    /// <summary>A riverbed sloping across the road: wading must leave it alone.</summary>
    private sealed class SlopedBedWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => 29.5f + wy * 0.2f;
    }

    [Fact]
    public void AWadedFordPaintsButDoesNotLevelTheBed()
    {
        var world = new SlopedBedWorld();
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadSpatialGrid.Clear();
        try
        {
            RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(-25f, 0f), new(25f, 0f) }, 4f, world, RoadRules.Plain, followTerrain: true);
            var zone = new Vector2s(0, 0);
            Heightmap hm = Heightmap.CreateForZone(zone);
            var points = RoadSpatialGrid.GetRoadPointsInZone(zone);
            Assert.NotEmpty(points);
            Assert.All(points, p => Assert.True(p.paintOnly));
            RoadTerrainModifier.ApplyRoadTerrainModsWithContext(zone, points, hm, hm.m_terrainComp!);

            TerrainComp tc = hm.m_terrainComp!;
            Assert.DoesNotContain(tc.m_modifiedHeight, m => m);
            Assert.All(tc.m_levelDelta, d => Assert.True(Mathf.Abs(d) < 0.001f, $"wade changed the terrain by {d:F3} m"));
            Assert.Contains(tc.m_modifiedPaint, m => m);

            // The flag survives the network's save format.
            byte[] data = RoadSpatialGrid.SerializeAllRoadPoints()!;
            RoadSpatialGrid.Clear();
            Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(data));
            Assert.All(RoadSpatialGrid.GetRoadPointsInZone(zone), p => Assert.True(p.paintOnly));
        }
        finally { RoadSpatialGrid.Clear(); }
    }

    [Fact]
    public void TheNetworkVersionChangesWhenAFordTurnsFromWadedToRaised()
    {
        // Zones are stamped with the network version and skip an unchanged
        // network on load; a point that stops being paint-only changes the
        // terrain and so must change the version, whatever its height.
        var world = new SlopedBedWorld();
        using var scope = new ValheimWorldScope().WithWorld(world);
        try
        {
            var path = new List<Vector2> { new(-25f, 0f), new(25f, 0f) };
            RoadSpatialGrid.Clear();
            RoadSpatialGrid.AddRoadPath(path, 4f, world, RoadRules.Plain, followTerrain: true);
            RoadSpatialGrid.FinalizeRoadNetwork();
            int waded = RoadSpatialGrid.RoadNetworkVersion;

            // Same points and heights, leveling on.
            RoadSpatialGrid.Clear();
            RoadSpatialGrid.AddRoadPath(path, 4f, world, RoadRules.Plain, followTerrain: false, minHeight: float.NegativeInfinity);
            var points = RoadSpatialGrid.GetRoadPointsInZone(new Vector2s(0, 0));
            RoadSpatialGrid.Clear();
            RoadSpatialGrid.AddRoadPath(path, 4f, world, RoadRules.Plain, followTerrain: true);
            var wadedPoints = RoadSpatialGrid.GetRoadPointsInZone(new Vector2s(0, 0));
            Assert.Equal(wadedPoints.Count, points.Count);

            RoadSpatialGrid.Clear();
            RoadSpatialGrid.AddRoadPath(path, 4f, world, RoadRules.Plain, followTerrain: false, minHeight: float.NegativeInfinity);
            // The plane slope smooths to itself, so only the flag differs.
            RoadSpatialGrid.FinalizeRoadNetwork();
            int leveled = RoadSpatialGrid.RoadNetworkVersion;
            Assert.NotEqual(0, waded);
            Assert.NotEqual(waded, leveled);
        }
        finally { RoadSpatialGrid.Clear(); }
    }

    /// <summary>A knee-deep gully with a 4 m deep channel hidden between the
    /// 8 m cell samples at x = 0 and x = 8.</summary>
    private sealed class HiddenChannelWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 100f || Mathf.Abs(wy) > 100f) return 20f;
            if (Mathf.Abs(wx) >= 12f) return 33f;
            return Mathf.Abs(wx - 4f) < 2f ? 26f : 29.5f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Abs(wx) < 12f ? 1f : 0f;
            width = 24f;
        }
    }

    [Fact]
    public void ARoadSegmentOverDeepWaterIsNotRecordedAsAFord()
    {
        // An ordinary move whose interior dips into a channel (today's
        // behaviour between two dry cells) is not a ford: nothing is
        // recorded, and nothing is raised over sailable water.
        var world = new HiddenChannelWorld();
        var segment = new List<Vector2> { new(-8f, 0f), new(8f, -16f) };
        Assert.True(world.GetHeight(4f, -12f) < RoadConstants.SeaLevel - RoadConstants.FordWadeDepth);
        Assert.Empty(RoadCrossingDetector.Detect(segment, world, RoadRules.Plain));

        // The same move over knee-deep water is a ford.
        var shallow = new GullyWorld();
        var ford = Assert.Single(RoadCrossingDetector.Detect(new List<Vector2> { new(-16f, 0f), new(16f, 0f) }, shallow, RoadRules.Plain));
        Assert.Equal(CrossingKind.Ford, ford.Kind);
    }

    [Fact]
    public void AChannelHiddenBetweenCellSamplesIsNotForded()
    {
        var world = new HiddenChannelWorld();
        Assert.Null(Pathfinder(world, true).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f)));
    }

    /// <summary>
    /// A swamp channel 1 m deep (bed 29 m: deeper than a ford's wading depth elsewhere, over the deep line, nothing
    /// sailable) is a ford where the crossing is built, so the search judges the jump the same way: a road that may only
    /// ford crosses it, and the crossing it gets is that ford. The search judged it a bridge and, with bridges off, found
    /// no way across.
    /// </summary>
    [Fact]
    public void ASwampChannelTheBuilderFordsIsFordedBySearch()
    {
        var swamp = new GullyWorld { Land = Heightmap.Biome.Swamp, Bed = 29f };
        var path = Pathfinder(swamp, true).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f));
        Assert.NotNull(path);
        var crossing = Assert.Single(RoadCrossingDetector.Detect(path!, swamp, RoadRules.Plain, bridges: false, fords: true));
        Assert.Equal(CrossingKind.Ford, crossing.Kind);

        // A swamp channel sailable for more than a boat's length is a bridge in both: no ford-only road across it.
        Assert.Null(Pathfinder(new GullyWorld { Land = Heightmap.Biome.Swamp, Bed = 28.5f }, true)
            .FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f)));
    }

    /// <summary>
    /// A jump from the search's first cell is judged from the point the road leaves from: the road begins at the exact start,
    /// not that cell's centre (the reconstruction puts the start in its place), so the jump built is the start's. A start
    /// 3.9 m behind its bank cell's centre, 48 m of river between the bank cells' centres: from the centre the jump is within
    /// the ford cap, from the start it is 51.9 m, past it. Judged from the centre, the search forded it and the builder,
    /// measuring the segment it was given, found a jump past the cap and, with bridges off, no crossing at all: a road
    /// across the river with nothing under it. Through the search, its reconstruction and the crossings built on it, alone
    /// and as generation builds a road.
    /// </summary>
    [Fact]
    public void AJumpFromTheFirstCellIsJudgedFromTheStartTheRoadLeavesFrom()
    {
        var world = new GullyWorld { HalfWidth = 20f };
        Vector2 start = new(-27.9f, 0f), end = new(80f, 0f);
        Assert.True(RoadCrossingDetector.WithinFordCap(Vector2.Distance(new Vector2(-24f, 0f), new Vector2(24f, 0f))));
        Assert.False(RoadCrossingDetector.WithinFordCap(Vector2.Distance(start, new Vector2(24f, 0f))));

        var path = Pathfinder(world, true).FindPath(start, end);
        Assert.NotNull(path);
        Assert.Equal(start, path![0]);
        var jump = FindJump(path, world);
        Assert.NotNull(jump);
        var crossing = Assert.Single(RoadCrossingDetector.Detect(path, world, RoadRules.Plain, bridges: false, fords: true));
        Assert.Equal(CrossingKind.Ford, crossing.Kind);
        Assert.True(RoadCrossingDetector.WithinFordCap(Vector2.Distance(jump!.Value.a, jump.Value.b)),
            $"the search forded a jump the builder measures at {Vector2.Distance(jump.Value.a, jump.Value.b):F1} m");

        using var scope = new ValheimWorldScope().WithWorld(world).WithZdos();
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true));
        try
        {
            // Generation builds no ford the builder measures past the cap: whatever it lays across this gully is a ford within
            // it. (The search takes no jump across the gully here but next to the fixture's edge, where the land ends 12 m
            // past the crossing; it is built there, a raised ford 1.75 m over the bed, under a ridge's depth.)
            bool built = RoadNetworkGenerator.GenerateRoad(start, 0f, end, 0f, 4f, TestRecord.Current, "ford from the first cell");
            foreach (RoadCrossing c in RoadNetworkGenerator.GetRoadCrossings())
            {
                Assert.Equal(CrossingKind.Ford, c.Kind);
                Assert.True(RoadCrossingDetector.WithinFordCap(Vector2.Distance(c.FromBank, c.ToBank)), $"generation laid {c}, past the ford cap");
            }
            Assert.True(built || RoadNetworkGenerator.GetRoadCrossings().Count == 0);
        }
        finally { TearDownGeneration(); }
    }

    /// <summary>
    /// The snap onto the network (RoadNetworkGenerator.SnapToNetwork) never lengthens a river jump the search priced, so the
    /// ford cap (RoadCrossingDetector.WithinFordCap) needs no slack for it. A 40 m gully, its bank cells' centres 48 m apart
    /// (the longest ford, RoadConstants.MaxFordSpan, priced as a ford by a fords-only search); a road built since runs along
    /// the near bank 0.4 m behind the bank cell's centre. Snapped onto it, the near bank stood 48.4 m from the far one: past
    /// the cap, so the builder (fords only) found no crossing on the road across the river. The jump keeps its priced banks.
    /// </summary>
    [Fact]
    public void ASnapOntoTheNetworkNeverLengthensARiverJumpTheSearchPriced()
    {
        var world = new GullyWorld { HalfWidth = 20f };
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadSpatialGrid.Clear();
        try
        {
            var rules = RoadRules.Plain with { RoadSnap = RoadRules.Default.RoadSnap, CorridorSnap = RoadRules.Default.CorridorSnap };
            using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
            var path = Pathfinder(world, true).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f));
            Assert.NotNull(path);
            var priced = FindJump(path!, world);
            Assert.NotNull(priced);
            float pricedLength = Vector2.Distance(priced!.Value.a, priced.Value.b);
            Assert.Equal(RoadConstants.MaxFordSpan, pricedLength, 3);

            float behind = priced.Value.a.x - 0.4f;
            Assert.True(RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(behind, priced.Value.a.y - 10f), new(behind, priced.Value.a.y + 40f) }, 4f, world, rules));
            var snapped = RoadNetworkGenerator.SnapToNetwork(path, rules)!;

            var jump = FindJump(snapped, world);
            Assert.NotNull(jump);
            Assert.True(Vector2.Distance(jump!.Value.a, jump.Value.b) <= pricedLength + 1e-3f,
                $"the snap made a {pricedLength:F2} m jump {Vector2.Distance(jump.Value.a, jump.Value.b):F2} m long");
            var crossing = Assert.Single(RoadCrossingDetector.Detect(snapped, world, rules, bridges: false, fords: true));
            Assert.Equal(CrossingKind.Ford, crossing.Kind);
        }
        finally { RoadSpatialGrid.Clear(); }
    }

    /// <summary>
    /// Ford or bridge is one rule (RoadCrossingDetector.IsFordJump): the class the search gives a jump is the class the
    /// detector builds on it, in and out of a swamp, either side of each depth line, and for a jump past the ford cap.
    /// </summary>
    [Theory]
    [InlineData(Heightmap.Biome.Meadows, 29.5f, 12f)]
    [InlineData(Heightmap.Biome.Meadows, 29f, 12f)]
    [InlineData(Heightmap.Biome.Swamp, 29f, 12f)]
    [InlineData(Heightmap.Biome.Swamp, 28.5f, 12f)]
    [InlineData(Heightmap.Biome.Swamp, 28.5f, 2f)]
    [InlineData(Heightmap.Biome.Swamp, 27.5f, 2f)]
    [InlineData(Heightmap.Biome.Swamp, 29.5f, 26f)]
    public void TheSearchClassesAJumpAsTheDetectorBuildsIt(Heightmap.Biome land, float bed, float halfWidth)
    {
        var world = new GullyWorld { Land = land, Bed = bed, HalfWidth = halfWidth };
        float reach = halfWidth + 4f;
        Vector2 a = new(-reach, 0f), b = new(reach, 0f);
        var crossing = Assert.Single(RoadCrossingDetector.Detect(new List<Vector2> { a, b }, world, RoadRules.Plain, bridges: true, fords: true));
        Assert.Equal(crossing.Kind == CrossingKind.Ford, RoadCrossingDetector.IsFordJump(a, b, world, RoadRules.Plain));
    }

    // ---- persistence ----

    [Fact]
    public void CrossingsSurviveASaveAndLoad()
    {
        var world = new GullyWorld { Ramp = 12f };
        using var scope = new ValheimWorldScope().WithWorld(world).WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true));
        try
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(80f, 0f), 0f, 4f, TestRecord.Current, "ford"));
            var saved = Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadNetworkPersistence.EnsureMetadataInstance();
            typeof(RoadNetworkGenerator).GetField("m_roadsGenerated", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, true); typeof(RoadNetworkGenerator).GetField("m_networkDirty", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, true);
            RoadNetworkGenerator.SaveGlobalRoadData();

            RoadNetworkGenerator.Reset();
            Assert.Empty(RoadNetworkGenerator.GetRoadCrossings());
            Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData(), "saved network did not load back");
            var loaded = Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
            Assert.Equal(saved.FromBank, loaded.FromBank);
            Assert.Equal(saved.ToBank, loaded.ToBank);
            Assert.Equal(saved.RiverbedHeight, loaded.RiverbedHeight);
            Assert.Equal(saved.FairwayCenter, loaded.FairwayCenter);
            Assert.Equal(saved.FairwayWidth, loaded.FairwayWidth);
            Assert.Equal(saved.Kind, loaded.Kind);
            Assert.Equal(saved.Style, loaded.Style);
            Assert.Equal(saved.Width, loaded.Width);
            Assert.Equal(saved.Direction, loaded.Direction);

            // A network saved without crossings loads back with none.
            RoadNetworkPersistence.SaveGlobalRoadData(new List<(Vector2 position, string label)>(), new List<RoadCrossing>(), new HashSet<Vector2s>());
            var none = new List<RoadCrossing> { saved };
            Assert.True(RoadNetworkPersistence.TryLoadGlobalRoadData(new List<(Vector2 position, string label)>(), none, new HashSet<Vector2s>()));
            Assert.Empty(none);
        }
        finally
        {
            RoadNetworkPersistence.Reset();
            TearDownGeneration();
        }
    }
}
