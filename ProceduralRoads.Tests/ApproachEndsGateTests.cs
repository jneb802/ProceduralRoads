using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// The staircase-end gate at the mod's own settings, on real ground: ways onto placed locations' landings captured offline as
/// generation laid them (<see cref="ApproachCaptureFile"/>), each laid again whole through the production planner
/// (RoadStairRuns.PlanPlacedLocationApproach with production's arguments: the planning lattice, the locations' preload, the footprints'
/// own test, the location's shape, its real refusals and the finish's way-off check) under the mod's defaults
/// (RoadRules.Default). The end at the location has a way off it (StairEnds: no miss, no gap) and is
/// finished as its rule chose (none unfinished), and each approach is laid, reaching its landing, with the finish chosen for
/// its top: so an approach refused, or one laid with no finish, fails as surely as a bad end.
/// The network-wide gate (NetworkRoundTripTests) runs one synthetic world on plain roads; these are tops captured and
/// checked in game. And the landings of each, pinned as they are laid today (both its ends read by the one end
/// reader, StairEnds): a change to how a crest's two legs meet must leave every one of them where it is.
/// The one home of the captured approaches: each is replayed once (<see cref="Replayed"/>), its tops handed out before their
/// finish recorded as it is laid, and every test here reads that replay.
/// </summary>
public sealed class ApproachEndsGateTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly ITestOutputHelper _out;

    public ApproachEndsGateTests(ITestOutputHelper output) => _out = output;

    public void Dispose()
    {
        PlacedLocations.Reset();
        RoadLocationProtection.Reset();
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    /// <summary>What the end at the location is finished with: a floor stepped off level (no stair down past it), a stair down
    /// (back to back, off a floor, or a crest's), or more than one floor (a floor laid on past the first).</summary>
    public enum Finish { Floor, Down, Floors }

    /// <summary>The captured approaches, the finish each top has, and why that is the approved one.</summary>
    public static IEnumerable<object[]> Cases() => new[]
    {
        // A stone tower's raised landing (its road's end at (-4774.6, 1726.9)): the top 0.09 m under the landing, one floor
        // row onto it.
        new object[] { "approach-capture-tower-crest.txt", Finish.Floor },
        // A tower's raised landing at its corner (its road's end at (-800, -4528)): the top on its lip cuts 0.07-0.14 m over
        // the landing, one floor row onto it (refused while a surface had to stand within a centimetre of the landing).
        new object[] { "approach-capture-tower-corner.txt", Finish.Floor },
        // A frost cave's approach (its road's end at (-3035.4, -1778.2)): its row a rise under the top that stood 0.17-0.31 m over
        // the landing ends there on its lip floor, one floor row onto the landing (its lip blend walked along the way off, the walk's
        // middle, as the end owner judges it; the row over it does not climb on and lay the stair down off it across the landing).
        new object[] { "approach-capture-mountaincave.txt", Finish.Floor },
        // Retired: a frost cave's top laid on in level floors past the first (a capture of an older network); the release
        // network lays no such approach to a frost cave. Floors laid on past the first are pinned by
        // BackToBackFinishTests.AFootInAStepBacksCaseKeepsItsMoreFloorsOn.
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void EveryCapturedApproachIsLaidWithItsTopFinishedAsItsRuleChoseAtTheModsDefaults(string fixture, Finish expected)
    {
        var (c, span, end, line) = Lay(fixture);
        // Floors are counted by rows: a 4 m row is RoadStairRuns.Width / StairLayout.PieceRun pieces abreast.
        int abreast = Mathf.RoundToInt(RoadStairRuns.Width / StairLayout.PieceRun);
        Finish finish = end.StairsPast > 0 ? Finish.Down : end.FloorsPast > abreast ? Finish.Floors : Finish.Floor;
        Assert.True(finish == expected && (expected == Finish.Down || end.FloorsPast >= 1), $"{line}: finished {finish}, {expected} expected");
    }

    /// <summary>Each captured approach's laid top, finished by the approach's own finish (RoadStairRuns.FinishApproachTop)
    /// through its own gates (its refusals of a finished top and the end reader's way off, handed out by
    /// RoadStairRuns.BeforeTopFinish), takes the finish chosen for it: the landing then the stair down off it, a
    /// crest onto a raised landing, a floor, two floors as one more level floor on.</summary>
    public static IEnumerable<object[]> Finishes() => new[]
    {
        // The tower's top just under its raised landing: a floor onto it.
        new object[] { "approach-capture-tower-crest.txt", StairLayout.TopFinish.TopFloor },
        // The frost cave's top: its row under the top that stood over its landing ends on its lip floor (the walk's middle walked
        // off, as the end owner judges the room beyond).
        new object[] { "approach-capture-mountaincave.txt", StairLayout.TopFinish.TopFloor },
    };

    [Theory]
    [MemberData(nameof(Finishes))]
    public void EachCapturedTopTakesItsApprovedFinishThroughTheApproachsOwnGates(string fixture, StairLayout.TopFinish expected)
    {
        var (_, span, finished, _) = LaidTop(fixture);
        Assert.True(finished.finish == expected, $"{fixture}: finished {finished.finish}, {expected} expected");
        Assert.True(StairRun.FromPlan(span.FromPoint, span.ToPoint, RoadStairRuns.Width, span.Plan).Pieces.Count > 0, fixture);
    }

    /// <summary>A top handed out before its finish as the replay laid it (RoadStairRuns.BeforeTopFinish): as it stood (the
    /// plan given), finished again on a copy by the approach's own finish and gates, with those gates and its ground.</summary>
    private sealed record Top(StairPlan Before, StairPlan After, StairLayout.TopFinish Finish, bool Bare, Func<StairPlan, bool> Fits,
        Func<float, float, float> Ground);

    /// <summary>One capture's replay: the capture, its world, the approach laid (or why none was) and every top handed out
    /// before its finish.</summary>
    private sealed record Replay(ApproachCaptureFile C, ApproachCaptureFile.World World, RoadStairSpan? Span, string Why, List<Top> Tops);

    private static readonly Dictionary<string, Replay> s_replays = new();

    /// <summary>The captured approach laid again under the mod's defaults, once per capture for the whole class (the replay is
    /// the cost: about 2.5 s each), each top handed out before its finish recorded. Asked again, the capture's location is
    /// prepared again (its preload, footprints and shape: the statics the recorded gates read, reset after every test) and the
    /// world set, so a test reads the same replay with the same ground under it.</summary>
    private Replay Replayed(string fixture)
    {
        if (s_replays.TryGetValue(fixture, out Replay? done))
        {
            _scope.WithWorld(done.World);
            done.C.Prepare(done.World);
            return done;
        }
        ApproachCaptureFile c = ApproachCaptureFile.Load(fixture);
        var world = new ApproachCaptureFile.World(c);
        _scope.WithWorld(world);
        PlacedLocation location = c.Prepare(world);
        var tops = new List<Top>();
        RoadStairRuns.BeforeTopFinish = (plan, fits, ground) =>
        {
            StairPlan after = plan.Copy(deepPieces: true);
            var (finish, bare) = RoadStairRuns.FinishApproachTop(after, ground, fits, refuseBare: true, TestRecord.Current);
            tops.Add(new Top(plan, after, finish, bare, fits, ground));
        };
        RoadStairSpan? span;
        string why;
        try { span = c.Replay(world, location, out why, joinedAims: true); }
        finally { RoadStairRuns.BeforeTopFinish = null; }
        return s_replays[fixture] = new Replay(c, world, span, why, tops);
    }

    /// <summary>The captured approach laid again, and the top its laid staircase was finished from: that top, finished again by
    /// the approach's own finish and gates, is the laid staircase. Returns how it was finished, and the top as it stood before
    /// (a copy), with those gates and its ground.</summary>
    private (ApproachCaptureFile c, RoadStairSpan span, (StairLayout.TopFinish finish, bool bare) finished,
        (StairPlan plan, Func<StairPlan, bool> fits, Func<float, float, float> ground) before) LaidTop(string fixture)
    {
        var (c, span, _, _) = Lay(fixture);
        List<Top> tops = Replayed(fixture).Tops;
        int laid = tops.FindLastIndex(t => Same(t.After, span.Plan));
        Assert.True(laid >= 0, $"{fixture}: none of its {tops.Count} tops finished is the laid staircase");
        Top t = tops[laid];
        return (c, span, (t.Finish, t.Bare), (t.Before.Copy(deepPieces: true), t.Fits, t.Ground));
    }

    private static bool Same(StairPlan a, StairPlan b) =>
        a.Pieces.Count == b.Pieces.Count && a.Pieces.Zip(b.Pieces, (p, q) => p.Kind == q.Kind && p.Prefab == q.Prefab
            && Vector3.Distance(p.Position, q.Position) < 0.001f && Mathf.Abs(p.YawDegrees - q.YawDegrees) < 0.01f).All(x => x);

    /// <summary>Lay the captured approach again under the mod's defaults and read the end at its location: laid, onto its
    /// landing, in its kit, the end there with a way off it and finished as its rule chose.</summary>
    private (ApproachCaptureFile c, RoadStairSpan span, StairEnds.End end, string line) Lay(string fixture)
    {
        var (c, world, span, why, _) = Replayed(fixture);

        // Laid, onto its landing, in the kit generation laid it in: refusing every layout does not pass.
        Assert.True(span != null, $"{fixture}: no approach laid: {why}");
        StairPlan plan = span!.Plan;
        Assert.True(plan.Reached, $"{fixture}: {plan.Reason}");
        Assert.Equal(c.Kit, plan.Kit);
        string laid = string.Join("; ", c.Differences(plan));

        StairEnds.End end = LocationEnd(c, span, world);
        string line = $"{fixture}: {StairEnds.Line(end)}{(laid == "" ? "" : " (laid otherwise than captured: " + laid + ")")}";
        Assert.True(end.Verdict == StairEnds.Verdict.Ok, line);
        Assert.True(StairEnds.Unfinished(end) == null, line + " UNFINISHED: " + StairEnds.Unfinished(end));
        return (c, span, end, line);
    }

    /// <summary>The end of the approach at its location (the one further from the road's end), read by the one end reader on
    /// the ground the approach was laid out on, as its finish judges it (RoadStairRuns.WayOffItsTop): the planning lattice
    /// after the plan's own lip cuts, where its top was laid on them (RoadStairRuns.AfterCuts). The end at the road's
    /// end is the road's, read with it by the network's gate.</summary>
    internal static StairEnds.End LocationEnd(ApproachCaptureFile c, RoadStairSpan span, WorldGenerator world)
    {
        StairRun run = StairRun.FromPlan(span.FromPoint, span.ToPoint, RoadStairRuns.Width, span.Plan);
        List<StairEnds.End> ends = StairEnds.Read(run, LaidOn(span, world), TestRecord.Current);
        Vector2 road = c.Request.RoadEnd;
        return ends.OrderByDescending(e => e.Edge is Vector3 p ? Vector2.Distance(new Vector2(p.x, p.z), road) : -1f).First();
    }
    // No captured approach is crested onto a raised landing. The crest is pinned by
    // LocationApproachTurnTests.ACrestMeetsAShoulderARiseAndAStepUpOverTheTop and
    // StairEndsTests.ATopUnderAShoulderTakesTheFloorOrTheCrestNeverNeither.

    /// <summary>An approach's top climbing a cliff to a stone tower's raised landing at its corner, as its layout left it,
    /// finished through the approach's own gates: a floor onto the landing, a step under its level ground, steps up onto it
    /// within a step and is kept: a walking surface may stand up to a step under a raised landing
    /// (RoadStairRuns.RaisedLandingSurfaceAllowed). Held to a centimetre, no floor onto it was clear of the landing.</summary>
    [Fact]
    public void AnApproachTopAtARaisedLandingsCornerTakesAFloorOntoItThroughItsOwnGates()
    {
        var (_, _, _, before) = LaidTop("approach-capture-tower-corner.txt");
        var (plan, fits, ground) = before;
        int floors = plan.Pieces.Count(p => p.Kind == StairPieceKind.Landing);
        var (finish, refusals) = Finished(plan, ground, fits);
        StairEnds.End top = RoadStairRuns.TopEnd(plan, ground, TestRecord.Current)!;
        Assert.True(finish == StairLayout.TopFinish.TopFloor, $"finished {finish} ({string.Join(", ", refusals.Distinct())}); {StairEnds.Line(top)}");
        Assert.True(plan.Pieces.Count(p => p.Kind == StairPieceKind.Landing) > floors, $"floors {floors} -> {plan.Pieces.Count(p => p.Kind == StairPieceKind.Landing)}; refused {string.Join(", ", refusals.Distinct())}");
        Assert.True(top.Verdict == StairEnds.Verdict.Ok, StairEnds.Line(top));
        Assert.True(fits(plan));
    }

    /// <summary>Each captured approach and both its ends as laid today: the end at the location, then the end at the road (each
    /// StairEnds.Line), and its walked pieces' count. Both are read on the ground the approach was laid out on (its lip cuts too),
    /// with no road stored (a foot's line reads the bare ground past it, so some read a gap the road meets in game): pinned as
    /// they read, not judged.</summary>
    public static IEnumerable<object[]> Landings() => new[]
    {
        new object[] { "approach-capture-tower-corner.txt",
            "[STAIRS] end top at (-838.8, 184.27, -4536.1): drop +0.14/+0.07 -> floor, laid 2 floors, walk-off -0.14 OK",
            "[STAIRS] end foot at (-800.8, 147.27, -4527.7): drop -4.70/-0.63 -> short, laid bare stair, walk-off +4.70 GAP: no edge steps off (+4.70 m)", 76 },
        new object[] { "approach-capture-tower-crest.txt",
            "[STAIRS] end top at (-4796.3, 186.21, 1713.6): drop -0.09/-0.09 -> floor, laid 2 floors, walk-off +0.09 OK",
            "[STAIRS] end foot at (-4774.0, 164.21, 1727.1): drop +2.45/+0.76 (sides disagree) -> reverse, laid bare stair, walk-off -2.45 GAP: no edge steps off (-2.45 m)", 46 },
        new object[] { "approach-capture-mountaincave.txt",
            // A row under the top laid before (0.6 m over, 2 stairs down across the landing): ended on its lip floor, its blend walked
            // along the way off (the walk's middle), as the end owner judges it.
            "[STAIRS] end top at (-3009.3, 138.17, -1785.6): drop +0.04/+0.15 -> floor, laid 2 floors, walk-off -0.04 OK",
            "[STAIRS] end foot at (-3036.7, 107.17, -1778.2): drop -4.81/+1.05 (sides disagree) -> step back, laid bare stair, walk-off +4.81 GAP: no edge steps off (+4.81 m)", 64 },
    };

    [Theory]
    [MemberData(nameof(Landings))]
    public void EveryCapturedApproachKeepsItsLandingAndItsFoot(string fixture, string location, string road, int walked)
    {
        var (c, world, span, why, _) = Replayed(fixture);
        string atLocation = "not laid: " + why, atRoad = "";
        int count = 0;
        if (span != null)
        {
            StairRun run = StairRun.FromPlan(span.FromPoint, span.ToPoint, RoadStairRuns.Width, span.Plan);
            List<StairEnds.End> ends = StairEnds.Read(run, LaidOn(span, world), TestRecord.Current);
            Vector2 roadEnd = c.Request.RoadEnd;
            float Off(StairEnds.End e) => e.Edge is Vector3 p ? Vector2.Distance(new Vector2(p.x, p.z), roadEnd) : -1f;
            var ordered = ends.OrderByDescending(Off).ToList();
            atLocation = StairEnds.Line(ordered[0]);
            atRoad = ordered.Count > 1 ? StairEnds.Line(ordered[1]) : "";
            count = span.Plan.Pieces.Count(p => p.Kind == StairPieceKind.Stair || p.Kind == StairPieceKind.Landing);
        }
        _out.WriteLine($"{fixture}|{atLocation}|{atRoad}|{count}");
        Assert.Equal(location, atLocation);
        Assert.Equal(road, atRoad);
        Assert.Equal(walked, count);
    }

    /// <summary>The ground <paramref name="span"/>'s top was finished on: the planning lattice, after the plan's own lip cuts where
    /// its top was laid on them (RoadStairRuns.AfterCuts, as the approach's finish reads it).</summary>
    internal static Func<float, float, float> LaidOn(RoadStairSpan span, WorldGenerator world)
    {
        Func<float, float, float> lattice = RoadStairRuns.LayoutGround.Lattice(world).Read;
        return span.Plan.LipCuts is { Count: > 0 } cuts ? RoadStairRuns.AfterCuts(cuts, lattice) : lattice;
    }

    /// <summary>A top finished over its ledge (RoadStairRuns.FinishOverLedge) through the approach's own gates, and what those
    /// refused on the way (the refusals its Fits traces).</summary>
    private static (StairLayout.TopFinish finish, List<string> refusals) Finished(StairPlan plan, Func<float, float, float> ground, Func<StairPlan, bool> fits)
    {
        StairLayout.Trace = new List<string>();
        try
        {
            StairLayout.TopFinish finish = RoadStairRuns.FinishOverLedge(plan, ground, RoadStairRuns.Width, fits, TestRecord.Current);
            return (finish, StairLayout.Trace.Where(l => l.StartsWith("refusal: ", StringComparison.Ordinal)).Select(l => l.Substring("refusal: ".Length)).ToList());
        }
        finally { StairLayout.Trace = null; }
    }
}
