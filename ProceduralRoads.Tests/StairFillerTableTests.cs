using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The wedge-filler table (StairFiller.Table.cs) is the ONLY owner of a wedge's fillers; the exact search that
/// wrote it (StairFillerSolver, this project only) is its generator and its proof. Three things are pinned: every row is a fresh
/// solve to the bit; every wedge the shipped kits can be asked is in the table (a new kit, width or turn fails here until the
/// table is regenerated); and nothing else is in it.
/// To regenerate: set STAIRFILLER_TABLE_OUT to a file path and run the test <see cref="WriteTheTable"/>, then replace
/// ProceduralRoads/Src/Roads/StairFiller.Table.cs with that file.
/// </summary>
public class StairFillerTableTests
{
    /// <summary>The widths a wedge is asked at: a staircase two stairs wide (StairWidth.TwoStairs), the release's only.</summary>
    internal static readonly float[] Widths = { StairWidth.TwoStairs.Metres };

    internal static FillerKind[] KindsOf(string kit) => StairKit.Named(kit)!.Fillers;

    /// <summary>Every key the table must hold: the shipped kits with fillers (StairKit.All, the roads' own staircases, and StairKit.Wooden,
    /// the wooden bridges' end flights), the widths, off a floor or not, whole corner or not,
    /// each turn of 1 to <see cref="StairLayout.MaxJoinTurnSteps"/> steps either way (a stair's turn, and a join's or a last floor row's), each heading of the hammer's grid within a
    /// quarter turn. In the order the file is written.</summary>
    internal static IEnumerable<(string kit, float within, int turn, float width, bool floor, bool whole)> Reachable()
    {
        int headings = Mathf.RoundToInt(90f / StairLayout.HeadingStep);
        foreach (StairKit kit in StairKit.All.Concat(StairKit.Wooden))
            foreach (float width in Widths)
                foreach (bool floor in new[] { false, true })
                    foreach (bool whole in new[] { false, true })
                        foreach (int turn in Enumerable.Range(-StairLayout.MaxJoinTurnSteps, 2 * StairLayout.MaxJoinTurnSteps + 1).Where(t => t != 0))
                            for (int h = 0; h < headings; h++)
                                yield return (kit.Name, h * StairLayout.HeadingStep, turn, width, floor, whole);
    }

    [Fact]
    public void TheTableHoldsEveryReachableWedgeAndNothingElse()
    {
        var table = StairFiller.TableForTests.Select(e => (e.kit, e.within, e.turn, e.width, e.floor, e.whole)).ToList();
        var reachable = Reachable().ToList();
        Assert.Equal(table.Count, table.Distinct().Count());
        Assert.Empty(reachable.Except(table));
        Assert.Empty(table.Except(reachable));
    }

    /// <summary>Asked the way the search asks (every heading of the grid, a shipped kit's filler set, the default one with none), no
    /// reachable wedge is a defect.</summary>
    [Fact]
    public void EveryReachableWedgeIsAnsweredAtEveryHeading()
    {
        int steps = Mathf.RoundToInt(360f / StairLayout.HeadingStep);
        foreach (var (kit, within, turn, width, floor, whole) in Reachable())
            for (int quarter = 0; quarter < 4; quarter++)
            {
                float heading = within + 90f * quarter;
                FillerPiece[] around = StairFiller.Around(heading, turn, width, floor, KindsOf(kit), whole);
                Assert.NotEmpty(around);
            }
        Assert.Equal(steps, 4 * Mathf.RoundToInt(90f / StairLayout.HeadingStep));
        Assert.Same(StairFiller.Around(45f, 2, Widths[0], false, null), StairFiller.Around(45f, 2, Widths[0], false, StairKit.Stone.Fillers));
    }

    /// <summary>A wedge no kit's table holds (a width, a turn, a filler set that is no shipped kit's) is refused, never solved on the
    /// way.</summary>
    [Fact]
    public void AWedgeTheTableDoesNotHoldIsRefused()
    {
        Assert.Throws<InvalidOperationException>(() => StairFiller.Around(0f, StairLayout.MaxJoinTurnSteps + 1, Widths[0], false, StairKit.Stone.Fillers));
        Assert.Throws<InvalidOperationException>(() => StairFiller.Around(0f, 1, 3f, false, StairKit.Stone.Fillers));
        Assert.Throws<InvalidOperationException>(() => StairFiller.Around(0f, 1, Widths[0], false, new[] { new FillerKind("stone_wall_1x1", 1f, 1f) }));
    }

