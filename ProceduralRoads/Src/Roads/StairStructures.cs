using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The road that meets one end of a staircase (StairRun.FromRoad, ToRoad): that road's own points, in its order from the
/// staircase's end outward, as it was planned and stored (<see cref="Of"/>). Its identity is its points' positions; their
/// heights are read from the network as it stands (<see cref="Stored"/>), so what a landing raised (RoadSpatialGrid.SetRoadHeights)
/// or an append moved (RoadSpatialGrid.PublishAppend) is what it reads, never the profile as it was planned. Saved with the
/// staircase (StairStructures.Serialize).
/// </summary>
public sealed class StairRoad
{
    /// <summary>The road's stored points, from the staircase's end outward.</summary>
    public readonly List<Vector2> Points;

    public StairRoad(List<Vector2> points) { Points = points; }

    /// <summary>The road meeting a staircase's end that <paramref name="piece"/> starts at (<paramref name="atStart"/>) or
    /// ends at.</summary>
    internal static StairRoad Of(RoadSpatialGrid.PlannedPath piece, bool atStart)
    {
        var points = new List<Vector2>(piece.Points);
        if (!atStart) points.Reverse();
        return new StairRoad(points);
    }

    /// <summary>Its points as the network stores them now, in order, and before its road is stored as they will be
    /// (RoadTerrainModifier.StoredAt, inside RoadTerrainModifier.AsStored); null where any is not.</summary>
    internal RoadSpatialGrid.RoadPoint[]? Stored() => RoadTerrainModifier.StoredAt(Points);
}

/// <summary>One staircase in the network: its pieces and the space each walked piece needs clear of rock.</summary>
public sealed class StairRun
{
    public Vector2 From;
    public Vector2 To;
    public float Width;
    /// <summary>A staircase onto a location's landing (built with its road): its clearance never carves or removes a rock standing in a location's
    /// footprint that is the location's own (a frost cave's boulders are likely
    /// part of its prefab).</summary>
    public bool KeepsLocationRocks;
    /// <summary>Where the road meets the staircase at <see cref="From"/>'s end and at <see cref="To"/>'s, its own last point
    /// there, where that is not the end itself; null: the end itself. A road's own staircase is recorded between the path
    /// points it climbs, and the road stops on its foot and on the far edge of the top landing laid on past them (staircase
    /// -1880,6632 -> -1944,6608: the road came onto its landing at -1882.8,6634.0, 3.4 m on from the recorded end).</summary>
    public Vector2? FromMeet, ToMeet;
    /// <summary>The road that meets <see cref="From"/>'s end and <see cref="To"/>'s (<see cref="StairRoad"/>): that road's own
    /// stored points from the end outward (RoadNetworkGenerator.RunOf, from RoadSpatialGrid.PlannedPath.StairAtStart and
    /// StairAtEnd; a landing's moved end, the landing's road: RoadStairRuns.MeetLanding). What the end audit reads a foot's
    /// road's slope on (StairEnds.OntoItsRoad) and the one road a landing onto the flight raises with it
    /// (RoadStairRuns.Land). Saved with the run. Null where it is not known: no road planned to that end, the road's end
    /// there not kept (RoadRide.Own).</summary>
    public StairRoad? FromRoad, ToRoad;
    /// <summary>The kit it was laid in, decided once when laid: the one its pieces stand in (StairKit.ForPlan); null for a
    /// run read from a record without it, whose pieces name their kit.</summary>
    public StairKit? Kit;
    /// <summary>The <see cref="StairLayout.LayoutVersion"/> that laid it.</summary>
    public int Layout = StairLayout.LayoutVersion;
    /// <summary>A flight off a viaduct's deck (StructureEnds.Flight): its top is the
    /// deck's end, its edge, the way onto the deck and the deck's walking surface there. The end reader meets its top on the
    /// deck as on a staircase's floor (<see cref="StairStructures.MetAtEnds(StairRun, IEnumerable{StairRun})"/>). Not saved.</summary>
    public (Vector2 Edge, Vector2 Up, float Height)? DeckTop;
    public readonly List<StructurePiece> Pieces = new();
    /// <summary>The island worker that laid it (<see cref="CrossIslandReads.Tag"/>): another island's worker does not see it.
    /// 0 for none. Not saved.</summary>
    public int Island;

    /// <summary>The kit's name for listings: the stored kit, else the one its first step names.</summary>
    public string KitName => Kit?.Name ?? (Pieces.Find(p => p.Kind == StructurePieceKind.StairStep)?.Prefab.Split('_')[0] ?? "?");

    /// <summary>Its two ends, From's then To's, as the kits meet them (<see cref="StairKit.Dress"/>): the one owner of where a
    /// staircase meets its road or its location. To's end is a location's landing where the staircase is one onto a location
    /// (<see cref="KeepsLocationRocks"/>): an entry's or an approach's runs from the road's end to the location (RoadStairRuns.Span).</summary>
    public StairEnd[] Ends => new[] { new StairEnd(From, FromMeet ?? From, atLocation: false),
        new StairEnd(To, ToMeet ?? To, KeepsLocationRocks, KeepsLocationRocks ? RoadStairRuns.LocationOf(this) : null) };

    public override string ToString() => System.FormattableString.Invariant($"{KitName} staircase {From} -> {To}, {Pieces.Count} pieces");

    /// <summary>Whether a walked piece of it (a step or a floor) may stand within <paramref name="reach"/> across of the box
    /// <paramref name="min"/>..<paramref name="max"/>: its walked pieces' box comes that close (a cheap test before any piece by
    /// piece one; no allocation).</summary>
    public bool WalkedNear(Vector2 min, Vector2 max, float reach)
    {
        float minX = float.PositiveInfinity, minZ = float.PositiveInfinity, maxX = float.NegativeInfinity, maxZ = float.NegativeInfinity;
        foreach (StructurePiece p in Pieces)
        {
            if (p.Kind is not (StructurePieceKind.StairStep or StructurePieceKind.StairFloor)) continue;
            minX = Mathf.Min(minX, p.Position.x); maxX = Mathf.Max(maxX, p.Position.x);
            minZ = Mathf.Min(minZ, p.Position.z); maxZ = Mathf.Max(maxZ, p.Position.z);
        }
        return minX <= max.x + reach && maxX >= min.x - reach && minZ <= max.y + reach && maxZ >= min.y - reach;
    }
    public readonly List<StairClearance> Clearances = new();
    /// <summary>The finished ground the run was settled on (<see cref="StairStructures.Settle"/>), which every terrain write
    /// levels to under it (<see cref="StructureGround.Held"/>); empty until it is settled.</summary>
    public readonly List<GroundPin> Ground = new();

    /// <summary>A run from a finished plan. The plan's cuts are not kept here:
    /// they go into the network as cut-only road points, which the road terrain
    /// writer applies as zones load.</summary>
    public static StairRun FromPlan(Vector2 from, Vector2 to, float width, StairPlan plan, StairKit? kit = null)
    {
        var run = new StairRun { From = from, To = to, Width = width, Kit = kit };
        foreach (StairPiece p in plan.Pieces)
            run.Pieces.Add(LaidPiece(p));
        run.Clearances.AddRange(plan.Clearances);
        return run;
    }

    /// <summary>A layout's piece as the run lays it (<see cref="FromPlan"/>; <see cref="PieceOf"/> the other way): a stair a
    /// step, a landing a floor, a filler a filler, anything else a support.</summary>
    internal static StructurePiece LaidPiece(StairPiece p) => new()
    {
        Kind = p.Kind switch
        {
            StairPieceKind.Stair => StructurePieceKind.StairStep,
            StairPieceKind.Landing => StructurePieceKind.StairFloor,
            StairPieceKind.Filler => StructurePieceKind.StairFiller,
            _ => StructurePieceKind.StairSupport,
        },
        Prefab = p.Prefab,
        Position = p.Position,
        YawDegrees = p.YawDegrees,
        Cantilevered = p.Cantilevered,
        Sunk = p.Sunk,
    };

    /// <summary>A laid run's piece as the layout's (<see cref="FromPlan"/>'s the other way): a step a stair, a floor a landing,
    /// a filler a filler, anything else a support.</summary>
    internal static StairPiece PieceOf(StructurePiece p) => new()
    {
        Kind = p.Kind switch
        {
            StructurePieceKind.StairStep => StairPieceKind.Stair,
            StructurePieceKind.StairFloor => StairPieceKind.Landing,
            StructurePieceKind.StairFiller => StairPieceKind.Filler,
            _ => StairPieceKind.Support,
        },
        Prefab = p.Prefab, Position = p.Position, YawDegrees = p.YawDegrees, Cantilevered = p.Cantilevered, Sunk = p.Sunk,
    };
}

/// <summary>One end of a staircase (<see cref="StairRun.Ends"/>): the point it was recorded at, where the road comes onto it
/// (<see cref="Meet"/>: the road's last point, or the location's ground the staircase ends on), and whether it ends on a
/// location's landing instead of a road.</summary>
public readonly struct StairEnd
{
    public readonly Vector2 At, Meet;
    public readonly bool AtLocation;
    /// <summary>At a location's landing, the point the staircase comes into there (RoadStairRuns.LocationOf: the way in), which
    /// its railing leaves open (StairRailing.Ways.Into); null for none.</summary>
    public readonly Vector2? Into;

    public StairEnd(Vector2 at, Vector2 meet, bool atLocation, Vector2? into = null)
    {
        At = at; Meet = meet; AtLocation = atLocation; Into = atLocation ? into : null;
    }
}

/// <summary>
/// Staircases as a structure source. Unlike a bridge, a staircase's layout is not
/// recomputed from the network on demand: a valley-to-summit plan takes seconds,
/// which a zone load cannot wait for. So each run's layout is made once, when the
/// run is added, and saved with the network with its clearances and the ground it
/// was settled on (<see cref="Serialize"/>). Its kit's pieces are laid over the
/// layout when its first zone is built, as a bridge's are solved, and saved then
/// (<see cref="Build"/>, <see cref="BuiltStairs"/>): every later zone lays the saved
/// pieces, and a staircase nobody has reached takes the kits of the build that
/// reaches it. Pure logic.
/// </summary>
public sealed class StairStructures : IStructureSource
{
    private static readonly List<StairRun> s_runs = new();
    /// <summary>Pathfinding cells a generated road climbed on a staircase, so a
    /// later road over the same ground walks that staircase instead of laying a
    /// second beside it. Generation only: never saved.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int), int> s_cells = new(CellPairComparer.Instance);

    private sealed class PlanningOverlay
    {
        internal readonly StairRun[] Runs;
        internal readonly HashSet<(int, int)> StandingCells;
        internal PlanningOverlay(StairRun[] runs, HashSet<(int, int)> standingCells) { Runs = runs; StandingCells = standingCells; }
    }

    private static volatile int s_overlayActive;
    [ThreadStatic] private static PlanningOverlay? t_overlay;
    private static PlanningOverlay? ActiveOverlay => s_overlayActive > 0 ? t_overlay : null;

    /// <summary>
    /// Installs a thread-scoped existing-staircase overlay from a client planning snapshot so client A*, snap, pull, sway,
    /// and <see cref="Between(Vector2, Vector2, Func{Vector2, Vector2, bool})"/> / <see cref="Runs"/> respect un-synced
    /// server staircases without mutating <see cref="s_runs"/> or <see cref="s_standing"/>. Always restores on dispose.
    /// </summary>
    internal static IDisposable UsePlanningOverlay(IReadOnlyList<SnapshotSpan> spans)
    {
        var runs = new List<StairRun>(spans.Count);
        var cells = new HashSet<(int, int)>(CellPairComparer.Instance);
        const float size = RoadPathfinder.CellSize, half = size / 2f;
        (int, int) Cell(Vector2 p) => (Mathf.RoundToInt(p.x / size), Mathf.RoundToInt(p.y / size));
        for (int i = 0; i < spans.Count; i++)
        {
            SnapshotSpan s = spans[i];
            var from = new Vector2(s.FromX, s.FromZ);
            var to = new Vector2(s.ToX, s.ToZ);
            float len = Vector2.Distance(from, to);
            if (!ManualRoadDraft.IsFinite(len) || len < 0.5f) continue;
            float width = s.Width > 0f && ManualRoadDraft.IsFinite(s.Width) ? s.Width : RoadStairRuns.Width;
            runs.Add(new StairRun { From = from, To = to, Width = width });

            float reach = Mathf.Max(width * 0.5f, RoadStairRuns.OnRoad);
            var endA = Cell(from);
            var endB = Cell(to);
            int samples = Math.Max(2, Mathf.CeilToInt(len / 2f));
            for (int k = 0; k <= samples; k++)
            {
                Vector2 pt = Vector2.Lerp(from, to, k / (float)samples);
                for (int cx = Mathf.RoundToInt((pt.x - reach) / size); cx <= Mathf.RoundToInt((pt.x + reach) / size); cx++)
                    for (int cz = Mathf.RoundToInt((pt.y - reach) / size); cz <= Mathf.RoundToInt((pt.y + reach) / size); cz++)
                    {
                        if ((cx, cz) == endA || (cx, cz) == endB) continue;
                        float dx = Mathf.Max(FloatBits.Abs(pt.x - cx * size) - half, 0f);
                        float dz = Mathf.Max(FloatBits.Abs(pt.y - cz * size) - half, 0f);
                        if (dx * dx + dz * dz < reach * reach) cells.Add((cx, cz));
                    }
            }
        }
        IDisposable round = GoesRound.Using(GoesRound.Part.Staircases, spans);
        PlanningOverlay? previous = t_overlay;
        t_overlay = new PlanningOverlay(runs.Count > 0 ? runs.ToArray() : Array.Empty<StairRun>(), cells);
        System.Threading.Interlocked.Increment(ref s_overlayActive);
        return new Undoing(() =>
        {
            round.Dispose();
            t_overlay = previous;
            System.Threading.Interlocked.Decrement(ref s_overlayActive);
        });
    }

    /// <summary>Whether the calling thread's planning overlay closes this pathfinding cell for an existing staircase.</summary>
    internal static bool OverlayBlocksCell(int cellX, int cellZ) =>
        ActiveOverlay is { StandingCells.Count: > 0 } ov && ov.StandingCells.Contains((cellX, cellZ));

    /// <summary>The runs as they are now: a copy taken under the lock islands add under, so a reader never walks a list
    /// being added to. On an island worker, its own island's and untagged runs; off one, all but an island hidden while it
    /// builds (CrossIslandReads).</summary>
    public static IReadOnlyList<StairRun> Runs
    {
        get
        {
            CrossIslandReads.View view = CrossIslandReads.Capture();
            List<StairRun> seen;
            lock (s_runs) seen = SeenRuns(view);
            if (ActiveOverlay is { Runs.Length: > 0 } ov)
            {
                for (int i = 0; i < ov.Runs.Length; i++)
                {
                    StairRun candidate = ov.Runs[i];
                    bool dup = false;
                    for (int j = 0; j < seen.Count; j++)
                        if (((seen[j].From - candidate.From).sqrMagnitude <= 1f && (seen[j].To - candidate.To).sqrMagnitude <= 1f)
                            || ((seen[j].From - candidate.To).sqrMagnitude <= 1f && (seen[j].To - candidate.From).sqrMagnitude <= 1f))
                        { dup = true; break; }
                    if (!dup) seen.Add(candidate);
                }
            }
            return seen.ToArray();
        }
    }

    /// <summary>The runs <paramref name="view"/> sees, in their order. Under the lock.</summary>
    private static List<StairRun> SeenRuns(CrossIslandReads.View view) =>
        view.SeesAll ? new List<StairRun>(s_runs) : s_runs.FindAll(r => view.Sees(r.Island));

    /// <summary>The approaches onto locations (<see cref="StairRun.KeepsLocationRocks"/>) with a walked piece's box within
    /// <paramref name="reach"/> of the box <paramref name="min"/>..<paramref name="max"/> (<see cref="StairRun.WalkedNear"/>), as
    /// <see cref="Runs"/> reads them: under the lock, on an island worker its own island's and untagged runs. Only those are
    /// copied.</summary>
    public static IReadOnlyList<StairRun> ApproachesNear(Vector2 min, Vector2 max, float reach)
    {
        CrossIslandReads.View view = CrossIslandReads.Capture();
        var near = new List<StairRun>();
        lock (s_runs)
            foreach (StairRun r in s_runs)
                if (r.KeepsLocationRocks && view.Sees(r.Island) && r.WalkedNear(min, max, reach)) near.Add(r);
        return near;
    }

    /// <summary>
    /// Per whole-metre vertex under a walked piece of the network's staircases, or whose terrain cell touches one (a step, a floor, a filler; not a support), the
    /// lowest a staircase's cut may take the ground there: the lowest walking surface over it, less
    /// <see cref="StairLayout.CutBelowSurface"/>, with the island that laid it. A cut lowers the ground only down to just under a
    /// walk (RoadTerrainModifier.CutAt): a flight's cut and its batter reaching under another flight beside it, or a row's
    /// reaching under the higher treads of its own, dug a hollow under the walk its supports stood in. Where staircases change, each vertex under them goes
    /// from its floor before to its floor after in one step (<see cref="ChangeWalkFloor"/>); made again as a whole it is swapped in
    /// (<see cref="RebuildWalkFloor"/>): a reader on another thread never sees a floor half made.
    /// </summary>
    private static volatile System.Collections.Concurrent.ConcurrentDictionary<(int, int), (float floor, int island)> s_walkFloor = new();

