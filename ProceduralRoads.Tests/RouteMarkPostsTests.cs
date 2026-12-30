using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>How high a route's markers stand over the ground there is before it is built, and how far down their posts go.</summary>
public class RouteMarkPostsTests
{
    private const float Tie = 1.3f, Hover = PlayerRoadClientPlanner.PreviewDotHoverHeight;

    /// <summary>A route along x, a dot to two metres, its surface at <paramref name="surface"/>.</summary>
    private static List<PreviewDot> Route(PreviewDotStand stand, Func<float, float> surface, float length = 40f) =>
        Enumerable.Range(0, (int)(length / 2f) + 1).Select(i => new PreviewDot(new Vector3(2f * i, surface(2f * i) + Hover, 0f), PreviewDotKind.Standard, Stand: stand)).ToList();

    private static List<RouteMarkPosts.Standing> Rope(List<PreviewDot> dots, Func<float, float> ground, params Vector3[] stakes) => Rope(dots, ground, _ => false, stakes);

    private static List<RouteMarkPosts.Standing> Rope(List<PreviewDot> dots, Func<float, float> ground, Func<float, bool> rock, params Vector3[] stakes) =>
        RouteMarkPosts.OfRope(dots, RouteMarkPlaces.Tied(dots, RouteMarkPlaces.Every(dots, 6f, 4f), stakes, -1, stakes.Length - 1, 6f), stakes, Tie, p => ground(p.x), p => rock(p.x));

    /// <summary>The rope from post to post is over the ground all along it, and each post stands in the ground.</summary>
    private static void Holds(List<RouteMarkPosts.Standing> posts, Func<float, float> ground, float clear)
    {
        Assert.All(posts, p => Assert.Equal(ground(p.At.x), p.At.y - p.Foot, 3));
        for (int k = 1; k < posts.Count; k++)
            for (float t = 0f; t <= 1f; t += 0.05f)
            {
                Vector3 p = Vector3.Lerp(posts[k - 1].At, posts[k].At, t);
                float rope = p.y + Tie - RouteLine.Hang(t);
                Assert.True(rope >= ground(p.x) + clear, $"the rope at {rope:F2} m, {p.x:F1} m along, the ground at {ground(p.x):F2}");
            }
    }

    [Fact]
    public void OnStairsRaisedOverTheSlopeThePostsGoDownToIt()
    {
        // Steps at an even climb over a hollow, four metres under them at most.
        float Steps(float x) => 40f + x / 2f;
        float Slope(float x) => Steps(x) - 4f * Mathf.Sin(x / 40f * Mathf.PI);
        List<PreviewDot> dots = Route(PreviewDotStand.Stairs, Steps);
        List<RouteMarkPosts.Standing> posts = Rope(dots, Slope);
        Assert.Equal(12, posts.Count);
        Assert.All(posts, p => Assert.Equal(Steps(p.At.x), p.At.y, 3));
        Assert.InRange(posts.Max(p => p.Foot), 3.9f, 4f);
        Holds(posts, Slope, 0.9f);
    }

    [Fact]
    public void OnStairsCutIntoTheSlopeThePostsStandOnTheGroundThereIs()
    {
        float Steps(float x) => 40f + x / 2f;
        // A steep hillside into which they are cut, up to five metres deep.
        float Hill(float x) => Steps(x) + (x is > 9f and < 31f ? 5f : -0.5f);
        List<PreviewDot> dots = Route(PreviewDotStand.Stairs, Steps);
        List<RouteMarkPosts.Standing> posts = Rope(dots, Hill);
        Assert.All(posts.Where(p => p.At.x is > 9f and < 31f), p => Assert.Equal((Hill(p.At.x), 0f), (p.At.y, p.Foot)));
        Holds(posts.Where(p => p.At.x is > 9f and < 31f).ToList(), Hill, 0.79f);
        // Where it goes straight up, a post stands on it within a metre of its edge.
        Assert.True(posts.Exists(p => p.At.x is > 9f and < 10f) && posts.Exists(p => p.At.x is > 30f and < 31f), string.Join(" ", posts.Select(p => p.At.x)));
    }

    [Theory]
    [InlineData(24f)]
    [InlineData(29.5f)]
    [InlineData(-10f)]
    public void OnStairsOverDeepWaterAndADeepDropThereAreNoPostsAndTheRopeHangsAcross(float bed)
    {
        const float deck = 34f;
        float Ground(float x) => x is > 10f and < 50f ? bed : deck;
        List<PreviewDot> dots = Route(PreviewDotStand.Stairs, _ => deck, 60f);
        List<RouteMarkPosts.Standing> posts = Rope(dots, Ground);
        bool some = bed > RoadWater.Surface - RouteMarkPosts.DeepestWater && deck - bed <= RouteMarkPosts.LongestFoot;
        Assert.Equal(some, posts.Exists(p => p.At.x is > 10f and < 50f));
        Assert.All(posts, p => Assert.True(p.At.y == deck && p.Foot <= RouteMarkPosts.LongestFoot && !p.Apart));
        Assert.True(posts.Count(p => p.At.x <= 10f) >= 2 && posts.Count(p => p.At.x >= 50f) >= 2);
        // A staircase turns at its corners, however high they are.
        for (int i = 0; i < dots.Count; i++) if (i == 15) dots[i] = dots[i] with { Stand = PreviewDotStand.StairCorner };
        Assert.Contains(Rope(dots, Ground), p => p.At.x == 30f);
    }

