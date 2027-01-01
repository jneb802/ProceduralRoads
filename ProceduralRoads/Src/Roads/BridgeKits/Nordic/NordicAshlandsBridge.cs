// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Ashlands_*).
// Adapted for ProceduralRoads ParametricBridgeKits with terrain-adaptive piers, ship-fairway clearance, and SupportGraph verification.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Ashlands Nordic grausten-and-flametal fortress bridge inspired by <c>Nordic_Bridge_Ashlands_*</c>.
/// Built with 100% native fireproof Ashlands prefabs: <c>Piece_grausten_floor_2x2</c> (<c>y = deckH - 0.25</c>),
/// <c>Piece_grausten_pillarbeam_medium</c>, <c>Piece_grausten_pillarbase_tapered</c> &amp;
/// <c>Piece_grausten_pillarbase_tapered_inverted</c>, <c>Piece_grausten_pillar_arch</c>,
/// <c>Piece_flametal_pillar</c> &amp; <c>Piece_flametal_beam</c> cores, and <c>piece_Lavalantern</c> beacons.
/// </summary>
internal static class NordicAshlandsBridge
{
    public const string KitId = "nordic_ashlands_bridge";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 8f, maxSpan: 96f, minClearance: 0f, maxPierHeight: 24f, weight: 1.0f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        Segmented(ctx, new CrossingParams(ctx), groundAtUV, flankTopOverDeck: 6.5f, flankHalfU: 1.05f, maxBay: 6f, pierHalfU: 1.05f, LayPier, LayBay);

