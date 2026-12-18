using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>The 4 m staircase gallery (road_stairgallery): every turn of the spec at 4 m and the chains of small turns, each
/// composed by the layout's moves and dressed by its kit as generation dresses a staircase; every piece held, every step
/// within the walk rule, no walked piece over another; the walled kit walls in black marble; a viaduct deck's end walked
/// straight off onto a flight.</summary>
public sealed class StairGalleryTests : IDisposable
{
    private const float Ground = 35f;
    private static readonly Vector2 Foot = new(100f, 200f);
    private readonly ITestOutputHelper _out;
    private readonly ValheimWorldScope _scope = new();

    public StairGalleryTests(ITestOutputHelper output) => _out = output;

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        _scope.Dispose();
    }

    private static readonly Func<float, float, float> Flat = (x, z) => Ground;
    private static readonly Func<int, int, float> FlatVertices = (x, z) => Ground;

    private static (StairPlan plan, StairRun run) Laid(StairGallery.Example e)
    {
        StairLayout.Composed c = StairGallery.Compose(e, Foot, Ground);
        StairPlan plan = c.Lay(e.Kit, Flat);
        return (plan, StairGallery.Run(e, Foot, Ground, Flat));
    }

    private static IEnumerable<StairGallery.Example> Composed(StairKit? turnsKit = null) =>
        StairGallery.Examples(turnsKit).Where(e => !e.OffAViaduct);

    [Fact]
    public void EveryStandardAngleAndEveryChainIsInTheGallery()
    {
        List<string> names = StairGallery.Examples().ConvertAll(e => e.ToString());
        Assert.Equal(new[]
        {
            "straight/walls", "straight/cornices", "straight/viaduct-end",
            "turns/turn-22.5", "turns/turn-45", "turns/turn-67.5", "turns/turn-90", "turns/turn-112.5", "turns/turn-135",
            "turns/turn-157.5", "turns/turn-180", "turns/turn-180-row",
            "chains/turn-45", "chains/chain-22.5+22.5", "chains/turn-67.5", "chains/chain-22.5+45", "chains/chain-45+22.5",
            "chains/turn-90", "chains/chain-45+45", "chains/chain-22.5+22.5+22.5+22.5",
        }, names);
        // Each chain turns as far as the one turn beside it.
        foreach (StairGallery.Example chain in StairGallery.Examples().Where(e => e.Name.StartsWith("chain-", StringComparison.Ordinal)))
            Assert.Contains(StairGallery.Examples(), e => e.Row == chain.Row && e.Name == $"turn-{chain.Turn.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}");
    }

    /// <summary>Each example leaves on the heading it arrives on turned by its turn, right; every one 4 m wide (two stairs
    /// abreast in every stair row).</summary>
    [Fact]
    public void EachExampleTurnsByItsAngleFourMetresWide()
    {
        foreach (StairGallery.Example e in Composed())
        {
            var (plan, _) = Laid(e);
            Assert.Equal(0f, plan.StartHeading);
            Assert.True(FloatBits.Abs(RailingCatalogue.Delta(StairLayout.Wrap(plan.StartHeading + e.Turn), plan.EndHeading)) < 0.01f,
                $"{e}: leaves on {plan.EndHeading}, not turned {e.Turn}");
            Assert.Equal(0, plan.Pieces.Count(p => p.Kind == StairPieceKind.Stair) % 2);
        }
    }

    /// <summary>The pieces each example is laid with, by the spec at 4 m: the small turns stair to stair with a filled wedge
    /// and no floor; 90 one square floor (four 2x2 floors), no wedge; over 90 two squares and a wedge; 180 two squares side by
    /// side (or one row of floors, as the search lays a switchback); the straight flights four stairs and a 4 x 4 landing.</summary>
    [Fact]
    public void EachExampleHasThePiecesTheSpecGivesIt()
    {
        var expected = new Dictionary<string, (int stairs, int floors, bool fillers)>
        {
            ["straight/walls"] = (8, 4, false), ["straight/cornices"] = (8, 4, false),
            ["turns/turn-22.5"] = (8, 0, true), ["turns/turn-45"] = (8, 0, true), ["turns/turn-67.5"] = (8, 0, true),
            ["turns/turn-90"] = (8, 4, false), ["turns/turn-112.5"] = (8, 4, true), ["turns/turn-135"] = (8, 4, true),
            ["turns/turn-157.5"] = (8, 4, true), ["turns/turn-180"] = (8, 8, false), ["turns/turn-180-row"] = (8, 4, false),
            ["chains/chain-22.5+22.5"] = (10, 0, true), ["chains/chain-22.5+45"] = (10, 0, true), ["chains/chain-45+22.5"] = (10, 0, true),
            ["chains/chain-45+45"] = (10, 0, true), ["chains/chain-22.5+22.5+22.5+22.5"] = (14, 0, true),
        };
        foreach (StairGallery.Example e in Composed())
        {
            if (!expected.TryGetValue(e.ToString(), out var want)) continue;
            var (plan, _) = Laid(e);
            int stairs = plan.Pieces.Count(p => p.Kind == StairPieceKind.Stair), floors = plan.Pieces.Count(p => p.Kind == StairPieceKind.Landing);
            int fillers = plan.Pieces.Count(p => p.Kind == StairPieceKind.Filler);
            _out.WriteLine($"{e}: {stairs} stairs, {floors} floors, {fillers} fillers ({string.Join(", ", plan.Pieces.Where(p => p.Kind == StairPieceKind.Filler).Select(p => p.Prefab))})");
            Assert.Equal(want.stairs, stairs);
            Assert.Equal(want.floors, floors);
            Assert.Equal(want.fillers, fillers > 0);
        }
    }

    /// <summary>No walked piece (a stair or a floor) of an example stands over another, seen from above.</summary>
    [Fact]
    public void NoWalkedPieceStandsOverAnother()
    {
        foreach (StairGallery.Example e in Composed())
        {
            var (plan, _) = Laid(e);
            var walked = plan.Pieces.Where(p => p.Kind is StairPieceKind.Stair or StairPieceKind.Landing).ToList();
            for (int i = 0; i < walked.Count; i++)
                for (int j = i + 1; j < walked.Count; j++)
                {
                    StairPiece a = walked[i], b = walked[j];
                    Assert.False(StairLayout.Footprints(new Vector2(a.Position.x, a.Position.z), a.YawDegrees, 2f, 2f,
                        new Vector2(b.Position.x, b.Position.z), b.YawDegrees, 2f, 2f), $"{e}: {a.Prefab} at {a.Position} over {b.Prefab} at {b.Position}");
                }
        }
    }

    /// <summary>The walk rule (StairLayout.Walkable, 0.2 m): the foot's first stair sets off from the ground it stands on, each
    /// stair sets off from a walking surface already reached (the one before it, a floor, a wedge), and each floor and filler
    /// stands level with one reached; the climb ends where its plan says.</summary>
    [Fact]
    public void EveryStepIsWithinTheWalkRule()
    {
        foreach (StairGallery.Example e in Composed())
        {
            var (plan, run) = Laid(e);
            StairKit kit = e.Kit;
            var reached = new List<float> { Ground };
            var left = run.Pieces.Where(p => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller).ToList();
            for (bool grew = true; grew && left.Count > 0;)
            {
                grew = false;
                foreach (StructurePiece p in left.ToList())
                {
                    float from = p.Kind == StructurePieceKind.StairStep ? p.Position.y : StairGallery.Surface(p, kit);
                    if (!reached.Exists(r => StairLayout.Walkable(r, from))) continue;
                    reached.Add(StairGallery.Surface(p, kit));
                    left.Remove(p);
                    grew = true;
                }
            }
            Assert.True(left.Count == 0, $"{e}: {left.Count} piece(s) no walk reaches, first {left.FirstOrDefault()?.Prefab} at {left.FirstOrDefault()?.Position}");
            Assert.Equal(Ground + plan.Rise, StairGallery.Top(run), 3);
        }
    }

    /// <summary>Every example is laid by its kit, on flat ground, with every walking piece held by the game's support rule
    /// (nothing unheld, nothing falling), its railing on, and its supports the kit's: black marble's cornices, or the walled
    /// kit's black marble walls (no stone, no cornice under a flight within the wall's height).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryExampleIsHeldAndRailedByItsKit(bool walls)
    {
        foreach (StairGallery.Example e in Composed(walls ? StairKit.BlackMarbleWalls : null))
        {
            var (_, run) = Laid(e);
            var shortfall = new StairSupport.Shortfall();
            List<StructurePiece> dressed = StairGallery.Dress(run, Flat, FlatVertices, shortfall, null);
            var supports = dressed.Where(p => p.Kind == StructurePieceKind.StairSupport).ToList();
            _out.WriteLine($"{e} ({e.Kit.Name}): {dressed.Count} pieces, {supports.Count} supports ({string.Join(", ", supports.GroupBy(p => p.Prefab).Select(g => $"{g.Count()} {g.Key}"))}), " +
                $"{dressed.Count(p => p.Kind == StructurePieceKind.Beam)} rails, {dressed.Count(p => p.Kind == StructurePieceKind.Post)} posts; " +
                $"unheld {shortfall.Unheld.Count}, falling {shortfall.Falling.Count}, fell {shortfall.Fell.Count}, weak {shortfall.Weak.Count}, short walls {shortfall.ShortWalls.Count}");
            Assert.True(dressed.Count > 0, $"{e}: refused by its kit");
            Assert.Empty(shortfall.Unheld);
            Assert.Empty(shortfall.Falling);
            if (e.Kit.Railing == StairKit.RailingKind.Wood) Assert.Contains(dressed, p => p.Kind == StructurePieceKind.Post);
            else if (e.Kit.Railing == StairKit.RailingKind.Parapet) Assert.DoesNotContain(dressed, p => p.Kind == StructurePieceKind.Post || p.Prefab.StartsWith("wood_", StringComparison.Ordinal));
            Assert.Contains(dressed, p => p.Kind == StructurePieceKind.Beam);
            Assert.DoesNotContain(dressed, p => p.Prefab.StartsWith("stone_", StringComparison.Ordinal));
            foreach (StructurePiece p in run.Pieces)
                Assert.Contains(dressed, d => d.Prefab == p.Prefab && Vector3.Distance(d.Position, p.Position) < 0.001f);
            if (e.Kit == StairKit.BlackMarbleWalls)
            {
                Assert.Contains(supports, p => p.Prefab == "blackmarble_2x1x1");
                Assert.Contains(supports, p => p.Prefab == "blackmarble_1x1");
                // Walled within the wall's height (StairSupport.WallHeight under a piece's underside), held by cornices only
                // over it: a cornice's top is the underside it holds, or a course under a higher one's.
                bool overTheWall = run.Pieces.Exists(p => p.Kind == StructurePieceKind.StairStep && p.Position.y - Ground > StairSupport.WallHeight);
                if (!overTheWall) Assert.DoesNotContain(supports, p => p.Prefab == "blackmarble_out_1");
            }
            else Assert.Contains(supports, p => p.Prefab == "blackmarble_out_1");
        }
    }

    /// <summary>The kits generation lays are unchanged by the walled kit: stone walls in stone, black marble is never walled.</summary>
    [Fact]
    public void OnlyTheGallerysKitWallsBlackMarble()
    {
        Assert.Equal("stone_wall_2x1", StairKit.Stone.WallStretcher);
        Assert.Equal("stone_wall_1x1", StairKit.Stone.WallHeader);
        Assert.False(StairKit.Stone.Cornices);
        Assert.False(StairKit.BlackMarble.Walled);
        Assert.True(StairKit.Stone.Walled);
        Assert.True(StairKit.BlackMarble.Cornices);
        Assert.DoesNotContain(StairKit.BlackMarbleWalls, StairKit.All);
        StairGallery.Example straight = StairGallery.Examples().Single(e => e.ToString() == "straight/walls");
        var stone = new StairGallery.Example { Kit = StairKit.Stone, Moves = straight.Moves };
        var (_, run) = Laid(stone);
        List<StructurePiece> dressed = StairGallery.Dress(run, Flat, FlatVertices, new StairSupport.Shortfall(), null);
        Assert.Contains(dressed, p => p.Prefab == "stone_wall_2x1");
        Assert.DoesNotContain(dressed, p => p.Prefab.StartsWith("blackmarble_", StringComparison.Ordinal));
    }


    private static Vector2 Xz(StairPiece p) => new(p.Position.x, p.Position.z);

    /// <summary>The rails and posts standing on the line between two lanes of one 4 m staircase: between each pair of its
    /// stairs side by side (one yaw, one base, 2 m apart across), over the middle of their shared side.</summary>
    private static List<string> OnTheMiddle(StairRun run, List<StructurePiece> dressed)
    {
        var steps = run.Pieces.Where(p => p.Kind == StructurePieceKind.StairStep).ToList();
        var railing = dressed.Where(p => p.Kind is StructurePieceKind.Post or StructurePieceKind.Beam).ToList();
        var found = new List<string>();
        for (int i = 0; i < steps.Count; i++)
            for (int j = i + 1; j < steps.Count; j++)
            {
                StructurePiece a = steps[i], b = steps[j];
                if (FloatBits.Abs(RailingCatalogue.Delta(a.YawDegrees, b.YawDegrees)) > 0.01f || FloatBits.Abs(a.Position.y - b.Position.y) > 0.01f) continue;
                Vector2 ca = new(a.Position.x, a.Position.z), cb = new(b.Position.x, b.Position.z);
                Vector2 dir = StairLayout.Forward(a.YawDegrees), right = StairLayout.Right(a.YawDegrees);
                if (FloatBits.Abs(Vector2.Dot(cb - ca, dir)) > 0.01f || FloatBits.Abs(FloatBits.Abs(Vector2.Dot(cb - ca, right)) - StairLayout.PieceRun) > 0.01f) continue;
                Vector2 mid = (ca + cb) * 0.5f;
                foreach (StructurePiece r in railing)
                {
                    Vector2 d = new Vector2(r.Position.x, r.Position.z) - mid;
                    if (FloatBits.Abs(Vector2.Dot(d, right)) < 0.3f && FloatBits.Abs(Vector2.Dot(d, dir)) < StairLayout.PieceRun / 2f - 0.2f
                        && r.Position.y > a.Position.y - 0.5f && r.Position.y < a.Position.y + StairLayout.PieceRise + 2.5f)
                        found.Add(FormattableString.Invariant($"{r.Prefab} at ({r.Position.x:F2}, {r.Position.y:F2}, {r.Position.z:F2})"));
                }
            }
        return found;
    }

    /// <summary>A 4 m staircase is railed on its two outer sides only, never between its lanes: every example, its turns, squares
    /// and corner pads, both turn kits, and the flight off the viaduct deck's end (StairRailing.Lay: the lanes of one wide
    /// stair are one walk).</summary>
    [Fact]
    public void NoRailRunsBetweenTheLanes()
    {
        var hits = new List<string>();
        foreach (StairKit? kit in new StairKit?[] { null, StairKit.BlackMarbleWalls })
            foreach (StairGallery.Example e in Composed(kit))
            {
                var (_, run) = Laid(e);
                hits.AddRange(OnTheMiddle(run, StairGallery.Dress(run, Flat, FlatVertices, new StairSupport.Shortfall(), null)).Select(h => $"{e} ({e.Kit.Name}): {h}"));
            }
        StairRun flight = StairGallery.ViaductStub.Flight(StairGallery.ViaductStub.Crossing(new Vector2(0f, 0f), Ground + StairGallery.ViaductStairs).ToEnd!.Value, Flat);
        hits.AddRange(OnTheMiddle(flight, StairGallery.Dress(flight, Flat, FlatVertices, new StairSupport.Shortfall(), null)).Select(h => $"viaduct-end flight: {h}"));
        Assert.True(hits.Count == 0, $"{hits.Count} rail(s) or post(s) between lanes: " + string.Join("; ", hits.Take(12)));
    }

    /// <summary>Railing (rails and posts) standing in the walk: its middle inside a walked footprint (a 4 m staircase's rows
    /// taken as one walk across its lanes, StairLanes; a turn's fillers too) by more than <paramref name="inset"/>, at a
    /// height a walker meets it (from under the walking surface there to a walker's height over it).</summary>
    internal static List<string> InTheWalk(StairRun run, List<StructurePiece> dressed, float inset = 0.3f)
    {
        StairKit kit = StairStructures.KitOf(run);
        var walks = new List<StairSupport.Walk>();
        foreach (StructurePiece p in run.Pieces)
            if (StairSupport.WalkOf(p, kit) is StairSupport.Walk w) walks.Add(w);
        var rows = StairLanes.Rows(walks, run.Width);
        var joined = new List<StairSupport.Walk>(walks);
        foreach (List<int> row in rows) joined.Add(StairLanes.Joined(walks, row));
        var found = new List<string>();
        foreach (StructurePiece r in dressed.Where(p => p.Kind is StructurePieceKind.Post or StructurePieceKind.Beam))
        {
            Vector2 at = new(r.Position.x, r.Position.z);
            foreach (StairSupport.Walk w in joined)
            {
                float along = Vector2.Dot(at - w.Back, w.Dir), across = Vector2.Dot(at - w.Back, w.Right);
                if (along < inset || along > w.Depth - inset || FloatBits.Abs(across) > w.Across / 2f - inset) continue;
                float surface = w.Surface(along, kit);
                if (r.Position.y < surface - 0.3f || r.Position.y > surface + 2f) continue;
                found.Add(FormattableString.Invariant($"{r.Prefab} at ({r.Position.x:F2}, {r.Position.y:F2}, {r.Position.z:F2}) yaw {r.YawDegrees:F1}"));
                break;
            }
        }
        return found;
    }

    /// <summary>No rail or post of any 4 m example stands in its walk (every one on its outer edges): a rail half across the
    /// walk at a small turn, a post on the line between lanes (in game, a chain of two 22.5 turns).</summary>
    [Fact]
    public void NoRailingStandsInTheWalk()
    {
        var hits = new List<string>();
        foreach (StairKit? kit in new StairKit?[] { null, StairKit.BlackMarbleWalls })
            foreach (StairGallery.Example e in Composed(kit))
            {
                var (_, run) = Laid(e);
                hits.AddRange(InTheWalk(run, StairGallery.Dress(run, Flat, FlatVertices, new StairSupport.Shortfall(), null)).Select(h => $"{e} ({e.Kit.Name}): {h}"));
            }
        Assert.True(hits.Count == 0, $"{hits.Count} rail(s) or post(s) in the walk: " + string.Join("; ", hits.Take(12)));
    }

    /// <summary>The walked footprints of a staircase as its railing sees them: a wide staircase's rows of stairs joined
    /// (StairLanes), its floors and fillers each their own.</summary>
    private static List<StairSupport.Walk> Footprints(StairRun run)
    {
        StairKit kit = StairStructures.KitOf(run);
        var walks = new List<StairSupport.Walk>();
        foreach (StructurePiece p in run.Pieces)
            if (StairSupport.WalkOf(p, kit) is StairSupport.Walk w) walks.Add(w);
        return walks;
    }

    private static bool Inside(StairSupport.Walk w, Vector2 at, float tolerance)
    {
        float along = Vector2.Dot(at - w.Back, w.Dir), across = Vector2.Dot(at - w.Back, w.Right);
        return along > -tolerance && along < w.Depth + tolerance && FloatBits.Abs(across) < w.Across / 2f + tolerance;
    }

    /// <summary>The open outline of a staircase's walk left unrailed: points every 0.25 m just outside each walked
    /// footprint's edges that no walked footprint holds (the walk's outer boundary), but its foot's and top's openings (within
    /// half its width and a run of where it is recorded to start and end), each with no rail within 0.35 m (a rail's line
    /// along its local x, a level or sloped rail 2 m, a short one 1 m).</summary>
    internal static List<Vector2> Unrailed(StairRun run, List<StructurePiece> dressed)
    {
        List<StairSupport.Walk> walks = Footprints(run);
        var rails = new List<(Vector2 c, Vector2 x, Vector2 z, float hx, float hz)>();
        foreach (StructurePiece r in dressed.Where(p => p.Kind == StructurePieceKind.Beam))
        {
            float hx, hz;
            if (BuriedPieces.BoundsOf(r.Prefab, out Vector3 min, out Vector3 max))
            {
                hx = (max.x - min.x) * 0.5f;
                hz = (max.z - min.z) * 0.5f;
            }
            else
            {
                hx = r.Prefab == StairRailing.ShortRailPrefab ? 0.5f : 1f;
                hz = 0.05f;
            }
            rails.Add((new Vector2(r.Position.x, r.Position.z), StairLayout.Right(r.YawDegrees), StairLayout.Forward(r.YawDegrees), hx, hz));
        }
        static float ToBox(Vector2 p, Vector2 c, Vector2 x, Vector2 z, float hx, float hz)
        {
            Vector2 d = p - c;
            float dx = Mathf.Max(0f, FloatBits.Abs(Vector2.Dot(d, x)) - hx);
            float dz = Mathf.Max(0f, FloatBits.Abs(Vector2.Dot(d, z)) - hz);
            return Mathf.Sqrt(dx * dx + dz * dz);
        }
        float open = run.Width / 2f + StairLayout.PieceRun;
        var gaps = new List<Vector2>();
        foreach (StairSupport.Walk w in walks)
        {
            var edges = new List<(Vector2 from, Vector2 to, Vector2 outward)>
            {
                (w.At(0f, -w.Across / 2f), w.At(w.Depth, -w.Across / 2f), -w.Right), (w.At(0f, w.Across / 2f), w.At(w.Depth, w.Across / 2f), w.Right),
                (w.At(0f, -w.Across / 2f), w.At(0f, w.Across / 2f), -w.Dir), (w.At(w.Depth, -w.Across / 2f), w.At(w.Depth, w.Across / 2f), w.Dir),
            };
            foreach (var (from, to, outward) in edges)
            {
                float length = Vector2.Distance(from, to);
                for (float s = 0.125f; s < length; s += 0.25f)
                {
                    Vector2 p = from + (to - from) * (s / length) + outward * 0.1f;
                    if (walks.Exists(o => Inside(o, p, 0.02f))) continue;
                    if (Vector2.Distance(p, run.From) < open || Vector2.Distance(p, run.To) < open) continue;
                    if (rails.Exists(r => ToBox(p, r.c, r.x, r.z, r.hx, r.hz) <= 0.35f)) continue;
                    gaps.Add(p);
                }
            }
        }
        return gaps;
    }

    /// <summary>A 4 m staircase is railed round its whole open outline, a turn's wedge and a square's sides included, with no
    /// gap but its foot and top (in game, a 45 degree turn's outer side was left open).</summary>
    [Fact]
    public void TheWholeOpenOutlineIsRailed()
    {
        var hits = new List<string>();
        foreach (StairKit? kit in new StairKit?[] { null, StairKit.BlackMarbleWalls })
            foreach (StairGallery.Example e in Composed(kit))
            {
                var (_, run) = Laid(e);
                List<Vector2> gaps = Unrailed(run, StairGallery.Dress(run, Flat, FlatVertices, new StairSupport.Shortfall(), null));
                if (gaps.Count > 0) hits.Add(FormattableString.Invariant($"{e} ({e.Kit.Name}): {gaps.Count * 0.25f:F2} m open, first at ({gaps[0].x - Foot.x:F2}, {gaps[0].y - Foot.y:F2}) from the foot"));
            }
        foreach (string h in hits) _out.WriteLine(h);
        Assert.True(hits.Count == 0, string.Join("; ", hits.Take(12)));
    }

    /// <summary>The clean corner's area (m²) a turn's fillers leave open at <paramref name="width"/>: the wedge between the
    /// piece below and the one above, and the mitre past its chord out to where their outer sides meet, read on a 5 cm grid,
    /// less what the fillers and the two pieces cover.</summary>
    internal static float CornerHole(int steps, float width, bool offFloor)
    {
        Vector2 pivot = new(width / 2f, 0f);
        float from = 0f, to = steps * StairLayout.HeadingStep;
        List<FillerPiece> fillers = StairFiller.Choose(pivot, from, steps, width, offFloor, StairKit.BlackMarble.Fillers);
        Vector2 outerOld = pivot - StairLayout.Right(from) * width, outerNew = pivot - StairLayout.Right(to) * width;
        Vector2 dOld = StairLayout.Forward(from), dNew = StairLayout.Forward(to);
        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
        Vector2 corner = outerOld + dOld * (Cross(outerNew - outerOld, dNew) / Cross(dOld, dNew));
        var below = new FillerPiece("", pivot - StairLayout.Right(from) * (width / 2f) - dOld * StairLayout.PieceRun, from, width, StairLayout.PieceRun);
        var above = new FillerPiece("", pivot - StairLayout.Right(to) * (width / 2f), to, width, StairLayout.PieceRun);
        static bool In(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = Cross(b - a, p - a), d2 = Cross(c - b, p - b), d3 = Cross(a - c, p - c);
            return !((d1 < 0 || d2 < 0 || d3 < 0) && (d1 > 0 || d2 > 0 || d3 > 0));
        }
        const float cell = 0.05f;
        int open = 0;
        for (float x = -8f; x <= 8f; x += cell)
            for (float z = -2f; z <= 10f; z += cell)
            {
                var p = new Vector2(x, z);
                if (!In(p, pivot, outerOld, corner) && !In(p, pivot, corner, outerNew)) continue;
                if (below.Contains(p, 0.01f) || above.Contains(p, 0.01f) || fillers.Exists(f => f.Contains(p, 0.01f))) continue;
                open++;
            }
        return open * cell * cell;
    }

    /// <summary>Most of a 4 m turn's clean corner its fillers leave open, square metres (dev only, my proposal for the gallery):
    /// a turn's corner is filled as far as the kit's pieces reach it (in game, a 67.5 turn's three floors left a large hole).</summary>
    public const float MostCornerHole = 0.1f;

    [Fact]
    public void AFourMetreTurnsCornerIsFilled()
    {
        var holes = new List<string>();
        foreach (bool offFloor in new[] { false, true })
            for (int steps = 1; steps <= 3; steps++)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                float hole = CornerHole(steps, StairGallery.Width, offFloor);
                _out.WriteLine(FormattableString.Invariant($"4 m {steps * 22.5f:0.#} off a {(offFloor ? "floor" : "stair")}: {hole:F2} m² open ({clock.ElapsedMilliseconds} ms)"));
                if (hole > MostCornerHole) holes.Add(FormattableString.Invariant($"{steps * 22.5f:0.#} off a {(offFloor ? "floor" : "stair")}: {hole:F2} m²"));
            }
        Assert.True(holes.Count == 0, string.Join("; ", holes));
    }

    /// <summary>Each 4 m row's inside lanes (StairLanes, read as the support owner reads them on flat ground: the wall side
    /// across the whole row, the outside lane downhill) with that wall side.</summary>
    private static List<(StairSupport.Walk inside, int side)> InsideLanes(StairRun run)
    {
        List<StairSupport.Walk> walks = Footprints(run);
        var inside = new List<(StairSupport.Walk, int)>();
        foreach (List<int> row in StairLanes.Rows(walks, run.Width))
        {
            int side = StairSupport.WallSide(StairLanes.Joined(walks, row), Flat);
            int outside = side > 0 ? row[0] : row[row.Count - 1];
            foreach (int i in row) if (i != outside) inside.Add((walks[i], side));
        }
        return inside;
    }

    /// <summary>A cornice of a column under <paramref name="w"/> itself (course k a metre further toward the wall side, 2 m
    /// lower a course, under either half of a stair), not one of the outside lane's stepping in under it.</summary>
    private static bool OwnColumn(StairSupport.Walk w, int side, StructurePiece c)
    {
        Vector2 at = new(c.Position.x, c.Position.z);
        float along = Vector2.Dot(at - w.Back, w.Dir), across = side * Vector2.Dot(at - w.Back, w.Right);
        if (along < 0f || along > w.Depth) return false;
        foreach (float top in w.Stair ? new[] { w.Underside, w.Underside - 1f } : new[] { w.Underside })
        {
            float k = (top - 1f - c.Position.y) / 2f;
            if (k > -0.01f && FloatBits.Abs(k - Mathf.Round(k)) < 0.01f && FloatBits.Abs(across - Mathf.Round(k)) < 0.05f) return true;
        }
        return false;
    }

    /// <summary>Black marble at 4 m, one wider stair: its cornice columns under the outside (downhill) lane only; each inside
    /// lane walled under its downhill half from its underside down to the outside lane's column as it steps in under it, never
    /// below that column's top; everything held (EveryExampleIsHeldAndRailedByItsKit).</summary>
    [Fact]
    public void TheCantileverIsUnderTheOutsideLaneAndTheInsideLaneIsWalledDownToIt()
    {
        var faults = new List<string>();
        foreach (StairGallery.Example e in Composed().Where(x => !x.Kit.Walled))
        {
            var (_, run) = Laid(e);
            List<StructurePiece> dressed = StairGallery.Dress(run, Flat, FlatVertices, new StairSupport.Shortfall(), null);
            var cornices = dressed.Where(p => p.Prefab is "blackmarble_out_1" or "blackmarble_outcorner").ToList();
            // Wall blocks: not the block under a stair's lower half its own cornice column holds (StairSupport.LayCornices).
            var stairBlocks = Footprints(run).Where(w => w.Stair).Select(w => (at: w.At(0.5f, 0f), y: w.Underside - 0.5f)).ToList();
            var blocks = dressed.Where(p => p.Kind == StructurePieceKind.StairSupport && p.Prefab is "blackmarble_2x1x1" or "blackmarble_1x1"
                && !stairBlocks.Exists(s => Vector2.Distance(s.at, new Vector2(p.Position.x, p.Position.z)) < 0.02f && FloatBits.Abs(s.y - p.Position.y) < 0.02f)).ToList();
            foreach (var (w, side) in InsideLanes(run))
            {
                if (cornices.Exists(c => OwnColumn(w, side, c))) faults.Add($"{e}: a cornice column under an inside lane at {w.Back}");
                // The inside lane's wall (a row standing free of the slope too, StairSupport.StandsFree: walled down to the ground,
                // its outside lane walled under its downhill half): blocks under its downhill half (a metre toward the outside lane), each over the column
                // tops under it.
                var wall = blocks.Where(b =>
                {
                    Vector2 at = new(b.Position.x, b.Position.z);
                    float along = Vector2.Dot(at - w.Back, w.Dir), across = side * Vector2.Dot(at - w.Back, w.Right);
                    return along > 0f && along < w.Depth && across > 0f && across < 1.01f && b.Position.y < w.Underside;
                }).ToList();
                if (w.Underside - Ground >= 1f && wall.Count == 0) faults.Add($"{e}: no wall under an inside lane at {w.Back}");
                // Under its uphill half, the wall's outer face flush with the stair's uphill edge: each block's middle half a
                // metre in from it.
                foreach (StructurePiece b in wall)
                {
                    // Flush where it is some inside lane's own wall (a turned lane's wall may stand in this one's band).
                    Vector2 at = new(b.Position.x, b.Position.z);
                    bool flush = InsideLanes(run).Exists(l => FloatBits.Abs(Vector2.Dot(at - l.inside.Back, l.inside.Dir) - Mathf.Clamp(Vector2.Dot(at - l.inside.Back, l.inside.Dir), 0f, l.inside.Depth)) < 0.01f
                        && FloatBits.Abs(l.side * Vector2.Dot(at - l.inside.Back, l.inside.Right) - 0.5f) < 0.02f);
                    if (!flush) faults.Add(FormattableString.Invariant($"{e}: an inside wall block at ({b.Position.x:F2}, {b.Position.z:F2}) not flush with the uphill edge"));
                }
                foreach (StructurePiece b in wall)
                {
                    Vector2 at = new(b.Position.x, b.Position.z);
                    float under = cornices.Where(c => FloatBits.Abs(Vector2.Dot(at - new Vector2(c.Position.x, c.Position.z), StairLayout.Right(c.YawDegrees))) <= 1.01f
                            && FloatBits.Abs(Vector2.Dot(at - new Vector2(c.Position.x, c.Position.z), StairLayout.Forward(c.YawDegrees))) <= 0.51f && c.Position.y + 1f < b.Position.y)
                        .Select(c => c.Position.y + 1f).DefaultIfEmpty(Ground).Max();
                    if (b.Position.y - 0.5f < under - 0.01f) faults.Add(FormattableString.Invariant($"{e}: an inside wall block at ({b.Position.x:F2}, {b.Position.y:F2}, {b.Position.z:F2}) below the column top {under:F2}"));
                }
            }
        }
        Assert.True(faults.Count == 0, $"{faults.Count}: " + string.Join("; ", faults.Take(10)));
    }

    /// <summary>Black marble's vines at 4 m on the outside (downhill) face, and on both faces of a row standing free of the slope
    /// (walled straight down, StairSupport.StandsFree, its inside lane's wall's uphill face hangs vines
    /// by the same rules): each hung on the outside lane's column or on a wall block's face, none on a column under an inside
    /// lane, none facing uphill but on a free-standing row's inside lane's wall (vines in the Mistlands).</summary>
    [Fact]
    public void VinesHangOnTheOutsideFaceAndOnBothFacesOfAFreeStandingRow()
    {
        var faults = new List<string>();
        int hung = 0;
        int walled = 0;
        int uphill = 0;
        foreach (StairGallery.Example e in Composed())
        {
            var (_, run) = Laid(e);
            List<StructurePiece> dressed = StairGallery.Dress(run, Flat, FlatVertices, new StairSupport.Shortfall(), (x, z) => Heightmap.Biome.Mistlands);
            var cornices = dressed.Where(p => p.Prefab == "blackmarble_out_1").ToList();
            var inside = InsideLanes(run);
            var blocks = dressed.Where(p => p.Prefab is "blackmarble_2x1x1" or "blackmarble_1x1").ToList();
            List<StairSupport.Walk> walks = Footprints(run);
            var sides = new List<(StairSupport.Walk w, int side, bool freeInside)>();
            foreach (List<int> row in StairLanes.Rows(walks, run.Width))
            {
                int s = StairSupport.WallSide(StairLanes.Joined(walks, row), Flat);
                int outside = s > 0 ? row[0] : row[row.Count - 1];
                // Standing free: its outside lane walled straight down, no cornice column of its own.
                bool free = !cornices.Exists(c => OwnColumn(walks[outside], s, c));
                foreach (int i in row) sides.Add((walks[i], s, free && i != outside));
            }
            foreach (StructurePiece v in dressed.Where(p => p.Prefab == Vines.Prefab))
            {
                hung++;
                StructurePiece? host = cornices.FirstOrDefault(c => Vector3.Distance(Vines.OnCorbel(c).Position, v.Position) < 0.01f);
                if (host == null)
                {
                    // On a wall: touching a wall block, facing away from the wall side (downhill) of the row it hangs beside, or
                    // facing uphill off a free-standing row's inside lane's wall.
                    if (!blocks.Exists(b => Vines.Touches(v, b))) { faults.Add($"{e}: a vine on no cornice and no wall at {v.Position}"); continue; }
                    Vector3 into = StructurePlacement.Rotation(v) * new Vector3(0f, 0f, 1f);
                    var (near, side, freeInside) = sides.OrderBy(s => (s.w.At(s.w.Depth / 2f, 0f) - new Vector2(v.Position.x, v.Position.z)).sqrMagnitude).First();
                    if (Vector2.Dot(new Vector2(-into.x, -into.z), near.Right * side) >= 0f)
                    {
                        if (!freeInside) faults.Add($"{e}: a wall vine facing uphill at {v.Position}");
                        uphill++;
                    }
                    walled++;
                    continue;
                }
                if (inside.Exists(l => OwnColumn(l.inside, l.side, host))) faults.Add($"{e}: a vine on an inside lane's column at {v.Position}");
            }
        }
        _out.WriteLine($"{hung} vines, {walled} on walls, {uphill} facing uphill");
        Assert.True(hung > 0, "no vines hung to read");
        Assert.True(walled > 0, "no vines on walls to read");
        Assert.True(uphill > 0, "no vines on a free-standing row's uphill face to read");
        Assert.True(faults.Count == 0, $"{faults.Count}: " + string.Join("; ", faults.Take(10)));
    }

    /// <summary>A vine is dressing (Vines): every gallery staircase, dressed with vines (the Mistlands) or none (no biome to read),
    /// lays every other piece the same, in the same order, its railing and supports alike; and some hang vines.</summary>
    [Fact]
    public void VinesOrNoneEveryOtherPieceIsTheSame()
    {
        int vines = 0;
        foreach (StairGallery.Example e in Composed())
        {
            var (_, run) = Laid(e);
            List<StructurePiece> with = StairGallery.Dress(run, Flat, FlatVertices, new StairSupport.Shortfall(), (x, z) => Heightmap.Biome.Mistlands);
            List<StructurePiece> none = StairGallery.Dress(run, Flat, FlatVertices, new StairSupport.Shortfall(), null);
            Assert.DoesNotContain(none, p => p.Prefab == Vines.Prefab);
            vines += with.Count(p => p.Prefab == Vines.Prefab);
            Assert.Equal(ProceduralRoads.Tests.VineOwnerViaductTests.Sig(none), ProceduralRoads.Tests.VineOwnerViaductTests.Sig(with.Where(p => p.Prefab != Vines.Prefab)));
        }
        Assert.True(vines > 0, "no vines hung");
    }

    /// <summary>The gallery's sites are fixed (no example moved on to other ground): its boxes apart, the rows one after another
    /// north; the pad under them all, its lines' road points reaching every point of it (each line half its width either side,
    /// the lines closer than that).</summary>
    [Fact]
    public void TheSitesAreFixedOnOnePad()
    {
        var start = new Vector2(-310f, -90f);
        List<StairGallery.Site> sites = StairGallery.Layout(start);
        Assert.Equal(StairGallery.Examples().Count, sites.Count);
        Assert.Equal(sites.Select(s => (s.Foot.x, s.Foot.y)), StairGallery.Layout(start).Select(s => (s.Foot.x, s.Foot.y)));
        for (int i = 0; i < sites.Count; i++)
            for (int j = i + 1; j < sites.Count; j++)
            {
                StairGallery.Site a = sites[i], b = sites[j];
                bool apart = a.Max.x <= b.Min.x + 0.01f || b.Max.x <= a.Min.x + 0.01f || a.Max.y <= b.Min.y + 0.01f || b.Max.y <= a.Min.y + 0.01f;
                Assert.True(apart, $"{a.Example} and {b.Example} overlap");
            }
        var pad = StairGallery.Pad(sites);
        foreach (StairGallery.Site s in sites)
            Assert.True(s.Min.x >= pad.min.x && s.Min.y >= pad.min.y && s.Max.x <= pad.max.x && s.Max.y <= pad.max.y);
        Assert.True(StairGallery.PadLineSpacing < StairGallery.PadLineWidth, "lines too far apart to overlap");
        List<RoadSpatialGrid.PlannedPath> lines = StairGallery.PadLines(pad, 80f);
        Assert.All(lines, l => Assert.True(l.Unpainted != null && l.Unpainted.All(u => u) && l.Heights.All(h => h == 80f) && !l.FollowTerrain));
        for (float z = pad.min.y; z <= pad.max.y; z += 0.5f)
            Assert.Contains(lines, l => FloatBits.Abs(l.Points[0].y - z) <= StairGallery.PadLineWidth / 2f);
        Assert.True(lines.Max(l => l.Points[0].y) >= pad.max.y - StairGallery.PadLineWidth / 2f);
        _out.WriteLine(FormattableString.Invariant($"pad x {pad.min.x:F0}..{pad.max.x:F0} z {pad.min.y:F0}..{pad.max.y:F0}: {pad.max.x - pad.min.x:F0} x {pad.max.y - pad.min.y:F0} m, {lines.Count} lines, {lines.Sum(l => l.Points.Count)} points"));
    }

    /// <summary>only=12,19,20 (numbers or names) lays just those, keeping their gallery numbers, packed in one row east from
    /// the start the usual distance apart, on a pad of their own; a word naming none is an error.</summary>
    [Fact]
    public void ASelectionIsLaidInOneRowOfItsOwn()
    {
        Assert.Equal(new[] { 12, 19, 20 }, StairGallery.Select("12,19,20"));
        Assert.Equal(new[] { 12, 19, 20 }, StairGallery.Select("chain-22.5+22.5+22.5+22.5,turns/turn-180-row,19"));
        Assert.Throws<ArgumentException>(() => StairGallery.Select("21"));
        Assert.Throws<ArgumentException>(() => StairGallery.Select("turn-200"));
        var start = new Vector2(-310f, -135f);
        List<StairGallery.Site> sites = StairGallery.Layout(start, null, StairGallery.Select("12,19,20"));
        Assert.Equal(new[] { 12, 19, 20 }, sites.Select(s => s.Number));
        Assert.Equal(new[] { "turns/turn-180-row", "chains/chain-45+45", "chains/chain-22.5+22.5+22.5+22.5" }, sites.Select(s => s.Example.ToString()));
        Assert.All(sites, s => Assert.Equal(sites[0].Foot.y, s.Foot.y, 3));
        Assert.Equal(start.x, sites[0].Foot.x, 3);
        for (int i = 1; i < sites.Count; i++) Assert.Equal(sites[i - 1].Max.x + StairGallery.Between, sites[i].Min.x, 3);
        var (min, max) = StairGallery.Pad(sites);
        Assert.True(max.x - min.x < 100f && min.y >= start.y - StairGallery.PadMargin - 0.01f);
        // The whole gallery's numbers are its order.
        Assert.Equal(Enumerable.Range(1, StairGallery.Examples().Count), StairGallery.Layout(start).Select(s => s.Number));
    }

    /// <summary>A site over ground not known (a Location's footprint whose levelling is not published) is found, at its first
    /// unknown vertex, and so not laid; one over known ground is not.</summary>
    [Fact]
    public void ASiteOverUnknownGroundIsReported()
    {
        Func<int, int, float> ground = (x, z) => x == -148 && z == -20 ? float.NaN : 79.79f;
        Assert.Equal(new Vector2(-148f, -20f), StairGallery.UnknownUnder(new Vector2(-150f, -25f), new Vector2(-140f, -10f), ground));
        Assert.Null(StairGallery.UnknownUnder(new Vector2(-170f, -25f), new Vector2(-150.5f, -10f), ground));
    }

    /// <summary>Every example's box, <see cref="StairGallery.ClearMargin"/> round, is within the road clearing's reach of the
    /// pad's lines or the band's round it (a road point within half a line's width), the whole gallery and a selection alike;
    /// the band's points stand at the ground's own height and none inside the pad.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("12,19,20")]
    public void EveryExampleIsClearedRound(string? selection)
    {
        var start = new Vector2(-310f, -90f);
        List<StairGallery.Site> sites = StairGallery.Layout(start, null, selection == null ? null : StairGallery.Select(selection));
        var pad = StairGallery.Pad(sites);
        Func<float, float, float> ground = (x, z) => 70f + 0.1f * x;
        List<RoadSpatialGrid.PlannedPath> band = StairGallery.ClearLines(pad, ground);
        var points = StairGallery.PadLines(pad, 79.79f).Concat(band).SelectMany(l => l.Points).ToList();
        foreach (var l in band)
            for (int i = 0; i < l.Points.Count; i++)
            {
                Vector2 p = l.Points[i];
                Assert.Equal(ground(p.x, p.y), l.Heights[i], 3);
                Assert.False(p.x > pad.min.x + 0.01f && p.x < pad.max.x - 0.01f && p.y > pad.min.y + 0.01f && p.y < pad.max.y - 0.01f, $"band point {p} inside the pad");
                Assert.True(l.Unpainted![i]);
                Assert.False(l.FollowTerrain); // a followed line is stored paint only (RoadSpatialGrid.AddPlan): not cleared, painted
            }
        // Cells of 2 m, so a nearest point is looked up near each sample only.
        var cells = points.GroupBy(p => (Mathf.FloorToInt(p.x / 2f), Mathf.FloorToInt(p.y / 2f))).ToDictionary(g => g.Key, g => g.ToList());
        float reach = StairGallery.PadLineWidth / 2f;
        foreach (StairGallery.Site s in sites)
            for (float x = s.Min.x - StairGallery.ClearMargin; x <= s.Max.x + StairGallery.ClearMargin; x += 1f)
                for (float z = s.Min.y - StairGallery.ClearMargin; z <= s.Max.y + StairGallery.ClearMargin; z += 1f)
                {
                    var at = new Vector2(x, z);
                    bool near = false;
                    for (int dx = -2; dx <= 2 && !near; dx++)
                        for (int dz = -2; dz <= 2 && !near; dz++)
                            if (cells.TryGetValue((Mathf.FloorToInt(x / 2f) + dx, Mathf.FloorToInt(z / 2f) + dz), out var cell))
                                near = cell.Exists(p => Vector2.Distance(p, at) <= reach);
                    Assert.True(near, $"{s.Example}: ({x:F0}, {z:F0}) out of the clearing's reach");
                }
    }

    private static string Said(StairTurns.Turn t) => FormattableString.Invariant($"{t.Kind} {t.Degrees:F1}");

    /// <summary>road_stairs_turns reads every turn off a staircase's laid pieces: a small turn stair to stair, each of a
    /// chain's, a 4 m and a 2 m turn over 90 off the square's side, a switchback; and a landing turned floor on floor then
    /// stair off floor (as the network's search turns one: StairLayout's floor-on-floor and join limits) as each of its turns
    /// and the whole turn over it.</summary>
    [Fact]
    public void EveryTurnIsReadOffTheLaidPieces()
    {
        List<string> Turns(string name, float width = StairGallery.Width)
        {
            StairGallery.Example e = StairGallery.Examples(StairKit.Stone).Single(x => x.ToString() == name);
            return StairTurns.Of(StairGallery.Run(e, Foot, Ground, Flat, width)).ConvertAll(Said);
        }
        Assert.Equal(new[] { "StairToStair 45.0" }, Turns("turns/turn-45"));
        Assert.Equal(new[] { "StairToStair 22.5", "StairToStair 22.5" }, Turns("chains/chain-22.5+22.5"));
        Assert.Equal(new[] { "OffAFloor 135.0" }, Turns("turns/turn-135"));
        Assert.Equal(new[] { "OffAFloor 157.5" }, Turns("turns/turn-157.5"));
        Assert.Equal(new[] { "OffAFloor 90.0" }, Turns("turns/turn-90"));
        Assert.Contains("Switchback 180.0", Turns("turns/turn-180-row"));
        // A landing as the search turns one: a floor on, a floor turned 45 over it, a stair turned 90 off it.
        var kinds = new[] { StairPieceKind.Stair, StairPieceKind.Landing, StairPieceKind.Landing, StairPieceKind.Stair, StairPieceKind.Stair };
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), Ground, new[] { 0f, 0f, 45f, 135f, 135f }, StairKit.BlackMarble, Flat, kinds);
        StairRun run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 0f), StairGallery.Width, plan, StairKit.BlackMarble);
        Assert.Equal(new[] { "FloorOnFloor 45.0", "OffAFloor 90.0", "OverALanding 135.0" }, StairTurns.Of(run).ConvertAll(Said));
    }


    /// <summary>Every turn over 90 (and a 180 opened): the 90's square (the 180's two squares side by side, 90 + 90,
    /// the 90's move twice) laid as the 90 lays it, then the wedge at the square's side, then the stair turned the whole way
    /// at once (90 + the rest; 180 less the small turn, opened): no stair leaving the side straight first; railed round its outline, held.</summary>
    [Theory]
    [InlineData(5, 4f)]
    [InlineData(6, 4f)]
    [InlineData(7, 4f)]
    public void ATurnOverNinetyIsTheSquareTheWedgeThenTheTurnedStair(int steps, float width)
    {
        StairGallery.Example Named(string name) => StairGallery.Examples().Single(x => x.ToString() == name);
        string Deg(float v) => v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        string over = $"turns/turn-{Deg(steps * 22.5f)}";
        StairRun base90 = StairGallery.Run(Named("turns/turn-90"), Foot, Ground, Flat, width);
        StairRun run = StairGallery.Run(Named(over), Foot, Ground, Flat, width);
        // As the 90 (the 180) up to its last floor.
        int squares = base90.Pieces.FindLastIndex(p => p.Kind == StructurePieceKind.StairFloor) + 1;
        Assert.Equal(base90.Pieces.Take(squares).Select(p => (p.Prefab, p.Position, p.YawDegrees)), run.Pieces.Take(squares).Select(p => (p.Prefab, p.Position, p.YawDegrees)));
        // Then the wedge's fillers, then the stair turned the whole way.
        var after = run.Pieces.Skip(squares).ToList();
        int firstStair = after.FindIndex(p => p.Kind == StructurePieceKind.StairStep);
        Assert.True(firstStair > 0, $"{over}: no wedge before the turned stair");
        Assert.All(after.Take(firstStair), p => Assert.Equal(StructurePieceKind.StairFiller, p.Kind));
        float floor = Ground + StairGallery.Before * StairLayout.PieceRise;
        float whole = steps * StairLayout.HeadingStep;
        var fromFloor = run.Pieces.Where(p => p.Kind == StructurePieceKind.StairStep && FloatBits.Abs(p.Position.y - floor) < 0.01f).ToList();
        Assert.Equal(Mathf.RoundToInt(width / StairLayout.PieceRun), fromFloor.Count);
        Assert.All(fromFloor, p => Assert.True(FloatBits.Abs(RailingCatalogue.Delta(StairLayout.Wrap(p.YawDegrees + 180f), whole)) < 0.01f, $"{over}: a stair off the floor at {p.YawDegrees + 180f}, not {whole}"));
        Assert.Contains(StairTurns.Of(run).ConvertAll(Said), s => s == FormattableString.Invariant($"OffAFloor {whole:F1}"));
        List<StructurePiece> dressed = StairGallery.Dress(run, Flat, FlatVertices, new StairSupport.Shortfall(), null);
        Assert.NotEmpty(dressed);
        Assert.Empty(Unrailed(run, dressed));
        Assert.Empty(InTheWalk(run, dressed));
    }
    /// <summary>A flat Mistlands world, for the viaduct's solve.</summary>
    private sealed class FlatMist : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => Mathf.Abs(wx) > 400f || Mathf.Abs(wy) > 400f ? 0f : Ground;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 76;
    }

    /// <summary>The viaduct end: the stub laid by its owner and held, its deck met level (no end stairs of its own: a short
    /// end's steps are the deck flight's), and the 4 m flight down off its edge straight on, no landing, its top tread's edge
    /// on the deck's edge at its height, in the staircase kit's wooden railing; its foot on the ground; held.</summary>
    [Fact]
    public void AViaductDecksEndWalksOffOntoAFlight()
    {
        var world = new FlatMist();
        _scope.WithWorld(world);
        float deck = Ground + StairGallery.ViaductStairs * StairLayout.PieceRise;
        var (crossing, viaduct, report) = StairGallery.ViaductStub.Aligned(new Vector2(0f, 0f), deck, world, TestRecord.Current);
        _out.WriteLine($"viaduct: {viaduct.Count} pieces ({string.Join(", ", viaduct.GroupBy(p => p.Prefab).Select(g => $"{g.Count()} {g.Key}"))}), unheld {report.Unheld.Count}");
        Assert.NotEmpty(viaduct);
        Assert.Empty(report.Unheld);
        StructureEnds.End far = crossing.ToEnd!.Value;
        Assert.Equal(0, far.Steps);
        float edgeAlong = crossing.Along(far.Edge), meetAlong = crossing.Along(far.Meet);
        // The deck reaches its far edge, met level: no end stairs of its own (a short end's steps are the deck flight's).
        Assert.Equal(edgeAlong, StairGallery.ViaductStub.FarEdge(crossing, viaduct), 2);
        Assert.DoesNotContain(viaduct, p => p.Prefab == DvergrViaduct.StepPrefab);
        StairRun run = StairGallery.ViaductStub.Flight(far, Flat);
        var steps = run.Pieces.Where(p => p.Kind == StructurePieceKind.StairStep).ToList();
        Assert.Equal(2 * StairGallery.ViaductStairs, steps.Count);
        Assert.DoesNotContain(run.Pieces, p => p.Kind == StructurePieceKind.StairFloor);
        var top = steps.Where(p => FloatBits.Abs(p.Position.y + StairLayout.PieceRise - far.MeetHeight) < 0.001f).ToList();
        Assert.Equal(2, top.Count);
        foreach (StructurePiece p in top) Assert.Equal(meetAlong + StairLayout.PieceRun / 2f, crossing.Along(new Vector2(p.Position.x, p.Position.z)), 3);
        Assert.True(StairLayout.Walkable(steps.Min(p => p.Position.y), Ground));
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> dressed = StairGallery.Dress(run, Flat, FlatVertices, shortfall, null);
        Assert.NotEmpty(dressed);
        Assert.Empty(shortfall.Unheld);
        Assert.Empty(shortfall.Falling);
        Assert.Contains(dressed, p => p.Kind == StructurePieceKind.Beam);
    }


    /// <summary>A 4 m 45 degree turn's corner railed as by hand (the gallery's turn-45, chains 45+22.5, 22.5+45 and 45+45): each
    /// flight's edge run on to the corner in a 2 m rail ending on it, at both heights, not 1 m rails.</summary>
    [Theory]
    [InlineData("turns/turn-45", "-2,4.657;-1.293,6.364", "-2,5.157;-1.646,6.010", 2f)]
    [InlineData("chains/chain-45+22.5", "-2,4.657;-1.293,6.364", "-2,5.157;-1.646,6.010", 2f)]
    [InlineData("chains/chain-22.5+45", "0.628,9.292;-0.679,7.985", "-0.488,8.447;0.166,9.101", 3f)]
    [InlineData("chains/chain-45+45", "-2,4.657;-1.293,6.364", "-2,5.157;-1.647,6.010", 2f)]
    [InlineData("chains/chain-45+45", "2.757,9.414;1.050,8.707", "1.404,9.061;2.257,9.414", 3f)]
    public void AFortyFiveDegreeCornerIsRailedInTwoMetreRails(string name, string beams, string gone, float lowest)
    {
        StairGallery.Example e = StairGallery.Examples(StairKit.Stone).Single(x => x.ToString() == name);
        var (_, run) = Laid(e);
        List<StructurePiece> dressed = StairGallery.Dress(run, Flat, FlatVertices, new StairSupport.Shortfall(), null);
        static float R(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
        foreach (string b in beams.Split(';'))
        {
            string[] v = b.Split(',');
            foreach (float tier in new[] { 0f, 1f })
            {
                var at = new Vector3(Foot.x + R(v[0]), Ground + lowest + tier, Foot.y + R(v[1]));
                Assert.True(dressed.Exists(p => p.Prefab == BridgeLayout.BeamPrefab && Vector3.Distance(p.Position, at) < 0.01f),
                    $"{name}: no 2 m rail at local ({v[0]}, {lowest + tier}, {v[1]})");
            }
        }
        foreach (string g in gone.Split(';'))
        {
            string[] v = g.Split(',');
            Assert.DoesNotContain(dressed, p => p.Prefab == StairRailing.ShortRailPrefab
                && new Vector2(p.Position.x - Foot.x - R(v[0]), p.Position.z - Foot.y - R(v[1])).magnitude < 0.01f);
        }
    }

    /// <summary>A flat Plains world, for the stone bridge's solve.</summary>
    private sealed class FlatPlains : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => Mathf.Abs(wx) > 400f || Mathf.Abs(wy) > 400f ? 0f : Ground;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Plains;
        public override int GetSeed() => 76;
    }

    /// <summary>A stone gallery's pieces: the stone kit's own ("stone_") and the staircases' wooden railing, as every kit's.</summary>
    private static bool StoneKitPiece(StructurePiece p) =>
        p.Prefab.StartsWith("stone_", StringComparison.Ordinal) || p.Prefab.StartsWith("wood_", StringComparison.Ordinal);

    /// <summary>kit=stone: the same examples as black marble's, in the same order and at the same sites (so the two galleries'
    /// numbers match), every one in stone: its walled flight walled in stone, its turns and chains in stone, the cornice
    /// flight's site kept but not laid (stone has no cornices), the viaduct end a stone bridge.</summary>
    [Fact]
    public void TheStoneGalleryHasEveryExampleOfTheBlackMarbleOne()
    {
        List<StairGallery.Example> stone = StairGallery.Examples(StairKit.Stone), marble = StairGallery.Examples();
        Assert.Equal(marble.ConvertAll(e => e.ToString()), stone.ConvertAll(e => e.ToString()));
        Assert.All(stone, e => Assert.Same(StairKit.Stone, e.Kit));
        Assert.Equal(new[] { "straight/cornices" }, stone.Where(e => e.Missing != null).Select(e => e.ToString()));
        Assert.DoesNotContain(marble, e => e.Missing != null);
        Assert.Same(StairKit.Stone, StairGallery.TurnsKit(StairKit.Stone, walls: true));
        Assert.Same(StairKit.BlackMarbleWalls, StairGallery.TurnsKit(StairKit.BlackMarble, walls: true));
        Assert.Equal(StairGallery.Layout(new Vector2(0f, 0f)).ConvertAll(s => (s.Number, s.Foot)),
            StairGallery.Layout(new Vector2(0f, 0f), StairKit.Stone).ConvertAll(s => (s.Number, s.Foot)));
    }

    /// <summary>Every example of the stone gallery laid (but the cornice flight's gap) with only the stone kit's pieces and
    /// the wooden railing, held by the game's support rule, railed round its open outline, no rail in the walk; the viaduct
    /// end's stub a stone bridge solved by its owner, held, its deck stopping on its recorded end at the deck's height, its stone
    /// flight off the deck's edge refused on the flat pad (over the wall's height, as generation refuses it).</summary>
    [Fact]
    public void TheStoneGalleryLaysEveryRowWithOnlyStonePieces()
    {
        var world = new FlatPlains();
        _scope.WithWorld(world);
        var hits = new List<string>();
        var refused = new List<string>();
        foreach (StairGallery.Example e in StairGallery.Examples(StairKit.Stone))
        {
            if (e.Missing != null) continue;
            var laid = new List<StructurePiece>();
            StairRun run;
            if (e.OffAViaduct)
            {
                float deck = Ground + StairGallery.ViaductStairs * StairLayout.PieceRise;
                var (crossing, stub, report) = StairGallery.ViaductStub.Aligned(new Vector2(0f, 0f), deck, world, TestRecord.Current, StairKit.Stone);
                _out.WriteLine($"{e} stub: {stub.Count} pieces ({string.Join(", ", stub.GroupBy(p => p.Prefab).Select(g => $"{g.Count()} {g.Key}"))}), unheld {report.Unheld.Count}");
                Assert.NotEmpty(stub);
                Assert.Empty(report.Unheld);
                Assert.Equal(BridgeStructures.Kit.Stone, crossing.Kit);
                StructureEnds.End far = crossing.ToEnd!.Value;
                Assert.Equal(0, far.Steps);
                float edgeAlong = crossing.Along(far.Edge), meetAlong = crossing.Along(far.Meet);
                Assert.Equal(edgeAlong, StairGallery.ViaductStub.FarEdge(crossing, stub), 2);
                Assert.All(stub.Where(p => p.Kind == StructurePieceKind.Deck), p => Assert.Equal(deck - BridgeLayout.StoneFloorDepth * 0.5f, p.Position.y, 3));
                Assert.DoesNotContain(stub, p => p.Prefab == BridgeLayout.StoneStairPrefab);
                Assert.Contains(stub, p => p.Prefab == BridgeLayout.StoneArchPrefab);
                run = StairGallery.ViaductStub.Flight(far, Flat, StairKit.Stone);
                Assert.Equal(2 * StairGallery.ViaductStairs, run.Pieces.Count(p => p.Kind == StructurePieceKind.StairStep));
                Assert.DoesNotContain(run.Pieces, p => p.Kind == StructurePieceKind.StairFloor);
                laid.AddRange(stub);
            }
            else run = StairGallery.Run(e, Foot, Ground, Flat);
            var shortfall = new StairSupport.Shortfall();
            List<StructurePiece> dressed = StairGallery.Dress(run, Flat, FlatVertices, shortfall, null);
            laid.AddRange(dressed);
            var supports = dressed.Where(p => p.Kind == StructurePieceKind.StairSupport).ToList();
            _out.WriteLine($"{e} ({e.Kit.Name}): {dressed.Count} pieces, {supports.Count} supports ({string.Join(", ", supports.GroupBy(p => p.Prefab).Select(g => $"{g.Count()} {g.Key}"))}); " +
                $"unheld {shortfall.Unheld.Count}, falling {shortfall.Falling.Count}, short walls {shortfall.ShortWalls.Count}");
            // Stone holds a piece over the wall's height only by a corbel arch off a face (StairSupport.Choose): on the flat
            // pad there is none, so an example climbing past it is refused by its kit, never laid unheld (reject, never protect).
            bool overTheWall = run.Pieces.Exists(p => p.Kind == StructurePieceKind.StairStep && p.Position.y - Ground > StairSupport.WallHeight);
            if (overTheWall)
            {
                refused.Add(e.ToString());
                if (dressed.Count > 0) hits.Add($"{e}: over the wall's height on flat ground but laid");
                else if (shortfall.Unheld.Count == 0) hits.Add($"{e}: refused with nothing unheld");
                continue;
            }
            if (dressed.Count == 0) { hits.Add($"{e}: refused by its kit"); continue; }
            if (shortfall.Unheld.Count > 0 || shortfall.Falling.Count > 0) hits.Add($"{e}: unheld {shortfall.Unheld.Count}, falling {shortfall.Falling.Count}");
            foreach (StructurePiece p in laid.Where(p => !StoneKitPiece(p)).GroupBy(p => p.Prefab).Select(g => g.First())) hits.Add($"{e}: a {p.Prefab}");
            if (!supports.Exists(p => p.Prefab == "stone_wall_2x1")) hits.Add($"{e}: no stone wall");
            if (!dressed.Exists(p => p.Kind == StructurePieceKind.Beam)) hits.Add($"{e}: no railing");
            if (!e.OffAViaduct)
            {
                List<Vector2> gaps = Unrailed(run, dressed);
                if (gaps.Count > 0) hits.Add(FormattableString.Invariant($"{e}: {gaps.Count * 0.25f:F2} m open, first at ({gaps[0].x - Foot.x:F2}, {gaps[0].y - Foot.y:F2})"));
                List<string> inWalk = InTheWalk(run, dressed);
                if (inWalk.Count > 0) hits.Add($"{e}: {inWalk.Count} in the walk, first {inWalk[0]}");
            }
        }
        foreach (string h in hits) _out.WriteLine(h);
        // The examples climbing past the wall's height: the viaduct end's flight, its six stairs from the deck's edge, and the chain of four small turns, a stair more per turn.
        Assert.Equal(new[] { "straight/viaduct-end", "chains/chain-22.5+22.5+22.5+22.5" }, refused);
        Assert.True(hits.Count == 0, string.Join("; ", hits.Take(12)));
    }

    /// <summary>A stone bridge laid at its banks' deck through the gallery's way in is the network's own, piece for piece (the
    /// deck height given is the stub's alone; no network's bridge is laid so).</summary>
    [Fact]
    public void AStoneBridgeAtItsBanksDeckIsTheNetworks()
    {
        var world = new FlatPlains();
        _scope.WithWorld(world);
        RoadCrossing c = StairGallery.ViaductStub.Crossing(new Vector2(0f, 0f), Ground + 6f, kit: StairKit.Stone);
        static string Key(StructurePiece p) => FormattableString.Invariant($"{p.Prefab} {p.Position.x:R} {p.Position.y:R} {p.Position.z:R} {p.YawDegrees:R}");
        List<string> network = BridgeLayout.SolveStoneComplete(c, world, 76, TestRecord.Current).ConvertAll(Key);
        Assert.NotEmpty(network);
        Assert.Equal(network, BridgeLayout.SolveStoneCompleteAt(c, world, 76, BridgeLayout.WoodDeckHeight(c, world), TestRecord.Current).ConvertAll(Key));
    }

    /// <summary>A kit three stairs wide (6 m) is data (StairWidth): the straight flight with its landing, the 90 and the 180
    /// are laid by the same moves, turned by their angle, three lanes to a row, every piece reached within the walk rule from
    /// the ground at the foot, no walked piece over another, dressed with no open outline and no railing in the walk; the
    /// road's end on the top row's middle is read as that row (RoadStairRuns.TopAt), its square end landing as deep as wide.</summary>
    [Theory]
    [InlineData("straight/cornices")]
    [InlineData("turns/turn-90")]
    [InlineData("turns/turn-180")]
    public void ASixMetreKitIsLaidByTheSameMoves(string name)
    {
        const float width = 3f * StairLayout.PieceRun;
        StairGallery.Example e = StairGallery.Examples(StairKit.Stone).Single(x => x.ToString() == name);
        StairPlan plan = StairGallery.Compose(e, Foot, Ground, width).Lay(e.Kit, Flat);
        StairRun run = StairGallery.Run(e, Foot, Ground, Flat, width);
        Assert.True(FloatBits.Abs(RailingCatalogue.Delta(StairLayout.Wrap(plan.StartHeading + e.Turn), plan.EndHeading)) < 0.01f,
            $"{e}: leaves on {plan.EndHeading}, not turned {e.Turn}");
        Assert.Equal(0, plan.Pieces.Count(p => p.Kind == StairPieceKind.Stair) % 3);
        Assert.Equal(0, plan.Pieces.Count(p => p.Kind == StairPieceKind.Landing) % 3);

        var walked = plan.Pieces.Where(p => p.Kind is StairPieceKind.Stair or StairPieceKind.Landing).ToList();
        for (int i = 0; i < walked.Count; i++)
            for (int j = i + 1; j < walked.Count; j++)
            {
                StairPiece a = walked[i], b = walked[j];
                Assert.False(StairLayout.Footprints(new Vector2(a.Position.x, a.Position.z), a.YawDegrees, 2f, 2f,
                    new Vector2(b.Position.x, b.Position.z), b.YawDegrees, 2f, 2f), $"{e}: {a.Prefab} at {a.Position} over {b.Prefab} at {b.Position}");
            }

        var reached = new List<float> { Ground };
        var left = run.Pieces.Where(p => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller).ToList();
        for (bool grew = true; grew && left.Count > 0;)
        {
            grew = false;
            foreach (StructurePiece p in left.ToList())
            {
                float from = p.Kind == StructurePieceKind.StairStep ? p.Position.y : StairGallery.Surface(p, e.Kit);
                if (!reached.Exists(r => StairLayout.Walkable(r, from))) continue;
                reached.Add(StairGallery.Surface(p, e.Kit));
                left.Remove(p);
                grew = true;
            }
        }
        Assert.True(left.Count == 0, $"{e}: {left.Count} piece(s) no walk reaches");
        Assert.Equal(Ground + plan.Rise, StairGallery.Top(run), 3);

        var walks = run.Pieces.Where(p => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor)
            .Select(p => StairSupport.WalkOf(p, e.Kit)).OfType<StairSupport.Walk>().ToList();
        List<List<int>> rows = StairLanes.Rows(walks, width);
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal(3, r.Count));

        var end = new Vector2(plan.End.x, plan.End.z);
        StairContinuation? top = RoadStairRuns.TopAt(end, plan.End.y, run.Pieces, width);
        Assert.True(top.HasValue, $"{e}: no top row at {end}");
        Assert.True(Vector2.Distance(top!.Value.Edge, end) < 0.05f, $"{e}: top edge {top.Value.Edge}, end {end}");
        Assert.Equal(width, StairEnds.SquareEndDepth(width), 3);

        List<StructurePiece> dressed = StairGallery.Dress(run, Flat, FlatVertices, new StairSupport.Shortfall(), null);
        Assert.NotEmpty(dressed);
        Assert.Empty(Unrailed(run, dressed));
        Assert.Empty(InTheWalk(run, dressed));
    }
}