    [Theory]
    [InlineData(24f)]
    [InlineData(29.5f)]
    [InlineData(33f)]
    public void ABridgeHasAPostAtEachEndAndNoneBetweenHoweverLowItIs(float bed)
    {
        const float deck = 34f;
        float Ground(float x) => x is > 10f and < 50f ? bed : deck;
        List<PreviewDot> dots = Route(PreviewDotStand.Ground, _ => deck, 60f);
        for (int i = 5; i <= 25; i++) dots[i] = dots[i] with { Stand = PreviewDotStand.Deck };
        List<RouteMarkPosts.Standing> posts = Rope(dots, Ground);
        Assert.Equal(new[] { 10f, 50f }, posts.Where(p => p.At.x is >= 10f and <= 50f).Select(p => p.At.x));
        Assert.All(posts, p => Assert.True(p.At.y == deck && !p.Apart));
        // So it has where its ends hang over the bed themselves.
        Assert.Equal(new[] { 10f, 50f }, Rope(dots, x => x is > 8f and < 52f ? bed : deck).Where(p => p.At.x is >= 10f and <= 50f).Select(p => p.At.x));
    }

    /// <summary>Beside a bridge's end stands no other post: neither where the bank goes on rising from it, which one farther on holds the rope over, nor where the road ends there.</summary>
    [Theory]
    [InlineData(0.5f, 90f)]
    [InlineData(1f, 90f)]
    [InlineData(2f, 90f)]
    [InlineData(0f, 52f)]
    public void ABridgesEndHasItsPostAlone(float rise, float length)
    {
        const float deck = 34f;
        float Ground(float x) => x is > 10f and < 50f ? 29.5f : deck + (x < 50f ? 0f : rise * Mathf.Min(1f, (x - 50f) / 1.5f));
        List<PreviewDot> dots = Route(PreviewDotStand.Ground, _ => deck, length);
        for (int i = 5; i <= 25; i++) dots[i] = dots[i] with { Stand = PreviewDotStand.Deck };
        List<RouteMarkPosts.Standing> posts = Rope(dots, Ground);
        Assert.Equal(new[] { 50f }, posts.Where(p => p.At.x is > 47f and < 52.9f).Select(p => p.At.x));
        if (rise > 0f) Holds(posts.FindAll(p => p.At.x >= 50f), Ground, 0.1f);
    }

    /// <summary>Nor where the deck begins some way back along the road, beside a post of it.</summary>
    [Fact]
    public void ABridgesEndHasItsPostAloneWhereItsDeckBeginsOffTheRoadsOwnPoint()
    {
        List<PreviewDot> dots = Route(PreviewDotStand.Ground, _ => 34f, 90f);
        for (int i = 9; i <= 25; i++) dots[i] = dots[i] with { Stand = PreviewDotStand.Deck };
        dots[9] = dots[9] with { Position = dots[9].Position + new Vector3(-4.8f, 0f, 0.5f) };
        Assert.Equal(new[] { 13.2f }, Rope(dots, _ => 34f).Where(p => p.At.x is > 10.3f and < 16.1f).Select(p => p.At.x));
    }

    [Fact]
    public void WhereTheGroundRisesThroughTheRopeAPostHoldsItUp()
    {
        // A knoll between two posts, wider at its foot.
        float Ground(float x) => 40f + Mathf.Max(0f, 3f - 2f * Mathf.Abs(x - 15f));
        List<PreviewDot> dots = Route(PreviewDotStand.Ground, _ => 40f, 36f);
        dots.RemoveAll(d => d.Position.x is > 13f and < 17f);
        List<RouteMarkPosts.Standing> posts = Rope(dots, Ground);
        RouteMarkPosts.Standing on = posts.OrderBy(p => Mathf.Abs(p.At.x - 15f)).First();
        Assert.True(Mathf.Abs(on.At.x - 15f) < 0.4f, $"the nearest post to its top is at {on.At.x:F1}");
        Holds(posts, Ground, 0.5f);
        Assert.Equal(posts.Select(p => p.At.x).OrderBy(x => x), posts.Select(p => p.At.x));
        Assert.Equal(posts.Select(p => p.Dot).OrderBy(x => x), posts.Select(p => p.Dot));
        // Level ground needs none.
        Assert.Equal(7, Rope(Route(PreviewDotStand.Ground, _ => 40f, 36f), _ => 40f).Count);
    }

