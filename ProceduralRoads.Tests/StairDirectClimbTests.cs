using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// A road's staircase climbs straight where its road wandered (StairLayout.FollowedRoute) and rests no longer than a road's
/// ease between its stairs (StairLayout.PastARest). Walked through every point of the road's path, a staircase walked
/// the road's own wander: across a gentle shelf and back, a switchback between, its spare length laid as long level walks of
/// floors; and with a floor costing about what a stair does, nothing priced those walks. On the ground of a generated
/// Mistlands world (the world generator's own heights on its 8 m grid, before any road): a 24 m climb whose road wound east
/// across a shelf and back laid 15 floors in a row and a switchback; a 30 m climb round a hill laid walks of up to 20 floors.
/// </summary>
[Collection("StairLayout")]
public class StairDirectClimbTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public StairDirectClimbTests() { RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StairStructures.Reset(); }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        _scope.Dispose();
    }

    /// <summary>A fixture's ground (StairLayoutTests.FixtureGround on its 8 m grid), the Mistlands throughout.</summary>
    private sealed class FixtureWorld : WorldGenerator
    {
        public readonly Func<float, float, float> Ground;
        public FixtureWorld(string fixture) => Ground = StairLayoutTests.FixtureGround(fixture, 8);
        public override float GetHeight(float wx, float wy) => Ground(wx, wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 77;
    }

    /// <summary>Dry ground rising steadily along +z at <see cref="Grade"/>, in one biome throughout.</summary>
    private sealed class SlopeWorld : WorldGenerator
    {
        public readonly float Grade;
        public readonly Heightmap.Biome Biome;
        public SlopeWorld(float grade, Heightmap.Biome biome) { Grade = grade; Biome = biome; }
        public override float GetHeight(float wx, float wy) => 50f + Grade * Mathf.Clamp(wy, -100f, 200f);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome;
        public override int GetSeed() => 77;
    }

    private static List<Vector2> Points(string line) => line.Split(' ').Select(p => p.Split(','))
        .Select(f => new Vector2(float.Parse(f[0], CultureInfo.InvariantCulture), float.Parse(f[1], CultureInfo.InvariantCulture))).ToList();

    /// <summary>The longest run of floors between two stairs (a rest or a walk; not those past its last stair or before its
    /// first), and the plan's walked pieces as S (a stair) and Fn (n floors), for the message.</summary>
    private static (int longest, string said) InteriorFloors(StairPlan plan)
    {
        int longest = 0, floors = 0;
        bool stair = false;
        var said = new System.Text.StringBuilder();
        foreach (StairPiece p in plan.Pieces.Where(p => !p.Sunk && p.Kind is StairPieceKind.Stair or StairPieceKind.Landing))
        {
            if (p.Kind == StairPieceKind.Landing) { floors++; continue; }
            if (floors > 0) said.Append($"F{floors} ");
            if (stair) longest = Math.Max(longest, floors);
            floors = 0;
            stair = true;
            said.Append("S ");
        }
        if (floors > 0) said.Append($"F{floors}");
        return (longest, said.ToString().Trim());
    }

    /// <summary>
    /// A road climbing about 24 m south-west up a hillside, its path wound east across a gentle shelf and back (a switchback
    /// the road search drew), every step of it that climbs a stair step: laid by RoadStairRuns.Lay, the road's staircase
    /// climbs straight up the hillside, with no switchback and no floor run longer than a rest. Walked through every point of
    /// the path, it laid floors east across the shelf, switched back and laid 15 floors back across the hillside.
    /// </summary>
    [Fact]
    public void AStaircaseWhoseRoadWoundAcrossAShelfAndBackClimbsStraightWithoutASwitchback()
    {
        var world = new FixtureWorld("stair-climb-past-a-shelf-8m.txt");
        _scope.WithWorld(world);
        List<Vector2> path = Points("3656,6800 3656,6792 3656,6784 3656,6776 3664,6768 3672,6768 3680,6768 3688,6768 3688,6760 3680,6752 "
            + "3672,6744 3664,6736 3656,6728 3648,6720 3640,6712 3640,6704 3632,6696 3624,6688");
        // From the foot of the hillside (3664, 6768) to its top (3640, 6704): every step that climbs is a stair step.
        var steps = new List<(Vector2 from, Vector2 to)>();
        for (int i = 5; i <= 15; i++)
            if (world.GetHeight(path[i].x, path[i].y) > world.GetHeight(path[i - 1].x, path[i - 1].y)) steps.Add((path[i - 1], path[i]));

        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current, out RoadStairRuns.LayRefusal refused);

        Assert.True(spans != null, $"not laid: {refused.Why} at {refused.Stretch}");
        RoadStairSpan span = Assert.Single(spans!);
        StairPlan plan = span.Plan;
        var (longest, said) = InteriorFloors(plan);
        // One search straight for its top: the road's points left out where a flight climbs straight past them.
        Assert.True(plan.Waypoints == 1, $"searched through {plan.Waypoints} waypoints: {said}");
        Assert.True(plan.Switchbacks == 0, $"{plan.Switchbacks} switchback(s): {said}");
        var runs = StairEnds.LevelRuns(StairRun.FromPlan(span.FromPoint, span.ToPoint, plan.Width, plan), RoadStairRuns.LayoutGround.Lattice(world).Read);
        string runsInfo = string.Join("; ", runs.Select(r => FormattableString.Invariant(
            $"{r.Rows} rows at ({r.At.x:F1},{r.At.y:F1}) beside {r.Beside} low {r.Low:F2} ends {r.EndA:F2}/{r.EndB:F2}{(r.PastARest ? " PAST" : "")}")));
        Assert.True(!runs.Exists(r => r.PastARest), $"level run past a rest: {runsInfo} | {said}");
        Assert.True(Mathf.Abs(span.ToHeight - span.FromHeight) > 20f, $"climbs {span.FromHeight:F1} -> {span.ToHeight:F1}");
    }

    /// <summary>
    /// A road climbing about 30 m east round the south of a hill, then over a saddle and gently rising ground to its top: its
    /// staircase, laid as RoadStairRuns lays a road's stretch (StairLayout.Build on the planning lattice, its road's path as its
    /// corridor, the generation's budgets, a sunk foot and one top landing), has no level run the road's final check refuses
    /// (StairEnds.LevelRuns: none past a rest, a walkway over a dip only over the dip). Walked through every point of the path, it
    /// laid a walk of 20 floors over the gently rising ground; then the layout search judged a run by its row centres and laid a
    /// 9-row run round a turn at (4290.9,-5723.3) whose inside lane joined the two legs beside the dip (8 rows), which the final
    /// check refused.
    /// </summary>
    [Fact]
    public void AStaircaseRoundAHillOverGentlyRisingGroundRestsNoLongerThanARoadsEase()
    {
        var world = new FixtureWorld("stair-climb-round-a-hill-8m.txt");
        _scope.WithWorld(world);
        List<Vector2> path = Points("4208,-5728 4216,-5728 4224,-5736 4232,-5744 4232,-5752 4240,-5752 4248,-5752 4256,-5752 "
            + "4264,-5744 4272,-5744 4280,-5736 4288,-5728 4296,-5720 4304,-5720");
        Vector2 foot = path[0], top = path[path.Count - 1];

        StairPlan plan = StairLayout.Build(foot, top, RoadStairRuns.LayoutGround.Lattice(world).Read, RoadStairRuns.Width, StairKit.BlackMarble,
            RoadStairRuns.GenerationExpansions, corridor: path, totalExpansions: RoadStairRuns.GenerationTotalExpansions,
            stallExpansions: RoadStairRuns.GenerationStall, topLandings: RoadStairRuns.TopLandings, sunkFoot: true);

        Assert.True(plan.Reached, plan.Reason);
        var (longest, said) = InteriorFloors(plan);
        Assert.True(plan.Rise > 25f, $"climbs {plan.Rise:F1} m: {said}");
        Func<float, float, float> lattice = RoadStairRuns.LayoutGround.Lattice(world).Read;
        var runs = StairEnds.LevelRuns(StairRun.FromPlan(foot, top, plan.Width, plan), lattice);
        string RunsSaid() => string.Join("; ", runs.Select(r => FormattableString.Invariant(
            $"{r.Rows} rows at ({r.At.x:F1},{r.At.y:F1}) beside {r.Beside} low {r.Low:F2} ends {r.EndA:F2}/{r.EndB:F2}{(r.PastARest ? " PAST" : "")}")));
        Assert.True(!runs.Exists(r => r.PastARest), $"{RunsSaid()} | {said}");
    }

    /// <summary>One judge of a staircase's level runs (docs/OWNERS.md, Jobs): the layout search reads a level run on its pieces as
    /// the layout lays them (StairEnds.LevelRuns, the piece-list form), the road's final check on the laid run; both give the same
    /// runs, rows, rows beside the dip, ground and verdict for the same staircase. Judging rows by their centres would pass a
    /// 9-row run round a turn (4290.9,-5723.3) that the final check refuses, its inside lane joining the two legs beside the
    /// dip (8 rows beside it).</summary>
    [Fact]
    public void TheLayoutSearchAndTheRoadsFinalCheckJudgeALevelRunAlike()
    {
        var world = new FixtureWorld("stair-climb-round-a-hill-8m.txt");
        _scope.WithWorld(world);
        List<Vector2> path = Points("4208,-5728 4216,-5728 4224,-5736 4232,-5744 4232,-5752 4240,-5752 4248,-5752 4256,-5752 "
            + "4264,-5744 4272,-5744 4280,-5736 4288,-5728 4296,-5720 4304,-5720");
        Func<float, float, float> lattice = RoadStairRuns.LayoutGround.Lattice(world).Read;
        StairPlan plan = StairLayout.Build(path[0], path[path.Count - 1], lattice, RoadStairRuns.Width, StairKit.BlackMarble,
            RoadStairRuns.GenerationExpansions, corridor: path, totalExpansions: RoadStairRuns.GenerationTotalExpansions,
            stallExpansions: RoadStairRuns.GenerationStall, topLandings: RoadStairRuns.TopLandings, sunkFoot: true);
        Assert.True(plan.Reached, plan.Reason);

        static string Said(IEnumerable<StairEnds.LevelRun> runs) => string.Join("; ", runs.Select(r => FormattableString.Invariant(
            $"{r.Rows}/{r.Beside} ({r.At.x:F2},{r.At.y:F2}) {r.Low:F3} {r.EndA:F3}/{r.EndB:F3} {r.PastARest}")));
        string laid = Said(StairEnds.LevelRuns(StairRun.FromPlan(path[0], path[path.Count - 1], plan.Width, plan), lattice));
        string searched = Said(StairEnds.LevelRuns(plan.Pieces, plan.Pieces.Count, plan.Width, lattice));
        Assert.True(laid.Length > 0, "no level run read");
        Assert.Equal(laid, searched);
    }

    /// <summary>Ground rising at the grade of a road's gentle climb (1 in 10) for 60 m, within the road grade cap
    /// (RoadGrade.Configured): the road search (RoadPathfinder.RoadStepCost, RoadRules.StairPrice) climbs it as a road and
    /// buys no stair step, in every stair-price tier (Meadows, Mistlands, and the Mountains where stairs are cheapest and
    /// mid-road staircases are enabled). StairLayout.Build has no gentle-ground rule of its own; gentle ground is left to
    /// the road by the search's pricing.</summary>
    [Theory]
    [InlineData(Heightmap.Biome.Meadows)]
    [InlineData(Heightmap.Biome.Mistlands)]
    [InlineData(Heightmap.Biome.Mountain)]
    public void ARoadOverGentleGroundBuysNoStairStep(Heightmap.Biome biome)
    {
        const float grade = 0.1f;
        Assert.True(grade < RoadGrade.Configured, $"grade {grade} should be within RoadGrade.Configured ({RoadGrade.Configured})");
        var world = new SlopeWorld(grade, biome);
        _scope.WithWorld(world);
        var finder = new RoadPathfinder(world, RoadRules.Default);

        List<Vector2>? path = finder.FindPath(new Vector2(0f, 0f), new Vector2(0f, 60f));

        Assert.NotNull(path);
        Assert.True(finder.Stairs);
        Assert.Empty(finder.LastStairSteps);
        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path!, finder.LastStairSteps, new List<RoadCrossing>(), world, RoadRules.Default);
        Assert.NotNull(spans);
        Assert.Empty(spans!);
    }

    /// <summary>The route a staircase follows its road's line by (StairLayout.FollowedRoute): where the line winds over ground
    /// a flight climbs straight, one search straight for the end, the road's points left out (a corridor chord joining the
    /// two); where it switches back up a face steeper than a flight, a waypoint on each leg of its switchback, as the road found
    /// the climb.</summary>
    [Fact]
    public void AFollowedLineKeepsItsTurnsOnlyWhereTheClimbNeedsThem()
    {
        // A gentle slope (0.2) up +z, the line wandering east 24 m and back: one leg, straight from foot to top.
        Func<float, float, float> gentle = (x, z) => 0.2f * z;
        var wander = Points("0,8 8,16 16,24 24,32 16,40 8,48 0,56");
        var (goals, chords) = StairLayout.FollowedRoute(new Vector2(0f, 0f), new Vector2(0f, 64f), wander, gentle);
        Assert.Equal(new[] { new Vector2(0f, 64f) }, goals);
        Assert.Equal(new[] { (new Vector2(0f, 0f), new Vector2(0f, 64f)) }, chords);

        // A face of 1.0 up +z climbed by a road's switchback 40 m across it and back twice: too steep for a flight straight
        // up, so the route keeps a waypoint on each leg, as far along it as a flight climbs straight (each turn's corner cut).
        Func<float, float, float> steep = (x, z) => z;
        var zigzag = Points("8,2 16,4 24,6 32,8 40,10 32,12 24,14 16,16 8,18 0,20 8,22 16,24 24,26 32,28 40,30");
        var (turns, _) = StairLayout.FollowedRoute(new Vector2(0f, 0f), new Vector2(40f, 30f), zigzag, steep);
        Assert.Equal(new[] { new Vector2(32f, 12f), new Vector2(8f, 22f), new Vector2(40f, 30f) }, turns);
    }
}
