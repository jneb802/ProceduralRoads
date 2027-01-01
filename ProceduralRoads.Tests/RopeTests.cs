using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>The rope from post to post and its turns about them.</summary>
public class RopeTests
{
    private const float Post = 0.1f;

    /// <summary>Posts along a road, round a square turn, up a steep flight and round a switchback's landing.</summary>
    private static List<RouteLine.Post> Posts() =>
        new Vector3[] { new(0f, 1f, 0f), new(6f, 1f, 0f), new(12f, 1.4f, 1f), new(12f, 1.4f, 7f), new(12f, 3.4f, 11f), new(12f, 5.4f, 15f), new(12f, 5.4f, 17f), new(16f, 5.4f, 17f), new(16f, 5.4f, 15f), new(16f, 9.4f, 7f), new(16f, 9.5f, 1f) }
            .Select((p, i) => new RouteLine.Post(p, Post, i * 2, false)).ToList();

    private static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
    private static float Level(Vector3 a, Vector3 b) => Vector2.Distance(new(a.x, a.z), new(b.x, b.z));

    [Fact]
    public void TheRopeHangsFromSideToSideOfThePosts()
    {
        List<RouteLine.Post> posts = Posts();
        for (int i = 1; i < posts.Count; i++)
        {
            var (from, to) = RouteLine.Span(posts[i - 1], posts[i])!.Value;
            Assert.Equal(RopeWrap.Round(Post, RouteLine.RopeRadius), Level(from, posts[i - 1].At), 3);
            Assert.Equal(RopeWrap.Round(Post, RouteLine.RopeRadius), Level(to, posts[i].At), 3);
            Assert.Equal((posts[i - 1].At.y, posts[i].At.y), (from.y, to.y));
        }
        Assert.Null(RouteLine.Span(posts[0], posts[0] with { At = new(0.25f, 1f, 0f) }));
        // Half way it hangs through.
        Assert.Equal(posts[0].At.y - RouteLine.Sag, RouteLine.Hanging(posts[0].At, posts[1].At, 8)[4].y, 3);
    }

    [Theory]
    [InlineData(0.1f, RopeWrap.OnPost)]
    [InlineData(0.11f, RopeWrap.OnStake)]
    [InlineData(0.095f, RopeWrap.OnPost)]
    public void TheKnotLiesCloseAboutThePostAndItsFacesLookOutward(float post, int turns)
    {
        const float rope = RouteLine.RopeRadius;
        float Out(Vector3 p) => Mathf.Sqrt(p.x * p.x + p.z * p.z);
        List<Vector3> coil = RopeWrap.Line(post, rope, turns);
        Assert.True(Out(coil[0]) < 0.2f * post && Out(coil[coil.Count - 1]) < 0.2f * post);
        // Half as many turns about a post as about a survey stake, and as many over the knot's middle as under it.
        Assert.Equal((2 * RopeWrap.OnPost, 0, 0), (RopeWrap.OnStake, RopeWrap.OnPost % 2, RopeWrap.OnStake % 2));
        Assert.Equal(-coil.Min(p => p.y), coil.Max(p => p.y), 3);
        // Drawn tight: the rope's middle runs over the wood, its corners too, by no more than half the rope, whose inner side is within even a flat side.
        Assert.InRange(RopeWrap.Round(post, rope), post, post + rope / 2f);
        Assert.True(RopeWrap.Round(post, rope) - rope < 0.84f * post);
        List<Vector3> about = coil.Skip(3).Take(coil.Count - 6).ToList();
        Assert.All(about, p => Assert.Equal(RopeWrap.Round(post, rope), Out(p), 3));
        Assert.Equal(turns * 14, about.Count - 1);
        Assert.All(coil, p => Assert.True(Mathf.Abs(p.y) + rope <= RopeWrap.Reach(rope, turns) + 0.001f));
        // On any side each turn lies on the one below.
        for (int k = 14; k < about.Count; k++) Assert.InRange(about[k].y - about[k - 14].y, 1.5f * rope, 2f * rope);
        var tube = new RopeTube();
        tube.Add(coil, rope, 8, new RopeTube.Picture(1.15f, 0.08f, 0.92f, true), snow: true);
        LooksOutward(tube);
    }

    /// <summary>The game's snow is whole where a face looks up by a half and gone below three tenths: of the rope's width seen from above less than
    /// half is white, and the side seen from beside is the dye's.</summary>
    [Fact]
    public void SnowLiesOnTheRopesTopInANarrowStrip()
    {
        const int sides = 8;
        foreach (Vector3 to in new Vector3[] { new(6f, 0f, 0f), new(0f, 0f, -6f), new(3f, 3f, 1f) })
        {
            var tube = new RopeTube();
            tube.Add(new[] { default, to }, 1f, sides, new RopeTube.Picture(1f, 0f, 1f, true), snow: true);
            Vector3 aside = Vector3.Cross(Vector3.up, to) * (1f / Mathf.Sqrt(to.x * to.x + to.z * to.z));
            float white = 0f, side = 0f;
            for (int k = 0; k < sides; k++)
                for (float t = 0.005f; t < 1f; t += 0.01f)
                {
                    Vector3 p = Vector3.Lerp(tube.Points[k], tube.Points[k + 1], t), n = Vector3.Lerp(tube.Normals[k], tube.Normals[k + 1], t);
                    if (n.y / Mathf.Sqrt(Dot(n, n)) < 0.4f) continue;
                    white += Mathf.Abs(Dot(tube.Points[k + 1] - tube.Points[k], aside)) * 0.01f;
                    side = Mathf.Max(side, Mathf.Abs(Dot(p, aside)));
                }
            Assert.InRange(white / 2f, 0.3f, 0.5f);
            Assert.InRange(side, 0.3f, 0.5f);
        }
    }

