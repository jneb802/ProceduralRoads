using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// Stone's corbel cap (StairSupport.ArchCourses) read from the game's support rule: the kit's own chain (a block under the
/// piece, an arch under it, each course 2 m out and 1 m down, StairSupport.Lay) laid against a slope that only the deepest
/// course's arch reaches, then the whole read with SupportGraph (StairSupport.Holding), course count by course count.
/// </summary>
[Collection("StairExplore")]
public class StoneCourseCapTests
{
    private readonly ITestOutputHelper _out;
    public StoneCourseCapTests(ITestOutputHelper output) => _out = output;

    private static readonly StairKit Stone = StairKit.Stone;

    /// <summary>The walking piece: an ordinary stair (2 x 2), or a turn's wedge filler (stone_floor_2x2, stone_wall_2x1,
    /// stone_wall_1x1), its underside 30 m up, turned <paramref name="yaw"/>.</summary>
    private static StructurePiece Walking(string prefab, float yaw) => prefab == Stone.Stair
        ? new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = prefab, Position = new Vector3(0f, 30f, 1f), YawDegrees = yaw }
        : new StructurePiece { Kind = StructurePieceKind.StairFiller, Prefab = prefab, Position = new Vector3(0f, 30f + 1f - Stone.FloorTop, 0f), YawDegrees = yaw };

    /// <summary><paramref name="courses"/> courses of <paramref name="piece"/>'s chain, laid against a cliff on its left
    /// (or a 1:1 slope rising to it, <paramref name="slope"/>) that only the last course reaches: its arch's tall end wholly
    /// in the face, 2 m further out than the course before's. Every laid piece's support as it settles; Lay has already left
    /// out the supports that fall (StairSupport.HoldUp).</summary>
    private static (StairSupport.Choice choice, List<ViaductSupport.Held> held) Chain(StructurePiece piece, int courses, bool slope)
    {
        StairSupport.Walk w = StairSupport.WalkOf(piece, Stone)!.Value;
        Vector2 centre = w.At(w.Depth / 2f, 0f);
        float shift = (StairLayout.PieceRun - w.Across) / 2f;
        float reach = shift + StairLayout.PieceRun / 2f + 2f * (courses - 1) - 0.1f, top = w.Underside - courses;
        float Out(float x, float z) => -Vector2.Dot(new Vector2(x, z) - centre, w.Right) - reach;
        Func<float, float, float> ground = slope
            ? (x, z) => Out(x, z) < 0f ? Mathf.Max(10f, top + Out(x, z)) : top + 50f
            : (x, z) => Out(x, z) < 0f ? 10f : top + 50f;
        StairSupport.Choice c = StairSupport.Choose(Stone, w, ground);
        var walking = new List<StructurePiece> { piece };
        List<StructurePiece> laid = StairSupport.Lay(Stone, walking, ground, (x, z) => ground(x, z));
        return (c, StairSupport.Holding(walking.Concat(laid).ToList(), (x, z) => ground(x, z)));
    }

    /// <summary>
    /// The chain holds a walking piece on <see cref="StairSupport.StoneCourses"/> (4) courses, and no more, by the game's
    /// rule; a turn's wedge filler (any of stone's three, at any turn) no worse than a stair. Where it runs out: each course
    /// hands its support sideways, from the block beside the arch's tall end into the arch (level contact, stone losing 1.0 a
    /// metre: 0.55 kept), then up into the block on the arch (0.87): 0.47 a course. The deepest course stands on the slope
    /// (1000); four leave the walking piece at 121, 1.21 times stone's least (the margin 1.2); a fifth leaves the top arch at
    /// 78: the top course breaks and the piece falls. The 2 m step out is not the cost: the level hand-off is.
    /// </summary>
    [Theory]
    [InlineData("stone_stair", 180f, false)]
    [InlineData("stone_stair", 180f, true)]
    [InlineData("stone_stair", 225f, false)]
    [InlineData("stone_floor_2x2", 180f, false)]
    [InlineData("stone_floor_2x2", 202.5f, false)]
    [InlineData("stone_wall_2x1", 180f, false)]
    [InlineData("stone_wall_2x1", 225f, true)]
    [InlineData("stone_wall_1x1", 180f, false)]
    [InlineData("stone_wall_1x1", 247.5f, false)]
    public void TheKitsArchAndBlockChainHoldsAPieceOnFourCoursesAndFallsOnFive(string prefab, float yaw, bool slope)
    {
        StairSupport.ForArchCourses = 12;
        try
        {
            for (int n = 1; n <= StairSupport.StoneCourses + 1; n++)
            {
                var (c, held) = Chain(Walking(prefab, yaw), n, slope);
                ViaductSupport.Held walk = held.First(h => h.Piece.Kind != StructurePieceKind.StairSupport);
                _out.WriteLine($"{prefab} yaw {yaw} slope {slope}: {n} courses chose {c.Style}/{c.Courses}, laid {held.Count - 1}, piece {walk.Support:F0} ({walk.Share:F2})");
                Assert.False(c.Refused);
                if (n == 1) continue; // walled or one arch on the slope
                Assert.Equal(n, c.Courses);
                if (n <= StairSupport.StoneCourses)
                    Assert.True(walk.Share >= DvergrViaduct.HoldMargin, $"{n} courses: the piece at {walk.Share:F2} of stone's least");
                else
                    Assert.True(walk.Support < walk.Min, $"{n} courses: the piece held at {walk.Support:F0}");
            }
        }
        finally { StairSupport.ForArchCourses = null; }
    }

    [Fact]
    public void TheCapIsStoneCourses()
    {
        Assert.Equal(StairSupport.StoneCourses, StairSupport.ArchCourses);
        Assert.Equal(4.5f, StairSupport.WallHeight);
    }

    /// <summary>
    /// A 4 m stone row is held lane by lane, as Lay holds it. As at a 4 m row at 315 degrees after a
    /// turn (6238,-1202) on a test world: held as one walk across both lanes on four courses while the kit lays each 2 m lane
    /// by itself, one lane's corbels would meet no slope: a walking stair left unheld. The same here, on uneven ground (the row's
    /// corbel line in the slope, its left lane's 2 m further on not): the row is refused when any lane is.
    /// </summary>
    [Fact]
    public void AWideStoneRowIsRefusedWhereAnyOfItsLanesIs()
    {
        Func<float, float, float> ground = (x, z) => 20f - 0.06212902f * x - 0.58205605f * z + 2.7932878f * Mathf.Sin(0.5575277f * x + 3.2436767f)
            + 2.6901438f * Mathf.Sin(0.5152249f * z * 1.7f + 0.5575277f * x * 2.3f);
        var row = new StairSupport.Walk(new Vector2(0f, 0f), 315f, 2f, 4f, 26.989372f, true, 0f);
        // Held as one walk across both lanes, the row would stand on four arch courses; its left lane is not held.
        Assert.True(StairSupport.Choose(Stone, StairSupport.Lane(row, 0, 2), ground).Refused);
        Assert.False(StairSupport.Choose(Stone, StairSupport.Lane(row, 1, 2), ground).Refused);
        Assert.True(StairSupport.Choose(Stone, row, ground).Refused);
    }

    /// <summary>The search's refusal-only verdict on stone (StairSupport.StoneHolds) is Choose's, on uneven
    /// ground, any heading, a stair or a floor, one lane or a 4 m row.</summary>
    [Fact]
    public void StoneHoldsIsChoosesVerdict()
    {
        var rnd = new System.Random(7);
        int held = 0, refused = 0;
        for (int t = 0; t < 20000; t++)
        {
            float ax = (float)rnd.NextDouble() * 0.6f, az = (float)rnd.NextDouble() * 0.6f, s1 = (float)rnd.NextDouble() * 6f, s2 = (float)rnd.NextDouble() * 3f;
            float ph = (float)rnd.NextDouble() * 6f, gx = (float)rnd.NextDouble() * 3f - 1.5f, gz = (float)rnd.NextDouble() * 2f - 1f;
            Func<float, float, float> ground = (x, z) => 20f + gx * x + gz * z + s1 * Mathf.Sin(ax * x + ph) + s2 * Mathf.Sin(az * z * 1.7f + ax * x * 2.3f);
            var w = new StairSupport.Walk(new Vector2(0f, 0f), 22.5f * rnd.Next(16), 2f, rnd.Next(2) == 0 ? 2f : 4f,
                20f + (float)rnd.NextDouble() * 16f, rnd.Next(2) == 0, 0f);
            bool choose = !StairSupport.Choose(Stone, w, ground).Refused;
            Assert.Equal(choose, StairSupport.StoneHolds(w, ground));
            if (choose) held++; else refused++;
        }
        Assert.True(held > 1000 && refused > 1000, $"held {held}, refused {refused}");
    }

}