    /// <summary>Over the tall grass everywhere: over level ground, over a dip between two posts, and over a hump right beside a stake.</summary>
    [Theory]
    [InlineData(-1f, 9f)]
    [InlineData(1f, 9f)]
    [InlineData(0.8f, 34f)]
    [InlineData(0f, 0f)]
    public void TheRopeHangsOverTheGrass(float high, float at)
    {
        float Ground(float x) => 40f + high * Mathf.Max(0f, 1f - Mathf.Abs(x - at) / 2.5f);
        List<RouteMarkPosts.Standing> posts = Rope(Route(PreviewDotStand.Ground, Ground, 36f), Ground, new Vector3(36f, Ground(36f), 0f));
        Assert.Equal(0, posts.Last().Stake);
        Holds(posts, Ground, 0.8f);
        Assert.InRange(posts.Count, 7, 10);
    }

    [Fact]
    public void ThroughARockTheRopeRunsStraightAndItsPostsStandOutside()
    {
        List<PreviewDot> dots = Route(PreviewDotStand.Ground, x => 40f + x / 10f, 48f);
        float Ground(float x) => 40f + x / 10f;
        List<RouteMarkPosts.Standing> open = Rope(dots, Ground);
        // One post's place is within a metre of the rock's near side, one in its middle, one a little within its far side.
        bool In(float x) => x is > 11.2f and < 24.8f;
        List<RouteMarkPosts.Standing> posts = Rope(dots, Ground, In);
        Assert.DoesNotContain(posts, p => In(p.At.x));
        Assert.Equal(new[] { 0f, 6f, 11f, 25f, 30f }, posts.Take(5).Select(p => Mathf.Round(p.At.x * 2f) / 2f));
        Assert.Equal(open.Count - 1, posts.Count);
        Assert.All(posts, p => Assert.Equal((Ground(p.At.x), p.At.x / 2f, false), (p.At.y, p.Dot, p.Apart)));
        // Where the ground itself rises over the rope it is held up there, and not in the rock.
        float Risen(float x) => Ground(x) + Mathf.Max(0f, 3f - Mathf.Abs(x - 28f));
        Assert.Contains(Rope(dots, Risen, In), p => p.At.x is > 26f and < 30f);
    }

    /// <summary>A rock has a post where the road goes in and one where it comes out, however small it is and wherever the other posts are; one there already is that post, but not a stake within the rock.</summary>
    [Theory]
    [InlineData(8.2f, 9.8f, "0 6 8 10 12 18 24 30 36")]
    [InlineData(6.9f, 9.2f, "0 6 9.5 12 18 24 30 36")]
    [InlineData(-1f, 9.2f, "9.5 12 18 24 30 36")]
    [InlineData(26.2f, 50f, "0 6 12 18 24 26 36")]
    [InlineData(-1f, 50f, "36")]
    public void ARockHasAPostWhereTheRoadGoesInAndWhereItComesOut(float from, float to, string posts)
    {
        List<RouteMarkPosts.Standing> stand = Rope(Route(PreviewDotStand.Ground, _ => 40f, 36f), _ => 40f, x => x > from && x < to, new Vector3(36f, 40f, 0f));
        Assert.Equal(posts, string.Join(" ", stand.Select(p => p.At.x)));
        Assert.Equal(0, stand[stand.Count - 1].Stake);
    }

    [Fact]
    public void AStakeIsTiedWhereItStands()
    {
        var stake = new Vector3(40f, 41.5f, 0f);
        RouteMarkPosts.Standing last = Rope(Route(PreviewDotStand.Ground, _ => 40f), _ => 40f, stake).Last();
        Assert.Equal((0, stake, 0f), (last.Stake, last.At, last.Foot));
    }

    [Fact]
    public void WhatIsRefusedHasNoMarkers()
    {
        List<PreviewDot> dots = Route(PreviewDotStand.Ground, _ => 40f, 60f);
        Assert.Equal(dots.Count, RouteMarksRed.Good(dots));
        for (int i = 21; i < dots.Count; i++) dots[i] = dots[i] with { Kind = PreviewDotKind.Refused };
        int good = RouteMarksRed.Good(dots);
        Assert.Equal(21, good);
        List<RouteMarkPosts.Standing> posts = Rope(dots.Take(good).ToList(), _ => 40f);
        // The rope ends at a post where the red begins.
        Assert.Equal(40f, posts.Last().At.x);
        // All of it, or all but its first dot: none.
        Assert.Equal(0, RouteMarksRed.Good(dots.Skip(20).ToList()));
        Assert.Equal(0, RouteMarksRed.Good(dots.Skip(21).ToList()));
    }

    [Fact]
    public void ARouteRefusedForAMomentKeepsItsMarkers()
    {
        var red = new RouteMarksRed();
        // Refused from the first: none to keep.
        Assert.False(red.Keeps(true, 10f));
        Assert.False(red.Keeps(false, 11f));
        Assert.True(red.Keeps(true, 12f));
        Assert.True(red.Keeps(true, 12f + RouteMarksRed.Stays / 2f));
        // Good again at once, and red once more: the moment starts anew.
        Assert.False(red.Keeps(false, 12.4f));
        Assert.True(red.Keeps(true, 12.5f));
        Assert.True(red.Keeps(true, 12.49f + RouteMarksRed.Stays));
        Assert.False(red.Keeps(true, 12.51f + RouteMarksRed.Stays));
        red.Keeps(false, 20f);
        red.Forget();
        Assert.False(red.Keeps(true, 20.1f));
    }
}
