// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Mistlands_*).
// Adapted for ProceduralRoads ParametricBridgeKits with terrain-adaptive piers, ship-fairway clearance, and SupportGraph verification.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Mistlands Nordic black-marble-and-woodiron bridge inspired by <c>Nordic_Bridge_Mistlands_*</c>.
/// Uses 100% native Mistlands prefabs: <c>blackmarble_2x2x2</c>, <c>blackmarble_floor</c> (<c>y = deckH - 0.5</c>),
/// <c>blackmarble_arch</c>, <c>blackmarble_2x1x1</c>, <c>blackmarble_column_1</c>, <c>blackmarble_1x1</c>,
/// and <c>blackmarble_head_big01/02</c> reinforced internally by <c>woodiron_pole</c>/<c>woodiron_beam</c>,
/// with <c>piece_groundtorch_mist</c> and Dvergr lantern flair.
/// </summary>
internal static class NordicMistlandsBridge
{
    public const string KitId = "nordic_mistlands_bridge";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 8f, maxSpan: 96f, minClearance: 0f, maxPierHeight: 24f, weight: 1.0f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        Segmented(ctx, new CrossingParams(ctx), groundAtUV, flankTopOverDeck: 6.5f, flankHalfU: 1.05f, maxBay: 6f, pierHalfU: 1.05f, LayPier, LayBay);

    private static void LayPier(List<BridgePieceSpec> list, in CrossingParams p, in PierSite site, Func<float, float, float> groundAtUV)
    {
        float pu = site.U;
        float deckH = p.DeckH;
        float hPier = PieceHealth(p, pu, 0f, deckH, 501);
        float gL = SampleMinGround(groundAtUV, pu, -1.5f, 1.0f, 1.0f, deckH - 6f);
        float gR = SampleMinGround(groundAtUV, pu, 1.5f, 1.0f, 1.0f, deckH - 6f);
        float minG = Math.Min(gL, gR);

        AddWoodIronPoleStack(list, pu, -1.0f, deckH - 2.0f, gL, hPier);
        AddWoodIronPoleStack(list, pu, 1.0f, deckH - 2.0f, gR, hPier);

        float capU = site.CapU;
        list.Add(Piece("woodiron_beam", capU, -1.0f, deckH - 1.0f, 0f, RoleBeam, hPier));
        list.Add(Piece("woodiron_beam", capU, 1.0f, deckH - 1.0f, 0f, RoleBeam, hPier));

        for (float y = deckH - 2.0f; y >= minG - 2.0f; y -= 2f)
        {
            list.Add(Piece("blackmarble_2x2x2", pu, -1.0f, y, 0f, RolePost, hPier));
            list.Add(Piece("blackmarble_2x2x2", pu, 1.0f, y, 0f, RolePost, hPier));
        }

        if (site.HasBayAfter(5.5f))
        {
            list.Add(Piece("blackmarble_arch", pu + 2.0f, -1.5f, deckH - 2.0f, -90f, RoleBeam, hPier));
            list.Add(Piece("blackmarble_arch", pu + 2.0f, 1.5f, deckH - 2.0f, -90f, RoleBeam, hPier));
        }
        if (site.HasBayBefore(5.5f))
        {
            list.Add(Piece("blackmarble_arch", pu - 2.0f, -1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
            list.Add(Piece("blackmarble_arch", pu - 2.0f, 1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
        }

        bool isUnderFlank = p.IsUnderDeckFlank(pu, pierHalfU: 1.05f);

        if (site.IsGapFlank || isUnderFlank || (site.IsEntry && !p.BlockedForOverheadGate(pu)))
        {
            AddMistlandsPortalPylons(list, pu, deckH, p, site.IsGapFlank || isUnderFlank);
        }
        else if (!p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 2.0f, 511, WeatheredKeepStandard))
        {
            list.Add(Piece("blackmarble_column_1", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapetSupport, hPier));
            list.Add(Piece("blackmarble_column_1", pu, BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapetSupport, hPier));
            list.Add(Piece("blackmarble_1x1", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.5f, 0f, RoleParapet, hPier));
            list.Add(Piece("blackmarble_1x1", pu, BridgeLayout.DeckHalfWidth, deckH + 2.5f, 0f, RoleParapet, hPier));
            if (SurvivesWeathered(p, pu, -1.8f, 512, 0.75f))
            {
                list.Add(Piece("piece_groundtorch_mist", pu, -BridgeLayout.DeckHalfWidth, deckH + 3.05f, 0f, RoleFlair, hPier));
                list.Add(Piece("piece_groundtorch_mist", pu, BridgeLayout.DeckHalfWidth, deckH + 3.05f, 0f, RoleFlair, hPier));
            }
        }
    }

    private static void LayBay(List<BridgePieceSpec> list, in CrossingParams p, float u)
    {
        float deckH = p.DeckH;
        float hDeck = PieceHealth(p, u, 0f, deckH, 521);

        list.Add(Piece("woodiron_beam", u, -1.0f, deckH - 1.0f, 90f, RoleBeam, hDeck));
        list.Add(Piece("woodiron_beam", u, 1.0f, deckH - 1.0f, 90f, RoleBeam, hDeck));
        list.Add(Piece("woodiron_beam", u, -1.75f, deckH - 1.0f, 90f, RoleBeam, hDeck));
        list.Add(Piece("woodiron_beam", u, 1.75f, deckH - 1.0f, 90f, RoleBeam, hDeck));

        list.Add(Piece("blackmarble_floor", u, -1.0f, deckH - 0.5f, 0f, RoleDeck, hDeck));
        list.Add(Piece("blackmarble_floor", u, 1.0f, deckH - 0.5f, 0f, RoleDeck, hDeck));

        if (!p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -1.75f, 531, 0.82f))
                list.Add(Piece("blackmarble_2x1x1", u, -BridgeLayout.DeckHalfWidth, deckH + 0.5f, 90f, RoleParapet, hDeck));
            if (SurvivesWeathered(p, u, 1.75f, 532, 0.82f))
                list.Add(Piece("blackmarble_2x1x1", u, BridgeLayout.DeckHalfWidth, deckH + 0.5f, 90f, RoleParapet, hDeck));
        }
    }

    private static void AddMistlandsPortalPylons(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p, bool tall)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 3f, 541);

