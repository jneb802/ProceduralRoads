using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>The ribbons on the survey stakes at a road's two ends: which stakes carry them, and their cloth in the wind.</summary>
public class RibbonClothTests
{
    private const float Post = 0.11f;

    private static List<PreviewDot> Route(float length, int refusedFrom = int.MaxValue) => Enumerable.Range(0, Mathf.RoundToInt(length / 3f) + 1)
        .Select(k => new PreviewDot(new Vector3(k * 3f, 0f, 0f), k >= refusedFrom ? PreviewDotKind.Refused : PreviewDotKind.Standard)).ToList();

    /// <summary>The stakes with the green ribbon and the red one, as RouteMarks finds them: x of each, or none.</summary>
    private static (float? green, float? red) Ribbons(List<PreviewDot> dots, int start, int end, params Vector3[] stakes)
    {
        IReadOnlyList<Vector3> left = stakes;
        int good = RouteMarksRed.Good(dots);
        if (good == 0) return (null, null);
        if (good < dots.Count) (left, start, end) = RouteMarksRed.WithoutEnd(stakes, start, end);
        dots = dots.Take(good).ToList();
        var (green, red) = RouteMarkPlaces.Ribbons(RouteMarkPlaces.Tied(dots, RouteMarkPlaces.Every(dots, 6f, 4f), left, start, end, 6f), start, end);
        return (green < 0 ? null : left[green].x, red < 0 ? null : left[red].x);
    }

    private static readonly Vector3 AtStart = new(1f, 0f, 3.3f), Middle = new(30f, 0f, 1f), AtEnd = new(60f, 0f, 0f);

    [Fact]
    public void TheStakesAtTheRoadsTwoEndsCarryTheRibbonsAndNoneBetween()
    {
        // The end's own marker and the start's, no stake placed; one placed that marks the end; several, whichever is the last.
        Assert.Equal((1f, 60f), Ribbons(Route(60f), 0, 1, AtStart, AtEnd));
        Assert.Equal((1f, 60f), Ribbons(Route(60f), 1, 0, AtEnd, AtStart));
        Assert.Equal((1f, 60f), Ribbons(Route(60f), 2, 1, Middle, AtEnd, AtStart));
        Assert.Equal((1f, 30f), Ribbons(Route(30f), 1, 0, Middle, AtStart));
        // The yard's road, stored with its stakes, is told the same way: no marker shown at an end, no ribbon there.
        Assert.Equal((null, 60f), Ribbons(Route(60f), -1, 0, AtEnd));
        Assert.Equal((1f, null), Ribbons(Route(60f), 0, -1, AtStart));
        // One stake for both ends of a short road marks its end.
        Assert.Equal((null, 6f), Ribbons(Route(6f), 0, 0, new Vector3(6f, 0f, 1f)));
    }

    [Fact]
    public void OnlyTheEndOfARouteThatWorksHasTheRedRibbon()
    {
        // The aimed stake the route does not reach.
        Assert.Equal((1f, null), Ribbons(Route(60f), 0, 1, AtStart, new Vector3(75f, 0f, 0f)));
        // Refused towards its end, whatever the stakes' order; refused altogether.
        Assert.Equal((1f, null), Ribbons(Route(60f, refusedFrom: 15), 0, 1, AtStart, AtEnd));
        Assert.Equal((1f, null), Ribbons(Route(60f, refusedFrom: 15), 1, 0, AtEnd, AtStart));
        Assert.Equal((null, null), Ribbons(Route(60f, refusedFrom: 0), 0, 1, AtStart, AtEnd));
        // No route.
        Assert.Equal((null, null), Ribbons(new List<PreviewDot>(), -1, -1));
    }

    private static IEnumerable<Vector3> Winds() =>
        from force in new[] { 0f, 0.3f, 1f } from k in Enumerable.Range(0, 8) select new Vector3(Mathf.Cos(k * Mathf.PI / 4f), 0f, Mathf.Sin(k * Mathf.PI / 4f)) * force;