    /// <summary>The game shows a face from where its corners go round clockwise.</summary>
    private static void LooksOutward(RopeTube tube)
    {
        for (int f = 0; f < tube.Faces.Count; f += 3)
        {
            Vector3 a = tube.Points[tube.Faces[f]], b = tube.Points[tube.Faces[f + 1]], c = tube.Points[tube.Faces[f + 2]];
            Assert.True(Dot(Vector3.Cross(b - a, c - a), tube.Normals[tube.Faces[f]]) > 0f, $"face {f / 3} looks inward");
        }
    }

    [Fact]
    public void ARopeSlopingOrUprightShowsItsOutside()
    {
        foreach (Vector3 to in new Vector3[] { new(6f, 0f, 0f), new(3f, -4f, 1f), new(0f, -3f, 0f), new(0f, 3f, 0f) })
        {
            var tube = new RopeTube();
            tube.Add(Enumerable.Range(0, 9).Select(k => to * (k / 8f)).ToList(), 0.03f, 6, new RopeTube.Picture(1.15f, 0.08f, 0.92f, true));
            LooksOutward(tube);
            // Its picture repeats with its length.
            Assert.Equal(1.15f * Vector3.Distance(to, default), tube.Uv.Max(uv => uv.x), 3);
        }
    }

    /// <summary>A knot laid into a longer rope's shape stands where it would on its own, turned as the post is.</summary>
    [Fact]
    public void ARopeAddedToAnotherIsTurnedAndMoved()
    {
        var picture = new RopeTube.Picture(1f, 0f, 1f, true);
        RopeTube knot = new(), all = new();
        knot.Add(RopeWrap.Line(0.1f, RouteLine.RopeRadius, RopeWrap.OnPost), RouteLine.RopeRadius, 8, picture, snow: true);
        all.Add(new[] { default, new Vector3(6f, 0f, 0f) }, RouteLine.RopeRadius, 8, picture, snow: true);
        int before = all.Points.Count;
        var at = new Vector3(6f, 1f, -2f);
        all.Add(knot, at, 90f);
        LooksOutward(all);
        Assert.Equal((before + knot.Points.Count, all.Points.Count, all.Points.Count), (all.Points.Count, all.Normals.Count, all.Uv.Count));
        // A quarter turn about the upright takes what is ahead (z) to the right (x).
        for (int i = 0; i < knot.Points.Count; i++)
            Assert.True(Vector3.Distance(at + new Vector3(knot.Points[i].z, knot.Points[i].y, -knot.Points[i].x), all.Points[before + i]) < 1e-4f);
    }

    /// <summary>The rope from the west comes to a turn under the knot's middle, the rope on to the north-east leaves from one over it: never at one place.</summary>
    [Fact]
    public void EachRopeMeetsATurnOfItsOwn()
    {
        const float rope = RouteLine.RopeRadius, post = 0.1f;
        foreach (int turns in new[] { RopeWrap.OnPost, RopeWrap.OnStake })
        foreach (float yaw in new[] { 0f, 137.5f, 275f })
            foreach (bool leaves in new[] { false, true })
                for (int side = 0; side < 8; side++)
                {
                    float angle = side * Mathf.PI / 4f + 0.1f, x = Mathf.Cos(angle), z = Mathf.Sin(angle), turn = yaw * Mathf.PI / 180f;
                    float height = RopeWrap.HeightAt(x, z, yaw, rope, leaves);
                    Assert.InRange(leaves ? height : -height, 0f, 2f * rope);
                    // The post turned about, as the game turns it.
                    Assert.Contains(RopeWrap.Line(post, rope, turns), p => Mathf.Abs(p.y - height) < 0.01f
                        && Vector2.Distance(new(p.x * Mathf.Cos(turn) + p.z * Mathf.Sin(turn), p.z * Mathf.Cos(turn) - p.x * Mathf.Sin(turn)), new(x * RopeWrap.Round(post, rope), z * RopeWrap.Round(post, rope))) < 0.04f);
                }
        var (from, to) = RouteLine.Span(new(default, post, 0f, false, 0f, 0.1f), new(new(6f, 0f, 0f), post, 1f, false, -0.05f))!.Value;
        Assert.Equal((0.1f, -0.05f), (from.y, to.y));
    }
}
