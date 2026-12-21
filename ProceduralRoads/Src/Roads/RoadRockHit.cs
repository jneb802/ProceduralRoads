using System;
using System.Collections.Generic;

namespace ProceduralRoads;

/// <summary>What a judged object is to the road: cleared, kept, or kept because another peer owns it. Decisions read this;
/// <see cref="RoadRockHit.Verdict"/> is the log's wording.</summary>
internal enum RoadRockHitKind { Keep, KeepNotOwner, Clear }

/// <summary>
/// What the rock pass (RoadRockProbe) decided about one object in the clearance boxes: judged once, by the first box to meet
/// it (<see cref="Judged"/>), and looked at again by every later one (<see cref="Revisited"/>). How it is then taken is
/// <see cref="RoadRockPolicy.HowTaken"/>'s alone.
/// </summary>
internal readonly struct RoadRockHit
{
    public readonly string Name, Verdict;
    public readonly float Size;
    public readonly bool Listed;
    public readonly RoadRockHitKind Kind;
    /// <summary>A deck's clearance takes it, whatever the road's rule (<see cref="RoadRockPolicy.DeckTakes"/>).</summary>
    public readonly bool DeckTakes;
    /// <summary>It stands in a location's protected area (RoadLocationProtection): an approach to the location may keep it as its own.</summary>
    public readonly bool InLocationArea;
    /// <summary>A Location's stakes in a way (<see cref="LocationRock.ClearedForAWay"/>): removed whole, never carved, never kept as
    /// the Location's own on its approach.</summary>
    public readonly bool LocationStakes;
    /// <summary>One of the network's own structure pieces, a viaduct pier's rock (<see cref="Judged"/>'s
    /// <c>structure</c>), which the pass may carve: only carved, never removed whole (<see cref="RoadRockPolicy.HowTaken"/>),
    /// its pier standing on what the carve leaves.</summary>
    public readonly bool Structure;
    /// <summary>Rooted in a zone generated with the network, its far side reaching a zone explored before it
    /// (<see cref="RoadRockPolicy.OldLand.FarSide"/>): carved, never removed whole, nothing taken in the explored zone.</summary>
    public readonly bool FarSideInOldLand;

    public RoadRockHit(string name, string verdict, float size, bool listed, RoadRockHitKind kind = RoadRockHitKind.Keep,
        bool deckTakes = false, bool inLocationArea = false, bool locationStakes = false, bool structure = false, bool farSideInOldLand = false)
    {
        Name = name; Verdict = verdict; Size = size; Listed = listed; Kind = kind; DeckTakes = deckTakes; InLocationArea = inLocationArea;
        LocationStakes = locationStakes; Structure = structure; FarSideInOldLand = farSideInOldLand;
    }

    public bool Clears => Kind == RoadRockHitKind.Clear;

    /// <summary>
    /// A rock the first box meets, as it stands to the land explored before the network (<paramref name="oldLand"/>,
    /// <see cref="RoadRockPolicy.OldLandOf"/>): rooted there, kept whole and never judged (<see cref="RootedInOldLand"/>,
    /// listed where <paramref name="clearableRock"/>); its far side there, judged (<paramref name="judge"/>) and then never
    /// removed whole (<see cref="WithFarSideInOldLand"/>); otherwise as judged. The rock pass's (RoadRockProbe) one way in.
    /// </summary>
    public static RoadRockHit ByOldLand(RoadRockPolicy.OldLand oldLand, string name, Func<bool> clearableRock, Func<RoadRockHit> judge) =>
        oldLand switch
        {
            RoadRockPolicy.OldLand.Rooted => RootedInOldLand(name, clearableRock()),
            RoadRockPolicy.OldLand.FarSide => judge().WithFarSideInOldLand(),
            _ => judge(),
        };

    /// <summary>An object rooted in a zone explored before the network (<see cref="RoadRockPolicy.OldLand.Rooted"/>): the players'
    /// landscape, kept whole; a rock the clearing knows (<paramref name="clearableRock"/>, RoadRockPolicy.IsClearableRock) is
    /// listed, so its line is logged once (a rock left on a road is never silent), anything else is not.</summary>
    public static RoadRockHit RootedInOldLand(string name, bool clearableRock) =>
        new RoadRockHit(name, RoadRockPolicy.KeptRootedInOldLand, 0f, clearableRock);

    /// <summary>This judgement of a rock whose far side reaches a zone explored before the network
    /// (<see cref="RoadRockPolicy.OldLand.FarSide"/>): taken as judged but never whole (<see cref="RoadRockPolicy.HowTaken"/>),
    /// its line saying so; listed as judged (a known rock is), so a keep is logged once and a carve as every carve.</summary>
    public RoadRockHit WithFarSideInOldLand() => new RoadRockHit(Name, Verdict + "; " + RoadRockPolicy.FarSideNote, Size, Listed, Kind,
        DeckTakes, InLocationArea, LocationStakes, Structure, farSideInOldLand: true);

    /// <summary>The verdict on a viaduct pier's rock the pass carves (<see cref="Judged"/>'s <c>structure</c>).</summary>
    public const string CarvedAsStructure = "a viaduct pier's rock outside its virtual pier: carve";

    public static string KeptForApproach(string why) => $"keep: the location's own rock ({why}), on its approach";

    /// <summary>
    /// A rock as the first box to meet it judges it, by the clearing rules (<see cref="RoadRockPolicy.CanClear"/>,
    /// <see cref="RoadRockPolicy.CanClearMistlands"/>, <see cref="RoadRockPolicy.DeckTakes"/>) under each of its
    /// <paramref name="policyNames"/> (<see cref="RoadRockPolicy.PolicyNames"/>). <paramref name="keptOnApproach"/>: why the
    /// location keeps it on this box's approach (LocationRock.KeptAt), or null: a location's rock, a location's part, a player's piece
    /// and another peer's rock are taken by no rule, a deck's neither. The one exception, a Location's stakes
    /// (<see cref="LocationRock.ClearedForAWay"/>, the one owner of which Location pieces a way may clear): taken whole by any box
    /// that meets them, a Location's part or not, unless a player placed them (<paramref name="piece"/>: placed by a player) or
    /// another peer owns them. Where a road or staircase goes through the spikes, the spikes go.
    /// <paramref name="structure"/>: one of the network's own structure pieces (its ZDO carries StructurePlans.MarkerHash),
    /// such as a viaduct pier's rock (StructurePieceKind.ViaductRock), which the pier stands on: kept by
    /// every rule, a deck's too, never carved. The pier continued down
    /// through its rock is a body every walk keeps out of (DvergrViaduct.VirtualPier), so a box meeting the rock meets it
    /// outside that column: carved by the one carve as any rock (RoadRockCarve.Carve, its chunks in the boxes and what that
    /// cuts off), never removed whole and never by a deck's rule (<see cref="Structure"/>), where this peer owns it.
    /// </summary>
    public static RoadRockHit Judged(string name, float size, IEnumerable<string> policyNames,
        ICollection<string> natural, bool mist, bool cliffs, bool locationChild, bool inLocationArea, string? keptOnApproach,
        bool piece, bool hasView, bool validView, bool owned, bool structure = false)
    {
        if (structure)
            return validView && owned
                ? new RoadRockHit(name, CarvedAsStructure, size, false, RoadRockHitKind.Clear, inLocationArea: inLocationArea, structure: true)
                : new RoadRockHit(name, validView ? "keep: not owner" : "keep: not loaded (no valid network view)", size, false,
                    validView ? RoadRockHitKind.KeepNotOwner : RoadRockHitKind.Keep, inLocationArea: inLocationArea, structure: true);
        if (LocationRock.ClearedForAWay(name))
        {
            bool free = !piece && (!hasView || (validView && owned));
            string why = free ? "a Location's stakes in the way: remove whole" : piece ? "keep: player piece"
                : hasView && !validView ? "keep: not loaded (no valid network view)" : "keep: not owner";
            RoadRockHitKind stakes = free ? RoadRockHitKind.Clear : piece || !validView ? RoadRockHitKind.Keep : RoadRockHitKind.KeepNotOwner;
            return new RoadRockHit(name, why, size, false, stakes, inLocationArea: inLocationArea, locationStakes: true);
        }
        bool protectedLocation = locationChild || keptOnApproach != null;
        bool listed = false, ok = false, deckTakes = false;
        foreach (string judged in policyNames)
        {
            listed |= RoadRockPolicy.IsNaturalBoulder(judged) || RoadRockPolicy.IsMistlandsRock(judged, mist, cliffs);
            ok |= RoadRockPolicy.CanClear(judged, natural.Contains(judged), protectedLocation, piece, hasView, validView, owned) ||
                RoadRockPolicy.CanClearMistlands(judged, mist, cliffs, natural.Contains(judged), protectedLocation, piece, hasView, validView, owned);
            deckTakes |= RoadRockPolicy.DeckTakes(judged, mist, cliffs, protectedLocation, piece, hasView, validView, owned);
        }
        string verdict = ok ? (inLocationArea ? "boulder in a location area: carve the road through it" : "boulder: clear") :
            !listed ? (RoadRockPolicy.IsMistlandsBoulder(name) ? "keep: Mistlands rock (add 'mist' to include)" :
                RoadRockPolicy.IsMistlandsCliff(name) ? "keep: Mistlands cliff (add 'cliffs' to include)" : "keep: not a listed natural boulder") :
            locationChild ? "keep: part of a location" :
            keptOnApproach != null ? KeptForApproach(keptOnApproach) :
            piece ? "keep: player piece" :
            hasView && !validView ? "keep: not loaded (no valid network view)" :
            hasView && !owned ? "keep: not owner" : "keep: vegetation rule";
        RoadRockHitKind kind = ok ? RoadRockHitKind.Clear
            : listed && !protectedLocation && !piece && hasView && !owned ? RoadRockHitKind.KeepNotOwner
            : RoadRockHitKind.Keep;
        return new RoadRockHit(name, verdict, size, listed, kind, deckTakes, inLocationArea);
    }

    /// <summary>
    /// The rock as a later box finds it, judged by an earlier one. On an approach to a location (<paramref name="keepsLocationRocks"/>)
    /// a rock in a location area that the location keeps (<paramref name="keptOnApproach"/>: why, or null; asked only for a rock some
    /// rule would take) is kept, whatever the first box decided: a road's clear as much as a deck's taking (a road box, visited
    /// first, judged a location rock the road kept but a deck takes, and the deck then removed it whole through the location's
    /// approach). Anything else stays as first judged.
    /// </summary>
    public RoadRockHit Revisited<T>(bool keepsLocationRocks, T rock, Func<T, string?> keptOnApproach)
    {
        if (LocationStakes || !keepsLocationRocks || !InLocationArea || !(Clears || DeckTakes)) return this;
        string? why = keptOnApproach(rock);
        return why == null ? this : new RoadRockHit(Name, KeptForApproach(why), Size, Listed);
    }
}
