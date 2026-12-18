using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// A parapet kit's 180 (StairLayout.SpacedSwitchbacks): the half row (the kit's small piece,
/// StairKit.HalfFloor) laid between its two squares, its legs a metre apart (a 5 m landing), first; the legs side by side
/// only where that does not fit (the legs side by side stay offered, every bend, priced dearer: StairLayout.SideBySidePrice). The
/// upper flight's 1 m inner parapet then stands whole beside the lower flight's full lane.
/// Wood-railed kits' 180 is unchanged.
/// </summary>
public class SpacedSwitchbackTests
{
    private readonly ITestOutputHelper _out;
    public SpacedSwitchbackTests(ITestOutputHelper output) => _out = output;

    private const float Width = 4f;

    /// <summary>A shaft two 4 m lanes wide with <paramref name="gap"/> between them (15 cm to spare round it), walled at 60:
    /// the west lane rises south from 0 at z 16 to 6, the south end level at 6 (the turn's floor), the east lane rises north
    /// from 6 to 12 at z 16; a wall between the lanes north of the turn (15 cm clear of each). <see cref="StairOneDirectionTests.Shaft"/>
    /// with its lanes apart.</summary>
    private static Func<float, float, float> Shaft(float gap) => (x, z) =>
    {
        const float spare = 0.15f;
        float half = Width + gap / 2f;
        if (Math.Abs(x) > half + spare || z < -spare || z > 18f) return 60f;
        if (z <= Width) return 6f;
        if (Math.Abs(x) < gap / 2f - spare) return 60f;
        return x < 0f ? 0.5f * (16f - Math.Min(z, 16f)) : 6f + 0.5f * (Math.Min(z, 16f) - Width);
    };

    private static StairPlan Down(float gap, StairKit kit, Func<float, float, float>? ground = null)
    {
        float lane = Width / 2f + gap / 2f;
        var top = new StairContinuation(new Vector2(lane, 16f), 180f, 12f, StairPieceKind.Landing, 1);
        return StairLayout.BuildDown(top, new Vector2(-lane, 16f), ground ?? Shaft(gap), Width, kit, sunkFoot: false);
    }

    private static StairPlan Up(float gap, StairKit kit)
    {
        float lane = Width / 2f + gap / 2f;
        return StairLayout.Build(new Vector2(-lane, 16f), new Vector2(lane, 16f), Shaft(gap), width: Width, kit: kit, sunkFoot: false, topLandings: 0);
    }

    private static string R(float v) => (Math.Round(v, 2) + 0.0).ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
    private static List<string> Pieces(StairPlan plan) => plan.Pieces
        .Select(p => FormattableString.Invariant($"{p.Kind} {p.Prefab} {R(p.Position.x)} {R(p.Position.y)} {R(p.Position.z)}{(p.Kind == StairPieceKind.Stair ? $" {Mathf.RoundToInt(p.YawDegrees) % 360}" : "")}"))
        .OrderBy(s => s, StringComparer.Ordinal).ToList();