    [Fact]
    public void TheClothIsClearOfThePostAndTheKnotInEveryWindAndOfTheGuyRopesShortOfAStormAcrossThePost()
    {
        var cloth = new RibbonCloth(Post, 1.3f - RouteRibbonHeight);
        const float knotTop = 1.3f - RouteRibbonHeight, crossbar = 2.65f - 0.24f - 0.08f - RouteRibbonHeight;
        foreach (Vector3 wind in Winds())
            for (float time = 0f; time < 3f; time += 0.21f)
            {
                cloth.Stir(wind, time);
                Assert.All(cloth.Points, p =>
                {
                    float off = Mathf.Sqrt(p.x * p.x + p.z * p.z);
                    Assert.True(off >= Post, $"{p} is in the post");
                    Assert.True(p.y < crossbar, $"{p} is at the crossbar");
                    // The rope's knot about the post, and the ropes from the mast's top to the ground before and behind it.
                    float knot = RopeWrap.Reach(RouteLine.RopeRadius, RopeWrap.OnStake);
                    Assert.False(p.y < knotTop + knot && off < Post + 2f * RouteLine.RopeRadius, $"{p} is in the rope's knot");
                    // Blown across the post in a storm they may touch one of those.
                    float guy = 2.35f - RouteRibbonHeight - (Mathf.Abs(p.z) - 0.05f) * (2.07f / 1.19f);
                    if (Mathf.Abs(p.z) > 0.05f && (wind.x >= -0.01f || Vector3.Distance(wind, default) < 0.5f)) Assert.False(Mathf.Abs(p.y - guy) < 0.05f && Mathf.Abs(p.x) < 0.05f, $"{p} is at a guy rope");
                });
            }
    }

    private const float RouteRibbonHeight = 1.95f, FromCoil = 0.22f;

    private static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;

    /// <summary>One on a rope lies about it wherever that runs, clear of it and of the post, and its tails of the coil, whatever the wind; its tails hang straight down in a calm, and stream with a storm; its picture is of its own band.</summary>
    [Theory]
    [InlineData(6f, 0f)]
    [InlineData(-3f, 2.4f)]
    [InlineData(0.9f, -0.5f)]
    public void ASmallRibbonIsTiedOnTheRopeBesideThePost(float away, float up)
    {
        RouteLine.Post a = new(new Vector3(10f, 5f, 10f), Post, 0f, false, 0f, 0.05f), b = new(new Vector3(10f + away, 5f + up, 10f + away * 0.5f), Post, 1f, false, -0.04f);
        foreach (bool atSecond in new[] { false, true })
        {
            var (at, way) = RouteLine.Beside(a, b, atSecond, FromCoil, FromCoil, 8)!.Value;
            Assert.True(Dot(way, b.At - a.At) > 0f, "the way the route is walked");
            var (from, to) = RouteLine.Span(a, b)!.Value;
            Assert.InRange(Vector3.Distance(at, atSecond ? to : from), 0.2f, 0.221f);
            List<Vector3> points = new() { default }, rope = RouteLine.Hanging(from, to, 8);
            List<Vector2> uv = new() { default };
            var faces = new List<int>();
            RibbonCloth one = RibbonCloth.OnRope(RouteLine.RopeRadius);
            Vector3 middle = (atSecond ? b : a).At;
            var tied = new RibbonCloth.Tied(at, way, middle, RopeWrap.Round(Post, RouteLine.RopeRadius) + RouteLine.RopeRadius, First: 1);
            one.AddTo(points, uv, faces, tied, band: 2, bands: 4);
            Assert.Equal((one.Points.Count + 1, one.Points.Count + 1, one.Faces.Count), (points.Count, uv.Count, faces.Count));
            Assert.All(faces, f => Assert.InRange(f, 1, points.Count - 1));
            Assert.All(uv.Skip(1), p => Assert.InRange(p.y, 0.5f + 0.02f, 0.75f - 0.02f));
            Vector3 along = Vector3.Normalize(way);
            void Clear(string wind)
            {
                for (int i = 1; i < points.Count; i++)
                {
                    Vector3 p = points[i], off = p - at;
                    Assert.True(Vector3.Distance(off, along * Dot(off, along)) >= RouteLine.RopeRadius, $"{off} is in the rope, {wind}");
                    Assert.True(new Vector2(p.x - middle.x, p.z - middle.z).magnitude > (i > one.Still ? tied.Thick - 0.005f : Post), $"{off} is in the post, or a tail in its coil, {wind}");
                }
            }
            Vector3 Tails() => points.Skip(1 + one.Still).Aggregate((p, q) => p + q) * (1f / (points.Count - 1 - one.Still)) - at;
            Clear("calm");
            Vector3 calm = Tails();
            Assert.InRange(calm.y, -0.35f, -0.12f);
            foreach (Vector3 wind in Winds())
                for (float waved = 0f; waved < 6.3f; waved += 0.7f)
                {
                    one.Stir(points, tied, wind, waved);
                    Clear($"wind {wind}");
                    if (Vector3.Distance(wind, default) < 0.9f) continue;
                    Assert.True(Tails().y > calm.y + 0.08f, $"{Tails()} in {wind}");
                    Assert.True(Dot(Tails() - calm, wind) > 0.08f, $"{Tails()} in {wind}, {calm} in a calm");
                }
        }
    }