    /// <summary>The lowest a staircase's cut may take the ground at a whole-metre vertex (<see cref="s_walkFloor"/>), negative
    /// infinity where no walked piece this thread sees stands over it; with <paramref name="notStored"/> (a road's staircases
    /// read before it is stored, RoadTerrainModifier.AsStored), as it will be once they are (<see cref="Add"/>: a lower walk
    /// over the vertex takes it). Any thread.</summary>
    internal static float CutFloor(Vector2 vertex, WalkFloor? notStored = null)
    {
        var key = (Mathf.RoundToInt(vertex.x), Mathf.RoundToInt(vertex.y));
        bool has;
        (float floor, int island) at;
        if (notStored?.Changed != null && notStored.Changed.TryGetValue(key, out var changed)) { has = changed.HasValue; at = changed.GetValueOrDefault(); }
        else
        {
            has = s_walkFloor.TryGetValue(key, out at);
            // A hidden island's own floors, kept apart until its show (s_hiddenFloors), read by its worker as the stored ones.
            if (s_anyHidden && CrossIslandReads.Me is int me && me != 0
                && s_hiddenFloors.TryGetValue(me, out var own) && own.TryGetValue(key, out var mine) && (!has || mine.floor < at.floor)) { at = mine; has = true; }
        }
        if (notStored != null && notStored.Floors.TryGetValue(key, out var walk) && (!has || walk.floor < at.floor)) { at = walk; has = true; }
        return has && CrossIslandReads.Sees(at.island) ? at.floor : float.NegativeInfinity;
    }

    /// <summary>The walk floor (<see cref="s_walkFloor"/>) of staircases not stored yet, made as <see cref="Add"/> would add
    /// them (<see cref="AddWalkFloor"/>, on this thread's island): read through <see cref="CutFloor"/> beside the stored one.</summary>
    internal sealed class WalkFloor
    {
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int), (float floor, int island)> Floors = new();
        /// <summary>With a staircase swapped for itself cut back (<see cref="Swap"/>): the floors under either as they will stand, none
        /// where nothing will, read instead of the stored ones there; null for no swap.</summary>
        internal readonly Dictionary<(int, int), (float floor, int island)?>? Changed;
        internal WalkFloor(IEnumerable<StairRun> runs, StairRun? standing = null, StairRun? trimmed = null)
        {
            if (standing != null && trimmed != null)
                lock (s_runs)
                    Changed = FloorsUnder(new[] { standing, trimmed }, s_runs.Select(run => (ReferenceEquals(run, standing) ? trimmed : run, run.Island)));
            int island = CrossIslandReads.Tag;
            foreach (StairRun run in runs) AddWalkFloor(run, Floors, island);
        }
    }

    /// <summary>A run's walked pieces into <see cref="s_walkFloor"/>: every vertex inside a piece's footprint, and every one whose terrain cell touches it (its nearest edge's walk)
    /// (<see cref="StairLayout.Footprint"/>), at its walking height there, a stair's rising along it.</summary>
    private static void AddWalkFloor(StairRun run, System.Collections.Concurrent.ConcurrentDictionary<(int, int), (float floor, int island)> into) =>
        AddWalkFloor(run, into, run.Island);

#if ROADS_TESTS
    /// <summary>How many pieces <see cref="AddWalkFloor(StairRun, System.Collections.Concurrent.ConcurrentDictionary{(int, int), (float floor, int island)})"/> has laid floors under.</summary>
    internal static long WalkPiecesForTests;