        // Keep pylon inner faces at |v| >= 1.25 m (2.5 m clear cart walkway) using 1 m-thick blackmarble_2x1x1 (yaw=90) at v = ±1.75.
        list.Add(Piece("woodiron_pole", pu, -1.75f, deckH, 0f, RoleParapetSupport, h));
        list.Add(Piece("woodiron_pole", pu, 1.75f, deckH, 0f, RoleParapetSupport, h));
        list.Add(Piece("woodiron_pole", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("woodiron_pole", pu, BridgeLayout.DeckHalfWidth, deckH + 2.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("blackmarble_2x1x1", pu, -BridgeLayout.DeckHalfWidth, deckH + 0.5f, 90f, RoleParapetSupport, h));
        list.Add(Piece("blackmarble_2x1x1", pu, BridgeLayout.DeckHalfWidth, deckH + 0.5f, 90f, RoleParapetSupport, h));
        list.Add(Piece("blackmarble_2x1x1", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.5f, 90f, RoleParapetSupport, h));
        list.Add(Piece("blackmarble_2x1x1", pu, BridgeLayout.DeckHalfWidth, deckH + 1.5f, 90f, RoleParapetSupport, h));

        if (tall)
        {
            list.Add(Piece("woodiron_pole", pu, -BridgeLayout.DeckHalfWidth, deckH + 4.0f, 0f, RoleParapetSupport, h));
            list.Add(Piece("woodiron_pole", pu, BridgeLayout.DeckHalfWidth, deckH + 4.0f, 0f, RoleParapetSupport, h));
            list.Add(Piece("blackmarble_2x1x1", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.5f, 90f, RoleParapetSupport, h));
            list.Add(Piece("blackmarble_2x1x1", pu, BridgeLayout.DeckHalfWidth, deckH + 2.5f, 90f, RoleParapetSupport, h));
            list.Add(Piece("blackmarble_2x1x1", pu, -BridgeLayout.DeckHalfWidth, deckH + 3.5f, 90f, RoleParapetSupport, h));
            list.Add(Piece("blackmarble_2x1x1", pu, BridgeLayout.DeckHalfWidth, deckH + 3.5f, 90f, RoleParapetSupport, h));
            list.Add(Piece("blackmarble_head_big01", pu, -BridgeLayout.DeckHalfWidth, deckH + 5.0f, 0f, RoleParapet, h));
            list.Add(Piece("blackmarble_head_big02", pu, BridgeLayout.DeckHalfWidth, deckH + 5.0f, 180f, RoleParapet, h));
        }
        else
        {
            list.Add(Piece("blackmarble_column_1", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.5f, 0f, RoleParapet, h));
            list.Add(Piece("blackmarble_column_1", pu, BridgeLayout.DeckHalfWidth, deckH + 2.5f, 0f, RoleParapet, h));
        }

        if (SurvivesWeathered(p, pu, 0f, 542, WeatheredKeepStandard))
        {
            float lanternY = tall ? deckH + 4.2f : deckH + 3.1f;
            // piece_dvergr_lantern_pole includes its own glowing lantern and extends along local -X: yaw=0 on -v and yaw=180 on +v mirror cleanly outward.
            list.Add(Piece("piece_dvergr_lantern_pole", pu, -1.75f, lanternY, 0f, RoleFlair, h));
            list.Add(Piece("piece_dvergr_lantern_pole", pu, 1.75f, lanternY, 180f, RoleFlair, h));
        }
    }
}
