using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>A surveyed route's dots lie in the order it is walked: what goes along them (the rope, the road's two end stakes, the refused part) follows the road.</summary>
public class PreviewDotOrderTests
{
    internal sealed class Flat : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 35f;
    }

    private static readonly RoadCrossing NoBridge = new() { Kind = CrossingKind.Ford, Style = FordStyle.Wade };

    /// <summary>A road along x, cut where <paramref name="parts"/> says: 'r' road, 's' a staircase, 'S' one laid from its top, 'b' a bridge; 30 m each. Returned as
    /// the planner hands them over: the pieces, the bridges and the staircases, each of the last two in no order.</summary>
    internal static (List<RoadSpatialGrid.PlannedPath> road, List<RoadCrossing> bridges, List<RoadStairSpan> stairs) Cut(string parts, bool marked = true)
    {
        var road = new List<RoadSpatialGrid.PlannedPath>();
        var bridges = new List<RoadCrossing>();
        var stairs = new List<RoadStairSpan>();
        var structures = new Dictionary<int, object>();
        float height = 35f;
        var heights = new List<float>();
        for (int k = 0; k < parts.Length; k++)
        {
            Vector2 from = new(k * 30f, 0f), to = new(k * 30f + 30f, 0f);
            heights.Add(height);
            if (parts[k] == 'b') { var c = new RoadCrossing { Kind = CrossingKind.Bridge, FromBank = from, ToBank = to, FromIndex = k * 10, ToIndex = k * 10 + 10 }; bridges.Insert(0, c); structures[k] = c; }
            if (parts[k] is 's' or 'S')
            {
                // Twelve rows of two stairs up, 3 m in from either end.
                var plan = new StairPlan { Width = 4f };
                for (int i = 0; i < 12; i++)
                    foreach (float z in new[] { -1f, 1f })
                        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(from.x + 4f + 2f * i, height + i, z), YawDegrees = 270f });
                if (parts[k] == 'S') plan.Pieces.Reverse();
                var s = new RoadStairSpan { FromPoint = from, ToPoint = to, FromHeight = height, ToHeight = height + 12f, FromIndex = k * 10, ToIndex = k * 10 + 10, Plan = plan };
                stairs.Insert(0, s); structures[k] = s;
                height += 12f;
            }
        }
        for (int k = 0; k < parts.Length; k++)
        {
            if (parts[k] != 'r') continue;
            var points = Enumerable.Range(0, 31).Select(i => new Vector2(k * 30f + i, 0f)).ToList();
            var piece = new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => heights[k]), 4f, 30f, false);
            if (marked && structures.TryGetValue(k - 1, out object? before))
            {
                piece.CrossingAtStart = before as RoadCrossing;
                if (before is RoadStairSpan s) piece.StairAtStart = (s, true);
            }
            if (marked && structures.TryGetValue(k + 1, out object? after))
            {
                piece.CrossingAtEnd = after as RoadCrossing;
                if (after is RoadStairSpan s) piece.StairAtEnd = (s, false);
            }
            road.Add(piece);
        }
        bridges.Add(NoBridge);
        return (road, bridges, stairs);
    }

    /// <summary>The dots run on from one to the next, none further off than <paramref name="step"/>.</summary>
    internal static void RunsOn(IReadOnlyList<PreviewDot> dots, float step)
    {
        for (int i = 1; i < dots.Count; i++)
        {
            float off = Vector3.Distance(dots[i - 1].Position, dots[i].Position);
            Assert.True(off <= step && !dots[i].Apart, $"{off:F1} m from dot {i - 1} at {dots[i - 1].Position} to {dots[i].Position} ({dots[i].Kind})");
        }
    }

    [Theory]
    [InlineData("rsr", true)]
    [InlineData("rSr", true)]
    [InlineData("rbr", true)]
    [InlineData("rsrsr", true)]
    [InlineData("rbrbr", true)]
    [InlineData("rsrbr", true)]
    [InlineData("srbrs", true)]
    [InlineData("rssr", true)]
    [InlineData("sbr", true)]
    [InlineData("s", true)]
    [InlineData("rsr", false)]
    [InlineData("srbrs", false)]
    [InlineData("rsrbr", false)]
    public void TheDotsFollowTheRouteAsItIsWalked(string parts, bool marked)
    {
        using var scope = new ValheimWorldScope().WithWorld(new Flat());
        var (road, bridges, stairs) = Cut(parts, marked);
        List<PreviewDot> dots = PlayerRoadClientPlanner.BuildPreviewDots(road, bridges, stairs, WorldGenerator.instance, RoadRules.Plain);
        Assert.Equal((0f, parts.Length * 30f), (dots[0].Position.x, dots[dots.Count - 1].Position.x));
        // A bridge's deck lies at its own height, over or under the road's: the way between is up its ends.
        var level = dots.ConvertAll(d => d.Kind == PreviewDotKind.Bridge ? d with { Position = new(d.Position.x, 0f, d.Position.z) } : d);
        for (int i = 1; i < dots.Count; i++)
        {
            bool deck = (dots[i].Kind == PreviewDotKind.Bridge) != (dots[i - 1].Kind == PreviewDotKind.Bridge);
            if (!deck) RunsOn(new[] { level[i - 1], level[i] }, 4.5f);
            Assert.InRange(dots[i].Position.x - dots[i - 1].Position.x, -0.01f, 3.01f);
        }
        Assert.DoesNotContain(dots, d => d.Apart);
    }

    /// <summary>A road is red from where its measured length (PlayerRoadCost.MeasureRouteLength) passes the limit, not from where the walk over its dots
    /// does: a staircase that goes there and back counts end to end.</summary>
    [Theory]
    [InlineData("rsr")]
    [InlineData("rbsr")]
    public void TheRefusedPartStartsWhereTheMeasuredLengthPassesTheLimit(string parts)
    {
        using var scope = new ValheimWorldScope().WithWorld(new Flat());
        var (road, bridges, stairs) = Cut(parts);
        // Two flights side by side, up the one and back down the length of the other: the walk is far longer than the staircase end to end.
        var plan = new StairPlan { Width = 4f };
        RoadStairSpan stair = Assert.Single(stairs);
        for (int i = 0; i < 24; i++)
            foreach (float z in new[] { -1f, 1f })
            {
                bool back = i >= 12;
                plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", YawDegrees = back ? 90f : 270f,
                    Position = new Vector3(stair.FromPoint.x + 4f + 2f * (back ? 23 - i : i), stair.FromHeight + i, z + (back ? 6f : 0f)) });
            }
        stair.Plan = plan;
        List<PreviewDot> dots = PlayerRoadClientPlanner.BuildPreviewDots(road, bridges, stairs, WorldGenerator.instance, RoadRules.Plain);
        float length = PlayerRoadCost.MeasureRouteLength(road, bridges, stairs), walked = 0f;
        for (int i = 1; i < dots.Count; i++) walked += Mathf.Abs(dots[i].Position.x - dots[i - 1].Position.x);
        Assert.True(walked > length + 15f, $"the walk is {walked:F1} m, the road {length:F1} m");
        Assert.Equal(length, dots[dots.Count - 1].Along, 2);

        PlayerRoadClientPlanner.MarkRefusedDots(dots, length - 10f);
        List<PreviewDot> red = dots.FindAll(d => d.Kind == PreviewDotKind.Refused);
        Assert.InRange(red.Count, 3, 6);
        Assert.All(red, d => Assert.InRange(d.Position.x, parts.Length * 30f - 10f, parts.Length * 30f));

        PlayerRoadClientPlanner.MarkRefusedDots(dots, 0f);
        Assert.All(dots, d => Assert.Equal(PreviewDotKind.Refused, d.Kind));
    }

    /// <summary>A road planned from its far end (PlayerRoadVerifier.PlanPath) is walked, measured and parted from where it leaves the network, all of it one way.</summary>
    [Theory]
    [InlineData("rsrbr", -1)]
    [InlineData("rSr", -1)]
    [InlineData("rrrsr", 1)]
    public void ARoadPlannedFromItsFarEndIsWalkedFromTheNetwork(string parts, int without)
    {
        using var scope = new ValheimWorldScope().WithWorld(new Flat());
        var (road, bridges, stairs) = Cut(parts);
        if (without >= 0) road.RemoveAt(without);
        float far = parts.Length * 30f, length = PlayerRoadCost.MeasureRouteLength(road, bridges, stairs);
        List<PreviewDot> dots = PlayerRoadClientPlanner.BuildPreviewDots(road, bridges, stairs, WorldGenerator.instance, RoadRules.Plain, turned: true);
        Assert.Equal((far, 0f), (dots[0].Position.x, dots[dots.Count - 1].Position.x));
        Assert.Equal((0f, length), (dots[0].Along, dots[dots.Count - 1].Along));
        for (int i = 1; i < dots.Count; i++)
        {
            Assert.InRange(dots[i - 1].Position.x - dots[i].Position.x, -0.01f, dots[i].Apart ? 30.01f : 3.01f);
            Assert.True(dots[i].Along >= dots[i - 1].Along);
        }
        if (without < 0) Assert.DoesNotContain(dots, d => d.Apart);
        else Assert.Equal(30f * without, Assert.Single(dots, d => d.Apart).Position.x);
        PlayerRoadClientPlanner.MarkRefusedDots(dots, length - 10f);
        Assert.All(dots, d => Assert.Equal(d.Position.x < 10f, d.Kind == PreviewDotKind.Refused));
    }

    /// <summary>The stake at an end of a surveyed road stands off every road, its own too, on ground that is walked, wherever the road leaves the one laid before.</summary>
    [Theory]
    [InlineData(0f, 90f)]
    [InlineData(0f, 60f)]
    [InlineData(0f, 25f)]
    [InlineData(0f, 8f)]
    [InlineData(0f, 0f)]
    [InlineData(4f, 15f)]
    [InlineData(-4f, 15f)]
    public void TheStakeAtARoadsEndStandsOffThePaving(float bend, float degrees)
    {
        // The road laid before runs along x; the surveyed one leaves it at this angle and bends by so much at each dot.
        var road = new List<Vector2> { new(0f, 0f) };
        for (int i = 1; i < 12; i++)
        {
            float a = (degrees + bend * (i - 1)) * Mathf.Deg2Rad;
            road.Add(road[i - 1] + 3f * new Vector2(Mathf.Cos(a), Mathf.Sin(a)));
        }
        foreach (float shore in new[] { -100f, 0f })
        {
            Vector2? at = SurveyStakePlace.Beside(road, p => p.y > shore, p => Mathf.Abs(p.y) < SurveyStakePlace.Clear);
            Assert.True(at is Vector2 p && p.y > shore && Mathf.Abs(p.y) >= SurveyStakePlace.Clear, $"{at}");
            for (int i = 1; i < road.Count; i++) Assert.True(Geometry2D.DistanceToSegment(at!.Value, road[i - 1], road[i]) >= SurveyStakePlace.ClearOfItsOwn);
            Assert.InRange(Vector2.Distance(at!.Value, road[0]), 0f, 18f);
        }
        Assert.Null(SurveyStakePlace.Beside(road, _ => true, _ => true));
    }

    /// <summary>A stake's place is kept while all it was chosen by is: a bend further along the route, or another network, has it looked for again.</summary>
    [Fact]
    public void AStakesPlaceIsLookedForAgainAsTheRouteBesideItChanges()
    {
        List<PreviewDot> route = Enumerable.Range(0, 30).Select(i => new PreviewDot(new Vector3(3f * i, 0f, 0f), PreviewDotKind.Standard)).ToList();
        int looked = 0;
        var kept = new SurveyStakePlace.Kept();
        bool Again(bool fromEnd = false, int network = 1)
        {
            int before = looked;
            Assert.NotNull(kept.Beside(route, fromEnd, network, _ => { looked++; return true; }, _ => false));
            return looked > before;
        }
        Assert.True(Again());
        Assert.False(Again());
        route[25] = route[25] with { Position = new Vector3(75f, 0f, 2f) };
        Assert.False(Again());
        route[8] = route[8] with { Position = new Vector3(24f, 0f, 2f) };
        Assert.True(Again());
        Assert.True(Again(network: 2));
        kept.Forget();
        Assert.True(Again(network: 2));
        Assert.Null(kept.Beside(route.GetRange(0, 1), false, 2, _ => true, _ => false));
    }

    [Fact]
    public void ARoadThatRidesAnotherIsParted()
    {
        using var scope = new ValheimWorldScope().WithWorld(new Flat());
        var (road, bridges, stairs) = Cut("rrrsr", marked: true);
        road.RemoveAt(1);
        List<PreviewDot> dots = PlayerRoadClientPlanner.BuildPreviewDots(road, bridges, stairs, WorldGenerator.instance, RoadRules.Plain);
        Assert.Equal(60f, Assert.Single(dots, d => d.Apart).Position.x);
        Assert.Equal(dots.Select(d => d.Position.x).OrderBy(x => x), dots.Select(d => d.Position.x));
    }
}