#endif

    /// <summary>The farthest a vertex under a walked piece, or whose terrain cell touches it, stands from the piece's position either way:
    /// past the 4 m floor's corner.</summary>
    private const float WalkedReach = 8f;

    /// <summary>With <paramref name="near"/>, only the pieces that may floor a vertex in that box.</summary>
    private static void AddWalkFloor(StairRun run, System.Collections.Concurrent.ConcurrentDictionary<(int, int), (float floor, int island)> into, int island,
        (Vector2 min, Vector2 max)? near = null)
    {
        // A vertex inside a piece's footprint reads that piece's walk there; one outside every footprint of the run whose
        // terrain cell touches a piece (the four cells it is a corner of: the mesh between whole-metre vertices) reads the
        // lowest such piece's walk at its nearest edge. Held only inside, a cut lowered a vertex just past a floor's corner and
        // the mesh dragged the ground under the floor down with it: a step under the top floor's pad (1824.5,-6942.5, 0.23 m).
        var inside = new HashSet<(int, int)>();
        var touching = new Dictionary<(int, int), float>();
        foreach (StructurePiece p in run.Pieces)
        {
            if (p.Kind is not (StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller)) continue;
            if (near is var (min, max) && (p.Position.x < min.x - WalkedReach || p.Position.x > max.x + WalkedReach
                || p.Position.z < min.y - WalkedReach || p.Position.z > max.y + WalkedReach)) continue;
#if ROADS_TESTS
            System.Threading.Interlocked.Increment(ref WalkPiecesForTests);
#endif
            var (back, heading, across, depth, height) = StairLayout.Footprint(StairRun.PieceOf(p));
            bool stair = p.Kind == StructurePieceKind.StairStep;
            Vector2 dir = StairLayout.Forward(heading), right = StairLayout.Right(heading);
            float reach = Mathf.Sqrt(across * across / 4f + depth * depth) + 1f;
            for (int x = Mathf.FloorToInt(back.x - reach); x <= Mathf.CeilToInt(back.x + reach); x++)
                for (int z = Mathf.FloorToInt(back.y - reach); z <= Mathf.CeilToInt(back.y + reach); z++)
                {
                    Vector2 off = new Vector2(x, z) - back;
                    float along = Vector2.Dot(off, dir), side = Vector2.Dot(off, right);
                    if (along >= 0f && along <= depth && FloatBits.Abs(side) <= across / 2f)
                    {
                        inside.Add((x, z));
                        float floor = StairLayout.WalkHeight(stair, height, along, StairLayout.CutBelowSurface);
                        into.AddOrUpdate((x, z), (floor, island), (_, was) => floor < was.floor ? (floor, island) : was);
                    }
                    else if (CellTouches(off, dir, right, across, depth))
                    {
                        float edge = StairLayout.WalkHeight(stair, height, Mathf.Clamp(along, 0f, depth), StairLayout.CutBelowSurface);
                        touching[(x, z)] = touching.TryGetValue((x, z), out float was) ? Mathf.Min(was, edge) : edge;
                    }
                }
        }
        foreach (var t in touching)
            if (!inside.Contains(t.Key))
                into.AddOrUpdate(t.Key, (t.Value, island), (_, was) => t.Value < was.floor ? (t.Value, island) : was);
    }

    /// <summary>Whether a terrain cell around a whole-metre vertex (the square a metre to each side of it, the four cells it
    /// is a corner of) overlaps a piece's footprint: <paramref name="off"/> the vertex from the footprint's back middle, the
    /// footprint <paramref name="across"/> wide and <paramref name="depth"/> deep along <paramref name="dir"/>. Separating axes:
    /// the world's two and the footprint's two; touching only along an edge or at a corner is no overlap.</summary>
    internal static bool CellTouches(Vector2 off, Vector2 dir, Vector2 right, float across, float depth)
    {
        Vector2 c = dir * (depth / 2f) - off; // the footprint's middle from the vertex
        float hd = depth / 2f, ha = across / 2f;
        if (FloatBits.Abs(c.x) >= 1f + FloatBits.Abs(dir.x) * hd + FloatBits.Abs(right.x) * ha) return false;
        if (FloatBits.Abs(c.y) >= 1f + FloatBits.Abs(dir.y) * hd + FloatBits.Abs(right.y) * ha) return false;
        if (FloatBits.Abs(Vector2.Dot(c, dir)) >= hd + FloatBits.Abs(dir.x) + FloatBits.Abs(dir.y)) return false;
        return FloatBits.Abs(Vector2.Dot(c, right)) < ha + FloatBits.Abs(right.x) + FloatBits.Abs(right.y);
    }

    /// <summary>The floor at every vertex any of <paramref name="under"/> floors, made of <paramref name="standing"/> (each with the island
    /// that laid it) as <see cref="AddWalkFloor(StairRun, System.Collections.Concurrent.ConcurrentDictionary{(int, int), (float floor, int island)})"/> makes it; null where none of them stands.</summary>
    private static Dictionary<(int, int), (float floor, int island)?> FloorsUnder(IEnumerable<StairRun> under, IEnumerable<(StairRun run, int island)> standing)
    {
        var at = new System.Collections.Concurrent.ConcurrentDictionary<(int, int), (float floor, int island)>();
        foreach (StairRun run in under) AddWalkFloor(run, at, 0);
        var floors = new Dictionary<(int, int), (float floor, int island)?>();
        if (at.IsEmpty) return floors;
        Vector2 min = new(float.PositiveInfinity, float.PositiveInfinity), max = new(float.NegativeInfinity, float.NegativeInfinity);
        foreach (var vertex in at)
        {
            var (x, z) = vertex.Key;
            min = new Vector2(Mathf.Min(min.x, x), Mathf.Min(min.y, z));
            max = new Vector2(Mathf.Max(max.x, x), Mathf.Max(max.y, z));
        }
        var made = new System.Collections.Concurrent.ConcurrentDictionary<(int, int), (float floor, int island)>();
        foreach (var (run, island) in standing) AddWalkFloor(run, made, island, (min, max));
        foreach (var vertex in at) floors[vertex.Key] = made.TryGetValue(vertex.Key, out var floor) ? floor : null;
        return floors;
    }

    /// <summary><see cref="s_walkFloor"/>, or a hidden island's own (<see cref="s_hiddenFloors"/>), as the runs now stand, where any of
    /// <paramref name="changed"/> stands or stood: runs just gone, laid, or changed (as they were). As <see cref="RebuildWalkFloor"/> would
    /// make it, the rest left as it is. Under the runs' lock.</summary>
    private static void ChangeWalkFloor(IEnumerable<StairRun> changed)
    {
        foreach (var of in changed.GroupBy(run => s_hiddenFloors.ContainsKey(run.Island) ? run.Island : 0).ToList())
        {
            var into = of.Key != 0 ? s_hiddenFloors[of.Key] : s_walkFloor;
            List<StairRun> beside = s_runs.FindAll(run => of.Key != 0 ? run.Island == of.Key : !s_hiddenFloors.ContainsKey(run.Island));
            foreach (var floor in FloorsUnder(of, beside.Select(run => (run, run.Island))))
                if (floor.Value is { } stands) into[floor.Key] = stands;
                else into.TryRemove(floor.Key, out _);
            if (of.Key != 0 && beside.Count == 0) s_hiddenFloors.TryRemove(of.Key, out _);
        }
        s_anyHidden = CrossIslandReads.KeepsStaged(!s_hiddenFloors.IsEmpty || !s_hiddenCells.IsEmpty);
    }

    /// <summary><see cref="s_walkFloor"/> made again from the runs as they now stand (the runs replaced, settled or tagged anew). An island's floors stay where they are kept now: apart while it has
    /// floors kept apart (<see cref="s_hiddenFloors"/>: from its first run added while hidden until its fold), else published.
    /// Not "is it hidden": between an island's fold at its publish and its show it is still hidden, and its folded floors put
    /// back apart there would never be folded again (its show folds nothing), leaving its published staircases with no cut
    /// floor. Under the runs' lock, as the fold is.</summary>
    private static void RebuildWalkFloor()
    {
        lock (s_runs)
        {
            var fresh = new System.Collections.Concurrent.ConcurrentDictionary<(int, int), (float floor, int island)>();
            var hidden = new System.Collections.Concurrent.ConcurrentDictionary<int, System.Collections.Concurrent.ConcurrentDictionary<(int, int), (float floor, int island)>>();
            var apart = s_hiddenFloors;
            foreach (StairRun run in s_runs)
                AddWalkFloor(run, apart.ContainsKey(run.Island) ? hidden.GetOrAdd(run.Island, _ => new()) : fresh);
            s_hiddenFloors = hidden;
            s_walkFloor = fresh;
            s_anyHidden = CrossIslandReads.KeepsStaged(!hidden.IsEmpty || !s_hiddenCells.IsEmpty);
        }
    }

    /// <summary>
    /// What an island hidden while it builds (CrossIslandReads.Hide) adds to the shared staircase indexes, kept apart by its
    /// tag until its show (<see cref="FoldStaged"/>): its walk floors (<see cref="s_walkFloor"/>' lowest floor per vertex is
    /// one value, and a hidden lower floor written there would take a published floor away from every other reader) and the
    /// cells its roads climbed (<see cref="s_cells"/> holds one island per cell). Its own worker reads them with the stored
    /// ones; nobody else does. Empty unless an island is hidden.
    /// </summary>
    private static volatile System.Collections.Concurrent.ConcurrentDictionary<int, System.Collections.Concurrent.ConcurrentDictionary<(int, int), (float floor, int island)>> s_hiddenFloors = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, System.Collections.Concurrent.ConcurrentDictionary<(int, int), byte>> s_hiddenCells = new();
    /// <summary>Whether anything is kept apart (<see cref="s_hiddenFloors"/>, <see cref="s_hiddenCells"/>): read on every
    /// search step instead of asking the dictionaries (IsEmpty takes every lock in the game's Mono).</summary>
    private static volatile bool s_anyHidden;

    /// <summary>
    /// Island <paramref name="tag"/>'s show: its walk floors and climbed cells join the shared indexes as its adds and marks
    /// would have written them, and the ground its settled runs stand on is held (<see cref="Settle"/> holds none while it is
    /// hidden). Main thread, before CrossIslandReads.Show. Its floors move under the runs' lock, so another island's worker
    /// making the walk floor again meanwhile (<see cref="RebuildWalkFloor"/>, its swap) sees them either still apart or
    /// published, never writes them back apart after the move nor drops them with the floor it replaces.
    /// </summary>
    internal static void FoldStaged(int tag)
    {
        lock (s_runs)
            if (s_hiddenFloors.TryRemove(tag, out var floors))
                foreach (var f in floors)
                    s_walkFloor.AddOrUpdate(f.Key, f.Value, (_, was) => f.Value.floor < was.floor ? f.Value : was);
        if (s_hiddenCells.TryRemove(tag, out var cells))
            foreach (var cell in cells.Keys) s_cells[cell] = tag;
        List<StairRun> runs;
        lock (s_runs) runs = s_runs.FindAll(r => r.Island == tag);
        foreach (StairRun run in runs) StructureGround.Hold(run.Ground);
        s_anyHidden = CrossIslandReads.KeepsStaged(s_hiddenFloors.Count > 0 || s_hiddenCells.Count > 0, t => t == tag);
    }

    /// <summary>
    /// Hidden island <paramref name="tag"/>'s staircases for its checkpoint (IslandImage): its runs in the network's order, each
    /// whole (CheckpointCodec.WriteFields) with the plan and kit it was laid from this generation (RoadStairRuns.WriteLaid),
    /// then the cells its roads climbed (<see cref="s_hiddenCells"/>), in cell order. What is made from the runs (its walk
    /// floors, the cells they stand on, the ground they hold at its show) is not written: <see cref="ReadIsland"/> makes it
    /// again by the owners that made it.
    /// </summary>
    internal static void WriteIsland(BinaryWriter w, int tag)
    {
        List<StairRun> mine;
        lock (s_runs) mine = s_runs.FindAll(r => r.Island == tag);
        w.Write(mine.Count);
        foreach (StairRun run in mine)
        {
            CheckpointCodec.WriteFields(w, run);
            RoadStairRuns.WriteLaid(w, run);
        }
        var cells = s_hiddenCells.TryGetValue(tag, out var own) ? own.Keys.ToList() : new List<(int, int)>();
        cells.Sort();
        w.Write(cells.Count);
        foreach (var (x, z) in cells) { w.Write(x); w.Write(z); }
    }

    /// <summary>
    /// Hidden island <paramref name="tag"/>'s staircases read back (<see cref="WriteIsland"/>) where it has none: each run added
    /// under its tag as it was laid (<see cref="Add"/>: its walk floor kept apart; <see cref="MarkStanding(StairRun, RoadRules)"/>
    /// with <paramref name="rules"/>: the cells it stands on; RoadStairRuns.LaidAgain: laid this generation), then the cells its
    /// roads climbed, kept apart as <see cref="MarkLaid"/> keeps them. The whole record is read before anything is written: one
    /// refused part way leaves nothing of the island's staircases behind, not even a laid plan. Its held ground is not: a
    /// hidden island holds none until its show (<see cref="FoldStaged"/>). On the island's thread (IslandImage.Restore), before
    /// its routing resumes.
    /// </summary>
    internal static void ReadIsland(BinaryReader r, int tag, RoadRules rules)
    {
        lock (s_runs)
            if (s_runs.Exists(run => run.Island == tag) || s_hiddenCells.ContainsKey(tag))
                throw new InvalidOperationException($"island {tag} already has staircases");
        int n = CheckpointCodec.Count(r, 1);
        var mine = new List<(StairRun run, (StairPlan plan, StairKit kit)? laid)>(n);
        for (int i = 0; i < n; i++)
        {
            StairRun run = CheckpointCodec.ReadFields<StairRun>(r);
            if (run.Island != tag) throw new InvalidDataException($"island {tag}'s image holds a staircase of island {run.Island}");
            mine.Add((run, RoadStairRuns.ReadLaid(r)));
        }
        int m = CheckpointCodec.Count(r, 8);
        var cells = new List<(int, int)>(m);
        for (int i = 0; i < m; i++) cells.Add((r.ReadInt32(), r.ReadInt32()));
        CrossIslandReads.On(tag, () =>
        {
            foreach (var (run, laid) in mine)
            {
                if (laid is var (plan, kit)) RoadStairRuns.LaidAgain(run, plan, kit);
                Add(run);
                MarkStanding(run, rules);
            }
            return true;
        });
        if (cells.Count == 0) return;
        var climbed = s_hiddenCells.GetOrAdd(tag, _ => new(CellPairComparer.Instance));
        foreach (var cell in cells) climbed[cell] = 0;
        s_anyHidden = true;
    }

    /// <summary>No staircases: the network's are gone, and the pieces their first builds saved with them.</summary>
    public static void Reset()
    {
        lock (s_runs) { s_runs.Clear(); s_walkFloor = new(); s_hiddenFloors = new(); }
        s_saved.Clear();
        s_hiddenCells.Clear();
        s_anyHidden = false;
        StairKeepOut.PartsChanged(0);
        s_cells.Clear();
        s_standing.Clear();
        s_anyStanding = false;
        RoadStairRuns.ForgetFlightBodies();
        StructurePlans.ForgetKept();
        StructurePlans.ForgetBuildableStaircases();
        BuiltStairs.Reset();
    }

    /// <summary>Mark the pathfinding cells (world / <see cref="RoadPathfinder.CellSize"/>, rounded) a road climbed on a staircase,
    /// each holding the island that marked it (<see cref="CrossIslandReads.Tag"/>).</summary>
    public static void MarkLaid(IEnumerable<Vector2> points)
    {
        RoadNetworkGenerator.IslandNetworkChanged();
        int tag = CrossIslandReads.Tag;
        if (CrossIslandReads.IsHidden(tag))
        {
            var own = s_hiddenCells.GetOrAdd(tag, _ => new(CellPairComparer.Instance));
            s_anyHidden = true;
            foreach (Vector2 p in points)
                own[(Mathf.RoundToInt(p.x / RoadPathfinder.CellSize), Mathf.RoundToInt(p.y / RoadPathfinder.CellSize))] = 0;
            return;
        }
        foreach (Vector2 p in points)
            s_cells[(Mathf.RoundToInt(p.x / RoadPathfinder.CellSize), Mathf.RoundToInt(p.y / RoadPathfinder.CellSize))] = tag;
    }

    // Every step of every road search asks these two, on every worker. ContainsKey alone: in the
    // game's Mono, ConcurrentDictionary.IsEmpty takes every one of the dictionary's locks (up to
    // 1024) on each call, and an IsEmpty guard here tripled in-game generation.
    // .NET 10 reads it without locks, so offline never showed it.
    // A cell found is checked against this thread's island (CrossIslandReads), the cells not found, nearly all, are not.
    // A hidden island's own climbed cells (s_hiddenCells) are asked first by its worker, behind one volatile read.
    public static bool OnLaidStair(int cellX, int cellZ) =>
        s_anyHidden && OnOwnHiddenStair(cellX, cellZ) || s_cells.TryGetValue((cellX, cellZ), out int tag) && Seen(tag, cellX, cellZ);

    private static bool OnOwnHiddenStair(int cellX, int cellZ)
    {
        int me = CrossIslandReads.Me;
        return me != 0 && s_hiddenCells.TryGetValue(me, out var own) && own.ContainsKey((cellX, cellZ));
    }

    /// <summary>Whether this thread sees a cell marked by island <paramref name="tag"/> (CrossIslandReads), counted if not.</summary>
    private static bool Seen(int tag, int cellX, int cellZ)
    {
        if (CrossIslandReads.Sees(tag)) return true;
        CrossIslandReads.Skipped(CrossIslandReads.Kind.Staircases, tag, new Vector2(cellX * RoadPathfinder.CellSize, cellZ * RoadPathfinder.CellSize));
        return false;
    }

    /// <summary>Whether any cell has a standing staircase (<see cref="MarkStanding(StairRun, RoadRules)"/>).</summary>
    private static volatile bool s_anyStanding;

    /// <summary>Whether any staircase of the network stands on a pathfinding cell.</summary>
    internal static bool AnyStanding => s_anyStanding || (s_overlayActive > 0 && t_overlay is { StandingCells.Count: > 0 });

    /// <summary>Pathfinding cells a staircase of the network stands on (laid, or loaded), its end cells apart: each entry
    /// holds the staircase and whether its walked pieces close the cell to snap/pull/sway (<see cref="StandingCells"/>; false
    /// for a cell reached only by a dressed support, read by <see cref="FlightsOver"/>).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int), (StairRun run, bool walked)[]> s_standing = new(CellPairComparer.Instance);

    /// <summary>Mark the cells under and beside a laid run's walked pieces (<see cref="StandingCells"/>) and dressed supports
    /// as standing for later road searches (<see cref="FlightsOver"/>, <see cref="Standing"/>), but for the cells of its two
    /// ends, where roads meet it.</summary>
    public static void MarkStanding(StairRun run) => MarkStanding(run, RoadRules.OfNetwork);

    /// <summary><see cref="MarkStanding(StairRun)"/> with <paramref name="rules"/> for dressing its supports.</summary>
    internal static void MarkStanding(StairRun run, RoadRules rules) =>
        MarkStanding(run, rules, RoadNetworkGenerator.GenerationWorld);

    private static void MarkStanding(StairRun run, RoadRules rules, WorldGenerator? world) => MarkStanding(run, SupportCells(run, world, rules));

    /// <summary><see cref="MarkStanding(StairRun)"/> with the cells of its supports known (<see cref="SupportCells"/>; null: its walked pieces' alone).</summary>
    private static void MarkStanding(StairRun run, HashSet<(int, int)>? supports)
    {
        RoadNetworkGenerator.IslandNetworkChanged();
        void AddCell((int, int) cell, bool walked) =>
            s_standing.AddOrUpdate(cell, _ => new[] { (run, walked) }, (_, had) =>
            {
                for (int i = 0; i < had.Length; i++)
                    if (ReferenceEquals(had[i].run, run))
                    {
                        if (had[i].walked || !walked) return had;
                        var updated = ((StairRun, bool)[])had.Clone();
                        updated[i] = (run, true);
                        return updated;
                    }
                var next = new (StairRun, bool)[had.Length + 1];
                Array.Copy(had, next, had.Length);
                next[had.Length] = (run, walked);
                return next;
            });
        HashSet<(int, int)> walkedCells = StandingCells(run);
        foreach (var cell in walkedCells) AddCell(cell, walked: true);
        if (supports != null)
            foreach (var cell in supports)
                if (!walkedCells.Contains(cell)) AddCell(cell, walked: false);
        s_anyStanding = true;
    }

    /// <summary>Re-index standing support cells for every loaded staircase after built staircases are loaded
    /// (<see cref="BuiltStairs.Load"/>), so cantilevered dressed supports are seen by later road searches. Their supports are
    /// dressed side by side (RoadParallel.SideWork), each on its own.</summary>
    internal static void RefreshSupportCells(WorldGenerator? world = null, RoadRules? rules = null)
    {
        using var preparation = new RoadPreparation(p => RefreshSupportSteps(p, world, rules ?? RoadRules.OfNetwork));
        preparation.Drain();
    }

    /// <summary><see cref="RefreshSupportCells"/> as a preparation's steps.</summary>
    internal static IEnumerable<bool> RefreshSupportSteps(RoadPreparation preparation, WorldGenerator? world, RoadRules use)
    {
        CrossIslandReads.View view = CrossIslandReads.Capture();
        List<StairRun> runs;
        lock (s_runs) runs = SeenRuns(view);
        BiomeBlendedHeight.HeightsWindow? heights = world != null ? BiomeBlendedHeight.BeginHeights(world) : null;
        try
        {
            var supports = new RoadParallel.SideWork<StairRun, HashSet<(int, int)>>(runs, run => SupportCells(run, world, use));
            foreach (var step in RoadPreparation.Own(RoadParallel.Steps(supports, preparation, "Setting up staircases", "staircases"))) yield return step;
            for (int i = 0; i < runs.Count; i++) MarkStanding(runs[i], supports.Results[i]);
        }
        finally { if (heights != null) BiomeBlendedHeight.EndHeights(heights); }
    }

    /// <summary>The cells within a road's half-width of <paramref name="run"/>'s support bodies (layout and dressed supports,
    /// RoadStairRuns.FlightUnderOf), its two end cells apart, so RoadPathfinder.UnderStaircases sees even a cantilevered
    /// support reaching past <see cref="StandingCells"/>.</summary>
    private static HashSet<(int, int)> SupportCells(StairRun run, WorldGenerator? world, RoadRules rules)
    {
        var cells = new HashSet<(int, int)>();
        StairKeepOut? supports = RoadStairRuns.FlightUnderOf(run, world, rules).Supports;
        if (supports == null) return cells;
        const float size = RoadPathfinder.CellSize, half = size / 2f;
        float roadHalf = RoadConstants.RoadWidth * 0.5f;
        (int, int) Cell(float x, float z) => (Mathf.RoundToInt(x / size), Mathf.RoundToInt(z / size));
        var ends = new HashSet<(int, int)> { Cell(run.From.x, run.From.y), Cell(run.To.x, run.To.y) };
        foreach (StairKeepOut.Box b in supports.Boxes)
        {
            Vector2 v = new(-b.U.y, b.U.x);
            float ex = FloatBits.Abs(b.U.x) * b.HalfU + FloatBits.Abs(v.x) * b.HalfV + roadHalf;
            float ez = FloatBits.Abs(b.U.y) * b.HalfU + FloatBits.Abs(v.y) * b.HalfV + roadHalf;
            for (int cx = Mathf.RoundToInt((b.Centre.x - ex - half) / size); cx <= Mathf.RoundToInt((b.Centre.x + ex + half) / size); cx++)
                for (int cz = Mathf.RoundToInt((b.Centre.y - ez - half) / size); cz <= Mathf.RoundToInt((b.Centre.y + ez + half) / size); cz++)
                {
                    if (ends.Contains((cx, cz))) continue;
                    float dx = Mathf.Max(FloatBits.Abs(b.Centre.x - cx * size) - half, 0f);
                    float dz = Mathf.Max(FloatBits.Abs(b.Centre.y - cz * size) - half, 0f);
                    if (dx < ex && dz < ez) cells.Add((cx, cz));
                }
        }
        return cells;
    }

    /// <summary>The cells within <see cref="RoadStairRuns.OnRoad"/> of a run's walked pieces (a piece that close to a road's
    /// centreline lies on the road), the cells under them included, but for its two end cells (<see cref="MarkStanding(StairRun)"/>).
    /// Only the cells under the pieces closed, a road searched in the cell beside them was laid along the flight's side, close
    /// enough to lie on it, and refused there again and again.</summary>
    private static HashSet<(int, int)> StandingCells(StairRun run)
    {
        const float size = RoadPathfinder.CellSize, half = size / 2f, reach = RoadStairRuns.OnRoad;
        (int, int) Cell(float x, float z) => (Mathf.RoundToInt(x / size), Mathf.RoundToInt(z / size));
        var ends = new HashSet<(int, int)> { Cell(run.From.x, run.From.y), Cell(run.To.x, run.To.y) };
        var cells = new HashSet<(int, int)>();
        foreach (StructurePiece p in run.Pieces)
        {
            if (p.Kind == StructurePieceKind.StairSupport) continue;
            // Every cell whose square comes within the reach of the piece's centre (its own cell at none).
            for (int cx = Mathf.RoundToInt((p.Position.x - reach) / size); cx <= Mathf.RoundToInt((p.Position.x + reach) / size); cx++)
                for (int cz = Mathf.RoundToInt((p.Position.z - reach) / size); cz <= Mathf.RoundToInt((p.Position.z + reach) / size); cz++)
                {
                    float dx = Mathf.Max(FloatBits.Abs(p.Position.x - cx * size) - half, 0f), dz = Mathf.Max(FloatBits.Abs(p.Position.z - cz * size) - half, 0f);
                    if (dx * dx + dz * dz < reach * reach && !ends.Contains((cx, cz))) cells.Add((cx, cz));
                }
        }
        return cells;
    }

    /// <summary>
    /// A standing run replaced by <paramref name="trimmed"/>, the same staircase cut back (RoadStairRuns.LayLanding): a
    /// reader holding the run as it stood keeps it whole, the cells under the pieces taken away are open to road again but
    /// where another run stands on them, and the structure plans are recomputed on their next use. False if
    /// <paramref name="standing"/> is not in the network.
    /// </summary>
    public static bool Swap(StairRun standing, StairRun trimmed, RoadRules? rules = null)
    {
        lock (s_runs)
        {
            int i = s_runs.IndexOf(standing);
            if (i < 0) return false;
            RoadNetworkGenerator.IslandNetworkChanged();
            // The ground it stands on stays the ground it was settled on.
            if (trimmed.Ground.Count == 0) trimmed.Ground.AddRange(standing.Ground);
            trimmed.Island = standing.Island;
            s_runs[i] = trimmed;
            StairKeepOut.PartsChanged(trimmed.Island);
            ChangeWalkFloor(new[] { standing, trimmed });
            StandNoMore(new HashSet<StairRun> { standing });
            MarkStanding(trimmed, rules ?? RoadRules.OfNetwork);
        }
        // Pieces saved for the run as it stood are not the trimmed run's: it is laid from its own layout.
        if (BuiltStairs.Of(standing) is BuiltStair saved)
        {
            BuiltStairs.Store.Forget(new[] { saved });
            var (low, high) = RoadStairRuns.BoxOf(standing);
            StructureGround.ChangedIn(low, high);
        }
        if (!CrossIslandReads.IsHidden(trimmed.Island)) StructurePlans.InvalidatePlans();
        return true;
    }

    /// <summary>Whether a staircase of the network stands on this pathfinding cell (walked pieces, <see cref="StandingCells"/>).</summary>
    public static bool Standing(int cellX, int cellZ)
    {
        if (ActiveOverlay is { StandingCells.Count: > 0 } ov && ov.StandingCells.Contains((cellX, cellZ))) return true;
        if (!s_anyStanding || !s_standing.TryGetValue((cellX, cellZ), out var entries)) return false;
        int skipped = 0;
        foreach (var (run, walked) in entries)
        {
            if (!walked) continue;
            if (CrossIslandReads.Sees(run.Island)) return true;
            skipped = run.Island;
        }
        if (skipped != 0) CrossIslandReads.Skipped(CrossIslandReads.Kind.Staircases, skipped, new Vector2(cellX * RoadPathfinder.CellSize, cellZ * RoadPathfinder.CellSize));
        return false;
    }

    /// <summary>Appends every laid staircase standing over (<paramref name="cellX"/>, <paramref name="cellZ"/>) that this island
    /// sees (CrossIslandReads) into <paramref name="all"/> (deduplicated) and optionally into <paramref name="cellRuns"/>,
    /// without allocating. Returns true if any visible run stood on the cell.</summary>
    internal static bool CollectFlightsOver(int cellX, int cellZ, List<StairRun> all, List<StairRun>? cellRuns = null)
    {
        if (!s_anyStanding || !s_standing.TryGetValue((cellX, cellZ), out var entries)) return false;
        bool any = false;
        int me = CrossIslandReads.Me;
        for (int i = 0; i < entries.Length; i++)
        {
            StairRun run = entries[i].run;
            if (!CrossIslandReads.Sees(me, run.Island))
            {
                CrossIslandReads.Skipped(CrossIslandReads.Kind.Staircases, run.Island, new Vector2(cellX * RoadPathfinder.CellSize, cellZ * RoadPathfinder.CellSize));
                continue;
            }
            any = true;
            if (!all.Contains(run)) all.Add(run);
            cellRuns?.Add(run);
        }
        return any;
    }

    /// <summary>The laid staircases standing over this pathfinding cell (walked pieces or dressed supports) that this island
    /// sees (CrossIslandReads), or null where none. Asked by RoadPathfinder.UnderStaircases.</summary>
    internal static List<StairRun>? FlightsOver(int cellX, int cellZ)
    {
        if (!s_anyStanding || !s_standing.TryGetValue((cellX, cellZ), out var entries)) return null;
        List<StairRun>? seen = null;
        foreach (var (run, _) in entries)
        {
            if (!CrossIslandReads.Sees(run.Island))
            {
                CrossIslandReads.Skipped(CrossIslandReads.Kind.Staircases, run.Island, new Vector2(cellX * RoadPathfinder.CellSize, cellZ * RoadPathfinder.CellSize));
                continue;
            }
            (seen ??= new List<StairRun>(1)).Add(run);
        }
        return seen;
    }

    /// <summary>Pieces of the network's staircases within <paramref name="reach"/> across of a point.</summary>
    public static List<StructurePiece> PiecesNear(Vector3 point, float reach)
    {
        var near = new List<StructurePiece>();
        var at = new Vector2(point.x, point.z);
        int me = CrossIslandReads.Me;
        int skipped = 0;
        lock (s_runs)
            foreach (StairRun run in s_runs)
            {
                if (Vector2.Distance(at, run.From) > 400f && Vector2.Distance(at, run.To) > 400f) continue;
                bool seen = CrossIslandReads.Sees(me, run.Island);
                foreach (StructurePiece p in run.Pieces)
                    if (Vector2.Distance(at, new Vector2(p.Position.x, p.Position.z)) < reach)
                    {
                        if (!seen) { skipped = run.Island; break; }
                        near.Add(p);
                    }
            }
        if (skipped != 0) CrossIslandReads.Skipped(CrossIslandReads.Kind.Staircases, skipped, at);
        return near;
    }

    /// <summary>
    /// Pieces of the network's staircases within <paramref name="reach"/> across of any of
    /// <paramref name="points"/>, under one lock: a staircase's overlap check asked
    /// <see cref="PiecesNear"/> once for each of its pieces, each time taking the lock every island
    /// worker shares and scanning the runs again. Empty for no points.
    /// </summary>
    public static List<StructurePiece> PiecesNearAny(IReadOnlyList<Vector2> points, float reach)
    {
        var near = new List<StructurePiece>();
        if (points.Count == 0) return near;
        float minX = float.PositiveInfinity, minZ = float.PositiveInfinity, maxX = float.NegativeInfinity, maxZ = float.NegativeInfinity;
        foreach (Vector2 q in points)
        {
            minX = Mathf.Min(minX, q.x); maxX = Mathf.Max(maxX, q.x);
            minZ = Mathf.Min(minZ, q.y); maxZ = Mathf.Max(maxZ, q.y);
        }
        // A run whose ends are both further than this from the points' box holds no piece near them
        // (as PiecesNear, by 400 m from its ends, widened by the box).
        var middle = new Vector2((minX + maxX) / 2f, (minZ + maxZ) / 2f);
        float runReach = 400f + Vector2.Distance(middle, new Vector2(maxX, maxZ));
        int me = CrossIslandReads.Me;
        int skipped = 0;
        lock (s_runs)
            foreach (StairRun run in s_runs)
            {
                if (Vector2.Distance(middle, run.From) > runReach && Vector2.Distance(middle, run.To) > runReach) continue;
                bool seen = CrossIslandReads.Sees(me, run.Island);
                foreach (StructurePiece p in run.Pieces)
                {
                    var at = new Vector2(p.Position.x, p.Position.z);
                    if (at.x < minX - reach || at.x > maxX + reach || at.y < minZ - reach || at.y > maxZ + reach) continue;
                    bool within = false;
                    foreach (Vector2 q in points)
                        if (Vector2.Distance(at, q) < reach) { within = true; break; }
                    if (!within) continue;
                    if (!seen) { skipped = run.Island; break; }
                    near.Add(p);
                }
            }
        if (skipped != 0) CrossIslandReads.Skipped(CrossIslandReads.Kind.Staircases, skipped, middle);
        return near;
    }

    /// <summary>A run with a walked piece within <paramref name="reach"/> of each of
    /// two points, and those pieces; null if none.</summary>
    public static (StairRun run, StructurePiece nearA, StructurePiece nearB)? Carrying(Vector2 a, Vector2 b, float reach)
    {
        int me = CrossIslandReads.Me;
        int skipped = 0;
        lock (s_runs)
            foreach (StairRun run in s_runs)
            {
                StructurePiece? nearA = null, nearB = null;
                float bestA = reach, bestB = reach;
                foreach (StructurePiece p in run.Pieces)
                {
                    if (p.Kind == StructurePieceKind.StairSupport) continue;
                    var at = new Vector2(p.Position.x, p.Position.z);
                    float da = Vector2.Distance(at, a), db = Vector2.Distance(at, b);
                    if (da <= bestA) { bestA = da; nearA = p; }
                    if (db <= bestB) { bestB = db; nearB = p; }
                }
                if (nearA != null && nearB != null && nearA != nearB)
                {
                    if (!CrossIslandReads.Sees(me, run.Island)) { skipped = run.Island; continue; }
                    if (skipped != 0) CrossIslandReads.Skipped(CrossIslandReads.Kind.Staircases, skipped, a);
                    return (run, nearA, nearB);
                }
            }
        if (skipped != 0) CrossIslandReads.Skipped(CrossIslandReads.Kind.Staircases, skipped, a);
        return null;
    }

    /// <summary>The run already laid between these two ends (either way round, within <paramref name="reach"/>), if any.</summary>
    public static StairRun? Between(Vector2 a, Vector2 b, float reach) =>
        Between(a, b, (end, p) => Vector2.Distance(end, p) <= reach);

    /// <summary>The run already laid between these two ends (either way round), each of the run's ends matched to
    /// <paramref name="a"/> or <paramref name="b"/> by <paramref name="isEnd"/> (the run's end, the point), if any.</summary>
    public static StairRun? Between(Vector2 a, Vector2 b, Func<Vector2, Vector2, bool> isEnd)
    {
        int me = CrossIslandReads.Me;
        int skipped = 0;
        StairRun? found = null;
        lock (s_runs)
            foreach (StairRun run in s_runs)
                if ((isEnd(run.From, a) && isEnd(run.To, b)) || (isEnd(run.From, b) && isEnd(run.To, a)))
                {
                    if (!CrossIslandReads.Sees(me, run.Island)) { skipped = run.Island; continue; }
                    found = run;
                    break;
                }
        if (skipped != 0) CrossIslandReads.Skipped(CrossIslandReads.Kind.Staircases, skipped, a);
        if (found == null && ActiveOverlay is { Runs.Length: > 0 } ov)
            for (int i = 0; i < ov.Runs.Length; i++)
            {
                StairRun run = ov.Runs[i];
                if ((isEnd(run.From, a) && isEnd(run.To, b)) || (isEnd(run.From, b) && isEnd(run.To, a)))
                { found = run; break; }
            }
        return found;
    }

    /// <summary>
    /// Every run settled on the finished ground (<see cref="Settle"/>), or with <paramref name="island"/> the runs of that
    /// island alone (a staged island's publish: never a published run, which other readers hold settled). Returns how many
    /// pieces were dropped, adding each to <paramref name="byPrefab"/>.
    /// </summary>
    public static int SettleOnFinishedGround(Func<int, int, float> vertex, IDictionary<string, int>? byPrefab = null, int? island = null)
    {
        List<StairRun> runs;
        lock (s_runs)
            // Every island but one hidden while it builds (its own publish settles it, with its tag).
            runs = s_runs.FindAll(run => island == null ? !CrossIslandReads.IsHidden(run.Island) : run.Island == island);
        int dropped = 0;
        var asTheyWere = new List<StairRun>();
        foreach (StairRun run in runs)
        {
            var was = new StairRun { Island = run.Island };
            was.Pieces.AddRange(run.Pieces);
            int of = Settle(run, vertex, byPrefab);
            if (of > 0) asTheyWere.Add(was);
            dropped += of;
        }
        // The cut floor from the pieces that stand, as a loaded network makes it (Replace).
        if (dropped > 0) { lock (s_runs) if (island == null) RebuildWalkFloor(); else ChangeWalkFloor(asTheyWere); if (island is not int only || !CrossIslandReads.IsHidden(only)) StructurePlans.InvalidatePlans(); }
        return dropped;
    }

    /// <summary>
    /// A run settled on the finished ground (<see cref="BuriedPieces"/>): its pieces wholly under the ground dropped where
    /// the rest stands without them on that ground (<see cref="BuriedPieces.Drop"/>; ground not known grounds and buries
    /// nothing); then the ground it stands on saved with it and held (<see cref="StructureGround.Measure"/>). Returns how
    /// many were dropped.
    /// </summary>
    public static int Settle(StairRun run, Func<int, int, float> vertex, IDictionary<string, int>? byPrefab = null) =>
        Settle(run, vertex, byPrefab, holdGround: true);

    internal static int Settle(StairRun run, Func<int, int, float> vertex, IDictionary<string, int>? byPrefab, bool holdGround)
    {
        int dropped = BuriedPieces.Drop(run, vertex, byPrefab);
        run.Ground.Clear();
        run.Ground.AddRange(StructureGround.Measure(run.Pieces, vertex));
        ChangedAsStored(run);
        // A hidden island's ground is held at its show (FoldStaged): held ground is read by every terrain write.
        if (holdGround && !CrossIslandReads.IsHidden(run.Island)) StructureGround.Hold(run.Ground);
        return dropped;
    }

    /// <summary>Add a run; the structure plans are recomputed on their next use.</summary>
    public static void Add(StairRun run) => Add(run, invalidatePlans: true);

    /// <summary>Add a run; callers that incrementally merge into <see cref="StructurePlans"/> pass
    /// <paramref name="invalidatePlans"/> false so warm full-world structure plans are not wiped.</summary>
    internal static void Add(StairRun run, bool invalidatePlans)
    {
        run.Island = CrossIslandReads.Tag;
        lock (s_runs)
        {
            s_runs.Add(run);
            if (CrossIslandReads.IsHidden(run.Island)) { AddWalkFloor(run, s_hiddenFloors.GetOrAdd(run.Island, _ => new())); s_anyHidden = true; }
            else AddWalkFloor(run, s_walkFloor);
        }
        StairKeepOut.PartsChanged(run.Island);
        RoadNetworkGenerator.IslandNetworkChanged();
        // A hidden island's staircase enters the plans at its show (StructurePlans.IslandShown), never from its worker.
        if (invalidatePlans && !CrossIslandReads.IsHidden(run.Island)) StructurePlans.InvalidatePlans();
    }

    /// <summary>Canonical ordering of two runs by endpoints.</summary>
    internal static int CompareCanonical(StairRun a, StairRun b)
    {
        int c = a.From.x.CompareTo(b.From.x);
        if (c == 0) c = a.From.y.CompareTo(b.From.y);
        if (c == 0) c = a.To.x.CompareTo(b.To.x);
        return c != 0 ? c : a.To.y.CompareTo(b.To.y);
    }

    /// <summary>Runs in a fixed order, whichever island laid its runs first:
    /// generation lays islands in parallel, and the saved bytes must not
    /// depend on which finished first.</summary>
    public static void SortCanonical()
    {
        lock (s_runs) CrossIslandReads.SortShown(s_runs, r => r.Island, CompareCanonical);
        StairKeepOut.PartsChanged(0);
    }

    public string LogTag => "[STAIRS]";

    public IEnumerable<StructurePiece> Plan(WorldGenerator world, int seed) => PlanWork(world).ToEnd().SelectMany(staircase => staircase);

    /// <summary><see cref="Plan"/>'s work, a staircase an item (StructurePlans.PlanSteps).</summary>
    internal static RoadParallel.SideWork<StairRun, List<StructurePiece>> PlanWork(WorldGenerator world) =>
        s_kept.Work(Runs.ToList(), world, run => PlanRun(run, world), StandsAsPlanned);

    /// <summary>The staircases' plans, each kept while its layout, its pieces as saved and what is round it, and round those it meets (whose
    /// posts it shares), are as they were.</summary>
    private static readonly KeptPlans<StairRun> s_kept = new();

    /// <summary>What a staircase is planned from as it is now: the answer tells later whether all of it still stands so.</summary>
    internal static Func<bool> StandsAsPlanned(StairRun run)
    {
        List<RoadStairRuns.Surroundings> near = MetEnds(run, Runs).Select(met => new RoadStairRuns.Surroundings(met.Item1)).ToList();
        near.Add(new RoadStairRuns.Surroundings(run));
        int count = run.Pieces.Count;
        BuiltStair? saved = BuiltStairs.Of(run);
        object dresser = Dressing;
        return () => run.Pieces.Count == count && ReferenceEquals(saved, BuiltStairs.Of(run)) && ReferenceEquals(dresser, Dressing) && near.TrueForAll(round => round.Stand);
    }

    /// <summary>Plans a single staircase run into its held-whole pieces with its <see cref="PlannedSite"/> and
    /// <see cref="StructurePiece.Staircase"/> attached.</summary>
    internal static List<StructurePiece> PlanRun(StairRun run, WorldGenerator world)
    {
        List<StructurePiece> pieces = PiecesOf(run, world);
        // Held back whole, as a bridge is, by every zone its pieces' bodies reach (StructurePlans.HoldWhole).
        StructurePlans.HoldWhole(pieces);
        StairRun saved = run;
        var planned = new PlannedSite(pieces, () => BuiltStairs.Of(saved) != null, w => Build(saved, w, RoadRules.OfNetwork, pieces));
        foreach (StructurePiece piece in pieces)
        {
            piece.Site = planned;
            piece.Staircase = run;
        }
        return pieces;
    }

    /// <summary>Whether a piece kind is one a staircase's layout holds (steps, floors, fillers, columns and brackets): any
    /// other a kit adds over it (<see cref="StairKit.Dress"/>).</summary>
    internal static bool IsLayoutKind(StructurePieceKind kind) =>
        kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller or StructurePieceKind.StairSupport;

    /// <summary>The kit a staircase is laid in: the one its layout was made for (<see cref="StairRun.Kit"/>), else the one its
    /// steps name; stone for neither.</summary>
    public static StairKit KitOf(StairRun run) => run.Kit ?? StairKit.Of(run.KitName);

    /// <summary>A staircase's kit laying its pieces over its layout on <paramref name="finished"/> ground
    /// (<see cref="StairKit.Dress"/>), each piece's support style chosen on the ground it was laid out on
    /// (<see cref="RoadStairRuns.PlanningGround"/>), what it refuses said in the shortfall. The one call of a staircase's kit:
    /// its first build (<see cref="Dresser"/>) and its road's reading before the road is stored (<see cref="Refusal"/>). A
    /// test's kit may stand here. <c>sharedPosts</c> off (the verdict, <see cref="Refusal"/>, which reads only the shortfall), the
    /// staircases it meets are not dressed for the posts they share (<see cref="DressAmong"/>).</summary>
    internal static Func<StairRun, WorldGenerator, Func<int, int, float>, StairSupport.Shortfall, bool, List<StructurePiece>> Dressing =
        (run, world, finished, shortfall, sharedPosts) => DressAmong(run, Runs, r => RoadStairRuns.PlanningGround(r, world), finished, shortfall, null,
            (x, z) => RoadBiome.At(world, x, z), sharedPosts, s_dressedOnce);

    /// <summary>A staircase's kit laying its pieces over its layout (<see cref="StairKit.Dress"/>) among the staircases
    /// <paramref name="among"/>, those meeting it end to end walked on across (<see cref="MetAtEnds(StairRun, IEnumerable{StairRun})"/>):
    /// the network's (<see cref="Dressing"/>), or a debug gallery's laid apart from it (StairGallery). The one call both make.
    /// <para>Two staircases met end to end each rail their own pieces, so at a corner they share both railings lay a post:
    /// it stands once (<see cref="StairRailing.LeaveShared"/>). Each one met that lays the shared posts
    /// (<see cref="StairRailing.LaysShared"/>) is dressed here as its own call dresses it, on its own planning ground
    /// (<paramref name="natural"/> of it), and the posts it lays are left out of this one's.</para>
    /// <para>With <paramref name="sharedPosts"/> off, the ones met are not dressed: only this one's own pieces and its
    /// <paramref name="shortfall"/>, which the ones met never change (each is dressed with a shortfall of its own), for a caller
    /// that reads only the shortfall (<see cref="Refusal"/>).</para></summary>
    [ThreadStatic] private static IReadOnlyList<StairRun>? t_dressBeside;
    [ThreadStatic] private static IReadOnlyList<RoadSpatialGrid.PlannedPath>? t_dressRoads;
    [ThreadStatic] private static RoadRules? t_dressRules;

    internal static List<StructurePiece> DressAmong(StairRun run, IEnumerable<StairRun> among, Func<StairRun, Func<float, float, float>> natural,
        Func<int, int, float> finished, StairSupport.Shortfall shortfall, bool? weathered, Func<float, float, Heightmap.Biome>? biomeAt,
        bool sharedPosts = true, System.Collections.Concurrent.ConcurrentDictionary<StairRun, OwnDressing>? once = null)
    {
        var all = among as IReadOnlyCollection<StairRun> ?? among.ToList();
        // Read among a road not stored yet (Refusal's), or by an island still building, its walks and roads are not the network's
        // alone, nor by a search among places of its own (GoesRound.Standing), whose ground is not the network's: nothing of it is kept or taken.
        if (t_dressBeside != null || t_dressRoads != null || CrossIslandReads.Me != 0 || GoesRound.Standing != null) once = null;
        bool? ownWeathered = weathered ?? (t_dressRules != null ? StructureWear.Enabled(t_dressRules) : (bool?)null);
        List<StructurePiece> Own(StairRun of, StairSupport.Shortfall said)
        {
            List<StructurePiece> Dress(StairSupport.Shortfall into)
            {
#if ROADS_TESTS
                System.Threading.Interlocked.Increment(ref s_dressings);
#endif
                return KitOf(of).Dress(of, natural(of), finished, ownWeathered, into, MetAtEnds(of, all), biomeAt, ExternalWalkHitFor(of, all, t_dressBeside, t_dressRoads));
            }
            // A staircase a road still being planned would add changes until it is stored.
            return once == null || !all.Contains(of) ? Dress(said) : once.GetOrAdd(of, run => new OwnDressing(run)).Take(Dress, said);
        }
        List<StructurePiece> pieces = Own(run, shortfall);
        if (pieces.Count == 0 || !sharedPosts) return pieces;
        foreach (StairRun other in Meeting(run, all))
        {
            // One met that lays nothing (its build's verdicts, Dresser: ground not known under it, its kit refusing it, not in the
            // world whole) lays no shared post either, so this one's stand.
            if (!StairRailing.LaysShared(other, run) || FirstUnknown(other, finished) != null) continue;
            List<StructurePiece> theirs = Own(other, new StairSupport.Shortfall());
            if (theirs.Count == 0 || WholeFault(other, theirs, finished) != null) continue;
            StairRailing.LeaveShared(pieces, theirs);
        }
        return pieces;
    }

