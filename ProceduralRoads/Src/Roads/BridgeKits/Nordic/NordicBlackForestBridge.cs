// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Black_Forest_*).
// Adapted for ProceduralRoads ParametricBridgeKits with terrain-adaptive piers, ship-fairway clearance, and SupportGraph verification.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Black Forest Nordic hybrid stone-and-core-wood bridge inspired by <c>Nordic_Bridge_Black_Forest_*</c>.
/// Combines native <c>stone_pillar</c> / <c>stone_wall_1x1</c> / <c>stone_arch</c> piers with heavy core-wood
/// logs (<c>wood_wall_log</c>, <c>wood_wall_log_4x0.5</c>, <c>wood_pole_log_4</c>, <c>wood_pole_log</c>,
/// <c>wood_log_26</c>, <c>wood_log_45</c>), <c>wood_floor</c> decking, <c>wood_roof_45</c>/<c>wood_roof_top_45</c>
/// gabled portal roofs, <c>wood_dragon1</c> finials, and <c>piece_groundtorch_wood</c> torches.
/// </summary>
internal static class NordicBlackForestBridge
{
    public const string KitId = "nordic_blackforest_bridge";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 8f, maxSpan: 84f, minClearance: 0f, maxPierHeight: 12f, weight: 1.0f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        Segmented(ctx, new CrossingParams(ctx), groundAtUV, flankTopOverDeck: 7.5f, flankHalfU: 1.15f, maxBay: 4f, pierHalfU: null, LayPier, LayBay);

