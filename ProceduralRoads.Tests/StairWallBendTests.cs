using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Walls meeting at an angled bend (StairSupport.Bends, the corner interlock's angled case): a 4 m wide staircase turns on
/// its inside corner and fills the wedge with fillers, each walled by itself. On the bend's outer face each run's wall would stop
/// at its own piece's end, an open notch up to the wedge's width (an open vertical slot at every
/// 22.5/45/67.5 degree bend, on both faces of a free-standing black marble staircase); on the inner face a run would run on past the
/// other's face into its wall. Each run's face ends where the two face lines meet: carried on in the kit's own blocks
/// where it fell short, its cells wholly past it left out.
/// </summary>
public class StairWallBendTests
{
    /// <summary>The kit's wall blocks (the stretcher and the header).</summary>
    private static bool IsBlock(StairKit kit, StructurePiece p) => p.Prefab == kit.WallStretcher || p.Prefab == kit.WallHeader;

    /// <summary>Whether a laid wall block of the course centred at <paramref name="y"/> covers the point <paramref name="q"/>.</summary>
    private static bool Covered(StairKit kit, IEnumerable<StructurePiece> laid, Vector2 q, float y) => laid.Any(p =>
    {
        if (!IsBlock(kit, p) || Mathf.Abs(p.Position.y - y) > 0.01f) return false;
        BuriedPieces.BoundsOf(p.Prefab, out Vector3 min, out Vector3 max);
        Vector2 d = q - new Vector2(p.Position.x, p.Position.z);
        float x = Vector2.Dot(d, StairLayout.Right(p.YawDegrees)), z = Vector2.Dot(d, StairLayout.Forward(p.YawDegrees));
        return x > min.x - 0.001f && x < max.x + 0.001f && z > min.z - 0.001f && z < max.z + 0.001f;
    });

    /// <summary>Where two lines meet: a point and a heading each.</summary>
    private static Vector2 Meet(Vector2 a, float ha, Vector2 b, float hb)
    {
        Vector2 da = StairLayout.Forward(ha), db = StairLayout.Forward(hb), w = b - a;
        float ta = (w.x * db.y - w.y * db.x) / (da.x * db.y - da.y * db.x);
        return a + da * ta;
    }

    /// <summary>
    /// A 4 m flight of three rows heading north, then a bend of <paramref name="turn"/> and three rows on, over ground a few metres
    /// under each piece and level across it (black marble standing free: walled straight down under both its outer faces; stone:
    /// walled under its downhill face, the left). On every walled face, every course the wall stands in two and a half metres either
    /// side of the bend (past the wedge's fillers) is closed all the way to where the two faces meet: a point just inside the face anywhere along it is in
    /// a block of that course.
    /// </summary>
    [Theory]
    [InlineData("stone", 22.5f)]
    [InlineData("stone", -22.5f)]
    [InlineData("stone", 45f)]
    [InlineData("stone", -45f)]
    [InlineData("stone", 67.5f)]
    [InlineData("stone", -67.5f)]
    [InlineData("blackmarble", 22.5f)]
    [InlineData("blackmarble", -22.5f)]
    [InlineData("blackmarble", 45f)]
    [InlineData("blackmarble", -45f)]
    [InlineData("blackmarble", 67.5f)]
    [InlineData("blackmarble", -67.5f)]
    public void AnAngledBendsWallIsClosedOnEveryWalledFace(string kitName, float turn)
    {
        StairKit kit = kitName == "stone" ? StairKit.Stone : StairKit.BlackMarble;
        float under = kit == StairKit.Stone ? 2.5f : 5f, across = kit == StairKit.Stone ? 0.5f : 0f;
        float t = StairLayout.Wrap(turn);
        var headings = new[] { 0f, 0f, 0f, t, t, t };
        List<StairSupport.Walk> Walks(StairPlan p) => p.Pieces.Select(x => StairSupport.WalkOf(new StructurePiece
        {
            Kind = x.Kind == StairPieceKind.Stair ? StructurePieceKind.StairStep : StructurePieceKind.StairFiller,
            Prefab = x.Prefab, Position = x.Position, YawDegrees = x.YawDegrees,
        }, kit)!.Value).ToList();
        List<StairSupport.Walk> shape = Walks(StairLayout.LayFlight(new Vector2(0f, 0f), 20f, headings, kit, (x, z) => 0f, width: 4f));
        Func<float, float, float> ground = kit.Cornices ? (x, z) => 14f : (x, z) =>
        {
            var q = new Vector2(x, z);
            StairSupport.Walk near = shape.OrderBy(o => Vector2.Distance(q, o.At(o.Depth / 2f, 0f))).First();
            return near.Underside - under + across * Vector2.Dot(q - near.At(near.Depth / 2f, 0f), near.Right);
        };
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 20f, headings, kit, ground, width: 4f);
        StairRun run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(plan.End.x, plan.End.z), 4f, plan, kit);
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> laid = StairSupport.Lay(kit, run.Pieces, ground, (x, z) => ground(x, z), shortfall, width: 4f);
        Assert.True(shortfall.Falling.Count == 0 && shortfall.Unheld.Count == 0, $"falling {shortfall.Falling.Count}, unheld {shortfall.Unheld.Count}");
        StoneArchTurnTests.AssertNoSupportStandsInAWalkedPiece(kit, run.Pieces.Concat(laid).ToList());

        // The two faces of the first row's lanes and of the last row's, each side.
        List<StairSupport.Walk> walks = run.Pieces.Where(p => p.Kind == StructurePieceKind.StairStep).Select(p => StairSupport.WalkOf(p, kit)!.Value).ToList();
        List<StairSupport.Walk> first = walks.Where(w => Mathf.Abs(StairLayout.Wrap(w.Heading - 0f + 180f) - 180f) < 0.1f).ToList();
        List<StairSupport.Walk> last = walks.Where(w => Mathf.Abs(StairLayout.Wrap(w.Heading - t + 180f) - 180f) < 0.1f).ToList();
        Vector2 Edge(List<StairSupport.Walk> row, int side)
        {
            StairSupport.Walk w = side > 0 ? row.OrderByDescending(o => Vector2.Dot(o.Back, o.Right)).First() : row.OrderBy(o => Vector2.Dot(o.Back, o.Right)).First();
            return w.At(0f, side * w.Across / 2f);
        }
        var faces = new List<int>();
        if (kit.Cornices) faces.AddRange(new[] { -1, 1 });
        else faces.Add(-StairSupport.Choose(kit, first[0], ground).Side);
        List<float> courses = laid.Where(p => IsBlock(kit, p)).Select(p => p.Position.y).Distinct().ToList();

        foreach (int side in faces)
        {
            Vector2 x = Meet(Edge(first, side), 0f, Edge(last, side), t);
            Vector2 inA = StairLayout.Right(0f) * -side * 0.05f, inB = StairLayout.Right(t) * -side * 0.05f;
            Vector2 OnA(float s) => x - StairLayout.Forward(0f) * s + inA;
            Vector2 OnB(float s) => x + StairLayout.Forward(t) * s + inB;
            int closed = 0;
            foreach (float y in courses)
            {
                if (!Covered(kit, laid, OnA(2.5f), y) || !Covered(kit, laid, OnB(2.5f), y)) continue;
                for (float s = 0.05f; s < 2.5f; s += 0.1f)
                {
                    Assert.True(Covered(kit, laid, OnA(s), y), $"{kitName} turn {turn} face {side}: open {s:0.00} m before the bend on the course at {y}, point {OnA(s)}");
                    Assert.True(Covered(kit, laid, OnB(s), y), $"{kitName} turn {turn} face {side}: open {s:0.00} m after the bend on the course at {y}, point {OnB(s)}");
                }
                closed++;
            }
            Assert.True(closed > 0, $"{kitName} turn {turn} face {side}: no course walled on both sides of the bend (met at {x}; per course, A: 5.5 m before it to it, B: from it to 5.5 m after; capital: in a block) " + string.Join(" | ", courses.Select(y => $"{y}: " + string.Concat(Enumerable.Range(0, 12).Select(k => Covered(kit, laid, OnA(5.5f - 0.5f * k), y) ? "A" : "a")) + " " + string.Concat(Enumerable.Range(0, 12).Select(k => Covered(kit, laid, OnB(0.5f * k), y) ? "B" : "b")))));
        }
    }
    /// <summary>
    /// A 4 m wide black marble staircase as generated (Fixtures/stair-walls-wide-bends.txt): its walking pieces, the natural
    /// ground it was searched on and the finished ground it stands on, each a whole-metre grid read between its points.
    /// </summary>
    internal static (List<StructurePiece> walking, Func<float, float, float> natural, Func<int, int, float> finished) WideBendsStaircase() =>
        Staircase("stair-walls-wide-bends.txt");

    /// <summary>A generated staircase from a fixture in <see cref="WideBendsStaircase"/>'s format: its P lines, then its N and F grids.</summary>
    internal static (List<StructurePiece> walking, Func<float, float, float> natural, Func<int, int, float> finished) Staircase(string fixture)
    {
        var walking = new List<StructurePiece>();
        var grids = new Dictionary<string, (int x0, int z0, float[,] h)>();
        string[] lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture));
        // The capture writes NaN as "nan": .NET Framework parses only "NaN" (net10 any case), so it is read here, on both.
        static float F(string v) => string.Equals(v, "nan", StringComparison.OrdinalIgnoreCase) ? float.NaN : float.Parse(v, CultureInfo.InvariantCulture);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.StartsWith("#", StringComparison.Ordinal) || line.Length == 0) continue;
            if (line.StartsWith("P,", StringComparison.Ordinal))
            {
                string[] f = line.Split(',');
                walking.Add(new StructurePiece
                {
                    Kind = (StructurePieceKind)Enum.Parse(typeof(StructurePieceKind), f[1]), Prefab = f[2], Position = new Vector3(F(f[3]), F(f[4]), F(f[5])), YawDegrees = F(f[6]),
                });
                continue;
            }
            string[] head = line.Split(' ');
            int x0 = int.Parse(head[1], CultureInfo.InvariantCulture), z0 = int.Parse(head[2], CultureInfo.InvariantCulture);
            int nx = int.Parse(head[3], CultureInfo.InvariantCulture), nz = int.Parse(head[4], CultureInfo.InvariantCulture);
            var h = new float[nx, nz];
            for (int k = 0; k < nz; k++)
            {
                string[] row = lines[++i].Split(' ');
                for (int j = 0; j < nx; j++) h[j, k] = F(row[j]);
            }
            grids[head[0]] = (x0, z0, h);
        }
        float At((int x0, int z0, float[,] h) g, int x, int z)
        {
            int i = x - g.x0, k = z - g.z0;
            return i >= 0 && k >= 0 && i < g.h.GetLength(0) && k < g.h.GetLength(1) ? g.h[i, k] : float.NaN;
        }
        var n = grids["N"];
        var fin = grids["F"];
        Func<float, float, float> natural = (x, z) =>
        {
            int i = Mathf.FloorToInt(x), k = Mathf.FloorToInt(z);
            float fx = x - i, fz = z - k;
            return (At(n, i, k) * (1 - fx) + At(n, i + 1, k) * fx) * (1 - fz) + (At(n, i, k + 1) * (1 - fx) + At(n, i + 1, k + 1) * fx) * fz;
        };
        return (walking, natural, (x, z) => At(fin, x, z));
    }

    /// <summary>
    /// The bends of a generated 4 m black marble staircase (the staircase from (-8952,2576) to (-8968,2584), read offline),
    /// each face closed on every course walled two and a half metres either side of where its faces meet:
    /// a free-standing row's wall turning onto a wide row's inside lane (the lane resting on its outside lane's columns, laid as
    /// another kind of wall: the bend was never met and stood open over a metre on four courses), and a bend's inner face, where
    /// a run's cells past the meeting point were left out though the other run's wall did not cover them (a slot opened on four
    /// courses that the walls before had closed).
    /// </summary>
    [Theory]
    [InlineData(292.5f, 85.44f, 247.5f, 86.44f, 1, 0f)]
    [InlineData(135f, 79.44f, 180f, 80.44f, 1, 4f)]
    public void AGeneratedWideStaircasesBendIsClosedWhereItsWallsOfAnyKindMeet(float ha, float ua, float hb, float ub, int side, float drop)
    {
        StairKit kit = StairKit.BlackMarble;
        var (walking, natural0, finished0) = WideBendsStaircase();
        Func<float, float, float> natural = drop > 0f ? (x, z) => natural0(x, z) - drop : natural0;
        Func<int, int, float> finished = drop > 0f ? (x, z) => finished0(x, z) - drop : finished0;
        List<StructurePiece> laid = StairSupport.Lay(kit, walking, natural, finished, new StairSupport.Shortfall(), width: 4f);
        List<StairSupport.Walk> walks = walking.Where(p => p.Kind == StructurePieceKind.StairStep).Select(p => StairSupport.WalkOf(p, kit)!.Value).ToList();
        List<StairSupport.Walk> Row(float h, float u) => walks.Where(w => Mathf.Abs(StairLayout.Wrap(w.Heading - h + 180f) - 180f) < 0.1f && Mathf.Abs(w.Underside - u) < 0.05f).ToList();
        Vector2 Edge(List<StairSupport.Walk> row)
        {
            StairSupport.Walk w = side > 0 ? row.OrderByDescending(o => Vector2.Dot(o.Back, o.Right)).First() : row.OrderBy(o => Vector2.Dot(o.Back, o.Right)).First();
            return w.At(0f, side * w.Across / 2f);
        }
        List<StairSupport.Walk> a = Row(ha, ua), b = Row(hb, ub);
        Assert.True(a.Count >= 2 && b.Count >= 2, $"rows {a.Count} {b.Count}");
        Vector2 x = Meet(Edge(a), ha, Edge(b), hb);
        Vector2 OnA(float s) => x - StairLayout.Forward(ha) * s - StairLayout.Right(ha) * side * 0.05f;
        Vector2 OnB(float s) => x + StairLayout.Forward(hb) * s - StairLayout.Right(hb) * side * 0.05f;
        int closed = 0;
        foreach (float y in laid.Where(p => IsBlock(kit, p)).Select(p => p.Position.y).Distinct())
        {
            if (!Covered(kit, laid, OnA(2.5f), y) || !Covered(kit, laid, OnB(2.5f), y)) continue;
            for (float s = 0.05f; s < 2.5f; s += 0.1f)
            {
                Assert.True(Covered(kit, laid, OnA(s), y), $"open {s:0.00} m before the bend at {x} on the course at {y}");
                Assert.True(Covered(kit, laid, OnB(s), y), $"open {s:0.00} m after the bend at {x} on the course at {y}");
            }
            closed++;
        }
        Assert.True(closed >= 3, $"{closed} courses walled both sides of the bend at {x}");
    }
}