    [Fact]
    public void NoRibbonIsTiedWhereNoRopeHangsOrTooLittle()
    {
        RouteLine.Post Post_(float x) => new(new Vector3(x, 0f, 0f), Post, x, false);
        Assert.Null(RouteLine.Beside(Post_(0f), Post_(0.2f), false, FromCoil, FromCoil, 8));
        Assert.Null(RouteLine.Beside(Post_(0f), Post_(0.7f), true, FromCoil, FromCoil, 8));
        Assert.NotNull(RouteLine.Beside(Post_(0f), Post_(1f), true, FromCoil, FromCoil, 8));
        // One kept farther off comes nearer where the rope is short.
        float Off(float length) => RouteLine.Beside(Post_(0f), Post_(length), false, 0.6f, FromCoil, 8)!.Value.at.x;
        Assert.InRange(Off(1.2f), FromCoil, 0.5f);
        Assert.InRange(Off(4f), 0.6f, 0.8f);
    }

    [Fact]
    public void TheWindLiftsTheTailsAndMovesNothingElse()
    {
        var cloth = new RibbonCloth(Post);
        List<Vector3> made = cloth.Points.ToList();
        Assert.Equal((made.Count, 0), (cloth.Uv.Count, cloth.Faces.Count % 3));
        Assert.All(cloth.Faces, f => Assert.InRange(f, 0, made.Count - 1));
        Assert.True(cloth.Faces.Count / 3 < 250, "coarse");
        float Low() => cloth.Points.Skip(cloth.Still).Average(p => p.y);
        cloth.Stir(default, 1f);
        float still = Low();
        Assert.InRange(still, -0.4f, -0.12f);
        // In a calm it does not wave.
        List<Vector3> calm = cloth.Points.ToList();
        cloth.Stir(default, 2.5f);
        Assert.Equal(calm, cloth.Points);
        cloth.Stir(new Vector3(0f, 0f, 1f), 1f);
        Assert.True(Low() > still + 0.08f);
        Assert.True(cloth.Points.Skip(cloth.Still).Max(p => p.z) > 0.3f);
        Assert.Equal(made.Count, cloth.Points.Count);
        Assert.Equal(made.Take(cloth.Still), cloth.Points.Take(cloth.Still));
        // From one frame to the next it goes a little way only.
        List<Vector3> before = cloth.Points.ToList();
        cloth.Stir(new Vector3(0f, 0f, 1f), 1f + RibbonCloth.Pace(1f) / 60f);
        Assert.All(before.Zip(cloth.Points, Vector3.Distance), way => Assert.InRange(way, 0f, 0.05f));
    }
}