    /// <summary>The middles (x) of the stairs of the two legs beside the turn: the lower leg's top stair and the upper leg's
    /// first, at the turn's height.</summary>
    private static (float lower, float upper) Legs(StairPlan plan)
    {
        var top = plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair && Math.Abs(p.Position.y - 5f) < 0.01f).ToList();
        var first = plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair && Math.Abs(p.Position.y - 6f) < 0.01f).ToList();
        Assert.NotEmpty(top);
        Assert.NotEmpty(first);
        return (top.Average(p => p.Position.x), first.Average(p => p.Position.x));
    }

    /// <summary>Room for it: a black marble 180 turns back with its legs a metre apart, the half row of blackmarble_2x1x1
    /// between its squares level with them; up and down the same staircase (StairLayout.Reverse carries the half row).</summary>
    [Fact]
    public void ABlackMarble180WithRoomLaysItsLegsAHalfRowApart()
    {
        const float gap = 1f;
        StairPlan down = Down(gap, StairKit.BlackMarble);
        _out.WriteLine(string.Join("; ", Pieces(down)));
        Assert.True(down.Reached, down.Reason);
        Assert.Equal(1, down.Switchbacks);
        var small = down.Pieces.Where(p => p.Prefab == StairKit.BlackMarble.HalfFloor!.Value.Prefab && p.Kind == StairPieceKind.Landing).ToList();
        Assert.Equal(2, small.Count);
        Assert.All(small, p => Assert.Equal(6f, p.Position.y + StairKit.BlackMarble.FloorTop, 3));
        // The half row between the squares: on the shaft's middle line, inside the turn's south end.
        Assert.All(small, p => { Assert.Equal(0f, p.Position.x, 2); Assert.True(p.Position.z < Width); });
        (float lower, float upper) = Legs(down);
        Assert.Equal(Width + gap, upper - lower, 2);
        StairPlan up = Up(gap, StairKit.BlackMarble);
        Assert.True(up.Reached, up.Reason);
        Assert.Equal(1, up.Switchbacks);
        Assert.Equal(Pieces(down), Pieces(up));
    }

    /// <summary>A cramped site: the shaft exactly two lanes wide (<see cref="StairOneDirectionTests.Shaft"/>) has no room for
    /// the half row; the 180 is laid with its legs side by side.</summary>
    [Fact]
    public void ACrampedBlackMarble180FallsBackToItsLegsSideBySide()
    {
        StairPlan down = Down(0f, StairKit.BlackMarble);
        Assert.True(down.Reached, down.Reason);
        Assert.Equal(1, down.Switchbacks);
        Assert.Equal(8, down.Landings);
        Assert.DoesNotContain(down.Pieces, p => p.Prefab == StairKit.BlackMarble.HalfFloor!.Value.Prefab);
        (float lower, float upper) = Legs(down);
        Assert.Equal(Width, upper - lower, 2);
    }

    /// <summary>A wood-railed kit's 180 has no spaced form: stone (its small piece stone_wall_2x1) has no spaced 180 and turns back on
    /// two squares side by side, by the two moves.</summary>
    [Fact]
    public void AWoodRailedKits180KeepsItsLegsSideBySide()
    {
        Assert.Null(StairLayout.SpacedSwitchbacks(StairKit.Stone));
        Assert.Null(StairLayout.SpacedSwitchbacks(StairKit.Wood));
        Assert.NotNull(StairKit.Stone.HalfFloor);
        StairPlan down = Down(0f, StairKit.Stone);
        Assert.True(down.Reached, down.Reason);
        Assert.Equal(1, down.Switchbacks);
        Assert.Equal(8, down.Landings);
        Assert.DoesNotContain(down.Pieces, p => p.Prefab == StairKit.Stone.HalfFloor!.Value.Prefab);
        (float lower, float upper) = Legs(down);
        Assert.Equal(Width, upper - lower, 2);
        Assert.DoesNotContain(StairLayout.MovesOffForTests("ff", Width, down: false), m => m.StartsWith("180 toward", StringComparison.Ordinal));
    }

    /// <summary>The search offers a parapet kit's spaced 180 as one move off a square it has not seen, beside (never instead of)
    /// the two moves that lay its legs side by side: the floors off the square's sides stay offered (the side by side form's
    /// first half), and the side by side form is not also offered as one move there (as for every kit).</summary>
    [Fact]
    public void TheSearchOffersAParapetKitsSpaced180BesideTheTwoMoves()
    {
        List<string> marble = StairLayout.MovesOffForTests("ff", Width, down: false, StairKit.BlackMarble);
        _out.WriteLine(string.Join("; ", marble));
        Assert.Contains("180 toward -1 spaced", marble);
        Assert.Contains("180 toward 1 spaced", marble);
        Assert.DoesNotContain("180 toward 1", marble);
        Assert.DoesNotContain("180 toward -1", marble);
        Assert.Contains("Landing turn 0 off 1 180 False", marble);
        Assert.Contains("Landing turn 0 off -1 180 False", marble);
        List<string> stone = StairLayout.MovesOffForTests("ff", Width, down: false);
        Assert.Equal(stone, marble.Where(m => !m.EndsWith(" spaced", StringComparison.Ordinal)).ToList());
    }

    /// <summary>A shaft as <see cref="Shaft"/> with room for the half row at its south end, whose foot lane runs on the 4 m
    /// 180's foot leg's line (a metre in from the spaced form's) and is wide enough for both forms only for its first
    /// <paramref name="wideFor"/> metres off the turn, descending half a metre a metre over 12 m from the turn's floor.</summary>
    private static Func<float, float, float> NarrowingShaft(float gap, float wideFor)
    {
        float footLane = -(Width / 2f + gap / 2f) + 1f;
        return (x, z) =>
        {
            const float spare = 0.15f;
            float half = Width + gap / 2f;
            float laneHalf = z - Width < wideFor ? Width / 2f + 1f : Width / 2f;
            if (z > Width && z <= 18f && Math.Abs(x - footLane) <= laneHalf + spare && x < gap / 2f)
                return 6f - 0.5f * Math.Min(z - Width, 12f);
            if (Math.Abs(x) > half + spare || z < -spare || z > 18f) return 60f;
            if (z <= Width) return 6f;
            return x >= gap / 2f ? 6f + 0.5f * (Math.Min(z, 16f) - Width) : 60f;
        };
    }

    /// <summary>A black marble 180 keeps every bend of its flight. Its legs side by side
    /// (the two moves: a floor off a square's side, a second square, the flight off its side round the same hand) offer the
    /// flight with every small turn, the same moves stone's do (not only the
    /// straight flight of the one move); its spaced form offers its flight with the bends too.</summary>
    [Fact]
    public void ABlackMarble180KeepsEveryBendOfItsFlight()
    {
        var marble = new List<string>();
        var stone = new List<string>();
        StairLayout.MovesOffForTests("ffqf", Width, down: false, StairKit.BlackMarble, marble);
        StairLayout.MovesOffForTests("ffqf", Width, down: false, StairKit.Stone, stone);
        _out.WriteLine("marble off a second square: " + string.Join("; ", marble));
        List<string> Flights(List<string> made) => made.Where(m => m.IndexOf(" 180 True ", StringComparison.Ordinal) >= 0 && m.EndsWith(" spaced False", StringComparison.Ordinal)).ToList();
        Assert.Contains(Flights(marble), m => m.IndexOf(" turn 0 ", StringComparison.Ordinal) < 0);
        Assert.Equal(Flights(stone), Flights(marble));
        var spaced = new List<string>();
        StairLayout.MovesOffForTests("ff", Width, down: false, StairKit.BlackMarble, spaced);
        _out.WriteLine("marble off a first square: " + string.Join("; ", spaced));
        List<string> spacedFlights = spaced.Where(m => m.EndsWith(" spaced True", StringComparison.Ordinal)).ToList();
        Assert.Contains(spacedFlights, m => m.IndexOf(" turn 0 ", StringComparison.Ordinal) >= 0);
        Assert.Contains(spacedFlights, m => m.IndexOf(" turn 1 ", StringComparison.Ordinal) >= 0);
        Assert.Contains(spacedFlights, m => m.IndexOf(" turn -1 ", StringComparison.Ordinal) >= 0);
    }

    /// <summary>Where the half row and the spaced form's first stair fit but its foot lane
    /// narrows to the 4 m form's below them, the spaced flight dead-ends; the 4 m form, offered beside it, still lays: the search tells the two apart
    /// (the spaced flight, a metre off the 4 m one and the cheaper, would otherwise take its states:
    /// StairLayout.Node.OffLattice).</summary>
    [Fact]
    public void AShaftNarrowingBelowTheTurnStillLaysTheLegsSideBySide()
    {
        const float gap = 1f;
        float lane = Width / 2f + gap / 2f;
        var top = new StairContinuation(new Vector2(lane, 16f), 180f, 12f, StairPieceKind.Landing, 1);
        StairPlan down = StairLayout.BuildDown(top, new Vector2(-lane + 1f, 16f), NarrowingShaft(gap, 2.2f), Width, StairKit.BlackMarble, sunkFoot: false);
        _out.WriteLine($"{down.Reached} {down.Reason} switchbacks {down.Switchbacks}: {string.Join("; ", Pieces(down))}");
        Assert.True(down.Reached, down.Reason);
        Assert.Equal(1, down.Switchbacks);
        Assert.DoesNotContain(down.Pieces, p => p.Prefab == StairKit.BlackMarble.HalfFloor!.Value.Prefab && p.Kind == StairPieceKind.Landing);
    }

    /// <summary>The half row is read by the owners a row's join is, among them the supports
    /// kept clear of another staircase's walk under it (StairLayout.SupportsClearOfWalks: a road's walk under a deck).
    /// A 3 m slot between the squares, walked along its floor by another staircase: the half row's support would stand
    /// in that walk, so no half row is laid there; without the walk the half row is laid over the slot.</summary>
    [Fact]
    public void AHalfRowWhoseSupportStandsInAWalkIsNotLaid()
    {
        const float gap = 1f;
        Func<float, float, float> shaft = Shaft(gap);
        Func<float, float, float> slot = (x, z) => Math.Abs(x) < 0.45f && z > 0.2f && z < Width - 0.2f ? 3f : shaft(x, z);
        StairPlan open = Down(gap, StairKit.BlackMarble, slot);
        _out.WriteLine($"open: {open.Reached} {open.Reason}");
        Assert.True(open.Reached, open.Reason);
        Assert.Contains(open.Pieces, p => p.Prefab == StairKit.BlackMarble.HalfFloor!.Value.Prefab && p.Kind == StairPieceKind.Landing);
        var walk = new StairKeepOut.Box(new Vector2(0f, Width / 2f), new Vector2(1f, 0f), 0.4f, Width / 2f - 0.3f, 3f, 3f + 2.2f,
            StructurePieceKind.StairStep, StairKeepOut.Source.Walk);
        StairKeepOut? was = StairLayout.KeptOut;
        StairLayout.KeptOut = new StairKeepOut(new[] { walk });
        try
        {
            StairPlan walked = Down(gap, StairKit.BlackMarble, slot);
            _out.WriteLine($"walked: {walked.Reached} {walked.Reason}: {string.Join("; ", Pieces(walked))}");
            Assert.DoesNotContain(walked.Pieces, p => p.Prefab == StairKit.BlackMarble.HalfFloor!.Value.Prefab && p.Kind == StairPieceKind.Landing);
        }
        finally { StairLayout.KeptOut = was; }
    }

    /// <summary>The parapet pieces (the kit's sloping side piece) beside each stair of the upper leg, on its inner side (toward
    /// the lower leg) and its outer side.</summary>
    private static (int inner, int outer, int stairs) UpperParapets(StairPlan plan, StairKit kit) => UpperParapets(plan, kit, out _);

    private static (int inner, int outer, int stairs) UpperParapets(StairPlan plan, StairKit kit, out List<StructurePiece> laid)
    {
        Vector3 foot = plan.Foot ?? plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair).OrderBy(p => p.Position.y).First().Position;
        StairRun run = StairRun.FromPlan(new Vector2(foot.x, foot.z), new Vector2(plan.End.x, plan.End.z), Width, plan, kit);
        List<StructurePiece> walking = run.Pieces.FindAll(p => p.Kind != StructurePieceKind.StairSupport);
        Func<int, int, float> finished = (x, z) => -50f;
        laid = StairRailing.Lay(kit, walking, run.Ends, finished, width: Width);
        (float lower, float upper) = Legs(plan);
        float middle = (lower + upper) / 2f;
        // The upper leg's stairs: north of the turn, east of the middle line, over the turn's floor.
        var stairs = plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair && p.Position.x > middle && p.Position.y >= 6f - 0.01f).ToList();
        List<StructurePiece> all = laid;
        var slopes = all.Where(p => p.Prefab == kit.ParapetSlope && p.Position.y > 6.5f).ToList();
        int inner = 0, outer = 0;
        foreach (float z in stairs.Select(p => p.Position.z).Distinct())
        {
            float y = stairs.First(p => Math.Abs(p.Position.z - z) < 0.01f).Position.y + 1f;
            bool At(float x) => slopes.Any(s => Math.Abs(s.Position.z - z) < 0.05f && Math.Abs(s.Position.x - x) < 0.05f && Math.Abs(s.Position.y - y) < 0.05f);
            if (At(upper - Width / 2f - 0.5f)) inner++;
            if (At(upper + Width / 2f + 0.5f)) outer++;
        }
        return (inner, outer, stairs.Select(p => p.Position.z).Distinct().Count());
    }

    /// <summary>The 5 m form's upper flight is closed by its whole inner parapet, every stair as on its outer side; in the metre
    /// between the legs, beside the landing, the lower leg's sloping piece (under the upper one's) is stepped down to its half
    /// course, one wall from the lower stair's underside up, and the half row's edge block hidden in it is left out. Side by
    /// side (the cramped fallback) the railing leaves the inner side out where it stands in the lower lane, as before.</summary>
    [Fact]
    public void TheSpacedLegsUpperFlightStandsItsWholeInnerParapet()
    {
        StairKit kit = StairKit.BlackMarble;
        StairRailing.SteppedUnderTurnedBackForTests = 0;
        (int inner, int outer, int stairs) = UpperParapets(Down(1f, kit), kit, out List<StructurePiece> laid);
        int steppedSpaced = StairRailing.SteppedUnderTurnedBackForTests;
        _out.WriteLine($"spaced: {stairs} stairs, {inner} inner, {outer} outer");
        Assert.True(stairs >= 4);
        Assert.Equal(stairs, outer);
        Assert.Equal(stairs, inner);
        // The gap's column (x 0) beside the landing (z 4 to 6): the upper leg's first sloping piece whole (6 to 8), the lower
        // leg's last stepped down to its half course (5 to 6), the landing's edge across the gap one block (6 to 7), no more.
        var column = laid.Where(p => Math.Abs(p.Position.x) < 0.05f && p.Position.z > 4f && p.Position.z < 6f).ToList();
        foreach (StructurePiece p in column) _out.WriteLine(FormattableString.Invariant($"{p.Prefab} {p.Position} yaw {p.YawDegrees}"));
        Assert.Single(column, p => p.Prefab == kit.ParapetSlope && Math.Abs(p.Position.y - 7f) < 0.01f);
        Assert.Single(column, p => p.Prefab == kit.ParapetHalfCourse && Math.Abs(p.Position.y - 5.5f) < 0.01f && Math.Abs(p.Position.z - 5f) < 0.01f);
        Assert.Single(column, p => p.Prefab == kit.ParapetCap && Math.Abs(p.Position.y - 6.5f) < 0.01f);
        Assert.Equal(3, column.Count);
        StairRailing.SteppedUnderTurnedBackForTests = 0;
        (int sideInner, int sideOuter, int sideStairs) = UpperParapets(Down(0f, kit), kit);
        int steppedSide = StairRailing.SteppedUnderTurnedBackForTests;
        _out.WriteLine($"side by side: {sideStairs} stairs, {sideInner} inner, {sideOuter} outer");
        Assert.Equal(sideStairs, sideOuter);
        Assert.True(sideInner < sideStairs);
        // The side by side railing is laid as without the spaced form: no sloping piece is
        // stepped down under a turned-back one there (StairRailing.TrimParapetsInWalk's walk rule alone decides it).
        Assert.Equal(0, steppedSide);
        Assert.True(steppedSpaced > 0);
    }
}
