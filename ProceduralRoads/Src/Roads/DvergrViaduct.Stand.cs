using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// How a viaduct's piers stand (ship ways too: a pier's most height is whatever carries the deck, the tallest pillar that
/// does, plus the mound, plus the rock; one owner every pier asks). A pier stands
/// no taller than it may (its ceiling, <see cref="PierCeiling"/>; a navigation bay's pier, the tallest whose deck reach
/// carries the bay, <see cref="TallestCarrying"/>) on its own ground, else on the existing pier mound
/// (<see cref="StructureGround.MayRaise"/>, the one earthwork limit), else on the existing pier rock on the least mound
/// (<see cref="PierRockOf"/>, the vanilla viaduct's rock, the pier's biome allowing one): <see cref="Stand"/>. A ship's way
/// whose bay piers cannot stand so low keeps its piers at their ceiling and leaves its deck open over the modules they do
/// not carry, as the wooden and stone kits open whole bays (<see cref="StandsOf"/>).
/// </summary>
public static partial class DvergrViaduct
{
    /// <summary>How a pier stands under the deck: its <see cref="Ground"/> (the lowest under its shafts, <see cref="PierGround"/>),
    /// the top of the mound under it (<see cref="Mound"/>, NaN with none), the scale of the rock on that (<see cref="Rock"/>, 0
    /// with none) and the height its footings end at (<see cref="Foot"/>: the ground, the mound's top or the rock's lowest point
    /// under them); the pier is the deck less its foot.</summary>
    internal readonly struct PierStand
    {
        public readonly float Ground, Mound, Rock, Foot;
        public PierStand(float ground, float mound, float rock, float foot) { Ground = ground; Mound = mound; Rock = rock; Foot = foot; }
        /// <summary>Whether it stands on earth made for it or a rock.</summary>
        public bool Raised => !float.IsNaN(Mound) || Rock > 0f;
    }

    /// <summary>
    /// The one owner of how a pier stands under a deck at <paramref name="deck"/>, no taller than <paramref name="most"/>
    /// (deck to its footings' end): on its ground (<see cref="PierGround"/>); else, with <paramref name="earth"/>, on a mound
    /// of its ground raised to <c>deck - most</c> where a mound may be made there (<see cref="StructureGround.MayRaise"/>, the
    /// one earthwork limit, above or under any water); else on a rock (<see cref="PierRockOf"/>, smallest scale first,
    /// BuriedPieces.PierRockScales) on the least mound that brings its lowest point under the footings to <c>deck - most</c>
    /// (none where the rock alone does). Null where none does. Every pier asks it: the ceiling (<see cref="DeckRefusal"/>),
    /// the mounds (<see cref="Mounds(RoadCrossing, WorldGenerator, float, RoadRules, GradeDeck?)"/>), the deck reach
    /// (<see cref="DeckReaches"/>) and a ship's way's bay (<see cref="StandsOf"/>). The rock the build lays is the support
    /// rule's (<see cref="RocksFor"/>, on the mound as stored), never more than the rule needs.
    /// </summary>
    internal static PierStand? Stand(RoadCrossing crossing, WorldGenerator world, float deck, float along, float most, bool earth, RoadRules rules) =>
        Stand(PierGround(crossing, along, world), deck, most, earth, rules, crossing, world, along);

    /// <summary>
    /// <see cref="Stand(RoadCrossing, WorldGenerator, float, float, float, bool, RoadRules)"/> for any kit's pier, its ground
    /// <paramref name="ground"/> read by the kit at the points it reads its pier's ground (the viaduct's
    /// <see cref="PierGround"/>, the stone kit's pier bay, BridgeLayout.StoneMounds): the one owner of raising a pier's ground
    /// to <c>deck - most</c>. A rock is tried only for a kit that lays one, the viaduct (<paramref name="rockCrossing"/> and
    /// <paramref name="world"/> given, its pier <paramref name="along"/> the deck); the stone kit stands on its ground or a mound.
    /// </summary>
    internal static PierStand? Stand(float ground, float deck, float most, bool earth, RoadRules rules,
        RoadCrossing? rockCrossing = null, WorldGenerator? world = null, float along = 0f)
    {
        if (!(deck - ground > most)) return new PierStand(ground, float.NaN, 0f, ground);
        if (!earth) return null;
        float top = deck - most;
        if (StructureGround.MayRaise(ground, top, rules)) return new PierStand(ground, top, 0f, top);
        if (rockCrossing is not RoadCrossing crossing || world == null) return null;
        foreach (float scale in BuriedPieces.PierRockScales)
        {
            if (PierRockOf(crossing, world, null, -1, along, scale) is not PierRock bare) continue;
            // The ground under the rock that brings its lowest point under the footings to the top the pier needs.
            float mound = top - (bare.Low - bare.Root.y);
            if (!(mound > ground))
            {
                if (!(deck - bare.Low > most)) return new PierStand(ground, float.NaN, scale, bare.Low);
                continue;
            }
            if (!StructureGround.MayRaise(ground, mound, rules)) continue;
            if (PierRockOf(crossing, world, null, -1, along, scale, mound) is PierRock onMound && !(deck - onMound.Low > most))
                return new PierStand(ground, mound, scale, onMound.Low);
        }
        return null;
    }

    /// <summary>The tallest pier, deck surface to its footings, whose floor <paramref name="distance"/> along the deck the deck
    /// reach carries (<see cref="FloorFromPier"/> at <see cref="FloorNeed"/>, read backwards: each 2 m of pier loses the screens a
    /// step, <see cref="IronStep"/>); a millimetre under, so the reach read back holds in floats. Under
    /// <see cref="FloorDrop"/> where even a pier that short does not carry it.</summary>
    public static float TallestCarrying(float distance)
    {
        float atFoot = FloorFromPier(FloorDrop, distance);
        if (atFoot < FloorNeed) return FloorDrop - 1e-3f;
        return FloorDrop + Module * (float)(Math.Log(FloorNeed / atFoot) / Math.Log(IronStep)) - 1e-3f;
    }

