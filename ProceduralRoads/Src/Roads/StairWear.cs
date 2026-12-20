using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// A staircase laid weathered (<see cref="StructureWear"/>), as the bridges are a ruin a player can repair: every piece worn
/// as a vanilla location's (<see cref="BridgeLayout.LocationDamageMin"/> to <see cref="BridgeLayout.LocationDamageMax"/> of
/// its health), and some of its railing's rails gone (<see cref="RailLoss"/>), a flight's lower rails and the roof top standing
/// for two crossed rails among them. Nothing anything rests on goes missing: no stair, floor or filler (the way stays
/// walkable), no support (what holds it up stays), no post (a rail stands on its posts, never a post on a rail). A short deck
/// flight (<see cref="KeepsEveryRail"/>) loses none of its rails or parapet either, only worn. Fixed per staircase, by its
/// ends: the same staircase is worn the same way on every build.
/// </summary>
public static class StairWear
{
    /// <summary>The share of a staircase's rails gone.</summary>
    public const float RailLoss = 0.2f;

    /// <summary>The most rises a flight off a viaduct's deck may climb and keep every rail and parapet piece when weathered
    /// (<see cref="KeepsEveryRail"/>).</summary>
    public const int ShortDeckFlightRises = 4;

    private const uint RoleHealth = 1, RoleRail = 2;
    /// <summary>The role a black marble cornice column's vine curtain is rolled by (StairSupport's vines).</summary>
    internal const uint RoleVine = 3;

    /// <summary>The one owner of weathering and ruin of stairs and bridges (docs/OWNERS.md): <paramref name="pieces"/>, the
    /// staircase <paramref name="run"/> as its kit lays it, worn, seeded by the run's ends.</summary>
    public static void Weather(List<StructurePiece> pieces, StairRun run)
    {
        uint seed = Mix(Mix(Mix(Mix(0x5EEDu, Key(run.From.x)), Key(run.From.y)), Key(run.To.x)), Key(run.To.y));
        bool keepRails = KeepsEveryRail(run);
        // Drop wooden rail beams and top-only masonry parapet pieces (slopes, top caps, top courses carrying nothing
        // above them) at RailLoss, while keeping every load-bearing lower parapet course; none on a short deck
        // flight.
        var dropped = new HashSet<StructurePiece>();
        foreach (StructurePiece p in pieces)
        {
            if (keepRails || p.Kind != StructurePieceKind.Beam) continue;
            if (StairRailing.IsParapet(p.Prefab) && !IsTopOnlyParapet(p, pieces)) continue;
            if (Roll(seed, p, RoleRail) < RailLoss) dropped.Add(p);
        }
        if (dropped.Count > 0) pieces.RemoveAll(dropped.Contains);
        foreach (StructurePiece p in pieces)
            p.HealthFraction = BridgeLayout.LocationHealth(Roll(seed, p, RoleHealth));
    }

    /// <summary>Whether weathering leaves every rail and parapet piece of <paramref name="run"/> in place (damaged, not gone):
    /// a flight off a viaduct's deck (its <see cref="StairRun.DeckTop"/>, or read back from the saved crossings,
    /// StairStructures.DeckTopOf) climbing <see cref="ShortDeckFlightRises"/> rises or fewer (its stairs' distinct heights). A
    /// longer deck flight, and any other staircase, loses some (<see cref="RailLoss"/>).</summary>
    internal static bool KeepsEveryRail(StairRun run)
    {
        var rises = new HashSet<int>();
        foreach (StructurePiece p in run.Pieces)
            if (p.Kind == StructurePieceKind.StairStep) rises.Add(Mathf.RoundToInt(p.Position.y * 100f));
        return rises.Count <= ShortDeckFlightRises && (run.DeckTop ?? StairStructures.DeckTopOf(run)) != null;
    }