    private static void LayPier(List<BridgePieceSpec> list, in CrossingParams p, in PierSite site, Func<float, float, float> groundAtUV)
    {
        float pu = site.U;
        float deckH = p.DeckH;
        float hPier = PieceHealth(p, pu, 0f, deckH, 101);
        float gL = SampleMinGround(groundAtUV, pu, -1.5f, 0.9f, 0.9f, deckH - 4f);
        float gR = SampleMinGround(groundAtUV, pu, 1.5f, 0.9f, 0.9f, deckH - 4f);
        float gC = SampleMinGround(groundAtUV, pu, 0f, 0.9f, 0.9f, deckH - 4f);

        AddStonePillarStack(list, pu, -1.5f, deckH - 1.0f, gL, hPier);
        AddStonePillarStack(list, pu, 0.0f, deckH - 1.0f, gC, hPier);
        AddStonePillarStack(list, pu, 1.5f, deckH - 1.0f, gR, hPier);

        float capU = site.CapU;
        list.Add(Piece("wood_wall_log_4x0.5", capU, 0.0f, deckH - 0.20f, 0f, RoleBeam, hPier));

        if (site.HasBayAfter(3.5f))
        {
            list.Add(Piece("stone_arch", pu + 0.8f, -1.5f, deckH - 1.0f, 90f, RoleBeam, hPier));
            list.Add(Piece("stone_arch", pu + 0.8f, 1.5f, deckH - 1.0f, 90f, RoleBeam, hPier));
        }
        if (site.HasBayBefore(3.5f))
        {
            list.Add(Piece("stone_arch", pu - 0.8f, -1.5f, deckH - 1.0f, -90f, RoleBeam, hPier));
            list.Add(Piece("stone_arch", pu - 0.8f, 1.5f, deckH - 1.0f, -90f, RoleBeam, hPier));
        }


        if (site.IsGapFlank || (site.IsEntry && !p.BlockedForOverheadGate(pu)))
        {
            AddBlackForestEntryPylons(list, pu, deckH, p, site.IsGapFlank);
        }
        else if (site.IsEntry && !p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 1.8f, 111, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_pole_log", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleRailingPost, hPier));
            list.Add(Piece("wood_pole_log", pu, BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleRailingPost, hPier));
        }
        else if (!p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 1.75f, 111, WeatheredKeepStandard))
        {
            list.Add(Piece("stone_wall_1x1", pu, -BridgeLayout.DeckHalfWidth, deckH + 0.5f, 0f, RoleParapetSupport, hPier));
            list.Add(Piece("stone_wall_1x1", pu, BridgeLayout.DeckHalfWidth, deckH + 0.5f, 0f, RoleParapetSupport, hPier));
            list.Add(Piece("wood_pole_log", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.0f, 0f, RoleRailingPost, hPier));
            list.Add(Piece("wood_pole_log", pu, BridgeLayout.DeckHalfWidth, deckH + 2.0f, 0f, RoleRailingPost, hPier));
            if (site.Index % 2 == 0 && SurvivesWeathered(p, pu, -1.75f, 112, 0.7f))
            {
                list.Add(Piece("piece_groundtorch_wood", pu, -BridgeLayout.DeckHalfWidth, deckH + 3.05f, 0f, RoleFlair, hPier));
                list.Add(Piece("piece_groundtorch_wood", pu, BridgeLayout.DeckHalfWidth, deckH + 3.05f, 0f, RoleFlair, hPier));
            }
        }
    }

    private static void LayBay(List<BridgePieceSpec> list, in CrossingParams p, float u)
    {
        float deckH = p.DeckH;
        float hDeck = PieceHealth(p, u, 0f, deckH, 121);

        list.Add(Piece("wood_wall_log", u, -1.5f, deckH - 0.15f, 90f, RoleBeam, hDeck));
        list.Add(Piece("wood_wall_log", u, 0.0f, deckH - 0.15f, 90f, RoleBeam, hDeck));
        list.Add(Piece("wood_wall_log", u, 1.5f, deckH - 0.15f, 90f, RoleBeam, hDeck));

        list.Add(Piece("wood_floor", u, -1.0f, deckH, 0f, RoleDeck, hDeck));
        list.Add(Piece("wood_floor", u, 1.0f, deckH, 0f, RoleDeck, hDeck));

        if (!p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -1.8f, 131, 0.8f))
            {
                list.Add(Piece("wood_wall_log", u, -BridgeLayout.DeckHalfWidth, deckH + 0.55f, 90f, RoleParapet, hDeck));
                list.Add(Piece("wood_wall_log", u, -BridgeLayout.DeckHalfWidth, deckH + 1.15f, 90f, RoleParapet, hDeck));
            }
            if (SurvivesWeathered(p, u, 1.8f, 132, 0.8f))
            {
                list.Add(Piece("wood_wall_log", u, BridgeLayout.DeckHalfWidth, deckH + 0.55f, 90f, RoleParapet, hDeck));
                list.Add(Piece("wood_wall_log", u, BridgeLayout.DeckHalfWidth, deckH + 1.15f, 90f, RoleParapet, hDeck));
            }
        }
    }

    private static void AddBlackForestEntryPylons(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p, bool isGapFlank)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 2f, 141);

        list.Add(Piece("stone_pillar", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("stone_pillar", pu, BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("wood_pole_log_4", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.5f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log_4", pu, BridgeLayout.DeckHalfWidth, deckH + 2.5f, 0f, RoleRailingPost, h));

        float lintelY = deckH + 4.25f;
        list.Add(Piece("wood_wall_log_4x0.5", pu, 0.0f, lintelY, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 142, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_log_45", pu, -1.1f, lintelY - 0.86f, 0f, RoleParapet, h));
            list.Add(Piece("wood_log_45", pu, 1.1f, lintelY - 0.86f, 180f, RoleParapet, h));
            list.Add(Piece("wood_log_45", pu, -1.0f, lintelY + 1.25f, 0f, RoleParapet, h));
            list.Add(Piece("wood_log_45", pu, 1.0f, lintelY + 1.25f, 180f, RoleParapet, h));
            list.Add(Piece("wood_roof_45", pu, -2.0f, lintelY + 0.25f, -90f, RoleFlair, h));
            list.Add(Piece("wood_roof_45", pu, 2.0f, lintelY + 0.25f, 90f, RoleFlair, h));
            list.Add(Piece("wood_roof_top_45", pu, 0.0f, lintelY + 1.25f, 90f, RoleFlair, h));
            list.Add(Piece("wood_dragon1", pu, -1.80f, lintelY + 0.30f, -90f, RoleFlair, h));
            list.Add(Piece("wood_dragon1", pu, 1.80f, lintelY + 0.30f, 90f, RoleFlair, h));
            if (isGapFlank)
            {
                list.Add(Piece("piece_groundtorch_wood", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.2f, 0f, RoleFlair, h));
                list.Add(Piece("piece_groundtorch_wood", pu, BridgeLayout.DeckHalfWidth, deckH + 2.2f, 0f, RoleFlair, h));
            }
        }
    }
}
