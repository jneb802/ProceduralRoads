using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// A later road's ridge or valley join attaches to a staircase an earlier road built as it is, or is refused: it never
/// edits that staircase's plan. Its StairRun was copied when it joined the network, so an
/// edit (a crest floor carried on, its foot's sunk step dropped, its flight cut back under a span) would reach the plan
/// only: the world would keep the old pieces, with a floor's gap or an overlap at the join.
/// </summary>
public class StairJoinTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    /// <summary>A sharp ridge (or valley) along z at x = 0 (4 m crest for the ridge, 12 m bottom for the valley),
    /// faces of 1.0 rising <see cref="Rise"/> m, flats at 40 beyond, sea past 200 m.</summary>
    private sealed class SharpRidgeWorld : WorldGenerator
    {
        public bool Valley;
        public float Rise = 16f;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            float rise = !Valley && Rise == 16f ? 18f : Rise;
            float bump = Valley
                ? Mathf.Clamp(rise - Mathf.Max(0f, Mathf.Abs(wx) - 6f) * 1.0f, 0f, rise)
                : Mathf.Clamp(rise - Mathf.Max(0f, Mathf.Abs(wx) - 2f) * 1.0f, 0f, rise);
            return Valley ? 40f + rise - bump : 40f + bump;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    public StairJoinTests() => RoadNetworkGenerator.Reset();

    public void Dispose()
    {
        SetPathfinder(null);
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    private static void SetPathfinder(RoadPathfinder? pathfinder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, pathfinder);

    private static string Pieces(StairPlan plan) =>
        string.Join(" ", plan.Pieces.Select(p => FormattableString.Invariant($"{p.Kind.ToString()[0]}({p.Position.x:F2},{p.Position.y:F2},{p.Position.z:F2})")));

    /// <summary>The road's staircases laid and accepted, as RoadNetworkGenerator commits them.</summary>
    private static void Accept(List<Vector2> path, List<RoadStairSpan> spans)
    {
        foreach (RoadStairSpan s in spans)
        {
            if (s.Existing) continue;
            var run = StairRun.FromPlan(path[s.FromIndex], path[s.ToIndex], RoadStairRuns.Width, s.Plan);
            StairStructures.Add(run);
            StairStructures.MarkStanding(run);
            RoadStairRuns.Laid(run, s.Plan, s.Kit);
        }
    }

    /// <summary>A road down into a sharp valley (or up to a sharp ridge) from the west, its staircase accepted; then a road on
    /// over to the east, walking that staircase and meeting it at the bottom (or the crest) with its own without editing
    /// the earlier staircase's plan.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALaterRoadThroughAValleyOrOverARidgeLeavesAnEarlierRoadsStaircaseAsItIs(bool valley)
    {
        var world = new SharpRidgeWorld { Valley = valley, Rise = valley ? 16f : 24f };
        _scope.WithWorld(world);
        var path = new List<Vector2>();
        float span = valley ? 48f : 40f;
        for (float x = -span; x <= span + 0.01f; x += 8f) path.Add(new Vector2(x, 0f));
        var steps = new List<(Vector2 from, Vector2 to)>();
        for (int i = 1; i < path.Count; i++)
            if (Mathf.Abs(world.GetHeight(path[i].x, 0f) - world.GetHeight(path[i - 1].x, 0f)) / 8f > 0.5f) steps.Add((path[i - 1], path[i]));
        int crest = path.FindIndex(p => Mathf.Abs(p.x) < 0.01f);
        List<Vector2> west = path.GetRange(0, crest + 1);

        List<RoadStairSpan>? first = RoadStairRuns.Lay(west, steps, new List<RoadCrossing>(), world, TestRecord.Current);
        Assert.True(first != null, valley ? "no staircase down into the valley" : "no staircase up to the ridge");
        Accept(west, first!);
        StairRun run = Assert.Single(StairStructures.Runs);
        StairPlan laid = RoadStairRuns.LaidPlan(run)!;
        string before = Pieces(laid);
        bool floored = laid.CrestFloored;

        List<RoadStairSpan>? second = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current);

        Assert.True(second != null && second.Count == 2 && second[0].Existing, "the second road did not walk the first's staircase: "
            + (second == null ? "not laid" : string.Join(" | ", second.Select(s => $"{s.FromIndex}..{s.ToIndex} existing {s.Existing}"))));
        Assert.Equal(before, Pieces(RoadStairRuns.LaidPlan(run)!));
        Assert.Equal(floored, RoadStairRuns.LaidPlan(run)!.CrestFloored);
    }

    /// <summary>The road generation panel counts a staircase when it joins the network, once, on the island laying it.</summary>
    [Fact]
    public void ALaidStaircaseIsCountedOnTheIslandsProgressRow()
    {
        var world = new SharpRidgeWorld { Valley = true };
        _scope.WithWorld(world);
        var path = new List<Vector2>();
        for (float x = -40f; x <= 0.01f; x += 8f) path.Add(new Vector2(x, 0f));
        var steps = new List<(Vector2 from, Vector2 to)>();
        for (int i = 1; i < path.Count; i++)
            if (Mathf.Abs(world.GetHeight(path[i].x, 0f) - world.GetHeight(path[i - 1].x, 0f)) / 8f > 0.5f) steps.Add((path[i - 1], path[i]));
        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current);
        Assert.NotNull(spans);

        var owner = new RoadIslandActivity(1, 1);
        RoadNetworkGenerator.IslandActivity = owner.Claim(1, 1);
        try { Accept(path, spans!); }
        finally { RoadNetworkGenerator.IslandActivity = null; }

        Assert.Equal(StairStructures.Runs.Count(), owner.Snapshot()[0].Staircases);
        Assert.True(owner.Snapshot()[0].Staircases > 0);
    }

    /// <summary>One crest owner (RoadStairRuns.DownFromCrest), for the merged ridge staircase as for the unmerged: a first
    /// staircase whose top is a stair gets the crest's 2x2 carried on from it and its span ends on that floor, so the second is
    /// searched down from the floor's edge (the merge laid it from the top stair's edge, with no floor between the two). A top
    /// that is a floor already is used as it is, and an earlier road's staircase is never edited.</summary>
    [Fact]
    public void TheCrestFloorIsCarriedOntoAFirstStaircaseWhateverTheCase()
    {
        // A flight of eight stairs up a slope as steep as the stairs (a rise a run), its top a stair on the flats: the search
        // finishes a 4 m top with its own floor where one lands (StairLayout.FinishTop), so the flight is laid as a search emits it.
        float Ground(float x, float z) => z < 0f ? 0f : z < 16f ? z * StairLayout.PieceRise / StairLayout.PieceRun : 8f;
        StairPlan Climb() => StairLayout.LayFlight(new Vector2(0f, 0f), 0f, Enumerable.Repeat(0f, 8).ToArray(), StairKit.Stone, Ground);
        RoadStairSpan Span(StairPlan plan) => new() { Plan = plan, Kit = StairKit.Stone, ToPoint = new Vector2(plan.End.x, plan.End.z), ToHeight = plan.End.y };

        StairPlan laid = Climb();
        Assert.True(laid.Reached, laid.Reason);
        Assert.Equal(StairPieceKind.Stair, laid.LastRowKind);
        RoadStairSpan up = Span(laid);
        Vector2 topEdge = up.ToPoint;
        StairContinuation row = RoadStairRuns.DownFromCrest(up, Ground, out bool floored)!.Value;
        Assert.True(floored);
        Assert.True(laid.CrestFloored);
        Assert.Equal(StairPieceKind.Landing, row.Kind);
        Assert.Equal(StairLayout.PieceRun, Vector2.Distance(topEdge, row.Edge), 2);
        Assert.Equal(new Vector2(laid.End.x, laid.End.z), up.ToPoint);

        // A floor already: used as it is.
        RoadStairSpan again = Span(laid);
        Assert.Equal(again.ToPoint, RoadStairRuns.DownFromCrest(again, Ground, out bool kept)!.Value.Edge);
        Assert.True(kept);

        // An earlier road's: met at its top stair, no floor carried.
        StairPlan theirs = Climb();
        RoadStairSpan existing = Span(theirs);
        existing.Existing = true;
        Vector2 theirTop = existing.ToPoint;
        StairContinuation back = RoadStairRuns.DownFromCrest(existing, Ground, out bool carried)!.Value;
        Assert.False(carried);
        Assert.False(theirs.CrestFloored);
        Assert.Equal(theirTop, back.Edge);
        Assert.Equal(StairPieceKind.Stair, back.Kind);
    }

    /// <summary>The road over <see cref="SharpRidgeWorld"/>'s crest along z = 0, its stair steps, and its staircases laid with
    /// nothing else in the world: the baseline both crest-floor tests read (laid once for the class; read only).</summary>
    private static readonly SharpRidgeWorld Ridge = new();
    private static readonly Lazy<(List<Vector2> path, List<(Vector2 from, Vector2 to)> steps, List<RoadStairSpan>? clear)> Crest = new(() =>
    {
        var path = new List<Vector2>();
        for (float x = -40f; x <= 40.01f; x += 8f) path.Add(new Vector2(x, 0f));
        var steps = new List<(Vector2 from, Vector2 to)>();
        for (int i = 1; i < path.Count; i++)
            if (Mathf.Abs(Ridge.GetHeight(path[i].x, 0f) - Ridge.GetHeight(path[i - 1].x, 0f)) / 8f > 0.5f) steps.Add((path[i - 1], path[i]));
        return (path, steps, RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), Ridge, TestRecord.Current));
    });

    /// <summary><see cref="Crest"/> in this test's world (the scope set to <see cref="Ridge"/> first: its lay reads it).</summary>
    private (SharpRidgeWorld world, List<Vector2> path, List<(Vector2 from, Vector2 to)> steps, List<RoadStairSpan>? clear) OverTheCrest()
    {
        _scope.WithWorld(Ridge);
        var (path, steps, clear) = Crest.Value;
        return (Ridge, path, steps, clear);
    }

    /// <summary>
    /// The crest's 2x2 carried onto the first staircase over a ridge (RoadStairRuns.DownFromCrest, asked as the second is laid)
    /// is that staircase's too, read by the one planning ground owner (RoadStairRuns.OnKeptGround) as the lay leaves it: a
    /// floor standing in a Location the road does not go to is never laid. Read only as the first was laid, before its floor
    /// was added, it reached the road's final check, which refused the road there.
    /// </summary>
    [Fact]
    public void ACrestFloorCarriedOntoTheFirstStaircaseKeepsOutOfALocationItsRoadDoesNotGoTo()
    {
        var (world, path, steps, clear) = OverTheCrest();
        // Laid with no location: the first's top carries the crest's floor (its last row, the pieces after its last stair).
        Assert.True(clear != null && clear.Count == 2 && clear[0].Plan.CrestFloored, "no crest floor carried onto the first staircase");
        List<StairPiece> first = clear![0].Plan.Pieces;
        int lastStair = first.FindLastIndex(p => p.Kind == StairPieceKind.Stair);
        var floor = first.Skip(lastStair + 1).Select(StairRun.LaidPiece).ToList();
        var others = first.Take(lastStair + 1).Concat(clear[1].Plan.Pieces).Select(StairRun.LaidPiece).ToList();
        Assert.NotEmpty(floor);

        // A vertex the crest floor stands on and nothing else does, clear of every other piece's body.
        var taken = new HashSet<(int, int)>(others.SelectMany(p => StructureGround.VerticesUnder(p.Position)));
        bool Clear(Vector2 v) => others.All(p =>
        {
            StructurePlans.BodyBox(p, out Vector2 low, out Vector2 high);
            var nearest = new Vector2(Mathf.Clamp(v.x, low.x, high.x), Mathf.Clamp(v.y, low.y, high.y));
            return Vector2.Distance(nearest, v) > 1f;
        });
        Vector2? only = floor.SelectMany(p => StructureGround.VerticesUnder(p.Position)).Where(v => !taken.Contains(v))
            .Select(v => new Vector2(v.x, v.z)).Where(Clear).Cast<Vector2?>().FirstOrDefault();
        Assert.True(only.HasValue, "no vertex under the crest floor alone");

        RoadNetworkGenerator.Reset();
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(only!.Value, 0.3f) });
        try
        {
            List<RoadStairSpan>? laid = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current);
            Assert.True(laid == null || laid.All(s => s.Existing || !RoadStairRuns.OnKeptGround(s.Plan)),
                FormattableString.Invariant($"a staircase laid with a piece in the location at ({only.Value.x}, {only.Value.y})"));
        }
        finally { RoadLocationProtection.Reset(); }
    }

    /// <summary>
    /// The crest's 2x2 carried onto the first staircase over a ridge (RoadStairRuns.DownFromCrest, after the first was judged)
    /// is judged as every piece added past where a staircase was judged is (RoadStairRuns.AddedFits, a top's finish's owner)
    /// as the lay leaves it: no walked piece on another road of the network. Judged only as the first was laid, before its
    /// floor was added, a floor standing on another road crossing the crest was laid.
    /// </summary>
    [Fact]
    public void ACrestFloorCarriedOntoTheFirstStaircaseKeepsOffAnotherRoad()
    {
        var (world, path, steps, clear) = OverTheCrest();
        Assert.True(clear != null && clear.Count == 2 && clear[0].Plan.CrestFloored, "no crest floor carried onto the first staircase");
        List<StairPiece> first = clear![0].Plan.Pieces;
        int lastStair = first.FindLastIndex(p => p.Kind == StairPieceKind.Stair);
        static Vector2 At(StairPiece p) => new(p.Position.x, p.Position.z);
        static bool Walked(StairPiece p) => p.Kind is StairPieceKind.Stair or StairPieceKind.Landing;
        var floor = first.Skip(lastStair + 1).Where(Walked).ToList();
        var others = first.Take(lastStair + 1).Concat(clear[1].Plan.Pieces).Where(Walked).ToList();
        Assert.NotEmpty(floor);
        // Another road's point beside the crest floor, on it as a road is (within RoadStairRuns.OnRoad of a floor), and off every
        // other piece of the two staircases.
        Vector2? road = null;
        foreach (StairPiece f in floor)
            for (float dx = -2.9f; dx <= 2.9f && road == null; dx += 0.1f)
                for (float dz = -2.9f; dz <= 2.9f && road == null; dz += 0.1f)
                {
                    Vector2 q = At(f) + new Vector2(dx, dz);
                    if (Vector2.Distance(q, At(f)) < RoadStairRuns.OnRoad - 0.05f && others.All(p => Vector2.Distance(At(p), q) > RoadStairRuns.OnRoad + 0.05f)) road = q;
                }
        Assert.True(road.HasValue, "no point beside the crest floor alone");

        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { road!.Value, road.Value + new Vector2(0.01f, 0f) },
            new List<float> { world.GetHeight(0f, 0f), world.GetHeight(0f, 0f) }, RoadConstants.RoadWidth);
        List<RoadStairSpan>? laid = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current);
        var onIt = (laid ?? new List<RoadStairSpan>()).Where(s => !s.Existing).SelectMany(s => s.Plan.Pieces).Where(Walked)
            .Where(p => Vector2.Distance(At(p), road.Value) < RoadStairRuns.OnRoad).ToList();
        Assert.True(onIt.Count == 0, FormattableString.Invariant($"{onIt.Count} walked piece(s) laid on the road at ({road.Value.x:F1}, {road.Value.y:F1})"));
    }

    /// <summary>
    /// A foot lowered at a junction (RoadStairRuns.LowerFoot, after the staircase was judged) has its joining step stand on the
    /// road it meets there, as a staircase's own joining step may (RoadStairRuns.JoinEnds, the one owner for OverRoad and
    /// AddedFits); a piece added away from either end, on another road, is still refused.
    /// </summary>
    [Fact]
    public void AStaircasesAddedJoiningStepMayMeetARoadWhereAnAddedPieceAwayFromItsEndsMayNot()
    {
        const float width = 4f;
        var world = new SharpRidgeWorld();
        _scope.WithWorld(world);
        var path = new List<Vector2> { new(-40f, 0f), new(-32f, 0f), new(-24f, 0f), new(-16f, 0f) };
        static StairPiece Piece(StairPieceKind kind, float x, float y, float z) =>
            new() { Kind = kind, Prefab = kind == StairPieceKind.Stair ? "stone_stair" : "stone_floor_2x2", Position = new Vector3(x, y, z), YawDegrees = 90f };
        RoadStairSpan Span(params StairPiece[] added)
        {
            var plan = new StairPlan { Kit = "stone", Reached = true, Width = width, StartHeading = 90f, EndHeading = 90f };
            plan.Pieces.Add(Piece(StairPieceKind.Stair, -28f, 42f, 0f));
            plan.Judged = plan.Pieces.ToArray();
            plan.Pieces.AddRange(added);
            return new RoadStairSpan { FromIndex = 1, ToIndex = 2, FromPoint = path[1], FromHeight = 40f, ToPoint = path[2], ToHeight = 44f, Plan = plan };
        }
        // The road met at the foot, a junction: 2 m off the lowered foot's joining step, at its level.
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(-33f, -10f), new(-33f, 10f) }, new List<float> { 40f, 40f }, RoadConstants.RoadWidth);
        StairPiece lowered = Piece(StairPieceKind.Stair, -31f, 39.5f, 0f);
        Assert.True(RoadStairRuns.AddedSinceJudgedFits(Span(lowered), path, world, RoadRules.Plain, null),
            "a foot lowered at a junction refused over the road it joins");

        // Another road beside a floor added between the ends: refused.
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(-28f, 2.5f), new(-27.99f, 2.5f) }, new List<float> { 44f, 44f }, RoadConstants.RoadWidth);
        StairPiece floor = Piece(StairPieceKind.Landing, -28f, 44f, 0f);
        Assert.False(RoadStairRuns.AddedSinceJudgedFits(Span(lowered, floor), path, world, RoadRules.Plain, null),
            "a floor added on another road away from the staircase's ends laid");

        // A finish judging only what it adds (RoadStairRuns.JudgedToo, as TopFits and FinishFootOntoNothing do) leaves the
        // floor added before it unjudged: it is still read, and refused.
        RoadStairSpan finished = Span(lowered, floor);
        StairPiece topStair = Piece(StairPieceKind.Stair, -25f, 43f, -6f);
        finished.Plan.Pieces.Add(topStair);
        RoadStairRuns.JudgedToo(finished.Plan, new[] { topStair });
        Assert.False(RoadStairRuns.AddedSinceJudgedFits(finished, path, world, RoadRules.Plain, null),
            "a floor added before a finish was judged with the finish's pieces");
        // Every piece judged: nothing added since.
        RoadStairRuns.JudgedToo(finished.Plan, new[] { lowered, floor });
        Assert.Equal(finished.Plan.Pieces.Count, finished.Plan.Judged!.Length);
        Assert.True(RoadStairRuns.AddedSinceJudgedFits(finished, path, world, RoadRules.Plain, null));
    }

    /// <summary>
    /// A top's finish (RoadStairRuns.TopFits) meets the road at the staircase's top by the rule its own joining step does
    /// (RoadStairRuns.JoinEnds.TopOf, the one owner for both ends): a top floor at a junction there, at the road's level, may
    /// stand on the road it joins; one past the joining step, on a road, is still refused.
    /// </summary>
    [Fact]
    public void ATopsFinishMayMeetARoadAtItsTopWhereOnePastItsJoiningStepMayNot()
    {
        const float width = 4f;
        var world = new SharpRidgeWorld { Rise = 24f };
        _scope.WithWorld(world);
        // Climbing east from path[1] (x -32, ground 40) to its top at path[2] (x -24, ground 42).
        var path = new List<Vector2> { new(-40f, 0f), new(-32f, 0f), new(-24f, 0f), new(-16f, 0f) };
        bool Fits(float x, float y)
        {
            var plan = new StairPlan { Kit = "stone", Reached = true, Width = width, StartHeading = 90f, EndHeading = 90f };
            plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(-26f, 41f, 0f), YawDegrees = 90f });
            plan.Judged = plan.Pieces.ToArray();
            plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Landing, Prefab = "stone_floor_2x2", Position = new Vector3(x, y, 0f), YawDegrees = 90f });
            return RoadStairRuns.TopFits(plan, 1, path, 1, 2, world, new List<RoadStairSpan>(), null, RoadRules.Plain, null);
        }
        // A road north to south across x, at 42 (its points a metre apart: CommitLevelled stores the points it is given).
        static void Across(float x) =>
            RoadSpatialGrid.CommitLevelled(Enumerable.Range(-10, 21).Select(z => new Vector2(x, z)).ToList(), Enumerable.Repeat(42f, 21).ToList(), RoadConstants.RoadWidth);
        // The road met at the top, a junction: 1 m past the top, at its level.
        Across(-23f);
        Assert.True(Fits(-23f, 42f), "a top floor at a junction refused over the road it joins");

        // Another road under a floor 6 m past the top, past its joining step: refused.
        Across(-18f);
        Assert.False(Fits(-18f, 42f), "a floor added past the top's joining step laid on another road");
    }
}
