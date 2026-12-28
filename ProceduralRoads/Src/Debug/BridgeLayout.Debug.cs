using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

public static partial class BridgeLayout
{
    /// <summary>How much bank the stairs have to absorb: the fall from the
    /// deck to each bank. Reported by the diagnostic; the deck itself is
    /// level, so this is a property of the CROSSING, not of the deck.</summary>
    public static (float from, float to) BankDrop(RoadCrossing crossing, WorldGenerator world)
    {
        (float from, float to) = DeckEndHeights(crossing, world);
        float deck = Mathf.Max(from, to);
        return (deck - from, deck - to);
    }

    /// <summary>Whether a point this far along the deck lies in a railed kit's open bays with their deck open
    /// (<see cref="RailedNavigationBays"/>), strictly between the columns that bound them.</summary>
    public static bool InRailedNavigationGap(RoadCrossing crossing, WorldGenerator world, RailedKit kit, float along) =>
        RailedNavigationBays(crossing, world, kit) is (int first, int count, true)
        && along > first * BayLength(kit) + 1e-3f && along < (first + count) * BayLength(kit) - 1e-3f;

    /// <summary>Dev only (the staircase gallery's stub, StairGallery.ViaductStub): the stone bridge whole as
    /// <see cref="SolveStoneComplete"/> lays it, its deck's walking surface at <paramref name="deck"/> instead of its banks'
    /// (<see cref="WoodDeckHeight"/>), over dry ground (its ship's way is read at the banks' deck). No network's bridge is
    /// laid so.</summary>
    internal static List<StructurePiece> SolveStoneCompleteAt(RoadCrossing crossing, WorldGenerator world, int worldSeed, float deck, RoadRules rules) =>
        SolveStone(crossing, world, worldSeed, ruin: false, rules, deck: deck);

    /// <summary>
    /// Whether each of a crossing's two stair runs reaches the dirt, near end
    /// first. The answer is geometry, not ruin -- a missing step is a repair,
    /// a run that never lands is a crossing this layout cannot walk off --
    /// so the diagnostic reports it apart from the missing pieces. An end the
    /// road met (<see cref="RoadCrossing.FromEnd"/>) lands on the road; one not met is walked off onto the ground before roads by the
    /// one walk-onto reader of a structure end (StructureEnds.WalksOntoItsRoad).
    /// </summary>
    public static (bool near, bool far) StairRunsLand(RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        if (crossing == null || world == null || crossing.Width < DeckSpan)
            return (true, true);
        bool span = crossing.Kind == CrossingKind.Ford && crossing.Style == FordStyle.Span;
        if (crossing.Kind == CrossingKind.Ford && !span)
            return (true, true);   // a wading or raised ford is road, not pieces

        var (near, far) = StructureEnds.Of(crossing, world, rules);
        System.Func<Vector2, float> ground = Generator(world);
        bool Lands(StructureEnds.End end, bool met) =>
            met || StructureEnds.WalksOntoItsRoad(end, (x, z) => ground(new Vector2(x, z)), out _);
        return (Lands(near, crossing.FromEnd != null), Lands(far, crossing.ToEnd != null));
    }
}
