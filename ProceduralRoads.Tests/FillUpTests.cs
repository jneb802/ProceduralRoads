using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// Fill up (filled from the lower stair toward the upper one, so a piece too big for the wedge fills in under the higher
/// stair): a turn's wedge is filled from the lower piece
/// toward the upper one whichever way the staircase was searched (StairLayout.ClimbWedge). A staircase searched down (a deck
/// flight off a viaduct, StairLayout.BuildDown) filled from the upper piece would stand a filler too big for the wedge up
/// through the lower stair's treads: on the deck flight off viaduct (5680,3232) a 2x2 black marble floor up to 0.65 m proud at
/// every 45 degree turn of the 4 m flight.
/// </summary>
public sealed class FillUpTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    public FillUpTests(ITestOutputHelper output) => _out = output;
    public void Dispose() { }

    private static float Flat(float x, float z) => 0f;

    /// <summary>Metres a filler level with a stair's top may read above the even ramp <see cref="MostProud"/> measures, where it
    /// reaches onto the stair's top tread (level, not a ramp): the test's reading, not a layout rule.</summary>
    private const float TopTread = 0.1f;

    /// <summary>Headings of a climb of <paramref name="rows"/> stairs north, turned <paramref name="turn"/> heading steps at its
    /// middle and back the same at three quarters (two turns, one each way).</summary>
    private static List<float> Headings(int turn, int rows = 8)
    {
        var h = new List<float>();
        for (int i = 0; i < rows; i++)
            h.Add(StairLayout.Wrap(i < rows / 2 ? 0f : i < 3 * rows / 4 ? turn * StairLayout.HeadingStep : 0f));
        return h;
    }

    /// <summary>The climb on <paramref name="headings"/> laid up from its foot (as the search up lays it), and the same climb walked
    /// down from its top (as a search down finds it, StairLayout.BuildDown) and turned round (StairLayout.Reverse).</summary>
    private static (StairPlan up, StairPlan down) UpAndDown(List<float> headings, float width, StairKit kit)
    {
        StairPlan up = StairLayout.LayFlight(new Vector2(0f, 0f), 0f, headings, kit, Flat, width: width);
        var top = new StairContinuation(new Vector2(up.End.x, up.End.z), StairLayout.Wrap(up.EndHeading + 180f), up.End.y, StairPieceKind.Stair, 1);
        var moves = new List<string>();
        for (int i = headings.Count - 1; i >= 0; i--)
        {
            // Walked down onto piece i from piece i + 1: turned the other way from the climb's turn onto piece i + 1.
            int t = i == headings.Count - 1 ? 0 : -Mathf.RoundToInt((Mathf.DeltaAngle(headings[i], headings[i + 1])) / StairLayout.HeadingStep);
            moves.Add(t == 0 ? "s" : FormattableString.Invariant($"s{t:+0;-0}"));
        }
        StairPlan down = StairLayout.LayDownForTests(top, moves, width, kit, Flat);
        return (up, down);
    }

    private static string R(float v) => (Math.Round(v, 2) + 0.0).ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
    private static List<string> Pieces(StairPlan plan, StairPieceKind? kind = null) => plan.Pieces
        .Where(p => kind == null || p.Kind == kind)
        .Select(p => FormattableString.Invariant($"{p.Kind} {p.Prefab} {R(p.Position.x)} {R(p.Position.y)} {R(p.Position.z)} {(Mathf.RoundToInt(p.YawDegrees * 10f) % 3600 + 3600) % 3600}"))
        .OrderBy(s => s, StringComparer.Ordinal).ToList();

    /// <summary>How far the plan's fillers stand above a stair's treads where they lie over it (metres, the most over all, 0 when
    /// none does): each filler's top (its measured box) against the stair's walking surface, rising 1 m over its 2 m toward its
    /// local -z (StairLayout's stairs, origin at the foot), sampled on a 10 cm grid; a filler under the treads stands below them.</summary>
    internal static float MostProud(StairPlan plan)
    {
        var stairs = plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair).ToList();
        float most = 0f;
        foreach (StairPiece f in plan.Pieces.Where(p => p.Kind == StairPieceKind.Filler))
        {
            Assert.True(BuriedPieces.BoundsOf(f.Prefab, out Vector3 min, out Vector3 max), f.Prefab);
            float top = f.Position.y + max.y, a = f.YawDegrees * Mathf.Deg2Rad;
            for (float lx = min.x + 0.05f; lx < max.x; lx += 0.1f)
                for (float lz = min.z + 0.05f; lz < max.z; lz += 0.1f)
                {
                    float x = f.Position.x + lx * Mathf.Cos(a) + lz * Mathf.Sin(a), z = f.Position.z - lx * Mathf.Sin(a) + lz * Mathf.Cos(a);
                    foreach (StairPiece s in stairs)
                    {
                        float b = s.YawDegrees * Mathf.Deg2Rad, dx = x - s.Position.x, dz = z - s.Position.z;
                        float sx = dx * Mathf.Cos(b) - dz * Mathf.Sin(b), sz = dx * Mathf.Sin(b) + dz * Mathf.Cos(b);
                        if (Mathf.Abs(sx) > 0.95f || Mathf.Abs(sz) > 0.95f) continue;
                        most = Mathf.Max(most, top - (s.Position.y + (1f - sz) / 2f));
                    }
                }
        }
        return most;
    }

    /// <summary>Fillup on: a staircase searched down and turned round lays every wedge as the climb lays it, so its pieces are the
    /// climb's, at 2 m and 4 m, either kit, every small turn either way.</summary>
    [Theory]
   
    [InlineData(4f, "stone", 1)] [InlineData(4f, "stone", -2)] [InlineData(4f, "stone", 3)]
    [InlineData(4f, "blackmarble", -1)] [InlineData(4f, "blackmarble", 2)] [InlineData(4f, "blackmarble", -2)] [InlineData(4f, "blackmarble", 3)]
    public void UpAndDownLayTheSameWedges(float width, string kitName, int turn)
    {
        StairKit kit = kitName == "stone" ? StairKit.Stone : StairKit.BlackMarble;
        (StairPlan up, StairPlan down) = UpAndDown(Headings(turn), width, kit);
        _out.WriteLine("up:   " + string.Join("; ", Pieces(up, StairPieceKind.Filler)));
        _out.WriteLine("down: " + string.Join("; ", Pieces(down, StairPieceKind.Filler)));
        Assert.Contains(up.Pieces, p => p.Kind == StairPieceKind.Filler);
        Assert.Equal(Pieces(up), Pieces(down));
    }

    /// <summary>No filler stands above the lower stair's treads, the climb's or one searched down. Read against the
    /// stair's surface as an even ramp, a filler level with a stair's top whose corner reaches a few centimetres past that stair's
    /// top edge (a 22.5 degree turn's 2x1 at 4 m: 5 cm) reads as standing over it; the stair's top tread is level there, so
    /// <see cref="TopTread"/> is allowed. A 4 m flight searched down never stands its 45 degree turn's 2x2 floor up through the lower
    /// stair.</summary>
    [Theory]
    [InlineData(4f, "stone", -1)] [InlineData(4f, "stone", 2)] [InlineData(4f, "stone", -3)]
    [InlineData(4f, "blackmarble", 1)] [InlineData(4f, "blackmarble", -2)] [InlineData(4f, "blackmarble", 2)] [InlineData(4f, "blackmarble", 3)]
    public void NoFillerStandsAboveTheLowerStairsTreads(float width, string kitName, int turn)
    {
        StairKit kit = kitName == "stone" ? StairKit.Stone : StairKit.BlackMarble;
        (StairPlan up, StairPlan down) = UpAndDown(Headings(turn), width, kit);
        _out.WriteLine($"fillup: up {MostProud(up):F2} m, down {MostProud(down):F2} m");
        Assert.True(MostProud(up) <= TopTread, $"up: a filler {MostProud(up):F2} m above the treads");
        Assert.True(MostProud(down) <= TopTread, $"down: a filler {MostProud(down):F2} m above the treads");
    }

}
