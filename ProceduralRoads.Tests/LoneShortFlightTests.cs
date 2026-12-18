using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Xunit;
using Valheim.Testing;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// A short flight off a bridge is laid, and so is one connected to another flight of stairs; a short flight on its own is
/// not. A road's staircase on its own in mid-road climbing less than
/// RoadRules.LoneFlightClimb is not laid (RoadStairRuns.LoneShortFlight): the lay is refused with its stretch, the road planned
/// with that stretch as road on earthwork (RoadNetworkGenerator.PlanFromPath), else searched again with it closed to stairs.
/// Pinned with four staircases as the test world's generation laid them (their pieces and climbs as built), then the lay
/// and the road's plan on fixture ground.
/// </summary>
public sealed class LoneShortFlightTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private IDisposable? _rules;

    public LoneShortFlightTests() => RoadNetworkGenerator.Reset();

    public void Dispose()
    {
        _rules?.Dispose();
        SetPathfinder(null);
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    private static void SetPathfinder(RoadPathfinder? pathfinder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, pathfinder);

    // The pieces of four staircases as the test world's generation laid them (S a stair, F a floor, f a filler; x, y, z, yaw).
    private const string ChainedLongFlight =
        "S 4415.018 61.751 -5856.271 292.50|S 4414.252 61.751 -5858.119 292.50|S 4416.866 62.751 -5857.036 292.50|S 4416.100 62.751 -5858.884 292.50|" +
        "f 4418.251 63.251 -5857.610 292.50|f 4417.486 63.251 -5859.458 292.50|f 4417.672 63.251 -5859.495 270.00|S 4419.172 63.751 -5857.495 270.00|" +
        "S 4419.172 63.751 -5859.495 270.00|f 4421.172 64.251 -5857.495 90.00|f 4421.172 64.251 -5859.495 90.00|f 4421.586 64.251 -5859.323 45.00|" +
        "S 4421.586 64.751 -5856.495 225.00|S 4423.000 64.751 -5857.909 225.00|S 4423.000 65.751 -5855.081 225.00|S 4424.414 65.751 -5856.495 225.00|" +
        "S 4424.414 66.751 -5853.667 225.00|S 4425.828 66.751 -5855.081 225.00|S 4425.828 67.751 -5852.252 225.00|S 4427.242 67.751 -5853.667 225.00|" +
        "f 4426.889 68.251 -5851.192 225.00|f 4428.303 68.251 -5852.606 225.00|f 4428.409 68.251 -5852.448 202.50|S 4427.135 68.751 -5850.297 202.50|" +
        "S 4428.982 68.751 -5851.062 202.50|f 4427.708 69.251 -5848.912 202.50|f 4429.556 69.251 -5849.677 202.50|f 4429.593 69.251 -5849.491 180.00|" +
        "S 4427.593 69.751 -5847.991 180.00|S 4429.593 69.751 -5847.991 180.00|S 4427.593 70.751 -5845.991 180.00|S 4429.593 70.751 -5845.991 180.00|" +
        "S 4427.593 71.751 -5843.991 180.00|S 4429.593 71.751 -5843.991 180.00|S 4427.593 72.751 -5841.991 180.00|S 4429.593 72.751 -5841.991 180.00|" +
        "F 4427.593 73.251 -5839.991 0.00|F 4429.593 73.251 -5839.991 0.00|S 4427.593 73.751 -5837.991 180.00|S 4429.593 73.751 -5837.991 180.00|" +
        "S 4427.593 74.751 -5835.991 180.00|S 4429.593 74.751 -5835.991 180.00|S 4427.593 75.751 -5833.991 180.00|S 4429.593 75.751 -5833.991 180.00|" +
        "S 4427.593 76.751 -5831.991 180.00|S 4429.593 76.751 -5831.991 180.00|S 4427.593 77.751 -5829.991 180.00|S 4429.593 77.751 -5829.991 180.00|" +
        "S 4427.593 78.751 -5827.991 180.00|S 4429.593 78.751 -5827.991 180.00|S 4427.593 79.751 -5825.991 180.00|S 4429.593 79.751 -5825.991 180.00|" +
        "S 4427.593 80.751 -5823.991 180.00|S 4429.593 80.751 -5823.991 180.00|S 4427.593 81.751 -5821.991 180.00|S 4429.593 81.751 -5821.991 180.00|" +
        "S 4427.593 82.751 -5819.991 180.00|S 4429.593 82.751 -5819.991 180.00|S 4427.593 83.751 -5817.991 180.00|S 4429.593 83.751 -5817.991 180.00|" +
        "f 4429.593 84.251 -5815.991 0.00|f 4427.593 84.251 -5815.991 0.00|f 4427.765 84.251 -5815.577 45.00|S 4429.179 84.751 -5814.163 225.00|" +
        "S 4430.593 84.751 -5815.577 225.00|S 4430.593 85.751 -5812.749 225.00|S 4432.007 85.751 -5814.163 225.00|f 4432.007 86.251 -5811.334 45.00|" +
        "f 4433.421 86.251 -5812.749 45.00|f 4433.593 86.251 -5812.334 0.00|F 4431.593 86.251 -5810.334 0.00|F 4433.593 86.251 -5810.334 0.00";
    private const string ChainedShortFlight =
        "S 4441.658 80.751 -5799.670 67.50|S 4440.893 80.751 -5797.822 67.50|S 4439.811 81.751 -5800.435 67.50|S 4439.045 81.751 -5798.587 67.50|" +
        "S 4437.963 82.751 -5801.200 67.50|S 4437.197 82.751 -5799.353 67.50|f 4436.577 83.251 -5801.774 67.50|f 4435.812 83.251 -5799.926 67.50|" +
        "f 4435.654 83.251 -5800.031 45.00|S 4436.007 83.751 -5802.506 45.00|S 4434.593 83.751 -5801.092 45.00|S 4434.593 84.751 -5803.920 45.00|" +
        "S 4433.179 84.751 -5802.506 45.00|f 4433.179 85.251 -5805.334 225.00|f 4431.765 85.251 -5803.920 225.00|f 4431.593 85.251 -5804.334 180.00|" +
        "S 4433.593 85.751 -5806.334 0.00|S 4431.593 85.751 -5806.334 0.00|F 4433.593 86.251 -5808.334 180.00|F 4431.593 86.251 -5808.334 180.00";
    private const string LoneTenMetreFlight =
        "S 5000.189 60.830 5640.435 247.50|S 5000.955 60.830 5638.587 247.50|S 5002.037 61.830 5641.200 247.50|S 5002.803 61.830 5639.353 247.50|" +
        "f 5003.423 62.330 5641.774 247.50|f 5004.188 62.330 5639.926 247.50|f 5004.346 62.330 5640.031 225.00|S 5003.993 62.830 5642.506 225.00|" +
        "S 5005.407 62.830 5641.092 225.00|f 5005.053 63.330 5643.567 225.00|f 5006.467 63.330 5642.153 225.00|f 5006.573 63.330 5642.311 202.50|" +
        "S 5005.299 63.830 5644.462 202.50|S 5007.147 63.830 5643.696 202.50|S 5006.064 64.830 5646.310 202.50|S 5007.912 64.830 5645.544 202.50|" +
        "S 5006.830 65.830 5648.157 202.50|S 5008.677 65.830 5647.392 202.50|S 5007.595 66.830 5650.005 202.50|S 5009.442 66.830 5649.239 202.50|" +
        "f 5008.360 67.330 5651.852 22.50|f 5009.528 67.330 5653.079 135.00|f 5010.589 67.330 5652.018 315.00|f 5010.208 67.330 5651.087 22.50|" +
        "S 5007.053 67.830 5652.725 135.00|S 5008.467 67.830 5654.139 135.00|S 5005.639 68.830 5654.139 135.00|S 5007.053 68.830 5655.553 135.00|" +
        "f 5004.225 69.330 5655.553 315.00|f 5005.639 69.330 5656.967 315.00|f 5005.225 69.330 5657.139 270.00|S 5003.225 69.830 5655.139 90.00|" +
        "S 5003.225 69.830 5657.139 90.00|S 5001.225 70.830 5655.139 90.00|S 5001.225 70.830 5657.139 90.00|F 4999.225 71.330 5655.139 270.00|" +
        "F 4999.225 71.330 5657.139 270.00";
    private const string LoneThreeMetreFlight =
        "S 5071.268 62.102 5768.845 202.50|S 5073.116 62.102 5768.079 202.50|S 5072.033 63.102 5770.692 202.50|S 5073.881 63.102 5769.927 202.50|" +
        "S 5072.798 64.102 5772.540 202.50|S 5074.646 64.102 5771.774 202.50|f 5073.563 64.602 5774.387 22.50|f 5075.411 64.602 5773.622 22.50|" +
        "f 5075.411 64.602 5774.070 337.50|S 5072.798 65.102 5775.152 157.50|S 5074.646 65.102 5775.918 157.50|F 5072.033 65.602 5777.000 337.50|" +
        "F 5073.880 65.602 5777.766 337.50";

    // Each staircase's climb as built (StairPlan.Rise: its top's height over its foot's), from its end lines: the chained long
    // flight's foot (4413.7, 61.75, -5856.8) top (4432.0, 86.75, -5812.7); the chained short flight's foot (4442.2, 80.75,
    // -5798.4) top (4432.6, 86.75, -5807.3), both tops "joined to the next staircase"; the lone ten-metre flight's foot (5001.5,
    // 61.83, 5639.9) top (5000.2, 71.83, 5656.1); the lone three-metre flight's foot (5072.6, 63.10, 5769.4) top (5073.3, 66.10,
    // 5776.5), both ends "onto its road".
    private const float ChainedLongClimb = 86.75f - 61.75f, ChainedShortClimb = 86.75f - 80.75f, LoneTenMetreClimb = 71.83f - 61.83f, LoneThreeMetreClimb = 66.10f - 63.10f;

    private static List<StairPiece> Pieces(string run) => run.Split('|').Select(p =>
    {
        string[] f = p.Split(' ');
        float F(int i) => float.Parse(f[i], CultureInfo.InvariantCulture);
        var kind = f[0] == "S" ? StairPieceKind.Stair : f[0] == "F" ? StairPieceKind.Landing : StairPieceKind.Filler;
        return new StairPiece { Kind = kind, Position = new Vector3(F(1), F(2), F(3)), YawDegrees = F(4) };
    }).ToList();

    /// <summary>A run as its road's staircase: its pieces and its climb as built, laid mid-road (its road on past both ends: path
    /// points 3..4 of 8), <paramref name="chained"/> as LayOnce marks a pair met top to top.</summary>
    private static RoadStairSpan Span(string run, float climb, bool chained = false)
    {
        var plan = new StairPlan();
        plan.Pieces.AddRange(Pieces(run));
        plan.Rise = climb;
        return new RoadStairSpan { FromIndex = 3, ToIndex = 4, Plan = plan, Chained = chained };
    }

    private const int PathCount = 8;

    /// <summary>The game's record: the rule as the game runs it.</summary>
    private static RoadRules Game => RoadRules.Default;

    [Fact]
    public void TheCutoffIsSixMetres() => Assert.Equal(6f, Game.LoneFlightClimb);

    /// <summary>At (5072,5772): a flight on its own in mid-road climbing 3 m over 8 m, where the road could hug the side hill
    /// on earthwork nearly at grade: refused. With the rule off it is laid.</summary>
    [Fact]
    public void ALoneThreeMetreFlightInMidRoadIsRefused()
    {
        RoadStairSpan lone = Span(LoneThreeMetreFlight, LoneThreeMetreClimb);
        Assert.Same(lone, RoadStairRuns.LoneShortFlight(new[] { lone }, PathCount, Game));
        Assert.Null(RoadStairRuns.LoneShortFlight(new[] { lone }, PathCount, Game with { LoneFlightClimb = 0f }));
    }

    /// <summary>At (5000,5648): on its own, 10 m over 16 m: fine, laid. On the same road as the three-metre flight, far off along
    /// it: that road's other staircase does not connect the two.</summary>
    [Fact]
    public void ALoneTenMetreFlightIsLaid()
    {
        Assert.Null(RoadStairRuns.LoneShortFlight(new[] { Span(LoneTenMetreFlight, LoneTenMetreClimb) }, PathCount, Game));
        RoadStairSpan lone = Span(LoneThreeMetreFlight, LoneThreeMetreClimb);
        Assert.Same(lone, RoadStairRuns.LoneShortFlight(new[] { Span(LoneTenMetreFlight, LoneTenMetreClimb), lone }, PathCount, Game));
    }

    /// <summary>At (4440,-5800): a flight of 6 m over 11 m, met top to top with a 25 m flight at (4432,-5808) ("joined to the
    /// next staircase" at both tops): fine. Connected, it is laid whatever it climbs; judged on its own against a cutoff over its
    /// climb it would not be.</summary>
    [Fact]
    public void TwoFlightsMetTopToTopAreLaid()
    {
        var pair = new[] { Span(ChainedLongFlight, ChainedLongClimb, chained: true), Span(ChainedShortFlight, ChainedShortClimb, chained: true) };
        Assert.Null(RoadStairRuns.LoneShortFlight(pair, PathCount, Game));
        Assert.Null(RoadStairRuns.LoneShortFlight(pair, PathCount, Game with { LoneFlightClimb = 7f }));
        Assert.NotNull(RoadStairRuns.LoneShortFlight(new[] { Span(ChainedShortFlight, ChainedShortClimb) }, PathCount, Game with { LoneFlightClimb = 7f }));
    }

    /// <summary>Off a bridge a short flight is laid: off a viaduct's deck row (RoadStairSpan.DeckTop) or with its foot carried to
    /// a crossing's end (RoadStairSpan.OffACrossingsEnd); and one at its road's end, with no road past its foot, or one an
    /// earlier road laid is not judged here.</summary>
    [Fact]
    public void AShortFlightOffABridgeAtItsRoadsEndOrAnEarlierRoadsIsLaid()
    {
        RoadStairSpan LoneThreeMetreFlightAs(Action<RoadStairSpan> set) { RoadStairSpan s = Span(LoneThreeMetreFlight, LoneThreeMetreClimb); set(s); return s; }
        foreach (RoadStairSpan s in new[]
        {
            LoneThreeMetreFlightAs(s => s.DeckTop = (new Vector2(5072f, 5778f), new Vector2(0f, 1f), 65.6f)),
            LoneThreeMetreFlightAs(s => s.OffACrossingsEnd = true),
            LoneThreeMetreFlightAs(s => s.Existing = true),
            LoneThreeMetreFlightAs(s => s.FromIndex = 0),
            LoneThreeMetreFlightAs(s => s.ToIndex = PathCount - 1),
            LoneThreeMetreFlightAs(s => s.NoRoadAtFoot = true),
        })
            Assert.Null(RoadStairRuns.LoneShortFlight(new[] { s }, PathCount, Game));
    }

    /// <summary>Flat at 40 m west of x = 0, rising east at <see cref="Grade"/> to 40 + <see cref="Rise"/>, flat beyond; with
    /// <see cref="Ridge"/>, a ridge along z at x = 0 instead: a crest 4 m wide, faces of <see cref="Grade"/> down <see cref="Rise"/>
    /// either side, flats at 40 beyond.</summary>
    private sealed class FaceWorld : WorldGenerator
    {
        public float Grade = 0.5f, Rise = 4f;
        public bool Ridge;
        public Heightmap.Biome Biome = Heightmap.Biome.Mountain;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            if (Ridge) return 40f + Mathf.Clamp(Rise - (Mathf.Abs(wx) - 2f) * Grade, 0f, Rise);
            return 40f + Mathf.Clamp(wx * Grade, 0f, Rise);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome;
        public override int GetSeed() => 77;
    }

    /// <summary>A road east along z = 0 from -40 to 56, its stair steps every 8 m cell climbing more than half its run.</summary>
    private static (List<Vector2> path, List<(Vector2 from, Vector2 to)> steps) East(FaceWorld world)
    {
        var path = new List<Vector2>();
        for (float x = -40f; x <= 56.01f; x += 8f) path.Add(new Vector2(x, 0f));
        var steps = new List<(Vector2 from, Vector2 to)>();
        for (int i = 1; i < path.Count; i++)
            if (Mathf.Abs(world.GetHeight(path[i].x, 0f) - world.GetHeight(path[i - 1].x, 0f)) / 8f >= 0.5f) steps.Add((path[i - 1], path[i]));
        return (path, steps);
    }

    private static RoadRules LayRules(float climb) => TestRecord.Current with { LoneFlightClimb = climb };

    /// <summary>The lay itself: a 4 m face in mid-road is climbed by a flight on its own, refused for it with its stretch (what
    /// the road's next search closes to stairs); with the rule off the same flight is laid. A 12 m face's flight is laid.</summary>
    [Fact]
    public void ALayLeavingAShortFlightOnItsOwnInMidRoadIsRefusedWithItsStretch()
    {
        var world = new FaceWorld { Rise = 4f };
        _scope.WithWorld(world);
        var (path, steps) = East(world);
        Assert.Single(steps);

        List<RoadStairSpan>? laid = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, LayRules(0f), out _);
        RoadStairSpan flight = Assert.Single(laid!);
        Assert.True(RoadStairRuns.Climb(flight.Plan) < 6f, $"climbs {RoadStairRuns.Climb(flight.Plan)}");
        Assert.False(flight.Chained);

        RoadNetworkGenerator.Reset();
        Assert.Null(RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, LayRules(Game.LoneFlightClimb), out RoadStairRuns.LayRefusal refused));
        Assert.Equal(RoadStairRuns.Refusal.LoneShortFlight, refused.Why);
        int stepAt = path.IndexOf(steps[0].from);
        Assert.True(refused.Stretch.from <= stepAt && refused.Stretch.to >= stepAt + 1, $"stretch {refused.Stretch}, the step at {stepAt}");

        var tall = new FaceWorld { Rise = 12f };
        _scope.WithWorld(tall);
        RoadNetworkGenerator.Reset();
        var (tallPath, tallSteps) = East(tall);
        Assert.NotNull(RoadStairRuns.Lay(tallPath, tallSteps, new List<RoadCrossing>(), tall, LayRules(Game.LoneFlightClimb), out _));
    }

    /// <summary>Over a sharp 5 m ridge, the two flights met top to top at its crest (LayOnce's meet) are connected: both laid,
    /// each short.</summary>
    [Fact]
    public void TwoShortFlightsMetOverARidgeAreLaid()
    {
        var world = new FaceWorld { Rise = 5f, Grade = 1f, Ridge = true };
        _scope.WithWorld(world);
        var (path, steps) = East(world);
        Assert.Equal(2, steps.Count);

        List<RoadStairSpan>? laid = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, LayRules(Game.LoneFlightClimb), out RoadStairRuns.LayRefusal refused);

        Assert.True(laid != null, $"refused: {RoadStairRuns.Said(refused.Why)}");
        Assert.Equal(2, laid!.Count);
        Assert.All(laid, s => Assert.True(s.Chained && RoadStairRuns.Climb(s.Plan) < 6f, $"chained {s.Chained}, climbs {RoadStairRuns.Climb(s.Plan)}"));
    }

    /// <summary>The road east along z = 0 with the search's stair steps on <paramref name="world"/>'s face, planned through the
    /// one pipeline with <paramref name="climb"/> as the cutoff and, with <paramref name="capped"/>, the game's earthwork cap.</summary>
    private RoadNetworkGenerator.RoadPlan PlanEast(FaceWorld world, float climb, bool capped = true)
    {
        _scope.WithWorld(world);
        _rules?.Dispose();
        _rules = StaticOverride.Set(() => RoadRules.AmbientForTests,
            RoadRules.Ambient with { EarthworkCap = capped ? RoadNetworkGenerator.DefaultEarthworkCap : 0f, LoneFlightClimb = climb });
        var finder = new RoadPathfinder(world, RoadRules.Ambient) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f };
        SetPathfinder(finder);
        var (path, steps) = East(world);
        finder.LastStairSteps.AddRange(steps);
        return RoadNetworkGenerator.PlanFromPath(finder, path, path[0], 0f, path[path.Count - 1], 0f, false, false, true, true, 4f, TestRecord.Current);
    }

    /// <summary>The lone three-metre flight's case on fixture ground: a 4 m rise in mid-road over one 8 m cell (50 %, a step the search buys stairs
    /// for), in the Mistlands. Its lone short flight is not laid: the road is planned on the same line on earthwork, the grade
    /// spread past the cell within the grade and earthwork caps, no staircase. With the rule off it is a staircase.</summary>
    [Fact]
    public void ALoneThreeMetreRiseInMidRoadIsLaidAsRoadOnEarthwork()
    {
        var off = PlanEast(new FaceWorld { Rise = 4f, Biome = Heightmap.Biome.Mistlands }, 0f);
        Assert.Equal(RoadNetworkGenerator.PlanStop.Planned, off.Stop);
        Assert.Single(off.Stairs);

        RoadNetworkGenerator.Reset();
        var planned = PlanEast(new FaceWorld { Rise = 4f, Biome = Heightmap.Biome.Mistlands }, Game.LoneFlightClimb);
        Assert.Equal(RoadNetworkGenerator.PlanStop.Planned, planned.Stop);
        Assert.NotNull(planned.Plans);
        Assert.Empty(planned.Stairs);
        Assert.Equal(1, RoadNetworkGenerator.LoneFlightsAsRoad);
        Assert.Equal(0, RoadNetworkGenerator.PastTerrainLimit(planned.Plans!, RoadNetworkGenerator.DefaultEarthworkCap, new List<Vector2>()));
        var points = planned.Plans!.SelectMany(p => p.Points.Select((q, i) => (q, h: p.Heights[i]))).ToList();
        for (int i = 1; i < points.Count; i++)
        {
            float run = Vector2.Distance(points[i - 1].q, points[i].q);
            if (run > 0.5f) Assert.True(Mathf.Abs(points[i].h - points[i - 1].h) / run <= RoadGrade.Configured + 0.02f,
                FormattableString.Invariant($"{(points[i].h - points[i - 1].h) / run:F2} at x {points[i].q.x:F1}"));
        }
    }

    /// <summary>A 12 m face: its flight is not short, laid as a staircase; no road on earthwork is tried.</summary>
    [Fact]
    public void ATallFlightOnItsOwnStaysStairs()
    {
        var planned = PlanEast(new FaceWorld { Rise = 12f, Grade = 1f, Biome = Heightmap.Biome.Mistlands }, Game.LoneFlightClimb);
        Assert.Equal(0, RoadNetworkGenerator.LoneFlightsAsRoad);
        Assert.True(planned.Stop == RoadNetworkGenerator.PlanStop.Staircase || planned.Stairs.Count > 0,
            $"laid as road: {planned.Stop}, {planned.Stairs.Count} staircase(s)");
        Assert.NotEqual(RoadStairRuns.Refusal.LoneShortFlight, planned.StairsRefused?.Why);
    }

    /// <summary>Where no road on earthwork is planned (here no earthwork cap to plan it within), the short flight is still not
    /// laid: the lay's refusal stands with its stretch, which the road's next search closes to stairs (reject, never protect).</summary>
    [Fact]
    public void WhereNoRoadFitsTheFlightIsStillRefused()
    {
        var planned = PlanEast(new FaceWorld { Rise = 4f, Biome = Heightmap.Biome.Mistlands }, Game.LoneFlightClimb, capped: false);
        Assert.Equal(RoadNetworkGenerator.PlanStop.Staircase, planned.Stop);
        Assert.Equal(RoadStairRuns.Refusal.LoneShortFlight, planned.StairsRefused?.Why);
        Assert.Equal(0, RoadNetworkGenerator.LoneFlightsAsRoad);
    }
}
