using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// Two staircases met end to end at a square turn (as at a pit's bottom, joined where their flights pass: RoadStairRuns.JoinHigh): the first's last stair
/// walked down to the join, the second's floor turned square off its foot with the wedge filled, in the second's layout.
/// Each staircase is railed by its own kit with the other beside it (StairStructures.DressAmong, StairRailing.Lay); the
/// wedge's outside is railed round its clean corner as a square turn within one staircase is.
/// </summary>
public class PitJoinRailingTests
{
    private readonly ITestOutputHelper m_out;
    public PitJoinRailingTests(ITestOutputHelper output) { m_out = output; }

    private static float SlopeGround(float x, float z) => 34.5f + 0.5f * Mathf.Clamp(z, 0f, 6f) + 0.5f * Mathf.Clamp(x, 0f, 6f);
    private static float SlopeGroundVertex(int x, int z) => SlopeGround(x, z);

    /// <summary>Two 4 m staircases met end to end at a square turn: the first climbs three rows north from the origin;
    /// the second, from the first's top edge, turns a quarter east with the turn's wedge filled in its own layout and climbs on.
    /// Laid as one flight (StairLayout.LayFlight) and parted at the turn, as a pit's or a valley's two staircases meet there.</summary>
    private static (List<StairRun> runs, Vector2 at) Joined(StairKit? kit = null)
    {
        kit ??= StairKit.Stone;
        float width = StairWidth.TwoStairsMetres;
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 36f, new[] { 0f, 0f, 0f, 90f, 90f, 90f }, kit, SlopeGround);
        var at = new Vector2(0f, 3f * StairLayout.PieceRun);
        bool First(StairPiece p) => p.Kind == StairPieceKind.Stair && Mathf.Abs(StairLayout.Wrap(p.YawDegrees + 180f)) < 0.01f
            && p.Position.z < at.y;
        var a = new StairRun { From = new Vector2(0f, 0f), To = at, Width = width, Kit = kit };
        a.Pieces.AddRange(plan.Pieces.Where(First).Select(StairRun.LaidPiece));
        var b = new StairRun { From = at, To = new Vector2(plan.End.x, plan.End.z), Width = width, Kit = kit };
        b.Pieces.AddRange(plan.Pieces.Where(p => !First(p)).Select(StairRun.LaidPiece));
        Assert.NotEmpty(a.Pieces);
        Assert.NotEmpty(b.Pieces);
        return (new List<StairRun> { a, b }, at);
    }

    /// <summary>The square turn's wedge between the two (fillers in the second's layout): the outline round the join is
    /// railed closed, and no rail stands across the walk.</summary>
    [Fact]
    public void TheOutsideOfASquareTurnBetweenTwoStaircasesMetEndToEndIsRailed()
    {
        foreach (StairKit kit in new[] { StairKit.Stone, StairKit.BlackMarble })
        {
            var (runs, at) = Joined(kit);
            Assert.Contains(runs[1].Pieces, p => p.Kind == StructurePieceKind.StairFiller);
            var dressed = runs.ConvertAll(r => StairStructures.DressAmong(r, runs, _ => SlopeGround, SlopeGroundVertex, new StairSupport.Shortfall(), false, null));
            Assert.All(dressed, d => Assert.NotEmpty(d));
            List<StructurePiece> railing = dressed.SelectMany(d => d).Where(p => p.Kind is StructurePieceKind.Post or StructurePieceKind.Beam).ToList();
            var walks = runs.SelectMany(r => r.Pieces).Select(p => StairSupport.WalkOf(p, kit)).OfType<StairSupport.Walk>().ToList();
            if (kit.Railing == StairKit.RailingKind.Wood)
            {
                var open = JoinOutline.OpenOutline(walks, railing, at, 4f);
                Assert.True(open.All(o => o.length < 0.1f), "railing open round the join: "
                    + string.Join(", ", open.Where(o => o.length >= 0.1f).Select(o => FormattableString.Invariant($"{o.length:F2} m at ({o.at.x:F2}, {o.at.y:F2})"))));
            }
            else
            {
                Assert.DoesNotContain(railing, p => p.Kind == StructurePieceKind.Post || p.Prefab.StartsWith("wood_", StringComparison.Ordinal));
                Assert.Contains(railing, p => p.Prefab == StairRailing.ParapetHalfCoursePrefab);
            }
            // No rail across the walk: none stands well inside a walked piece at its walking height.
            foreach (StructurePiece rail in railing.Where(p => p.Kind == StructurePieceKind.Beam))
            {
                var r = new Vector2(rail.Position.x, rail.Position.z);
                Assert.DoesNotContain(walks, w => StairLayout.OnFootprint(w.Back, w.Dir, w.Right, w.Depth, w.Across, r, -0.3f)
                    && Mathf.Abs(w.Surface(Mathf.Clamp(Vector2.Dot(r - w.Back, w.Dir), 0f, w.Depth), kit) - rail.Position.y) < 0.6f);
            }
        }
    }

    /// <summary>Every level rail round the join ends on a post of one of the two staircases' railings (the wedge's rail run on
    /// from the other staircase's corner included), or carries on in line into the next rail of a straight run: posts stand at
    /// a way round's corners with whole rails between (StairRailing), and a 4 m floor edge is two rails long (re-expressed at 4 m).</summary>
    [Fact]
    public void EveryRailRoundTheJoinEndsOnAPost()
    {
        var (runs, at) = Joined();
        var dressed = runs.ConvertAll(r => StairStructures.DressAmong(r, runs, _ => SlopeGround, SlopeGroundVertex, new StairSupport.Shortfall(), false, null));
        var all = dressed.SelectMany(d => d).ToList();
        var posts = all.Where(p => p.Kind == StructurePieceKind.Post).Select(p => new Vector3(p.Position.x, p.Position.y, p.Position.z)).ToList();
        var lines = new List<string>();
        foreach (StructurePiece r in all.Where(p => p.Kind == StructurePieceKind.Beam && p.Prefab is StairRailing.LevelRailPrefab or StairRailing.ShortRailPrefab))
        {
            var mid = new Vector2(r.Position.x, r.Position.z);
            if (Vector2.Distance(mid, at) > 4f) continue;
            Vector2 axis = StairLayout.Forward(r.YawDegrees + 90f) * (r.Prefab == StairRailing.ShortRailPrefab ? 0.5f : 1f);
            foreach (Vector2 end in new[] { mid - axis, mid + axis })
                if (!posts.Any(q => Vector2.Distance(new Vector2(q.x, q.z), end) < 0.35f) && !InLine(r, end, all))
                    lines.Add(FormattableString.Invariant($"{r.Prefab} at ({mid.x:F2}, {r.Position.y:F2}, {mid.y:F2}) yaw {r.YawDegrees:F0}: end ({end.x:F2}, {end.y:F2}) on no post"));
        }
        Assert.True(lines.Count == 0, string.Join("; ", lines));
    }

    /// <summary>Whether another level rail at <paramref name="rail"/>'s height and heading (either way round) ends where it ends:
    /// the two in one line.</summary>
    private static bool InLine(StructurePiece rail, Vector2 end, List<StructurePiece> all) => all.Exists(o => !ReferenceEquals(o, rail)
        && o.Kind == StructurePieceKind.Beam && o.Prefab is StairRailing.LevelRailPrefab or StairRailing.ShortRailPrefab
        && Mathf.Abs(o.Position.y - rail.Position.y) < 0.01f && Mathf.Abs(StairLayout.Wrap(o.YawDegrees - rail.YawDegrees + 0.01f) % 180f) < 0.02f
        && new[] { -1f, 1f }.Any(s => Vector2.Distance(new Vector2(o.Position.x, o.Position.z)
            + s * StairLayout.Forward(o.YawDegrees + 90f) * (o.Prefab == StairRailing.ShortRailPrefab ? 0.5f : 1f), end) < 0.05f));

    /// <summary>The verdict's dress (StairStructures.Refusal, sharedPosts off) dresses only its own staircase: the one it meets
    /// is not dressed for the posts they share (its ground never asked), and its shortfall is the full dress's, read the same
    /// whether or not the one met is dressed; with them on, the one met that lays the shared posts is dressed (its ground asked).</summary>
    [Fact]
    public void TheVerdictsDressLeavesTheStaircaseItMeetsUndressed()
    {
        var (runs, _) = Joined();
        int metDressed = 0;
        foreach (StairRun run in runs)
        {
            var asked = new List<StairRun>();
            Func<StairRun, Func<float, float, float>> natural = r => { asked.Add(r); return SlopeGround; };
            var own = new StairSupport.Shortfall();
            List<StructurePiece> alone = StairStructures.DressAmong(run, runs, natural, SlopeGroundVertex, own, false, null, sharedPosts: false);
            Assert.Equal(new[] { run }, asked);
            asked.Clear();
            var full = new StairSupport.Shortfall();
            List<StructurePiece> dressed = StairStructures.DressAmong(run, runs, natural, SlopeGroundVertex, full, false, null);
            if (asked.Exists(r => !ReferenceEquals(r, run))) metDressed++;
            Assert.Equal(full.Falling, own.Falling);
            Assert.Equal(full.Unheld, own.Unheld);
            Assert.Equal(full.Fell, own.Fell);
            Assert.Equal(full.ShortWalls, own.ShortWalls);
            Assert.Equal(full.Weak, own.Weak);
            Assert.NotEmpty(alone);
            Assert.True(alone.Count >= dressed.Count);
        }
        // Of two staircases met end to end one lays the posts they share (StairRailing.LaysShared): the other's full dress
        // dresses it.
        Assert.Equal(1, metDressed);
    }

    /// <summary>No post laid twice round the join: the two staircases' railings share a corner there, and one post stands
    /// at it, not one from each (StairRailing.LeaveShared).</summary>
    [Fact]
    public void NoPostIsLaidTwiceRoundTheJoin()
    {
        var (runs, _) = Joined();
        var dressed = runs.ConvertAll(r => StairStructures.DressAmong(r, runs, _ => SlopeGround, SlopeGroundVertex, new StairSupport.Shortfall(), false, null));
        var posts = dressed.SelectMany(d => d).Where(p => p.Kind == StructurePieceKind.Post).Select(p => p.Position).ToList();
        var twice = new List<string>();
        for (int i = 0; i < posts.Count; i++)
            for (int j = i + 1; j < posts.Count; j++)
                if (Vector3.Distance(posts[i], posts[j]) < 0.05f)
                    twice.Add(FormattableString.Invariant($"two posts at ({posts[i].x:F2}, {posts[i].y:F2}, {posts[i].z:F2})"));
        Assert.True(twice.Count == 0, string.Join("; ", twice));
    }
    /// <summary>Where the staircase that lays the posts two met end to end share lays nothing at its build
    /// (StairStructures.Dresser's verdicts), the other keeps its posts there (StairStructures.DressAmong): one not in the world
    /// whole (its held ground past the world's edge), and one on ground not known under its walking pieces.</summary>
    [Fact]
    public void ASharedPostStandsWhereTheStaircaseThatLaysItLaysNothing()
    {
        var (runs, _) = Joined();
        StairRun owner = runs.Single(r => runs.Exists(o => !ReferenceEquals(o, r) && StairRailing.LaysShared(r, o)));
        StairRun other = runs.Single(r => !ReferenceEquals(r, owner));
        int Posts(Func<int, int, float> finished, bool shared) => StairStructures.DressAmong(other, runs, _ => SlopeGround, finished,
            new StairSupport.Shortfall(), false, null, shared).Count(p => p.Kind == StructurePieceKind.Post);
        Func<int, int, float> known = SlopeGroundVertex;
        int alone = Posts(known, false);
        Assert.True(Posts(known, true) < alone, "the shared posts are not left out where the staircase that lays them lays them");

        // Its own walking pieces' ground known, the other's not everywhere: the other lays nothing (Dresser, StructureGround.NotLaid).
        var mine = new HashSet<(int, int)>(StairStructures.WalkingPieces(other).SelectMany(p => StructureGround.VerticesUnder(p.Position)));
        Func<int, int, float> partly = (x, z) => mine.Contains((x, z)) ? SlopeGroundVertex(x, z) : float.NaN;
        Assert.Null(StairStructures.UnknownGround(other, partly));
        Assert.NotNull(StairStructures.UnknownGround(owner, partly));
        Assert.Equal(Posts(partly, false), Posts(partly, true));

        // Its held ground past the world's edge: not in the world whole (StructureSites.SpatialFault), so it lays nothing.
        owner.Ground.Add(new GroundPin(30000, 0, 34f));
        Assert.NotNull(StructureSites.SpatialFault(owner.From, owner.To, owner.Pieces, owner.Ground));
        Assert.Equal(alone, Posts(known, true));
    }
}