    /// <summary>Every row of the table is a fresh solve of its wedge, bit for bit (a 4 m 67.5 degree wedge takes a second or two to
    /// solve: the rows are solved side by side). The whole re-solve runs only when what the solve reads changed:
    /// <see cref="SolveInputs"/> hashed (<see cref="SolveInputsHash"/>) against the hash recorded in
    /// ProceduralRoads.Tests/StairFillerTable.solved at the last whole re-solve. The same: the table's first-turn rows at the
    /// grid's own heading are still re-solved every run. Changed: every row is re-solved, and once they all match the test asks
    /// for the new hash to be recorded (so the next run is quick again). A part of the solve's reading not found where
    /// <see cref="SolveInputs"/> says fails it until the list is updated.</summary>
    [Fact]
    public void EveryRowIsAFreshSolve()
    {
        string? missing = null;
        string hash = SolveInputsHash(ref missing);
        Assert.True(missing == null, $"StairFillerTableTests.SolveInputs: {missing} not found; update the list of what the solve reads");
        string stampFile = System.IO.Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads.Tests", "StairFillerTable.solved");
        string recorded = System.IO.File.Exists(stampFile) ? System.IO.File.ReadAllText(stampFile).Trim() : "";
        bool whole = recorded != hash;
        var rows = StairFiller.TableForTests.Where(e => whole || (Math.Abs(e.turn) == 1 && e.within == 0f)).ToList();
        Assert.NotEmpty(rows);
        var wrong = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.ForEach(rows, e =>
        {
            FillerPiece[] solved = Solve(e.kit, e.within, e.turn, e.width, e.floor, e.whole);
            bool same = solved.Length == e.pieces.Length;
            for (int i = 0; same && i < solved.Length; i++)
                same = solved[i].Prefab == e.pieces[i].Prefab
                    && FloatBits.ToInt(solved[i].Back.x) == FloatBits.ToInt(e.pieces[i].Back.x)
                    && FloatBits.ToInt(solved[i].Back.y) == FloatBits.ToInt(e.pieces[i].Back.y)
                    && FloatBits.ToInt(solved[i].Heading) == FloatBits.ToInt(e.pieces[i].Heading)
                    && FloatBits.ToInt(solved[i].Across) == FloatBits.ToInt(e.pieces[i].Across)
                    && FloatBits.ToInt(solved[i].Depth) == FloatBits.ToInt(e.pieces[i].Depth);
            if (!same) wrong.Add($"{e.kit} {e.within} {e.turn} {e.width} floor={e.floor} whole={e.whole}");
        });
        Assert.Empty(wrong);
        Assert.False(whole, $"Every row is a fresh solve of what the solve reads now: record {hash} as the one line of {stampFile}");
    }

    /// <summary>What the solve reads (StairFillerSolver.Solve through <see cref="Solve"/>, the keys from <see cref="Reachable"/>):
    /// whole files, or one declaration of a larger file (from the line declaring it to the end of its statement or block). Mathf
    /// and Vector2 are Unity's.</summary>
    private static readonly (string file, string? declares)[] SolveInputs =
    {
        ("ProceduralRoads.Tests/StairFillerSolver.cs", null),
        ("ProceduralRoads.Tests/StairFillerTableTests.cs", null),
        ("ProceduralRoads/Src/Roads/StairFiller.cs", null),
        ("ProceduralRoads/Src/Roads/StairFiller.Table.cs", null),
        ("ProceduralRoads/Src/Roads/StairKit.cs", null),
        ("ProceduralRoads/Src/Roads/StairWidth.cs", null),
        ("ProceduralRoads/Src/Utils/FloatBits.cs", null),
        ("ProceduralRoads/Src/Roads/StairLayout.cs", "const float PieceRun"),
        ("ProceduralRoads/Src/Roads/StairLayout.cs", "const float HeadingStep"),
        ("ProceduralRoads/Src/Roads/StairLayout.cs", "const int MaxJoinTurnSteps"),
        ("ProceduralRoads/Src/Roads/StairLayout.cs", "static Vector2 Forward(float headingDegrees)"),
        ("ProceduralRoads/Src/Roads/StairLayout.cs", "static Vector2 Right(float headingDegrees)"),
        ("ProceduralRoads/Src/Roads/StairLayout.cs", "static Vector2 ForwardRead(float headingDegrees)"),
        ("ProceduralRoads/Src/Roads/StairLayout.cs", "static Vector2 RightRead(float headingDegrees)"),
        ("ProceduralRoads/Src/Roads/StairLayout.cs", "static float Wrap(float degrees)"),
        ("ProceduralRoads/Src/Roads/StairLayout.cs", "class HeadingTable"),
        ("ProceduralRoads/Src/Roads/StairLayout.Tops.cs", "static int Lanes(float width)"),
        ("ProceduralRoads/Src/Roads/StairLayout.Tops.cs", "static bool IsRow(float width)"),
        ("ProceduralRoads/Src/Roads/BridgeLayout.cs", "const float PlaceableHeadingStep"),
    };