    /// <summary>How far from its pier the farthest module of a navigation bay stands that the pier nearer it must carry (the
    /// deck's gap over <paramref name="way"/>, <see cref="NavigationGap"/>, has none): the bay's middle module, 16 m out,
    /// under a whole deck; 10 m beside a gap for the hull, 8 m beside one for the yard.</summary>
    internal static float BayReachNeed(BridgeLayout.ShipWay way)
    {
        var (nearBay, farBay) = BayPiers(way);
        float gapHalf = way.DeckWidth > 0f ? NavigationGap(way) * 0.5f - Module * 0.5f : -1f;
        float need = 0f;
        for (float c = nearBay + Module; c < farBay - 1e-3f; c += Module)
            if (!(FloatBits.Abs(c - way.Centre) <= gapHalf + 1e-3f)) need = Mathf.Max(need, Mathf.Min(c - nearBay, farBay - c));
        return need;
    }

    /// <summary>A viaduct's piers as they stand (<see cref="Stand"/>), by pier as <see cref="Piers"/>, and its deck's gap over
    /// its ship's way (<see cref="Gap"/>, metres, centred on the way; 0 with none), wider than the ship's own
    /// (<see cref="NavigationGap"/>) where its bay is left open (<see cref="Open"/>).</summary>
    internal sealed class PierStands
    {
        public readonly List<float> Piers;
        public readonly List<PierStand> Stands;
        public readonly float Gap;
        public readonly bool Open;
        public PierStands(List<float> piers, List<PierStand> stands, float gap, bool open) { Piers = piers; Stands = stands; Gap = gap; Open = open; }
    }

    /// <summary>
    /// How every pier of a deck at <paramref name="deck"/> stands, and its gap over a ship's way (S, then G): each pier under its ceiling (<see cref="Stand"/> at <see cref="PierCeiling"/>; null where one cannot, the
    /// viaduct refused). Over a ship's way whose navigation bay the deck reach does not carry from them (<see cref="DeckReaches"/>,
    /// the bay's modules alone): (S) its two bay piers stand no taller than the tallest that carries the bay
    /// (<see cref="TallestCarrying"/> of <see cref="BayReachNeed"/>), on their mounds and rocks; else (G) they stand as every
    /// pier, and the deck's gap opens from the ship's, a module either side at a time, to the modules they carry, as the
    /// wooden and stone kits leave whole bays open (BridgeLayout.OpenBays). <paramref name="earth"/> false: no mound and no rock
    /// (a raise, <see cref="RaisedSteps"/>). <paramref name="grade"/>: the deck at grade's piers and way, read once there.
    /// </summary>
    internal static PierStands? StandsOf(RoadCrossing crossing, WorldGenerator world, float deck, bool earth, RoadRules rules, GradeDeck? grade = null)
    {
        BridgeLayout.ShipWay? way = grade != null ? grade.Way : ShipWayUnder(crossing, world);
        List<float> piers = grade?.Piers ?? PierAlongs(crossing, world, rules);
        var stands = new List<PierStand>(piers.Count);
        foreach (float a in piers)
        {
            if (Stand(crossing, world, deck, a, PierCeiling, earth, rules) is not PierStand s) return null;
            stands.Add(s);
        }
        if (way is not BridgeLayout.ShipWay w) return new PierStands(piers, stands, 0f, false);
        float shipGap = w.DeckWidth > 0f ? NavigationGap(w) : 0f;
        var (_, first, last) = DeckBounds(crossing.Width, w);
        static bool Carried(RoadCrossing crossing, WorldGenerator world, float deck, BridgeLayout.ShipWay w, List<float> piers, List<PierStand> on, float first, float last, float gap)
        {
            ViaductScratch scratch = ScratchMine();
            int n = on.Count;
            if (scratch.BayHeights.Length < n) scratch.BayHeights = new float[n];
            float[] heights = scratch.BayHeights;
            for (int k = 0; k < n; k++) heights[k] = deck - on[k].Foot;
            return Carries(crossing, world, deck, w, piers, heights, first, last, bayOnly: true, gap);
        }
        if (Carried(crossing, world, deck, w, piers, stands, first, last, shipGap)) return new PierStands(piers, stands, shipGap, false);
        // S: the bay piers no taller than carries the bay, on their mounds and rocks.
        var (nearBay, farBay) = BayPiers(w);
        float most = Mathf.Min(PierCeiling, TallestCarrying(BayReachNeed(w)));
        var bay = new List<PierStand>(stands);
        bool stood = true;
        for (int k = 0; k < piers.Count && stood; k++)
        {
            if (FloatBits.Abs(piers[k] - nearBay) > 1e-3f && FloatBits.Abs(piers[k] - farBay) > 1e-3f) continue;
            if (Stand(crossing, world, deck, piers[k], most, earth, rules) is PierStand s) bay[k] = s;
            else stood = false;
        }
        if (stood && Carried(crossing, world, deck, w, piers, bay, first, last, shipGap)) return new PierStands(piers, bay, shipGap, false);
        // G: the deck open over the modules the bay piers do not carry, in whole modules centred on the way; at most every
        // module between them (none of the bay's then left to carry).
        for (float gap = shipGap > 0f ? shipGap + 2f * Module : Module; ; gap += 2f * Module)
            if (gap >= farBay - nearBay - Module - 1e-3f || Carried(crossing, world, deck, w, piers, stands, first, last, gap)) return new PierStands(piers, stands, Mathf.Min(gap, farBay - nearBay - Module), true);
    }
}