    private static void LayPier(List<BridgePieceSpec> list, in CrossingParams p, in PierSite site, Func<float, float, float> groundAtUV)
    {
        float pu = site.U;
        float deckH = p.DeckH;
        float hPier = PieceHealth(p, pu, 0f, deckH, 701);
        float gL = SampleMinGround(groundAtUV, pu, -1.2f, 1.0f, 1.0f, deckH - 6f);
        float gR = SampleMinGround(groundAtUV, pu, 1.2f, 1.0f, 1.0f, deckH - 6f);
        float minG = Math.Min(gL, gR);

        AddFlametalPillarStack(list, pu, -1.0f, deckH - 0.5f, gL, hPier);
        AddFlametalPillarStack(list, pu, 1.0f, deckH - 0.5f, gR, hPier);

        float capU = site.CapU;
        list.Add(Piece("Piece_flametal_beam", capU, -1.0f, deckH - 0.65f, 0f, RoleBeam, hPier));
        list.Add(Piece("Piece_flametal_beam", capU, 1.0f, deckH - 0.65f, 0f, RoleBeam, hPier));

        list.Add(Piece("Piece_grausten_pillarbase_tapered_inverted", pu, -1.0f, deckH - 2.5f, 0f, RolePost, hPier));
        list.Add(Piece("Piece_grausten_pillarbase_tapered_inverted", pu, 1.0f, deckH - 2.5f, 0f, RolePost, hPier));

        for (float curTop = deckH - 2.5f; curTop > minG - 1.0f; curTop -= 2.0f)
        {
            list.Add(Piece("Piece_grausten_pillarbase_tapered", pu, -1.0f, curTop - 2.0f, 0f, RolePost, hPier));
            list.Add(Piece("Piece_grausten_pillarbase_tapered", pu, 1.0f, curTop - 2.0f, 0f, RolePost, hPier));
        }

        if (site.HasBayAfter(5.5f))
        {
            list.Add(Piece("Piece_grausten_pillar_arch", pu, -1.25f, deckH - 2.95f, 90f, RoleBeam, hPier));
            list.Add(Piece("Piece_grausten_pillar_arch", pu, 1.25f, deckH - 2.95f, 90f, RoleBeam, hPier));
        }
        if (site.HasBayBefore(5.5f))
        {
            list.Add(Piece("Piece_grausten_pillar_arch", pu, -1.25f, deckH - 2.95f, -90f, RoleBeam, hPier));
            list.Add(Piece("Piece_grausten_pillar_arch", pu, 1.25f, deckH - 2.95f, -90f, RoleBeam, hPier));
        }

        bool isUnderFlank = p.IsUnderDeckFlank(pu, pierHalfU: 1.05f);

        if (site.IsGapFlank || isUnderFlank || (site.IsEntry && !p.BlockedForOverheadGate(pu)))
        {
            AddAshlandsFortressGate(list, pu, deckH, p, site.IsGapFlank || isUnderFlank);
        }
        else if (!p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 1.75f, 711, WeatheredKeepStandard))
        {
            list.Add(Piece("Piece_grausten_pillarbeam_medium", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapet, hPier));
            list.Add(Piece("Piece_grausten_pillarbeam_medium", pu, BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapet, hPier));
            if (SurvivesWeathered(p, pu, -1.75f, 712, 0.78f))
            {
                list.Add(Piece("piece_Lavalantern", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.0f, 0f, RoleFlair, hPier));
                list.Add(Piece("piece_Lavalantern", pu, BridgeLayout.DeckHalfWidth, deckH + 2.0f, 0f, RoleFlair, hPier));
            }
        }
    }

    private static void LayBay(List<BridgePieceSpec> list, in CrossingParams p, float u)
    {
        float deckH = p.DeckH;
        float hDeck = PieceHealth(p, u, 0f, deckH, 721);

        list.Add(Piece("Piece_flametal_beam", u, -1.0f, deckH - 0.65f, 90f, RoleBeam, hDeck));
        list.Add(Piece("Piece_flametal_beam", u, 1.0f, deckH - 0.65f, 90f, RoleBeam, hDeck));
        list.Add(Piece("Piece_flametal_beam", u, -1.75f, deckH - 0.65f, 90f, RoleBeam, hDeck));
        list.Add(Piece("Piece_flametal_beam", u, 1.75f, deckH - 0.65f, 90f, RoleBeam, hDeck));

        list.Add(Piece("Piece_grausten_floor_2x2", u, -1.0f, deckH - 0.25f, 0f, RoleDeck, hDeck));
        list.Add(Piece("Piece_grausten_floor_2x2", u, 1.0f, deckH - 0.25f, 0f, RoleDeck, hDeck));

        if (!p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -1.75f, 731, 0.82f))
            {
                list.Add(Piece("Piece_grausten_pillarbeam_medium", u - 0.5f, -BridgeLayout.DeckHalfWidth, deckH + 0.5f, 0f, RoleParapet, hDeck));
                list.Add(Piece("Piece_grausten_pillarbeam_medium", u + 0.5f, -BridgeLayout.DeckHalfWidth, deckH + 0.5f, 0f, RoleParapet, hDeck));
            }
            if (SurvivesWeathered(p, u, 1.75f, 732, 0.82f))
            {
                list.Add(Piece("Piece_grausten_pillarbeam_medium", u - 0.5f, BridgeLayout.DeckHalfWidth, deckH + 0.5f, 0f, RoleParapet, hDeck));
                list.Add(Piece("Piece_grausten_pillarbeam_medium", u + 0.5f, BridgeLayout.DeckHalfWidth, deckH + 0.5f, 0f, RoleParapet, hDeck));
            }
        }
    }

    private static void AddAshlandsFortressGate(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p, bool tall)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 3f, 741);

        list.Add(Piece("Piece_flametal_pillar", pu, -1.75f, deckH - 0.5f, 0f, RoleParapetSupport, h));
        list.Add(Piece("Piece_flametal_pillar", pu, 1.75f, deckH - 0.5f, 0f, RoleParapetSupport, h));
        list.Add(Piece("Piece_flametal_pillar", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapetSupport, h));
        list.Add(Piece("Piece_flametal_pillar", pu, BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapetSupport, h));

        list.Add(Piece("Piece_grausten_pillarbase_tapered", pu, -BridgeLayout.DeckHalfWidth, deckH, 0f, RoleParapetSupport, h));
        list.Add(Piece("Piece_grausten_pillarbase_tapered", pu, BridgeLayout.DeckHalfWidth, deckH, 0f, RoleParapetSupport, h));
        list.Add(Piece("Piece_grausten_pillarbase_tapered_inverted", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("Piece_grausten_pillarbase_tapered_inverted", pu, BridgeLayout.DeckHalfWidth, deckH + 2.0f, 0f, RoleParapetSupport, h));

        if (tall)
        {
            list.Add(Piece("Piece_flametal_pillar", pu, -BridgeLayout.DeckHalfWidth, deckH + 3.5f, 0f, RoleParapetSupport, h));
            list.Add(Piece("Piece_flametal_pillar", pu, BridgeLayout.DeckHalfWidth, deckH + 3.5f, 0f, RoleParapetSupport, h));
            list.Add(Piece("Piece_flametal_beam", pu, -1.0f, deckH + 4.15f, 0f, RoleParapet, h));
            list.Add(Piece("Piece_flametal_beam", pu, 1.0f, deckH + 4.15f, 0f, RoleParapet, h));
            list.Add(Piece("Piece_grausten_pillarbeam_medium", pu, -1.5f, deckH + 4.5f, 0f, RoleParapet, h));
            list.Add(Piece("Piece_grausten_pillarbeam_medium", pu, -0.5f, deckH + 4.5f, 0f, RoleParapet, h));
            list.Add(Piece("Piece_grausten_pillarbeam_medium", pu, 0.5f, deckH + 4.5f, 0f, RoleParapet, h));
            list.Add(Piece("Piece_grausten_pillarbeam_medium", pu, 1.5f, deckH + 4.5f, 0f, RoleParapet, h));
        }

        if (SurvivesWeathered(p, pu, 0f, 742, WeatheredKeepStandard))
        {
            float lanternY = tall ? deckH + 5.0f : deckH + 4.0f;
            list.Add(Piece("piece_Lavalantern", pu, -1.75f, lanternY, 0f, RoleFlair, h));
            list.Add(Piece("piece_Lavalantern", pu, 1.75f, lanternY, 0f, RoleFlair, h));
        }
    }
}
