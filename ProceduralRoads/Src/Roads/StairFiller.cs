using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>One flat piece that fills part of a turn's wedge. <see cref="Back"/>
/// is the centre of its back edge; it reaches <see cref="Depth"/> along
/// <see cref="Heading"/> and <see cref="Across"/> across it.</summary>
public readonly struct FillerPiece
{
    public readonly string Prefab;
    public readonly Vector2 Back;
    public readonly float Heading;
    public readonly float Across;
    public readonly float Depth;

    public FillerPiece(string prefab, Vector2 back, float heading, float across, float depth)
    {
        Prefab = prefab; Back = back; Heading = heading; Across = across; Depth = depth;
    }

    public bool Contains(Vector2 p, float tolerance = 0f)
    {
        Vector2 local = p - Back;
        float along = Vector2.Dot(local, StairLayout.Forward(Heading));
        float across = Vector2.Dot(local, StairLayout.Right(Heading));
        return along >= -tolerance && along <= Depth + tolerance && FloatBits.Abs(across) <= Across / 2f + tolerance;
    }
}

/// <summary>
/// The flat pieces that fill the wedge a turn leaves on its outside: the
/// triangle between the inside corner both pieces share, the outer corner of
/// the piece below and the outer corner of the piece above. Pure logic.
///
/// The layout chooses, turn by turn (a 45 degree turn filled by a fan of two blocks could instead take a single large
/// 2x2, or 2x1s side by side, or a 1x1 on the outer part snapped to the upslope stairs; the layout
/// chooses). Candidates are the kit's flat pieces (stone's
/// are 2x1 and 1x1 blocks and 2x2 floors), every one level with the top of the piece below and on the
/// hammer's grid: laid across the old edge, hinged on the inside corner at
/// any heading of the turn, or tucked behind the new edge. Of the sets of up
/// to <see cref="MaxPieces"/> that cover the whole wedge, the one that shows
/// least outside the clean corner wins; fewer pieces break a tie. The clean
/// corner is the outline a mason would give it: the outer side of the piece
/// below carried straight on until it meets the outer side of the piece
/// above. Measured against the wedge alone, the fan of two blocks
/// was as good as anything; measured against the corner, its
/// second block pokes past the stair above and a 2x1 across the old edge
/// with a 1x1 tucked behind the new one -- the third option -- wins.
/// A filler hidden under the stair above is not seen (its treads stand
/// higher); one that pokes up through the stair below is.
/// </summary>
public static partial class StairFiller
{
    /// <summary>
    /// Fillers for a turn of <paramref name="turnSteps"/> (positive right) about
    /// <paramref name="pivot"/>, the inside corner of the old edge.
    /// <paramref name="belowIsFloor"/>: the piece below is a floor, level with
    /// the fillers, so a filler lying on it does not show. <paramref name="kinds"/>:
    /// the kit's filler pieces (stone's when none are given). The choice is the same wherever the pivot is: worked out once
    /// round the origin for each heading, turn, width and kit (the search asks whether every turn it tries is held, see
    /// StairLayout.Route.WedgeHeld, and solving afresh each time made it many times slower) and moved to the pivot.
    /// </summary>
    public static List<FillerPiece> Choose(Vector2 pivot, float oldHeading, int turnSteps, float width, bool belowIsFloor, FillerKind[]? kinds = null,
        bool wholeCorner = false)
    {
        FillerPiece[] around = Around(oldHeading, turnSteps, width, belowIsFloor, kinds, wholeCorner);
        var placed = new List<FillerPiece>(around.Length);
        foreach (FillerPiece f in around) placed.Add(At(f, pivot));
        return placed;
    }

    /// <summary>The fillers <see cref="Choose"/> chooses, round the origin: the one shared answer, never changed, which a
    /// reader moves to its pivot (<see cref="At"/>). The search reads a turn's wedge so for every turn it tries
    /// (StairLayout.Route.WedgeFits, WedgeHeld), with nothing allocated.</summary>
    internal static FillerPiece[] Around(float oldHeading, int turnSteps, float width, bool belowIsFloor, FillerKind[]? kinds = null, bool wholeCorner = false) =>
        Reused(oldHeading, turnSteps, width, belowIsFloor, kinds ?? StairKit.Stone.Fillers, wholeCorner);