    /// <summary>Whether masonry parapet piece <paramref name="p"/> is a top-only piece (parapet slope, cap, or top
    /// half-course — never a lower 2x2x2 course) with NO other structural piece in <paramref name="pieces"/> resting on
    /// top of it (so removing it cannot leave anything floating or break <see cref="SupportGraph"/>).</summary>
    private static bool IsTopOnlyParapet(StructurePiece p, List<StructurePiece> pieces)
    {
        if (p.Prefab == StairRailing.ParapetCoursePrefab) return false;
        if (!BuriedPieces.BoundsOf(p.Prefab, out Vector3 pMin, out Vector3 pMax)) return false;
        float pTop = p.Position.y + pMax.y;
        Vector2 pCenter = new(p.Position.x, p.Position.z);
        Vector2 pU = StairLayout.Right(p.YawDegrees), pV = StairLayout.Forward(p.YawDegrees);
        float pHu = Mathf.Max(0.05f, (pMax.x - pMin.x) * 0.5f - 0.05f);
        float pHv = Mathf.Max(0.05f, (pMax.z - pMin.z) * 0.5f - 0.05f);
        for (int i = 0; i < pieces.Count; i++)
        {
            StructurePiece o = pieces[i];
            if (ReferenceEquals(o, p) || o.Kind == StructurePieceKind.Flair) continue;
            if (!BuriedPieces.BoundsOf(o.Prefab, out Vector3 oMin, out Vector3 oMax)) continue;
            float oBot = o.Position.y + oMin.y;
            float oTop = o.Position.y + oMax.y;
            if (oTop <= pTop + 0.05f) continue;
            if (oBot < pTop - 0.15f || oBot > pTop + 0.15f) continue;
            Vector2 oCenter = new(o.Position.x, o.Position.z);
            Vector2 oU = StairLayout.Right(o.YawDegrees), oV = StairLayout.Forward(o.YawDegrees);
            float oHu = Mathf.Max(0.05f, (oMax.x - oMin.x) * 0.5f - 0.05f);
            float oHv = Mathf.Max(0.05f, (oMax.z - oMin.z) * 0.5f - 0.05f);
            if (FootprintsOverlap(pCenter, pU, pV, pHu, pHv, oCenter, oU, oV, oHu, oHv))
                return false;
        }
        return true;
    }

    private static bool FootprintsOverlap(Vector2 ac, Vector2 au, Vector2 av, float ahu, float ahv,
        Vector2 bc, Vector2 bu, Vector2 bv, float bhu, float bhv)
    {
        Vector2 d = bc - ac;
        return !Separates(au) && !Separates(av) && !Separates(bu) && !Separates(bv);
        bool Separates(Vector2 axis)
        {
            float dist = FloatBits.Abs(Vector2.Dot(d, axis));
            float ra = ahu * FloatBits.Abs(Vector2.Dot(au, axis)) + ahv * FloatBits.Abs(Vector2.Dot(av, axis));
            float rb = bhu * FloatBits.Abs(Vector2.Dot(bu, axis)) + bhv * FloatBits.Abs(Vector2.Dot(bv, axis));
            return dist > ra + rb;
        }
    }

    /// <summary>A roll in [0, 1) for a piece, keyed by where it stands and what it decides.</summary>
    private static float Roll(uint seed, StructurePiece p, uint role) => Roll(seed, p.Position, role);

    /// <summary>A roll in [0, 1) for a location on a staircase, keyed by where it is and what it decides: the same on every
    /// build, whether the staircase is weathered or not.</summary>
    internal static float Roll(Vector3 at, uint role) => Roll(0x5EEDu, at, role);

    /// <summary>The one roll: <paramref name="seed"/>, the location to the centimetre, and the role.</summary>
    private static float Roll(uint seed, Vector3 at, uint role)
    {
        uint h = Mix(Mix(Mix(Mix(seed, Key(at.x)), Key(at.y)), Key(at.z)), role);
        return (h >> 8) / 16777216f;
    }

    private static uint Key(float v) => unchecked((uint)Mathf.RoundToInt(v * 100f));

    private static uint Mix(uint h, uint v)
    {
        unchecked
        {
            h ^= v + 0x9E3779B9u + (h << 6) + (h >> 2);
            h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
            return h;
        }
    }
}
