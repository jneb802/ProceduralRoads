using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The turns a laid staircase makes, read off its walking pieces as its layout emitted them (in walk order: the stairs and
/// floors, a row's lanes side by side read as one, a turn's fillers skipped): each change of heading from one row to the
/// next, and over a landing (the floors between two stairs) the whole turn from the stair before it to the stair after it.
/// Read-only, for listings (road_stairs_turns); decides nothing. Pure logic.
/// </summary>
public static class StairTurns
{
    /// <summary>How a staircase turns there: stair to stair, a stair off a floor, a floor off a stair (a join), a floor over
    /// a floor, a switchback (a half turn onto the other leg), or the whole turn over a landing.</summary>
    public enum Kind { StairToStair, OffAFloor, AtAJoin, FloorOnFloor, Switchback, OverALanding }

    /// <summary>One turn: where (between the two rows, at the walking surface there), how far (degrees, right positive) and how.</summary>
    public readonly struct Turn
    {
        public readonly Vector3 At;
        public readonly float Degrees;
        public readonly Kind Kind;
        public Turn(Vector3 at, float degrees, Kind kind) { At = at; Degrees = degrees; Kind = kind; }
    }

    private readonly struct Row
    {
        public readonly float Heading, Base;
        public readonly bool Stair;
        public readonly Vector2 Middle;
        public Row(float heading, float floorBase, bool stair, Vector2 middle) { Heading = heading; Base = floorBase; Stair = stair; Middle = middle; }
    }

    /// <summary>The run's turns, in walk order.</summary>
    public static List<Turn> Of(StairRun run)
    {
        StairKit kit = StairStructures.KitOf(run);
        var rows = new List<Row>();
        foreach (StructurePiece p in run.Pieces)
        {
            if (p.Kind is not (StructurePieceKind.StairStep or StructurePieceKind.StairFloor)) continue;
            if (StairSupport.WalkOf(p, kit) is not StairSupport.Walk w) continue;
            // The walking surface a row sets off from: a stair's foot, a floor's top.
            float from = w.Stair ? w.Underside : w.Underside + w.Thickness;
            Vector2 middle = w.At(w.Depth / 2f, 0f);
            if (rows.Count > 0)
            {
                Row last = rows[rows.Count - 1];
                // A lane beside the last row's (one heading, one height, one kind): the same row.
                if (last.Stair == w.Stair && FloatBits.Abs(RailingCatalogue.Delta(last.Heading, w.Heading)) < 0.01f && FloatBits.Abs(last.Base - from) < 0.01f
                    && FloatBits.Abs(Vector2.Dot(middle - last.Middle, w.Dir)) < 0.01f) continue;
            }
            rows.Add(new Row(w.Heading, from, w.Stair, middle));
        }
        var turns = new List<Turn>();
        Row? lastStair = null;
        bool floorsSince = false;
        float landingTurn = 0f;
        int landingTurns = 0;
        for (int i = 1; i < rows.Count; i++)
        {
            Row a = rows[i - 1], b = rows[i];
            if (a.Stair) { lastStair = a; floorsSince = false; landingTurn = 0f; landingTurns = 0; }
            float d = RailingCatalogue.Delta(a.Heading, b.Heading);
            var at = new Vector3((a.Middle.x + b.Middle.x) / 2f, b.Base, (a.Middle.y + b.Middle.y) / 2f);
            if (!b.Stair) floorsSince = true;
            if (FloatBits.Abs(d) > 0.01f)
            {
                Kind kind = FloatBits.Abs(FloatBits.Abs(d) - 180f) < 0.01f ? Kind.Switchback
                    : a.Stair && b.Stair ? Kind.StairToStair : a.Stair ? Kind.AtAJoin : b.Stair ? Kind.OffAFloor : Kind.FloorOnFloor;
                turns.Add(new Turn(at, d, kind));
                if (!a.Stair || !b.Stair) { landingTurn += d; landingTurns++; }
            }
            // A stair after floors: the whole turn over that landing, where it is more than its one last turn.
            if (b.Stair && floorsSince && lastStair is Row before && landingTurns > 1)
            {
                float whole = RailingCatalogue.Delta(before.Heading, b.Heading);
                if (FloatBits.Abs(landingTurn) > 179.99f) whole = landingTurn;
                turns.Add(new Turn(at, whole, Kind.OverALanding));
            }
        }
        return turns;
    }
}