    /// <summary>A wedge's answer read from the table for its heading within a quarter turn (<see cref="Tabled"/>) and turned by
    /// whole quarter turns for the rest (the hammer's grid turns onto itself), once per key even when threads ask together (Lazy).</summary>
    private static FillerPiece[] Reused(float oldHeading, int turnSteps, float width, bool belowIsFloor, FillerKind[] kinds, bool whole)
    {
        var key = (oldHeading, turnSteps, width, belowIsFloor, kinds, whole);
        if (s_reused.TryGetValue(key, out System.Lazy<FillerPiece[]>? hit)) return hit.Value;
        return s_reused.GetOrAdd(key, k => new System.Lazy<FillerPiece[]>(() =>
        {
            float h = StairLayout.Wrap(k.heading);
            int quarters = Mathf.FloorToInt(h / 90f + 1e-4f);
            float within = h - 90f * quarters;
            if (within < 1e-3f) within = 0f;
            FillerPiece[] first = Tabled(within, k.turn, k.width, k.floor, k.kinds, k.whole);
            if (quarters == 0) return first;
            var turned = new FillerPiece[first.Length];
            for (int i = 0; i < first.Length; i++)
            {
                Vector2 b = first[i].Back;
                // A quarter turn right (heading + 90): Forward(h) to Forward(h + 90), (x, z) to (z, -x).
                for (int r = 0; r < quarters; r++) b = new Vector2(b.y, -b.x);
                turned[i] = new FillerPiece(first[i].Prefab, b, StairLayout.Wrap(first[i].Heading + 90f * quarters), first[i].Across, first[i].Depth);
            }
            return turned;
        }, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }

    /// <summary>A wedge's answer within a quarter turn: the table (StairFiller.Table.cs) is its one owner. The table is
    /// written by the exact filler search (the test project's
    /// StairFillerSolver, StairFillerTableTests.WriteTheTable) for every kit with fillers, the release's width, every turn a
    /// staircase lays and both floors and corners, and StairFillerTableTests pins that every such wedge is in it. A key it does not
    /// hold is a defect (a new kit, width or turn not written into it): refused, never solved on the way.</summary>
    private static FillerPiece[] Tabled(float within, int turn, float width, bool floor, FillerKind[] kinds, bool whole)
    {
        string? kit = KitOf(kinds);
        if (kit != null && s_tabled.Value.TryGetValue((kit, within, turn, width, floor, whole), out FillerPiece[]? pieces)) return pieces;
        throw new System.InvalidOperationException(System.FormattableString.Invariant(
            $"no wedge filler table entry for kit {kit ?? "(fillers of no kit)"}, heading {within} within a quarter turn, turn {turn}, width {width}, floor {floor}, whole {whole}"));
    }

    /// <summary>The kit whose own filler set <paramref name="kinds"/> is (the table's key), else null.</summary>
    private static string? KitOf(FillerKind[] kinds)
    {
        foreach (StairKit kit in StairKit.All) if (ReferenceEquals(kinds, kit.Fillers)) return kit.Name;
        foreach (StairKit kit in StairKit.Wooden) if (ReferenceEquals(kinds, kit.Fillers)) return kit.Name;
        return null;
    }

#if ROADS_TESTS
    /// <summary>Tests: the table as written.</summary>
    internal static (string kit, float within, int turn, float width, bool floor, bool whole, FillerPiece[] pieces)[] TableForTests => Table;
#endif

    private static readonly System.Lazy<Dictionary<(string kit, float within, int turn, float width, bool floor, bool whole), FillerPiece[]>> s_tabled =
        new(() =>
        {
            var d = new Dictionary<(string, float, int, float, bool, bool), FillerPiece[]>();
            foreach (var e in Table!) d[(e.kit, e.within, e.turn, e.width, e.floor, e.whole)] = e.pieces;
            return d;
        });

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(float heading, int turn, float width, bool floor, FillerKind[] kinds, bool whole), System.Lazy<FillerPiece[]>> s_reused = new();

    /// <summary>A filler of <see cref="Around"/> moved to <paramref name="pivot"/>.</summary>
    internal static FillerPiece At(FillerPiece around, Vector2 pivot) =>
        new(around.Prefab, pivot + around.Back, around.Heading, around.Across, around.Depth);
}