#if ROADS_TESTS
    private static int s_dressings;
    /// <summary>Tests: how many times a staircase's kit has laid its pieces over its layout this process (<see cref="DressAmong"/>).</summary>
    internal static int Dressings => System.Threading.Volatile.Read(ref s_dressings);
#endif

    private static volatile System.Collections.Concurrent.ConcurrentDictionary<StairRun, OwnDressing>? s_dressedOnce;

    /// <summary>The dressings of the last <see cref="DressedOnce"/>, and the world and rules they were laid in.</summary>
    private static volatile System.Collections.Concurrent.ConcurrentDictionary<StairRun, OwnDressing> s_keptDressings = new();
    private static (WorldGenerator? world, RoadRules? rules) s_keptIn;

    /// <summary>
    /// Until disposed, each staircase of the network is dressed once however many ask (<see cref="Dressing"/>): for the bodies of its
    /// supports, for its planned pieces and for the posts it shares with those it meets. Only while nothing a dressing reads changes
    /// (a loaded network made ready, RoadNetworkGenerator.LoadSteps, the plans made, StructurePlans): the staircases, the roads, the
    /// locations' ground, the ground held. One inside another shares its dressings. What the last one laid is taken again where
    /// nothing near the staircase changed since (<see cref="OwnDressing.Stands"/>), but in a generation, whose roads are stored
    /// uncounted. Main thread.
    /// </summary>
    internal static IDisposable DressedOnce()
    {
        if (s_dressedOnce != null) return new DressedOnceScope(opened: false);
        var once = new System.Collections.Concurrent.ConcurrentDictionary<StairRun, OwnDressing>();
        if (!RoadNetworkGenerator.IsGenerating)
        {
            var (world, rules) = (WorldGenerator.instance, RoadRules.OfNetwork);
            if (ReferenceEquals(s_keptIn.world, world) && rules.LaysTheSame(s_keptIn.rules))
                foreach (StairRun run in Runs)
                    if (s_keptDressings.TryGetValue(run, out OwnDressing? kept) && kept.Stands(run)) once[run] = kept;
            s_keptIn = (world, rules);
            s_keptDressings = once;
        }
        s_dressedOnce = once;
        return new DressedOnceScope(opened: true);
    }

    /// <summary>No dressing and no plan is taken again (StructurePlans.ForgetKept).</summary>
    internal static void ForgetDressings()
    {
        s_keptDressings = new();
        s_keptIn = default;
        s_kept.Forget();
    }

    private sealed class DressedOnceScope : IDisposable
    {
        private readonly bool m_opened;
        internal DressedOnceScope(bool opened) => m_opened = opened;
        public void Dispose() { if (m_opened) s_dressedOnce = null; }
    }

    /// <summary>One staircase's own pieces and what its kit says is short of them, laid by the first that asks; every asker gets
    /// pieces of its own. A dressing that throws is tried again by the next.</summary>
    internal sealed class OwnDressing
    {
        private readonly int m_count;
        private readonly RoadStairRuns.Surroundings m_near;
        private List<StructurePiece>? m_pieces;
        private StairSupport.Shortfall? m_said;

        internal OwnDressing(StairRun run) { m_count = run.Pieces.Count; m_near = new(run); }

        /// <summary>Whether it is what dressing <paramref name="run"/> now would lay: its layout as it was, and nothing near it changed.</summary>
        internal bool Stands(StairRun run) => run.Pieces.Count == m_count && m_near.Stand;

        internal List<StructurePiece> Take(Func<StairSupport.Shortfall, List<StructurePiece>> dress, StairSupport.Shortfall into)
        {
            lock (this)
            {
                if (m_pieces == null)
                {
                    var said = new StairSupport.Shortfall();
                    m_pieces = dress(said);
                    m_said = said;
                }
                into.Add(m_said!);
                return m_pieces.ConvertAll(piece => piece.Clone());
            }
        }
    }

    /// <summary>External lower-walk hit probe for <see cref="StairSupport.Lay"/> so arch-overpass bridging
    /// clears the exact same other-staircase walking boxes (<see cref="SupportInOtherWalk"/>) and road headroom envelopes
    /// (<see cref="SupportOnRoad"/>) that <see cref="Refusal"/> verifies. Returns null when no other staircase or road stands near
    /// <paramref name="run"/>.</summary>
    private static StairSupport.ExternalWalkHit? ExternalWalkHitFor(StairRun run, IReadOnlyCollection<StairRun> among,
        IReadOnlyList<StairRun>? besideRuns, IReadOnlyList<RoadSpatialGrid.PlannedPath>? ownRoads)
    {
        float minX = float.PositiveInfinity, minZ = float.PositiveInfinity, maxX = float.NegativeInfinity, maxZ = float.NegativeInfinity;
        foreach (StructurePiece p in run.Pieces)
        {
            if (p.Kind == StructurePieceKind.StairSupport) continue;
            minX = Mathf.Min(minX, p.Position.x); maxX = Mathf.Max(maxX, p.Position.x);
            minZ = Mathf.Min(minZ, p.Position.z); maxZ = Mathf.Max(maxZ, p.Position.z);
        }
        if (minX > maxX) return null;
        Vector2 sMin = new(minX, minZ), sMax = new(maxX, maxZ);

        List<(StairRun other, float sharedReach, List<Vector2> sharedEnds)>? nearRuns = null;
        IEnumerable<StairRun> checkRuns = besideRuns == null ? among : among.Concat(besideRuns);
        Vector2[] runEnds = { run.From, run.To, run.FromMeet ?? run.From, run.ToMeet ?? run.To };
        foreach (StairRun other in checkRuns)
        {
            if (ReferenceEquals(other, run) || other.Clearances.Count == 0) continue;
            if (!other.WalkedNear(sMin, sMax, StairLayout.PieceRun * 3f)) continue;
            float sharedReach = EndToEnd + Mathf.Max(run.Width, other.Width) + StairLayout.PieceRun;
            var sharedEnds = new List<Vector2>();
            Vector2[] otherEnds = { other.From, other.To, other.FromMeet ?? other.From, other.ToMeet ?? other.To };
            foreach (Vector2 re in runEnds)
                if (Array.Exists(otherEnds, oe => Vector2.Distance(re, oe) <= sharedReach))
                    sharedEnds.Add(re);
            (nearRuns ??= new()).Add((other, sharedReach, sharedEnds));
        }

        bool checkNet = RoadSpatialGrid.IsInitialized;
        bool checkOwn = ownRoads is { Count: > 0 };
        if (nearRuns == null && !checkNet && !checkOwn) return null;

        List<(Vector2 p, float surface)>? joinEnds = null;
        if (checkNet || checkOwn)
        {
            joinEnds = JoiningEnds(run);
        }

        bool AtJoiningEnd(in StairKeepOut.Box b) => joinEnds != null && ReachesUnder(joinEnds, b);
        bool RoadPointAtJoiningEnd(Vector2 q, float roadH) => joinEnds != null && RoadMeets(joinEnds, q, roadH);

        return (in StairKeepOut.Box b, float ownerUnderside) =>
        {
            float highestHit = float.NaN;
            Vector2 bCentre = b.Centre;
            if (nearRuns != null)
            {
                foreach (var (other, sharedReach, sharedEnds) in nearRuns)
                {
                    bool atSharedEnd = sharedEnds.Count > 0 && sharedEnds.Exists(e => Vector2.Distance(bCentre, e) <= sharedReach);
                    foreach (StairClearance w in other.Clearances)
                    {
                        if (!StairKeepOut.BodyMeetsWalk(b, w)) continue;
                        float wTop = StairLayout.HighestWalk(w.Centre, w.Half, w.Surface);
                        if (atSharedEnd && b.High <= wTop + 0.01f) continue;
                        float passTop = BridgeStructures.PassUnderTop(w);
                        if (float.IsNaN(highestHit) || passTop > highestHit) highestHit = passTop;
                    }
                }
            }
            if ((checkNet || checkOwn) && !AtJoiningEnd(b))
            {
                RoadStairRuns.RoadHeadroomRange(b, isSupport: true, out float lowest, out float highest);
                if (checkNet && RoadSpatialGrid.TryGetRoadWithin(b.Centre, RoadStairRuns.OnRoad, out Vector2 netPt, minHeight: lowest, maxHeight: highest))
                {
                    if (RoadSpatialGrid.TryGetRoadHeightWithin(netPt, RoadBeside.OnRoad, out float netH))
                    {
                        if (!RoadPointAtJoiningEnd(netPt, netH))
                        {
                            float passTop = BridgeStructures.PassUnderTop(netH);
                            if (float.IsNaN(highestHit) || passTop > highestHit) highestHit = passTop;
                        }
                    }
                    else
                    {
                        float passTop = BridgeStructures.PassUnderTop(highest);
                        if (float.IsNaN(highestHit) || passTop > highestHit) highestHit = passTop;
                    }
                }
                if (checkOwn)
                {
                    foreach (RoadSpatialGrid.PlannedPath path in ownRoads!)
                    {
                        IReadOnlyList<Vector2> pts = path.Points;
                        IReadOnlyList<float> hs = path.Heights;
                        for (int i = 1; i < pts.Count; i++)
                        {
                            Vector2 s0 = pts[i - 1], s1 = pts[i];
                            if (!RoadStairRuns.OnRoadSegment(b.Centre, s0, s1)) continue;
                            Vector2 d = s1 - s0;
                            float t = d.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(b.Centre - s0, d) / d.sqrMagnitude) : 0f;
                            Vector2 roadPt = s0 + d * t;
                            float roadH = Mathf.Lerp(hs[i - 1], hs[i], t);
                            if (RoadPointAtJoiningEnd(roadPt, roadH)) continue;
                            if (roadH > lowest && roadH < highest)
                            {
                                float passTop = BridgeStructures.PassUnderTop(roadH);
                                if (float.IsNaN(highestHit) || passTop > highestHit) highestHit = passTop;
                            }
                        }
                    }
                }
            }
            return highestHit;
        };
    }

    /// <summary>Why a staircase dressed as <paramref name="pieces"/> is not in the world whole, or null where it is:
    /// <see cref="StructureSites.SpatialFault"/> over its ends, its pieces and the ground its record would hold
    /// (<see cref="BuiltStairs.GroundOf"/>). The one test its build asks (<see cref="Dresser"/>, through
    /// <see cref="StructureSites.Refuses"/>, which says it) and a staircase it shares posts with (<see cref="DressAmong"/>).</summary>
    private static string? WholeFault(StairRun run, List<StructurePiece> pieces, Func<int, int, float> finished) =>
        StructureSites.SpatialFault(run.From, run.To, pieces, BuiltStairs.GroundOf(run, pieces, finished));

    /// <summary>A staircase's kit laying its pieces over its layout now: this build's kits (<see cref="StairKit.Dress"/>),
    /// each piece's support style chosen on the ground its layout was laid out on and priced on
    /// (<see cref="RoadStairRuns.PlanningGround"/>), the ground as locations will leave it (chosen on the natural ground, a
    /// flight on a placed location's raised landing was held up as if over the slope under it); what it lays (walls, arches,
    /// corbels, cornices) stands on the finished ground (<see cref="StructureGround.Vertices"/>), on which the support
    /// rule grounds it: chosen and laid on the planning ground, an arch over a road's cut stopped short of the ground the
    /// writer leaves and fell. A later build's kits stand here; so may a test's.</summary>
    /// <para>Where the finished ground under its walking pieces is not known (<see cref="UnknownGround"/>: inside a location whose
    /// ground is not published, a bug under the preload-list rule) its kit lays nothing, said as an error once
    /// (<see cref="StructureGround.NotLaid"/>): its layout's ground is not a stand-in, and nothing waits for it.</para>
    /// <para>One its kit refuses (a walking piece the game's support rule breaks however it is held,
    /// <see cref="StairKit.Dress"/>) lays nothing either, said once (<see cref="SayShortfall"/>); nothing of it is saved, so
    /// each later plan dresses it again on the ground as it then stands. Nor does one not in the world whole
    /// (<see cref="StructureSites.Refuses"/>), which no record keeps either.</para></summary>
    internal static Func<StairRun, WorldGenerator, List<StructurePiece>> Dresser = (run, world) =>
    {
        Func<int, int, float> finished = StructureGround.Vertices(world, t_dressRules ?? RoadRules.OfNetwork);
        if (FirstUnknown(run, finished) is StructurePiece unknown)
        {
            StructureGround.NotLaid(run, Named(run), unknown);
            return new List<StructurePiece>();
        }
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> pieces = Dressing(run, world, finished, shortfall, true);
        if (shortfall.Any) SayShortfall(run, shortfall);
        // Not in the world whole (StructureSites.SpatialFault over its pieces and the ground its record would hold,
        // BuiltStairs.GroundOf): one verdict for laying and saving, so none of it is laid, in any zone.
        if (pieces.Count > 0 && StructureSites.Refuses(run, "staircase", run.From, run.To, pieces, BuiltStairs.GroundOf(run, pieces, finished)))
            return new List<StructurePiece>();
        return pieces;
    };

    /// <summary>The network's staircases as their first build lays them (<see cref="Dresser"/>, the one call: ground not known
    /// under them, the support rule breaking a walking piece however held, not in the world whole), on
    /// <paramref name="world"/>'s finished ground: how many were dressed, and a line for each one its build lays nothing for.
    /// A staircase refused there leaves its road without stairs; the ends audit (StairEnds.AuditAll) reads the layouts, so
    /// only this shows it offline (the maps tool's summary).</summary>
    internal static (int dressed, List<string> refused) DressAll(WorldGenerator world)
    {
        var refused = new List<string>();
        CrossIslandReads.View view = CrossIslandReads.Capture();
        List<StairRun> runs;
        lock (s_runs) runs = SeenRuns(view);
        foreach (StairRun run in runs)
            if (Dresser(run, world).Count == 0) refused.Add(Named(run) + ": laid nothing at its first build (StairStructures.Dresser)");
        return (runs.Count, refused);
    }

    /// <summary>Why a road is refused for a staircase its kit refuses (<see cref="Refusal"/>), in its refusal line.</summary>
    internal const string RefusedBySupport = "a staircase the support rule breaks however held";

    /// <summary>Why a road is refused for a staircase whose dressed supports drop into its own walk
    /// (<see cref="Refusal"/>).</summary>
    internal const string RefusedBySupportInWalk = "a staircase whose supports block its own walk";

    /// <summary>Why a road is refused for a staircase whose dressed supports drop into another staircase's walk
    /// (<see cref="Refusal"/>).</summary>
    internal const string RefusedBySupportInOtherWalk = "a staircase whose supports block another staircase's walk";

    /// <summary>Why a road is refused for a staircase whose dressed supports drop onto a road
    /// (<see cref="Refusal"/>).</summary>
    internal const string RefusedBySupportOnRoad = "a staircase whose supports block a road";

    /// <summary>
    /// Whether <paramref name="run"/>, not stored yet, would be refused by its kit (<see cref="StairKit.Dress"/>: a walking
    /// piece the game's support rule breaks however held) or by its dressed supports (a dressed support piece blocking its own
    /// walk, another staircase's walk, or a road), read through <see cref="Dressing"/> on the finished ground
    /// (<see cref="StructureGround.Vertices"/>), the ground its first build reads (<see cref="Dresser"/>): asked by its road
    /// before it is stored (RoadNetworkGenerator.StairsRefusal), inside RoadTerrainModifier.AsStored, so that ground is the
    /// network's with the road's own fill, cuts and mounds and its staircases' cuts in it, as the writer will leave them:
    /// <see cref="RefusedBySupport"/>, <see cref="RefusedBySupportInWalk"/>, <see cref="RefusedBySupportInOtherWalk"/>, or
    /// <see cref="RefusedBySupportOnRoad"/>, and at <paramref name="at"/> the first offending piece; null where its kit lays it cleanly.
    /// A walking or dressed piece in a location its road does not go to is refused first by the location owner
    /// (NetworkGround.StructureRefusal, with the road's targets), as a crossing's structure is: a Location not on the preload
    /// list keeps its whole footprint, and its ground is not known by design. Where the ground under its walking pieces is still
    /// not known after that (<see cref="UnknownGround"/>: inside a location it may enter whose ground is not published, a bug
    /// under the preload-list rule) its build would lay nothing (<see cref="Dresser"/>), so its road is refused for it: <see cref="UnknownGroundRefusal"/>,
    /// and at <paramref name="at"/> that piece; the one list says the refusal (RoadNetworkGenerator.StairsRefusal, as an error).
    /// <para>Its railing's and parapet's pieces let clip a location or a kept zone go in
    /// <paramref name="clips"/> where asked (NetworkGround.ClipsOf, as its kit dresses it), for its road's record
    /// (RoadNetworkGenerator.ManualAppend.Clipped); read only where it passes.</para>
    /// </summary>
    internal static string? Refusal(StairRun run, WorldGenerator world, out Vector2 at, RoadRules rules,
        IReadOnlyList<StairRun>? besideRuns = null, IReadOnlyList<RoadSpatialGrid.PlannedPath>? ownRoads = null,
        List<NetworkGround.Clip>? clips = null)
    {
        at = run.From;
        // In a location its road does not go to first, by the location owner (NetworkGround.StructureRefusal), as a crossing's
        // structure is (RoadNetworkGenerator.InAnotherLocation): a Location no generation chose has no published ground on any
        // path, so ground not known there is that refusal, not a preload-list bug. Ground not known after it is the bug.
        List<RoadLocationProtection.Targets> targets = TargetsOf(run, ownRoads);
        if (LocationRefusal(run, targets, out Vector2 walkInGroundAt) is string walkInGround)
        {
            at = walkInGroundAt;
            return walkInGround;
        }
        Func<int, int, float> finished = StructureGround.Vertices(world, rules);
        if (FirstUnknown(run, finished) is StructurePiece unknown)
        {
            at = new Vector2(unknown.Position.x, unknown.Position.z);
            return UnknownGroundRefusal + ": " + StructureGround.NotKnown(unknown);
        }
        // Its verdict reads only its own shortfall: the staircases it meets are not dressed for the posts they share.
        var shortfall = new StairSupport.Shortfall();
        IReadOnlyList<StairRun>? prevBeside = t_dressBeside;
        IReadOnlyList<RoadSpatialGrid.PlannedPath>? prevRoads = t_dressRoads;
        t_dressBeside = besideRuns;
        t_dressRoads = ownRoads;
        List<StructurePiece> dressed;
        try { dressed = Dressing(run, world, finished, shortfall, false); }
        finally { t_dressBeside = prevBeside; t_dressRoads = prevRoads; }
        if (dressed.Count > 0)
        {
            IEnumerable<StructurePiece> structural = StructuralPieces(dressed);
            if (LocationRefusal(run, targets, out Vector2 inGroundAt, dressed, clips: clips) is string inGround)
            {
                at = inGroundAt;
                return inGround;
            }
            if (StructureGround.FirstOnUnknownGround(structural, finished) is StructurePiece unknownDressed)
            {
                at = new Vector2(unknownDressed.Position.x, unknownDressed.Position.z);
                return UnknownGroundRefusal + ": " + StructureGround.NotKnown(unknownDressed);
            }
        }
        if (shortfall.Falling.Count > 0)
        {
            at = new Vector2(shortfall.Falling[0].x, shortfall.Falling[0].z);
            return RefusedBySupport;
        }
        if (shortfall.InItsWalk.Count > 0)
        {
            at = new Vector2(shortfall.InItsWalk[0].x, shortfall.InItsWalk[0].z);
            return RefusedBySupportInWalk;
        }
        if (SupportInOtherWalk(run, dressed, besideRuns, out at) is string otherWalk)
            return otherWalk;
        if (SupportOnRoad(run, dressed, ownRoads, out at))
            return RefusedBySupportOnRoad;
        return null;
    }

    /// <summary>
    /// The one read of the pieces a staircase lays against the locations and zones the network keeps out of
    /// (NetworkGround.StructureRefusal, RoadLocationProtection.StructureEnters, with <paramref name="targets"/> the locations it
    /// may enter): its walking pieces and, where its kit has dressed it (<paramref name="dressed"/>, <see cref="Dressing"/>), its
    /// kit's structural pieces (<see cref="StructuralPieces"/>: supports, cornices, railings and parapets), which stand outside
    /// its walk (a black marble parapet's half course, half a metre out past a floor's railed edge, reaches a metre past it).
    /// Asked by its road's final check (<see cref="Refusal"/>) and by the lay as it hands a staircase on
    /// (RoadStairRuns.OnKeptGround of its span, dressed on the planning ground: a railing's and a parapet's places are its walk's),
    /// so a staircase the lay passes is one the final check passes. Null where none enters.
    /// </summary>
    internal static string? LocationRefusal(StairRun run, IReadOnlyList<RoadLocationProtection.Targets> targets, out Vector2 at,
        IReadOnlyList<StructurePiece>? dressed = null, IEnumerable<Vector3>? cuts = null, List<NetworkGround.Clip>? clips = null)
    {
        IEnumerable<StructurePiece> pieces = WalkingPieces(run);
        if (dressed is { Count: > 0 }) pieces = pieces.Concat(StructuralPieces(dressed));
        return NetworkGround.StructureRefusal(pieces, targets, out at, cuts, clips);
    }

    /// <summary>The structural pieces of a dressed staircase (walking, step blocks, supports, railings/parapets; excluding
    /// decorative vines and debris, matching <see cref="StructureGround.Measure"/>).</summary>
    private static IEnumerable<StructurePiece> StructuralPieces(IEnumerable<StructurePiece> pieces) =>
        pieces.Where(p => p.Kind != StructurePieceKind.Flair && p.Kind != StructurePieceKind.Debris);

    /// <summary>The location targets a staircase may enter when checking its dressed pieces against
    /// <see cref="NetworkGround.StructureRefusal"/>: its road's targets (<paramref name="ownRoads"/>), plus its own location
    /// when <paramref name="run"/> is a location approach (<see cref="StairRun.KeepsLocationRocks"/>).</summary>
    private static List<RoadLocationProtection.Targets> TargetsOf(StairRun run, IReadOnlyList<RoadSpatialGrid.PlannedPath>? ownRoads)
    {
        var targets = new List<RoadLocationProtection.Targets>();
        if (ownRoads != null)
            foreach (RoadSpatialGrid.PlannedPath p in ownRoads)
                targets.Add(p.Locations);
        if (run.KeepsLocationRocks && RoadStairRuns.LocationOf(run) is Vector2 loc)
            targets.Add(new RoadLocationProtection.Targets(null, loc));
        return targets;
    }

    /// <summary>Whether any dressed support piece of <paramref name="run"/> intersects the pass-under
    /// walking box (<see cref="StairKeepOut.BodyMeetsWalk"/>) of another staircase in the network (<see cref="Runs"/>) or on
    /// the same road (<paramref name="besideRuns"/>).</summary>
    private static string? SupportInOtherWalk(StairRun run, List<StructurePiece> dressed, IReadOnlyList<StairRun>? besideRuns, out Vector2 at)
    {
        at = default;
        var supports = new List<StairKeepOut.Box>();
        float minX = float.PositiveInfinity, minZ = float.PositiveInfinity, maxX = float.NegativeInfinity, maxZ = float.NegativeInfinity;
        foreach (StructurePiece p in dressed)
        {
            if (p.Kind != StructurePieceKind.StairSupport) continue;
            StairKeepOut.Box b = StairKeepOut.BodyOf(p);
            supports.Add(b);
            Vector2 v = new(-b.U.y, b.U.x);
            float ex = FloatBits.Abs(b.U.x) * b.HalfU + FloatBits.Abs(v.x) * b.HalfV;
            float ez = FloatBits.Abs(b.U.y) * b.HalfU + FloatBits.Abs(v.y) * b.HalfV;
            minX = Mathf.Min(minX, b.Centre.x - ex); maxX = Mathf.Max(maxX, b.Centre.x + ex);
            minZ = Mathf.Min(minZ, b.Centre.y - ez); maxZ = Mathf.Max(maxZ, b.Centre.y + ez);
        }
        if (supports.Count == 0) return null;
        Vector2 sMin = new(minX, minZ), sMax = new(maxX, maxZ);
        IEnumerable<StairRun> CheckList = besideRuns == null ? Runs : Runs.Concat(besideRuns);
        foreach (StairRun other in CheckList)
        {
            if (ReferenceEquals(other, run) || other.Clearances.Count == 0) continue;
            if (!other.WalkedNear(sMin, sMax, StairLayout.PieceRun * 2f)) continue;
            float sharedReach = EndToEnd + Mathf.Max(run.Width, other.Width) + StairLayout.PieceRun;
            var sharedEnds = new List<Vector2>();
            Vector2[] runEnds = { run.From, run.To, run.FromMeet ?? run.From, run.ToMeet ?? run.To };
            Vector2[] otherEnds = { other.From, other.To, other.FromMeet ?? other.From, other.ToMeet ?? other.To };
            foreach (Vector2 re in runEnds)
                if (Array.Exists(otherEnds, oe => Vector2.Distance(re, oe) <= sharedReach))
                    sharedEnds.Add(re);
            foreach (StairKeepOut.Box b in supports)
            {
                bool atSharedEnd = sharedEnds.Count > 0 && sharedEnds.Exists(e => Vector2.Distance(b.Centre, e) <= sharedReach);
                foreach (StairClearance w in other.Clearances)
                {
                    if (!StairKeepOut.BodyMeetsWalk(b, w)) continue;
                    float wTop = StairLayout.HighestWalk(w.Centre, w.Half, w.Surface);
                    if (atSharedEnd && b.High <= wTop + 0.01f) continue;
                    at = b.Centre;
                    return RefusedBySupportInOtherWalk;
                }
            }
        }
        return null;
    }

    /// <summary>A staircase's pieces at its lowest and its highest walk, where a road may meet it: by its ends only where it is all level.</summary>
    private static List<(Vector2 p, float surface)> JoiningEnds(StairRun run)
    {
        var ends = new List<(Vector2 p, float surface)>();
        float low = float.PositiveInfinity, high = float.NegativeInfinity;
        foreach (StructurePiece p in run.Pieces)
        {
            if (p.Kind == StructurePieceKind.StairSupport) continue;
            float s = RoadStairRuns.Surface(p);
            low = Mathf.Min(low, s); high = Mathf.Max(high, s);
        }
        bool flat = high - low <= 0.1f;
        bool hasEnds = (run.From - run.To).sqrMagnitude > 1e-4f;
        foreach (StructurePiece p in run.Pieces)
        {
            if (p.Kind == StructurePieceKind.StairSupport) continue;
            float s = RoadStairRuns.Surface(p);
            if (!(s <= low + 0.1f || s >= high - 0.1f)) continue;
            var pos = new Vector2(p.Position.x, p.Position.z);
            if (flat && hasEnds && Vector2.Distance(pos, run.From) > StairLayout.PieceRun && Vector2.Distance(pos, run.To) > StairLayout.PieceRun) continue;
            ends.Add((pos, s));
        }
        return ends;
    }

    /// <summary>Whether a support stands within a joining step of one of <paramref name="ends"/>, no higher than its walk's junction.</summary>
    private static bool ReachesUnder(List<(Vector2 p, float surface)> ends, in StairKeepOut.Box b)
    {
        foreach (var e in ends)
            if (Vector2.Distance(b.Centre, e.p) <= RoadStairRuns.JoiningStep && b.High <= e.surface + RoadStairRuns.JunctionHeight)
                return true;
        return false;
    }

    /// <summary>Whether a road at <paramref name="q"/>, <paramref name="roadH"/> high, meets the staircase at one of <paramref name="ends"/>.</summary>
    private static bool RoadMeets(List<(Vector2 p, float surface)> ends, Vector2 q, float roadH)
    {
        foreach (var e in ends)
            if (Vector2.Distance(q, e.p) <= RoadStairRuns.JoiningStep && FloatBits.Abs(e.surface - roadH) <= RoadStairRuns.JunctionHeight)
                return true;
        return false;
    }

    /// <summary>Whether any dressed support piece of <paramref name="run"/> stands inside the pass-under
    /// headroom box (RoadStairRuns.RoadHeadroomRange) of a network road (<see cref="RoadSpatialGrid"/>) or of its own road
    /// (<paramref name="ownRoads"/>), outside its joining ends at the ends' level.</summary>
    private static bool SupportOnRoad(StairRun run, List<StructurePiece> dressed, IReadOnlyList<RoadSpatialGrid.PlannedPath>? ownRoads, out Vector2 at)
    {
        at = default;
        bool checkNet = RoadSpatialGrid.IsInitialized;
        bool checkOwn = ownRoads is { Count: > 0 };
        if (!checkNet && !checkOwn) return false;
        var supports = new List<StairKeepOut.Box>();
        foreach (StructurePiece p in dressed)
            if (p.Kind == StructurePieceKind.StairSupport) supports.Add(StairKeepOut.BodyOf(p));
        if (supports.Count == 0) return false;
        List<(Vector2 p, float surface)> ends = JoiningEnds(run);
        bool RoadPointAtJoiningEnd(Vector2 q, float roadH) => RoadMeets(ends, q, roadH);
        foreach (StairKeepOut.Box b in supports)
        {
            if (ReachesUnder(ends, b)) continue;
            RoadStairRuns.RoadHeadroomRange(b, isSupport: true, out float lowest, out float highest);
            if (checkNet && RoadSpatialGrid.TryGetRoadWithin(b.Centre, RoadStairRuns.OnRoad, out Vector2 netPt, minHeight: lowest, maxHeight: highest))
            {
                bool atEnd = false;
                if (RoadSpatialGrid.TryGetRoadHeightWithin(netPt, RoadBeside.OnRoad, out float netH))
                    atEnd = RoadPointAtJoiningEnd(netPt, netH);
                if (!atEnd)
                {
                    at = b.Centre;
                    return true;
                }
            }
            if (checkOwn)
            {
                foreach (RoadSpatialGrid.PlannedPath path in ownRoads!)
                {
                    IReadOnlyList<Vector2> pts = path.Points;
                    IReadOnlyList<float> hs = path.Heights;
                    for (int i = 1; i < pts.Count; i++)
                    {
                        Vector2 s0 = pts[i - 1], s1 = pts[i];
                        if (!RoadStairRuns.OnRoadSegment(b.Centre, s0, s1)) continue;
                        Vector2 d = s1 - s0;
                        float t = d.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(b.Centre - s0, d) / d.sqrMagnitude) : 0f;
                        Vector2 roadPt = s0 + d * t;
                        float roadH = Mathf.Lerp(hs[i - 1], hs[i], t);
                        if (RoadPointAtJoiningEnd(roadPt, roadH)) continue;
                        if (roadH > lowest && roadH < highest)
                        {
                            at = b.Centre;
                            return true;
                        }
                    }
                }
            }
        }
        return false;
    }

    /// <summary>Why a road is refused for a staircase on ground not known under its walking pieces (<see cref="Refusal"/>).</summary>
    internal const string UnknownGroundRefusal = "a staircase on ground not known";

    /// <summary>A staircase as said in the logs.</summary>
    private static string Named(StairRun run) => FormattableString.Invariant(
        $"[STAIRS] staircase {KitOf(run).Name} ({run.From.x:F1}, {run.From.y:F1}) -> ({run.To.x:F1}, {run.To.y:F1})");

    /// <summary>The first of <paramref name="run"/>'s walking pieces on ground not known (<see cref="UnknownGround"/>'s test).</summary>
    private static StructurePiece? FirstUnknown(StairRun run, Func<int, int, float> finished) =>
        StructureGround.FirstOnUnknownGround(WalkingPieces(run), finished);

    /// <summary>The first of <paramref name="run"/>'s walking pieces with a vertex of <paramref name="finished"/> ground not
    /// known within <see cref="StructureGround.HeldReach"/> of its origin (<see cref="StructureGround.FirstOnUnknownGround"/>),
    /// said; null where all of it is known.</summary>
    internal static string? UnknownGround(StairRun run, Func<int, int, float> finished) =>
        StructureGround.FirstOnUnknownGround(WalkingPieces(run), finished) is StructurePiece piece ? StructureGround.NotKnown(piece) : null;

    /// <summary>The pieces of <paramref name="run"/>'s layout whose ground must be known (<see cref="UnknownGround"/>): its
    /// walking pieces, its layout's columns and brackets not among them.</summary>
    internal static IEnumerable<StructurePiece> WalkingPieces(StairRun run) =>
        run.Pieces.Where(p => IsLayoutKind(p.Kind) && p.Kind != StructurePieceKind.StairSupport);

    /// <summary>How near another staircase's end must stand to one of <see cref="MetAtEnds"/>'s run's for the two to meet end to
    /// end, and how far round it their walking pieces are taken.</summary>
    private const float EndToEnd = 1.5f, EndToEndReach = 6f;

    /// <summary>The walking pieces (steps, floors, fillers) of every other staircase with an end where one of
    /// <paramref name="run"/>'s is (its recorded point or where the road meets it, within <see cref="EndToEnd"/>), those within
    /// <see cref="EndToEndReach"/> of it: two staircases meeting end to end, the walk carried on from one onto the other
    /// (two black marble staircases in game, a 2x2 connector at -6921.0,-3653.8 with a flight on each side). Each is
    /// laid by its own staircase; the railing walks on across them (<see cref="StairRailing.Lay"/>).</summary>
    internal static List<StructurePiece> MetAtEnds(StairRun run) => MetAtEnds(run, Runs);

    /// <summary><see cref="MetAtEnds(StairRun)"/> among the staircases <paramref name="among"/> rather than the network's.</summary>
    internal static List<StructurePiece> MetAtEnds(StairRun run, IEnumerable<StairRun> among)
    {
        var beside = new List<StructurePiece>();
        foreach (var (other, end) in MetEnds(run, among))
            foreach (StructurePiece p in other.Pieces)
                if (p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller
                    && Vector2.Distance(new Vector2(p.Position.x, p.Position.z), end) <= EndToEndReach && !beside.Contains(p))
                    beside.Add(p);
        // A flight off a viaduct's deck meets the deck at its top: the deck's last module, two floors abreast at its
        // walking surface inward of its edge (DvergrViaduct's deck, the flight's width), as the end reader reads a floor. The
        // deck's end is read back from the saved crossings where the run was (DeckTopOf): no record keeps StairRun.DeckTop.
        if ((run.DeckTop ?? DeckTopOf(run)) is { } deck)
        {
            Vector2 across = new(-deck.Up.y, deck.Up.x);
            foreach (float side in new[] { -0.5f, 0.5f })
            {
                Vector2 c = deck.Edge + deck.Up * (StairLayout.PieceRun / 2f) + across * (side * StairLayout.PieceRun);
                beside.Add(new StructurePiece
                {
                    Kind = StructurePieceKind.StairFloor, Prefab = StairKit.BlackMarble.Floor,
                    Position = new Vector3(c.x, deck.Height - StairKit.BlackMarble.FloorTop, c.y), YawDegrees = BridgeLayout.YawDegrees(deck.Up),
                });
            }
        }
        return beside;
    }

    /// <summary>Whether <paramref name="run"/> has a walking step or floor on the first row off <paramref name="end"/>'s deck edge,
    /// level with the deck within a step: the one test of a staircase meeting a deck end (<see cref="DeckTopOf"/> and
    /// DvergrViaduct.FlightAt).</summary>
    internal static bool MeetsDeckEnd(StairRun run, StructureEnds.End end)
    {
        if (end.Steps != 0) return false;
        float floorTop = StairKit.Of(run.KitName).FloorTop;
        Vector2 first = StructureEnds.StepCentre(end.Edge, end.Up, 0);
        foreach (StructurePiece p in run.Pieces)
            if (p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor
                && Vector2.Distance(new Vector2(p.Position.x, p.Position.z), first) <= StairLayout.PieceRun
                && (StairLayout.Walkable(p.Position.y + StairLayout.PieceRise, end.Height) || StairLayout.Walkable(p.Position.y, end.Height)
                    || StairLayout.Walkable(p.Position.y + floorTop, end.Height)))
                return true;
        return false;
    }

    /// <summary>
    /// The deck end a staircase read back without its <see cref="StairRun.DeckTop"/> (not
    /// saved) leaves at its top, from the network's saved crossings (RoadCrossing.FromEnd, ToEnd): an end with no steps whose
    /// edge is one of the run's ends (its recorded <see cref="StairRun.From"/>/<see cref="StairRun.To"/> or where it meets the
    /// road/deck, <see cref="StairRun.FromMeet"/>/<see cref="StairRun.ToMeet"/>, as <see cref="MetEnds"/> reads them: a stair-gate
    /// flight off a deck records the bank cell in From/To and the deck edge in FromMeet/ToMeet), where a walked piece of the run
    /// stands on the deck's first row off the edge, level with the deck within a step (<see cref="MeetsDeckEnd"/>): a flight off the
    /// deck (StructureEnds.Flight or RoadStairSpan off a deck row), as the viaduct reads it back the other way
    /// (DvergrViaduct.FlightAt). Null for any other staircase. Without it, a world read back would rail the deck's side of a flight's top across
    /// the way onto the deck (as at a 45 degree viaduct's west end, -8598,69.7,3415, or where a stair-gate parapet flight's
    /// FromMeet meets end.Edge while From stands a metre off at ToBank). Whatever the flight's
    /// kit: a flight is laid in its crossing's own stair kit (StructureEnds.FlightKit, a stone bridge's in stone, a wooden kit's in
    /// its wood), its floor's walking surface its kit's (StairKit.FloorTop); read for black marble alone, a stone flight read back
    /// would find no deck.
    /// </summary>
    internal static (Vector2 Edge, Vector2 Up, float Height)? DeckTopOf(StairRun run)
    {
        Vector2[] ends = { run.From, run.To, run.FromMeet ?? run.From, run.ToMeet ?? run.To };
        foreach (RoadCrossing c in RoadNetworkGenerator.CrossingsSnapshot())
            foreach (StructureEnds.End? e in new[] { c.FromEnd, c.ToEnd })
            {
                if (e is not StructureEnds.End end || !end.IsStructure || end.Steps != 0) continue;
                if (!Array.Exists(ends, p => Vector2.Distance(p, end.Edge) <= DeckEndReach)) continue;
                if (MeetsDeckEnd(run, end)) return (end.Edge, end.Up, end.Height);
            }
        return null;
    }

    /// <summary>How near a staircase's end must be to a deck's edge for <see cref="DeckTopOf"/>: the flight's run ends on the
    /// edge itself (RoadNetworkGenerator's flights, RunOf to the end's edge); a saved point's rounding.</summary>
    private const float DeckEndReach = 0.1f;

    /// <summary>Every piece of the network's staircases meeting <paramref name="run"/> end to end (<see cref="Meeting"/>), whole:
    /// a level run carried on across onto one is judged with all of its floors (StairEnds.LevelRuns), not only those within
    /// <see cref="EndToEndReach"/> of the end.</summary>
    internal static List<StructurePiece> MetEndToEnd(StairRun run) => Meeting(run, Runs).SelectMany(o => o.Pieces).ToList();

    /// <summary>The staircases among <paramref name="among"/> that meet <paramref name="run"/> end to end
    /// (<see cref="MetEnds"/>), each once.</summary>
    private static IEnumerable<StairRun> Meeting(StairRun run, IEnumerable<StairRun> among) =>
        MetEnds(run, among).Select(m => m.other).Distinct();

    /// <summary>Each other staircase among <paramref name="among"/> with an end where one of <paramref name="run"/>'s is (its
    /// recorded point or where the road meets it, within <see cref="EndToEnd"/>), with that end of <paramref name="run"/>'s: the
    /// one test of two staircases met end to end (<see cref="MetAtEnds(StairRun, IEnumerable{StairRun})"/>).</summary>
    private static IEnumerable<(StairRun other, Vector2 end)> MetEnds(StairRun run, IEnumerable<StairRun> among)
    {
        Vector2[] Points(StairRun r) => new[] { r.From, r.To, r.FromMeet ?? r.From, r.ToMeet ?? r.To };
        Vector2[] mine = Points(run);
        foreach (StairRun other in among)
        {
            if (ReferenceEquals(other, run)) continue;
            foreach (Vector2 end in mine)
                if (Array.Exists(Points(other), p => Vector2.Distance(p, end) <= EndToEnd)) yield return (other, end);
        }
    }

    /// <summary>The staircases whose shortfall was said already: a staircase is dressed again each time the plans are made.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<StairRun, object> s_saidShortfall = new();

    /// <summary>Say, once per staircase, what its kit could not hold up as its search priced it (<see cref="StairSupport.Lay"/>):
    /// a walking piece left with nothing under it, a wall stopped short of the ground, a support the game's support rule would
    /// break, a walking piece it breaks however held (the staircase refused, <see cref="StairKit.Dress"/>), or a walking piece
    /// it holds under the margin. The search never lays any of them (an
    /// older build's saved layout, or the search and the kit reading different ground): unsaid, a check in game found a floating stair
    /// by eye or not at all.</summary>
    /// <summary>True when a shortfall left walking pieces unheld, refused the staircase, or intruded into the walk;
    /// pruned support pieces (<see cref="StairSupport.Shortfall.Fell"/>), max-course skirts
    /// (<see cref="StairSupport.Shortfall.ShortWalls"/>), and low-margin but standing walking pieces
    /// (<see cref="StairSupport.Shortfall.Weak"/>) are non-actionable diagnostics logged at Debug.</summary>
    internal static bool IsStructuralWarning(StairSupport.Shortfall shortfall) =>
        shortfall.Unheld.Count > 0 || shortfall.Falling.Count > 0 || shortfall.InItsWalk.Count > 0;

    private static void SayShortfall(StairRun run, StairSupport.Shortfall shortfall)
    {
        lock (s_saidShortfall)
        {
            if (s_saidShortfall.TryGetValue(run, out _)) return;
            s_saidShortfall.Add(run, run);
        }
        static string At(List<Vector3> points) => string.Join(" ", points.ConvertAll(p =>
            FormattableString.Invariant($"({p.x:F1}, {p.y:F1}, {p.z:F1})")).Distinct());
        string message = FormattableString.Invariant(
            $"[STAIRS] staircase {KitOf(run).Name} ({run.From.x:F1}, {run.From.y:F1}) -> ({run.To.x:F1}, {run.To.y:F1}){(run.KeepsLocationRocks ? " at a location" : "")}: ") +
            string.Join("; ", Array.FindAll(new[]
            {
                shortfall.Unheld.Count > 0 ? $"{shortfall.Unheld.Count} walking piece(s) with nothing within reach to hold them up, left unheld at {At(shortfall.Unheld)}" : "",
                shortfall.ShortWalls.Count > 0 ? FormattableString.Invariant($"{shortfall.ShortWalls.Count} wall cell(s) stopped at {StairSupport.MostCourses} courses short of the ground, lowest at {At(shortfall.ShortWalls)}") : "",
                shortfall.Fell.Count > 0 ? $"{shortfall.Fell.Count} support piece(s) the game's support rule would break, left out, at {At(shortfall.Fell)}" : "",
                shortfall.Falling.Count > 0 ? $"refused, nothing laid: {shortfall.Falling.Count} walking piece(s) the game's support rule breaks however held, at {At(shortfall.Falling)}" : "",
                shortfall.Weak.Count > 0 ? FormattableString.Invariant($"{shortfall.Weak.Count} walking piece(s) held under {DvergrViaduct.HoldMargin} times their least, laid, at {At(shortfall.Weak)}") : "",
                shortfall.InItsWalk.Count > 0 ? $"{shortfall.InItsWalk.Count} support piece(s) in its own walk (refused at generation), at {At(shortfall.InItsWalk)}" : "",
            }, t => t.Length > 0));
        if (IsStructuralWarning(shortfall))
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning(message);
        else
            DevBuild.Say(message);
    }

    /// <summary>The pieces of a staircase as they are laid: those saved when its first zone was built
    /// (<see cref="BuiltStairs"/>), else its kit's laid over its layout now (<see cref="Dresser"/>): a staircase nobody has
    /// reached, or one a world built zones of before staircases were saved, which is laid zone by zone so.</summary>
    public static List<StructurePiece> PiecesOf(StairRun run, WorldGenerator world) => BuiltStairs.Of(run)?.PiecesForPlan() ?? Dresser(run, world);

    /// <summary><see cref="PiecesOf(StairRun, WorldGenerator)"/> with explicit <paramref name="rules"/> (e.g. player-road
    /// <see cref="RoadRules.Weathered"/>) and optional uncommitted <paramref name="ownRoads"/> visible to
    /// <see cref="ExternalWalkHitFor"/> so background pre-dressing matches post-commit <see cref="RoadSpatialGrid"/> reads.</summary>
    internal static List<StructurePiece> PiecesOf(StairRun run, WorldGenerator world, RoadRules? rules, IReadOnlyList<RoadSpatialGrid.PlannedPath>? ownRoads = null)
    {
        if (rules == null && (ownRoads == null || ownRoads.Count == 0)) return PiecesOf(run, world);
        RoadRules? prevRules = t_dressRules;
        IReadOnlyList<RoadSpatialGrid.PlannedPath>? prevRoads = t_dressRoads;
        if (rules != null) t_dressRules = rules;
        if (ownRoads != null && ownRoads.Count > 0) t_dressRoads = ownRoads;
        try { return PiecesOf(run, world); }
        finally { t_dressRules = prevRules; t_dressRoads = prevRoads; }
    }

    /// <summary>
    /// The pieces of a staircase whose first zone is built now: <paramref name="planned"/>, the pieces of the plan being
    /// laid, else its kit's laid over its layout now (<see cref="Dresser"/>), with this build's kits; saved with the ground its
    /// layout was settled on (<see cref="BuiltStairs.Keep"/>), so every later zone, on this build or a later one, lays the
    /// same pieces on the same ground. A staircase saved already keeps its pieces.
    /// </summary>
    public static List<StructurePiece> Build(StairRun run, WorldGenerator world, RoadRules rules, List<StructurePiece>? planned = null,
        List<GroundPin>? ground = null)
    {
        if (BuiltStairs.Of(run) is BuiltStair built) return built.PiecesForPlan();
        List<StructurePiece> pieces = planned ?? Dresser(run, world);
        if (pieces.Count > 0) BuiltStairs.Keep(run, KitOf(run), pieces, world, rules, ground);
        return pieces;
    }

    /// <summary>Vegetation kept off a staircase's pieces: a square 1.5 m each way round the middle of each walked piece and of
    /// each railing post and rail, the railing's own clearing (not walking space: about 1.5 m past the walk's edge). None
    /// round a support, nor a vine, which hangs on the staircase's own pieces. The one owner of the railing's clearing
    /// (docs/OWNERS.md, vegetation).</summary>
    public void AddClearAreas(List<StructurePiece> zonePieces, List<(Vector3 centre, float radius)> areas)
    {
        foreach (StructurePiece piece in zonePieces)
            if (piece.Kind is not (StructurePieceKind.StairSupport or StructurePieceKind.Flair))
                areas.Add((piece.Position, StairLayout.PieceRun * 0.75f));
    }

    /// <summary>
    /// A staircase's walk: its stored walking boxes (<see cref="StairRun.Clearances"/>, StairLayout.AddClearance), every walked
    /// piece's whether it is laid or left out as buried (BuriedPieces.Drop leaves its box), those whose middle stands in a
    /// near zone, each as a walk (<see cref="WalkOf(StairClearance)"/>). The one stored walk the rock clearing reads too
    /// (<see cref="AddClearances"/>), as a bridge's vegetation and rock read its own (BridgeStructures.WalkOf). Read from the
    /// staircase's stored boxes when any of its planned pieces may be laid (<see cref="StructurePlans.BuildableStaircases"/>).
    /// The nearby-zone <paramref name="buildable"/> alone cannot decide this: a buried flight may have pieces only far away.
    /// </summary>
    public void AddWalksNear(IReadOnlyList<Vector2s> near, Func<Vector2s, List<StructurePiece>?> buildable, List<StairSupport.Walk> walks)
    {
        foreach (var (_, box) in StructurePlans.StairWalks().In(near)) walks.Add(WalkOf(box));
    }

    /// <summary>The walking surface of each laid walking piece of a staircase (a step, a floor, a filler), in its staircase's
    /// kit (StairSupport.WalkOf, the footprint its supports are chosen under): its footprint and its underside, a step's its
    /// foot, a floor's or a block's its bottom. None for a support, a rail or a vine. A buried piece left out is not laid, so
    /// it has none.</summary>
    public void AddWalks(List<StructurePiece> pieces, List<StairSupport.Walk> walks)
    {
        foreach (StructurePiece piece in pieces)
        {
            if (!piece.Walked) continue;
            StairKit kit = piece.Staircase is StairRun run ? KitOf(run) : StairKit.OfPrefab(piece.Prefab);
            if (StairSupport.WalkOf(piece, kit) is StairSupport.Walk walk) walks.Add(walk);
        }
    }

    /// <summary>A stored walking box as the walk it stands over: its footprint, from its lowest walk
    /// (<see cref="StairLayout.LowestWalk"/>) to its highest (<see cref="StairLayout.HighestWalk"/>), so what reaches it is what
    /// reaches the walking surface or the headroom over it (VegetationClearing.CentresOf), not the piece's underside: a buried
    /// flight's walk is its walking surface, under the ground over it.</summary>
    internal static StairSupport.Walk WalkOf(StairClearance box)
    {
        float lowest = StairLayout.LowestWalk(box.Centre, box.Half), highest = StairLayout.HighestWalk(box.Centre, box.Half, box.Surface);
        Vector2 back = new Vector2(box.Centre.x, box.Centre.z) - StairLayout.Forward(box.YawDegrees) * box.Half.z;
        return new StairSupport.Walk(back, box.YawDegrees, 2f * box.Half.z, 2f * box.Half.x, lowest, false, highest - lowest);
    }

    public void AddClearances(Vector3 centre, float radius, List<StructureClearance> clearances)
    {
        var c = new Vector2(centre.x, centre.z);
        float reach = radius + StairLayout.PieceRun;
        foreach (var (run, boxes) in StructurePlans.StairWalks().Near(c, reach))
        {
            AddClearances(run, boxes, c, reach, clearances);
        }
    }

    /// <summary>The rock a walker on <paramref name="run"/>, laid or planned, needs cleared, of its walking boxes <paramref name="boxes"/> within
    /// <paramref name="reach"/> of <paramref name="c"/>: a row's lanes as one row box with one walker's corridor through its middle (RowsOf,
    /// RoadRockPolicy.MinOpening): rock is cleared for a player to get through, and may overlap the rest of the stair over its tread layer.</summary>
    internal static void AddClearances(StairRun run, IEnumerable<StairClearance> boxes, Vector2 c, float reach, List<StructureClearance> clearances)
    {
        foreach (StairClearance box in RowsOf(boxes, run.Width, c, reach))
            if (Vector2.Distance(new Vector2(box.Centre.x, box.Centre.z), c) <= reach)
                clearances.Add(new StructureClearance(box.Centre, box.Half, box.YawDegrees, box.Surface, wholeOnly: false, run.KeepsLocationRocks,
                    RoadRockPolicy.MinOpening * 0.5f));
    }

    /// <summary>A run's stored walking boxes (<paramref name="boxes"/>, <paramref name="width"/> wide) near <paramref name="c"/>, the lanes of one row (boxes abreast: the same heading, surface
    /// and place along the walk, side by side) as one row box. Its clearance (<see cref="AddClearances"/>) is one walker's corridor
    /// the narrowest a carve leaves (<see cref="RoadRockPolicy.MinOpening"/>, the player capsule and about a quarter metre either
    /// side) centred on the row, not each lane's own; the tread layer stays the row's whole width (RockClearances.AddBox).</summary>
    internal static IEnumerable<StairClearance> RowsOf(IEnumerable<StairClearance> boxes, float width, Vector2 c, float reach)
    {
        var near = boxes.Where(b => Vector2.Distance(new Vector2(b.Centre.x, b.Centre.z), c) <= reach + width).ToList();
        var used = new bool[near.Count];
        for (int i = 0; i < near.Count; i++)
        {
            if (used[i]) continue;
            used[i] = true;
            StairClearance a = near[i];
            Vector2 across = new Vector2(Mathf.Cos(a.YawDegrees * Mathf.Deg2Rad), -Mathf.Sin(a.YawDegrees * Mathf.Deg2Rad));
            Vector2 along = StairLayout.Forward(a.YawDegrees);
            float minX = -a.Half.x, maxX = a.Half.x;
            Vector2 a2 = new(a.Centre.x, a.Centre.z);
            float low = a.Centre.y - a.Half.y, high = a.Centre.y + a.Half.y;
            for (int j = i + 1; j < near.Count; j++)
            {
                StairClearance b = near[j];
                if (used[j] || Mathf.Abs(Mathf.DeltaAngle(a.YawDegrees, b.YawDegrees)) > 0.5f || Mathf.Abs(a.Surface - b.Surface) > 0.01f
                    || Mathf.Abs(a.Half.z - b.Half.z) > 0.01f) continue;
                Vector2 d = new Vector2(b.Centre.x, b.Centre.z) - a2;
                if (Mathf.Abs(Vector2.Dot(d, along)) > 0.05f) continue;
                float x = Vector2.Dot(d, across);
                // Abreast and touching (a lane's width apart, within 5 cm).
                if (x - b.Half.x > maxX + 0.05f || x + b.Half.x < minX - 0.05f) continue;
                used[j] = true;
                minX = Mathf.Min(minX, x - b.Half.x); maxX = Mathf.Max(maxX, x + b.Half.x);
                low = Mathf.Min(low, b.Centre.y - b.Half.y); high = Mathf.Max(high, b.Centre.y + b.Half.y);
            }
            Vector2 mid = a2 + across * ((minX + maxX) * 0.5f);
            yield return new StairClearance(new Vector3(mid.x, (low + high) * 0.5f, mid.y), new Vector3((maxX - minX) * 0.5f, (high - low) * 0.5f, a.Half.z),
                a.YawDegrees, a.Surface);
        }
    }

    /// <summary>The format the staircase record is written in, 8: per run its ends, width, whether it keeps a location's rocks,
    /// its kit and the layout that laid it; per piece its kind, prefab, position, yaw and whether it is cantilevered; then its clearances; then the
    /// ground it stands on (<see cref="GroundPin"/>); then where the road meets each end (<see cref="StairRun.FromMeet"/>,
    /// <see cref="StairRun.ToMeet"/>); then the road that meets
    /// each end (<see cref="StairRun.FromRoad"/>, <see cref="StairRun.ToRoad"/>: a count of its points, -1 for none, then
    /// each). The released 1.4.x saved no staircases. An earlier format is read only as an empty list (the same eight-byte
    /// header in every format): its network is not read (RoadSpatialGrid.SavedEncoding), so staircases in one stand on a
    /// network that is gone, and the record is kept as it is (RoadNetworkPersistence.ReadOrKeep).</summary>
    private const int FormatVersion = 8;

    internal static bool IsLegacy(byte[]? bytes) =>
        bytes is { Length: >= 8 } && BitConverter.ToInt32(bytes, 0) is > 0 and < FormatVersion;

    public static byte[] Serialize()
    {
        List<AsStored> runs = RunsAsStored();
        var head = new byte[2 * sizeof(int)];
        BitConverter.GetBytes(FormatVersion).CopyTo(head, 0);
        BitConverter.GetBytes(runs.Count).CopyTo(head, sizeof(int));
        return s_saved.Bytes(runs, (writer, run) => Write(writer, run.Run), _ => head, Array.Empty<byte>());
    }

    /// <summary>The staircases a save would write afresh, written ahead of it.</summary>
    internal static void KeepSaved() => s_saved.Keep(RunsAsStored(), (writer, run) => Write(writer, run.Run));

    private static List<AsStored> RunsAsStored() => Runs.Select(run => s_asStored.GetValue(run, r => new AsStored(r))).ToList();

    /// <summary>A stored run as it stands since it last changed (<see cref="ChangedAsStored"/>): what its bytes in the record are kept by.</summary>
    private sealed class AsStored
    {
        internal readonly StairRun Run;
        internal AsStored(StairRun run) => Run = run;
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<StairRun, AsStored> s_asStored = new();
    private static readonly SavedParts<AsStored> s_saved = new();

    /// <summary><paramref name="run"/>, already stored, was changed in place: a save writes it afresh. Its settling (<see cref="Settle"/>)
    /// and the road that meets its new foot (RoadStairRuns.MeetLanding) are the only such changes.</summary>
    internal static void ChangedAsStored(StairRun run) => s_asStored.Remove(run);

    private static void Write(BinaryWriter writer, StairRun run)
    {
        writer.Write(run.From.x); writer.Write(run.From.y);
        writer.Write(run.To.x); writer.Write(run.To.y);
        writer.Write(run.Width);
        writer.Write(run.KeepsLocationRocks);
        writer.Write(run.Kit?.Name ?? "");
        writer.Write(run.Layout);
        writer.Write(run.Pieces.Count);
        foreach (StructurePiece p in run.Pieces)
        {
            writer.Write((int)p.Kind); writer.Write(p.Prefab);
            writer.Write(p.Position.x); writer.Write(p.Position.y); writer.Write(p.Position.z);
            writer.Write(p.YawDegrees);
            writer.Write(p.Cantilevered);
        }
        writer.Write(run.Clearances.Count);
        foreach (StairClearance b in run.Clearances)
        {
            writer.Write(b.Centre.x); writer.Write(b.Centre.y); writer.Write(b.Centre.z);
            writer.Write(b.Half.x); writer.Write(b.Half.y); writer.Write(b.Half.z);
            writer.Write(b.YawDegrees); writer.Write(b.Surface);
        }
        GroundPin.WriteAll(writer, run.Ground);
        Vector2 fromMeet = run.FromMeet ?? run.From, toMeet = run.ToMeet ?? run.To;
        writer.Write(fromMeet.x); writer.Write(fromMeet.y);
        writer.Write(toMeet.x); writer.Write(toMeet.y);
        foreach (StairRoad? road in new[] { run.FromRoad, run.ToRoad })
        {
            writer.Write(road?.Points.Count ?? -1);
            if (road != null)
                foreach (Vector2 p in road.Points) { writer.Write(p.x); writer.Write(p.y); }
        }
    }

    /// <summary>Replace the runs with saved ones (none for null or empty data), the cells of their dressed supports left to
    /// <see cref="RefreshSupportCells"/>, once what they stand on is read too. Malformed data throws, changing nothing.</summary>
    public static void Load(byte[]? bytes) => Replace(Parse(bytes), supports: false);

    /// <summary>Set the runs to ones already parsed (<see cref="Load"/>).</summary>
    public static void Replace(List<StairRun> runs, bool supports = true)
    {
        lock (s_runs)
        {
            s_runs.Clear();
            s_runs.AddRange(runs);
        }
        StairKeepOut.PartsChanged(0);
        RebuildWalkFloor();
        // A saved staircase stands for the roads planned on the loaded network (a manual road's search) as a laid one does.
        s_standing.Clear();
        s_anyStanding = false;
        // The ground they leave held before their supports are dressed on it.
        StructureGround.Rebuild();
        RoadStairRuns.ForgetFlightBodies();
        StructurePlans.ForgetKept();
        foreach (StairRun run in runs)
            if (supports) MarkStanding(run);
            else MarkStanding(run, (HashSet<(int, int)>?)null);
        StructurePlans.InvalidatePlans();
    }

    /// <summary><paramref name="runs"/> gone, the rest standing as they were, nothing of theirs made again: a manual road refused
    /// after its staircases were added (RoadNetworkGenerator.AppendManualRoad), or torn up. Without <paramref name="invalidatePlans"/>
    /// the plans and the ground they held are the caller's to make again, once its built structures are gone too
    /// (<see cref="StructureGround.Rebuild"/>).</summary>
    internal static void Forget(ICollection<StairRun> runs, bool invalidatePlans = true)
    {
        if (runs.Count == 0) return;
        var gone = new HashSet<StairRun>(runs);
        lock (s_runs)
        {
            s_runs.RemoveAll(gone.Contains);
            ChangeWalkFloor(gone);
        }
        StairKeepOut.PartsChanged(0);
        StandNoMore(gone);
        if (invalidatePlans) StructureGround.Rebuild();
        foreach (StairRun run in gone)
        {
            var (low, high) = RoadStairRuns.BoxOf(run);
            StructureGround.ChangedIn(low, high);
        }
        if (invalidatePlans) StructurePlans.InvalidatePlans();
    }

    /// <summary>The cells <paramref name="gone"/> stood on (<see cref="MarkStanding(StairRun)"/>) without them, every other
    /// staircase's as they are.</summary>
    private static void StandNoMore(HashSet<StairRun> gone)
    {
        var standingEntries = (ICollection<KeyValuePair<(int, int), (StairRun run, bool walked)[]>>)s_standing;
        foreach (var kv in s_standing)
        {
            var key = kv.Key;
            while (s_standing.TryGetValue(key, out var arr))
            {
                if (!Array.Exists(arr, e => gone.Contains(e.run))) break;
                var remaining = Array.FindAll(arr, e => !gone.Contains(e.run));
                if (remaining.Length == 0)
                {
                    if (standingEntries.Remove(new KeyValuePair<(int, int), (StairRun run, bool walked)[]>(key, arr))) break;
                }
                else if (s_standing.TryUpdate(key, remaining, arr)) break;
            }
        }
        foreach (StairRun run in gone) RoadStairRuns.ForgetFlightBody(run);
        s_anyStanding = CrossIslandReads.KeepsStaged(!s_standing.IsEmpty, tag => gone.Any(run => run.Island == tag));
    }

    /// <summary>The runs of an island tag <paramref name="byTag"/> picks, or with an end where <paramref name="byPlace"/> picks, are
    /// gone, with the cells roads climbed on that such a tag marked or that stand there (<see cref="MarkLaid"/>); the rest stand as
    /// they were (<see cref="Replace"/>), tagged <paramref name="retag"/> when given (RoadNetworkGenerator.ForgetNetworkOn: a kept
    /// network's, or a generation's failed islands left out). With <paramref name="neverShown"/> the island gone was never shown:
    /// nothing kept, planned or held knew of it, and nothing is made again. How many went.</summary>
    internal static int ForgetOn(Func<int, bool> byTag, Func<Vector2, bool> byPlace, int? retag, bool neverShown = false)
    {
        var kept = new List<StairRun>();
        var gone = new List<StairRun>();
        int all;
        lock (s_runs)
        {
            all = s_runs.Count;
            foreach (StairRun run in s_runs)
                if (!byTag(run.Island) && !byPlace(run.From) && !byPlace(run.To)) { if (retag is int tag) run.Island = tag; kept.Add(run); }
                else gone.Add(run);
        }
        RoadStairRuns.ForgetLaid(gone);
        foreach (var cell in s_cells)
            if (byTag(cell.Value) || byPlace(new Vector2(cell.Key.Item1 * RoadPathfinder.CellSize, cell.Key.Item2 * RoadPathfinder.CellSize))) s_cells.TryRemove(cell.Key, out _);
        foreach (int hidden in new List<int>(s_hiddenCells.Keys))
            if (byTag(hidden)) s_hiddenCells.TryRemove(hidden, out _);
        if (gone.Count == 0 && retag == null) return 0;
        if (neverShown)
        {
            var goneSet = new HashSet<StairRun>(gone);
            lock (s_runs)
            {
                s_runs.RemoveAll(goneSet.Contains);
                ChangeWalkFloor(goneSet);
            }
            StairKeepOut.PartsChanged(0);
            StandNoMore(goneSet);
            return all - kept.Count;
        }
        Replace(kept);
        return all - kept.Count;
    }

    /// <summary>Every run carries <paramref name="tag"/> from now on, all of them standing as they did
    /// (RoadNetworkGenerator.KeepLoadedNetworkApart): only their cut floors hold a tag of their own and are made again. The
    /// cells they stand on hold the runs themselves, and neither those, the held ground nor the structure plans change with
    /// whose the runs are.</summary>
    internal static void Retag(int tag)
    {
        lock (s_runs)
        {
            foreach (StairRun run in s_runs) run.Island = tag;
            RebuildWalkFloor();
        }
        // Every reader's view of the staircases changed: 0, the whole network's.
        StairKeepOut.PartsChanged(0);
    }

    /// <summary>Saved runs, read without touching the current ones. Malformed data throws.</summary>
    public static List<StairRun> Parse(byte[]? bytes)
    {
        var loaded = new List<StairRun>();
        if (bytes != null && bytes.Length > 0)
        {
            using var stream = new MemoryStream(bytes);
            using var reader = new BinaryReader(stream);
            int version = reader.ReadInt32();
            if (bytes.Length == 8 && IsLegacy(bytes) && BitConverter.ToInt32(bytes, 4) == 0) return loaded;
            if (version != FormatVersion) throw new InvalidDataException("Unknown stair run data version.");
            int runs = reader.ReadInt32();
            if (runs < 0 || runs > 10000) throw new InvalidDataException("Invalid stair run count.");
            int total = 0, roadPoints = 0;
            for (int i = 0; i < runs; i++)
            {
                var run = new StairRun
                {
                    From = new Vector2(reader.ReadSingle(), reader.ReadSingle()),
                    To = new Vector2(reader.ReadSingle(), reader.ReadSingle()),
                    Width = reader.ReadSingle(),
                    KeepsLocationRocks = reader.ReadBoolean(),
                };
                string kit = reader.ReadString();
                if (kit.Length > 0) run.Kit = StairKit.Named(kit) ?? throw new InvalidDataException("Unknown stair kit.");
                run.Layout = reader.ReadInt32();
                if (run.Layout < 0) throw new InvalidDataException("Invalid stair layout.");
                int pieces = reader.ReadInt32();
                if (pieces < 0 || (total += pieces) > 500000) throw new InvalidDataException("Invalid stair piece count.");
                for (int j = 0; j < pieces; j++)
                {
                    int kind = reader.ReadInt32();
                    string prefab = reader.ReadString();
                    var pos = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    float yaw = reader.ReadSingle();
                    bool cantilevered = reader.ReadBoolean();
                    if (prefab.Length > RoadNetworkPersistence.MaxSavedPrefabName || !Enum.IsDefined(typeof(StructurePieceKind), kind) ||
                        !ManualRoadDraft.IsFinite(pos.y) || !ManualRoadDraft.IsFinite(yaw))
                        throw new InvalidDataException("Invalid stair piece.");
                    run.Pieces.Add(new StructurePiece { Kind = (StructurePieceKind)kind, Prefab = prefab, Position = pos, YawDegrees = yaw, Cantilevered = cantilevered });
                }
                int boxes = reader.ReadInt32();
                if (boxes < 0 || boxes > 500000) throw new InvalidDataException("Invalid stair clearance count.");
                for (int j = 0; j < boxes; j++)
                {
                    var centre = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    var half = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    float yaw = reader.ReadSingle(), surface = reader.ReadSingle();
                    if (!RoadConstants.InWorld(new Vector2(centre.x, centre.z)) || !ManualRoadDraft.IsFinite(centre.y) ||
                        !ManualRoadDraft.IsFinite(half.x) || !ManualRoadDraft.IsFinite(half.y) || !ManualRoadDraft.IsFinite(half.z) ||
                        !ManualRoadDraft.IsFinite(yaw) || !ManualRoadDraft.IsFinite(surface))
                        throw new InvalidDataException("Invalid stair clearance.");
                    run.Clearances.Add(new StairClearance(centre, half, yaw, surface));
                }
                GroundPin.ReadAll(reader, run.Ground);
                if (StructureSites.SpatialFault(run.From, run.To, run.Pieces, run.Ground) is string fault)
                    throw new InvalidDataException($"Invalid stair run: {fault}.");
                run.FromMeet = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                run.ToMeet = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                if (!RoadConstants.InWorld(run.FromMeet.Value) || !RoadConstants.InWorld(run.ToMeet.Value))
                    throw new InvalidDataException("Invalid stair meeting point.");
                run.FromRoad = ReadRoad(reader, ref roadPoints);
                run.ToRoad = ReadRoad(reader, ref roadPoints);
                loaded.Add(run);
            }
            if (stream.Position != stream.Length) throw new InvalidDataException("Trailing stair run data.");
        }
        return loaded;
    }

    /// <summary>The road a saved run records at one end (<see cref="Serialize"/>), or null for none; <paramref name="total"/>
    /// counts the points read, held to the record's piece limit. Malformed data throws.</summary>
    private static StairRoad? ReadRoad(BinaryReader reader, ref int total)
    {
        int count = reader.ReadInt32();
        if (count == -1) return null;
        if (count < 0 || (total += count) > 500000) throw new InvalidDataException("Invalid stair road point count.");
        var points = new List<Vector2>(count);
        for (int i = 0; i < count; i++)
        {
            var p = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            if (!RoadConstants.InWorld(p)) throw new InvalidDataException("Invalid stair road point.");
            points.Add(p);
        }
        return new StairRoad(points);
    }
}