    /// <summary>The SHA-256 of <see cref="SolveInputs"/>' text (line ends ignored); <paramref name="missing"/> names the first part
    /// not found.</summary>
    internal static string SolveInputsHash(ref string? missing)
    {
        var text = new StringBuilder();
        foreach (var (file, declares) in SolveInputs)
        {
            string path = System.IO.Path.Combine(OwnersDocTests.RepoRoot(), file);
            if (!System.IO.File.Exists(path)) { missing ??= file; continue; }
            string[] lines = System.IO.File.ReadAllText(path).Replace("\r", "").Split('\n');
            text.Append(file).Append('\n');
            if (declares == null) { text.Append(string.Join("\n", lines)).Append('\n'); continue; }
            int at = Array.FindIndex(lines, l => l.Contains(declares) && !l.TrimStart().StartsWith("//"));
            if (at < 0) { missing ??= $"{file}: {declares}"; continue; }
            int depth = 0;
            bool opened = false;
            for (int i = at; i < lines.Length; i++)
            {
                text.Append(lines[i]).Append('\n');
                foreach (char c in lines[i]) { if (c == '{') { depth++; opened = true; } else if (c == '}') depth--; }
                if (opened ? depth <= 0 : depth == 0 && lines[i].TrimEnd().EndsWith(";")) break;
            }
        }
        using var sha = System.Security.Cryptography.SHA256.Create();
        return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToString())).Select(b => b.ToString("x2")));
    }

    private static FillerPiece[] Solve(string kit, float within, int turn, float width, bool floor, bool whole) =>
        StairFillerSolver.Solve(new Vector2(0f, 0f), within, turn, width, floor, KindsOf(kit), whole).ToArray();

    /// <summary>The generator: with STAIRFILLER_TABLE_OUT set to a path, writes StairFiller.Table.cs there from the exact search
    /// (every float as it came out). Without it the test does nothing.</summary>
    [Fact]
    public void WriteTheTable()
    {
        if (Environment.GetEnvironmentVariable("STAIRFILLER_TABLE_OUT") is not { Length: > 0 } path) return;
        var keys = Reachable().ToList();
        var solved = new FillerPiece[keys.Count][];
        Parallel.For(0, keys.Count, i => solved[i] = Solve(keys[i].kit, keys[i].within, keys[i].turn, keys[i].width, keys[i].floor, keys[i].whole));
        var sb = new StringBuilder();
        sb.Append("// Written by StairFillerTableTests.WriteTheTable from StairFillerSolver (the exact search); do not edit by hand.\r\n");
        sb.Append("using UnityEngine;\r\n\r\nnamespace ProceduralRoads;\r\n\r\npublic static partial class StairFiller\r\n{\r\n");
        sb.Append("    private static readonly (string kit, float within, int turn, float width, bool floor, bool whole, FillerPiece[] pieces)[] Table =\r\n    {\r\n");
        for (int i = 0; i < keys.Count; i++)
        {
            var k = keys[i];
            sb.Append($"        (\"{k.kit}\", {F(k.within)}, {k.turn}, {F(k.width)}, {B(k.floor)}, {B(k.whole)}, new FillerPiece[] {{ ");
            sb.Append(string.Join(", ", solved[i].Select(p => $"new(\"{p.Prefab}\", new Vector2({F(p.Back.x)}, {F(p.Back.y)}), {F(p.Heading)}, {F(p.Across)}, {F(p.Depth)})")));
            sb.Append(" }),\r\n");
        }
        sb.Append("    };\r\n}\r\n");
        System.IO.File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    private static string B(bool v) => v ? "true" : "false";
    private static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture) + "f";
}
