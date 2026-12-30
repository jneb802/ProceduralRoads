using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>The line a walker takes over a planned staircase goes the short way over its landings: it never crosses itself, turns back or leaves the pieces.</summary>
public class StairWalkLineTests
{
    /// <summary>A staircase that climbs round bends and once back on itself, where the next flight sets off beside the last one, turned from it.</summary>
    private static StairPlan RoundBends()
    {
        var plan = new StairPlan { Width = StairWidth.TwoStairsMetres };
        foreach (string line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "stair-line-round-bends.txt")).Where(l => !l.StartsWith("#")))
        {
            string[] f = line.Split(' ');
            float At(int i) => float.Parse(f[i], CultureInfo.InvariantCulture);
            plan.Pieces.Add(new StairPiece { Kind = (StairPieceKind)Enum.Parse(typeof(StairPieceKind), f[0]), Prefab = f[1], Position = new Vector3(At(2), At(3), At(4)), YawDegrees = At(5) });
        }
        return plan;
    }

    private static StairPlan Plan(string ground)
    {
        const float width = StairWidth.TwoStairsMetres;
        return ground switch
        {
            "bends" => RoundBends(),
            "shaft" => StairLayout.Build(new Vector2(-width / 2f, 16f), new Vector2(width / 2f, 16f), StairOneDirectionTests.Shaft, width: width, kit: StairKit.BlackMarble, sunkFoot: false, topLandings: 0),
            _ => StairLayoutTests.Face.Value.plan,
        };
    }

    private static List<Vector3> Line(StairPlan plan)
    {
        StairPiece first = plan.Pieces.First(p => p.Kind == StairPieceKind.Stair && !p.Sunk), last = plan.Pieces.Last(p => p.Kind == StairPieceKind.Stair);
        static Vector3 In(StairPiece p) { Vector2 f = StairLayout.Forward(StairLayout.Wrap(p.YawDegrees + 180f)); return new Vector3(f.x, 0f, f.y); }
        return StairWalkLine.Of(plan, first.Position - In(first), last.Position + In(last) + Vector3.up);
    }

    private static bool Cross(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        static float Side(Vector3 p, Vector3 q, Vector3 r) => (q.x - p.x) * (r.z - p.z) - (q.z - p.z) * (r.x - p.x);
        return Side(a, b, c) * Side(a, b, d) < 0f && Side(c, d, a) * Side(c, d, b) < 0f;
    }

    [Theory]
    [InlineData("bends")]
    [InlineData("shaft")]
    [InlineData("face")]
    public void TheLineNeverCrossesItselfTurnsBackOrLeavesThePieces(string ground)
    {
        StairPlan plan = Plan(ground);
        List<Vector3> line = Line(plan);
        Assert.True(line.Count >= 6);
        var walked = plan.Pieces.Where(p => p.Walked).ToList();
        for (int i = 1; i < line.Count; i++)
        {
            for (int j = i + 2; j < line.Count; j++)
                Assert.False(Cross(line[i - 1], line[i], line[j - 1], line[j]) && Mathf.Abs(line[i].y - line[j - 1].y) < 2f, $"{line[i - 1]} to {line[i]} crosses {line[j - 1]} to {line[j]}");
            if (i + 1 < line.Count)
            {
                Vector2 before = new(line[i].x - line[i - 1].x, line[i].z - line[i - 1].z), after = new(line[i + 1].x - line[i].x, line[i + 1].z - line[i].z);
                Assert.True(Vector2.Dot(before.normalized, after.normalized) > -0.5f, $"turns back at {line[i]}");
            }
            for (float t = 0f; t <= 1f; t += 0.125f)
            {
                Vector3 p = Vector3.Lerp(line[i - 1], line[i], t);
                Assert.True(walked.Exists(w => Vector2.Distance(new(w.Position.x, w.Position.z), new(p.x, p.z)) < 1.6f && Mathf.Abs(RoadStairRuns.Surface(StairRun.LaidPiece(w)) - p.y) < 1.1f), $"{p} is over no piece");
            }
        }
    }

    /// <summary>Over the landing where the way goes back on itself: a step out, across, and up the next flight.</summary>
    [Fact]
    public void OverALandingItTakesTheShortWay()
    {
        List<Vector3> line = Line(RoundBends());
        int top = line.FindIndex(p => Vector2.Distance(new(p.x, p.z), new(-3096.79f, -2367.58f)) < 0.1f), foot = line.FindIndex(p => Vector2.Distance(new(p.x, p.z), new(-3097.56f, -2371.43f)) < 0.1f);
        Assert.True(top >= 0);
        Assert.Equal(top + 3, foot);
        float way = 0f;
        for (int i = top; i < foot; i++) way += Vector3.Distance(line[i], line[i + 1]);
        Assert.InRange(way, 3.9f, 7.5f);
    }

    /// <summary>A row that has not all its lanes is one of its flight: the way goes on up the flight's middle.</summary>
    [Theory]
    [InlineData("bends")]
    [InlineData("shaft")]
    [InlineData("face")]
    public void ALaneThatIsMissingDoesNotSendItAside(string ground)
    {
        StairPlan plan = Plan(ground);
        List<Vector3> whole = Line(plan);
        var walked = plan.Pieces.Where(p => p.Walked).ToList();
        List<List<int>> rows = StairLayout.LaneRows(walked, plan.Width).rows.Where(r => walked[r[0]].Kind == StairPieceKind.Stair).ToList();
        int tried = 0;
        foreach (List<int> row in rows)
        {
            // One with a row of its flight before and after it: a flight's end is where its last row is.
            Vector3 at = walked[row[0]].Position;
            if (rows.Count(r => r != row && Mathf.Abs(StairLayout.Wrap(walked[r[0]].YawDegrees - walked[row[0]].YawDegrees)) < 1f && Vector3.Distance(walked[r[0]].Position, at) < 2.4f) != 2) continue;
            tried++;
            foreach (int lane in row)
            {
                var without = new StairPlan { Width = plan.Width };
                without.Pieces.AddRange(plan.Pieces.Where(p => p.Kind != StairPieceKind.Stair || p.Position != walked[lane].Position));
                List<Vector3> line = StairWalkLine.Of(without, whole[0], whole[whole.Count - 1]);
                Assert.Equal(whole.Count, line.Count);
                Assert.All(whole.Zip(line, Vector3.Distance), off => Assert.InRange(off, 0f, 0.05f));
            }
        }
        Assert.True(tried > 0);
    }

    /// <summary>Two flights abreast that climb the same way: up the middle of one, down the middle of the other, never up one lane and down the next.</summary>
    [Fact]
    public void OfTwoFlightsAbreastEachIsWalkedInItsOwnMiddle()
    {
        var plan = new StairPlan { Width = StairWidth.TwoStairsMetres };
        for (int row = 0; row < 4; row++)
            for (int lane = 0; lane < 4; lane++)
                plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(-3f + 2f * lane, 40f + row, 2f * row), YawDegrees = 180f });
        List<Vector3> line = StairWalkLine.Of(plan, new Vector3(-2f, 40f, -4f), new Vector3(2f, 40f, -4f));
        Assert.All(line, p => Assert.Equal(2f, Mathf.Abs(p.x), 2));
        Assert.Equal(6, line.Count);
    }
}
