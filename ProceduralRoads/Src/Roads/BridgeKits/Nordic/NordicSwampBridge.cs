// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Swamp_*).
// Adapted for ProceduralRoads ParametricBridgeKits with terrain-adaptive piers, ship-fairway clearance, and SupportGraph verification.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Swamp Nordic iron-reinforced core-wood bridge with flanking Boat Towers inspired by <c>Nordic_Bridge_Swamp_*</c>.
/// Uses 100% native Swamp prefabs: <c>woodiron_pole</c>/<c>woodiron_beam</c> iron structural reinforcement,
/// <c>wood_pole_log_4</c>/<c>wood_pole_log</c>/<c>wood_wall_log</c>/<c>wood_wall_log_4x0.5</c> core-wood piles and
/// railings, <c>iron_wall_1x1</c> &amp; <c>iron_floor_1x1_v2</c> Boat Tower grates,
/// <c>wood_floor</c> decking, <c>wood_roof_45</c>/<c>wood_roof_top_45</c> tower roofs, and <c>piece_groundtorch_green</c>.
/// </summary>
internal static class NordicSwampBridge
{
    public const string KitId = "nordic_swamp_bridge";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 8f, maxSpan: 96f, minClearance: 0f, maxPierHeight: 22f, weight: 1.0f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        Segmented(ctx, new CrossingParams(ctx), groundAtUV, flankTopOverDeck: 9.8f, flankHalfU: 1.25f, maxBay: 6f, pierHalfU: null, LayPier, LayBay);

    private static void LayPier(List<BridgePieceSpec> list, in CrossingParams p, in PierSite site, Func<float, float, float> groundAtUV)
    {
        float pu = site.U;
        float deckH = p.DeckH;
        float hPier = PieceHealth(p, pu, 0f, deckH, 201);
        float gL = SampleMinGround(groundAtUV, pu, -1.8f, 1.0f, 1.0f, deckH - 6f);
        float gC = SampleMinGround(groundAtUV, pu, 0.0f, 1.0f, 1.0f, deckH - 6f);
        float gR = SampleMinGround(groundAtUV, pu, 1.8f, 1.0f, 1.0f, deckH - 6f);

        AddWoodIronPoleStack(list, pu, -1.8f, deckH - 1.1f, gL, hPier);
        AddWoodIronPoleStack(list, pu, 0.0f, deckH - 1.1f, gC, hPier);
        AddWoodIronPoleStack(list, pu, 1.8f, deckH - 1.1f, gR, hPier);

        AddCoreWoodPoleStack(list, pu, -2.0f, deckH, gL, hPier);
        AddCoreWoodPoleStack(list, pu, 2.0f, deckH, gR, hPier);

        float capU = site.CapU;
        list.Add(Piece("woodiron_beam", capU, -1.0f, deckH - 0.20f, 0f, RoleBeam, hPier));
        list.Add(Piece("woodiron_beam", capU, 1.0f, deckH - 0.20f, 0f, RoleBeam, hPier));
        list.Add(Piece("wood_wall_log_4x0.5", capU, 0.0f, deckH - 0.30f, 0f, RoleBeam, hPier));

        bool isUnderFlank = p.IsUnderDeckFlank(pu);
        bool isMidTower = site.IsMidTower(p);

        if (site.IsGapFlank || isUnderFlank || isMidTower)
        {
            AddSwampBoatTower(list, pu, deckH, p);
        }
        else if (site.IsEntry && !p.BlockedForOverheadGate(pu))
        {
            AddSwampEntryGate(list, pu, deckH, p);
        }
        else if (!p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 2.0f, 211, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_pole_log", pu, -2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
            list.Add(Piece("wood_pole_log", pu, 2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
            if (SurvivesWeathered(p, pu, -2.0f, 212, 0.75f))
            {
                list.Add(Piece("piece_groundtorch_green", pu, -2.0f, deckH + 2.1f, 0f, RoleFlair, hPier));
                list.Add(Piece("piece_groundtorch_green", pu, 2.0f, deckH + 2.1f, 0f, RoleFlair, hPier));
            }
        }
    }

    private static void LayBay(List<BridgePieceSpec> list, in CrossingParams p, float u)
    {
        float deckH = p.DeckH;
        float hDeck = PieceHealth(p, u, 0f, deckH, 221);

        list.Add(Piece("woodiron_beam", u, -1.8f, deckH - 0.15f, 90f, RoleBeam, hDeck));
        list.Add(Piece("woodiron_beam", u, -1.0f, deckH - 0.15f, 90f, RoleBeam, hDeck));
        list.Add(Piece("woodiron_beam", u, 1.0f, deckH - 0.15f, 90f, RoleBeam, hDeck));
        list.Add(Piece("woodiron_beam", u, 1.8f, deckH - 0.15f, 90f, RoleBeam, hDeck));

        list.Add(Piece("wood_floor", u, -1.0f, deckH, 0f, RoleDeck, hDeck));
        list.Add(Piece("wood_floor", u, 1.0f, deckH, 0f, RoleDeck, hDeck));

        if (!p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -2.0f, 231, 0.78f))
            {
                list.Add(Piece("wood_wall_log", u, -2.0f, deckH + 0.55f, 90f, RoleParapet, hDeck));
                list.Add(Piece("wood_wall_log", u, -2.0f, deckH + 1.15f, 90f, RoleParapet, hDeck));
            }
            if (SurvivesWeathered(p, u, 2.0f, 232, 0.78f))
            {
                list.Add(Piece("wood_wall_log", u, 2.0f, deckH + 0.55f, 90f, RoleParapet, hDeck));
                list.Add(Piece("wood_wall_log", u, 2.0f, deckH + 1.15f, 90f, RoleParapet, hDeck));
            }
        }
    }

    private static void AddSwampBoatTower(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 4f, 241);

        for (float y = deckH + 1.0f; y <= deckH + 5.1f; y += 2f)
        {
            list.Add(Piece("woodiron_pole", pu, -1.8f, y, 0f, RoleRailingPost, h));
            list.Add(Piece("woodiron_pole", pu, 1.8f, y, 0f, RoleRailingPost, h));
        }
        list.Add(Piece("wood_pole_log_4", pu, -2.05f, deckH + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log_4", pu, 2.05f, deckH + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log", pu, -2.05f, deckH + 5.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log", pu, 2.05f, deckH + 5.0f, 0f, RoleRailingPost, h));

        for (float y = deckH + 1.0f; y <= deckH + 5.01f; y += 1f)
        {
            list.Add(Piece("iron_wall_1x1", pu, -1.9f, y, 90f, RoleParapetSupport, h));
            list.Add(Piece("iron_wall_1x1", pu, 1.9f, y, 90f, RoleParapetSupport, h));
        }

        list.Add(Piece("woodiron_beam", pu, -1.0f, deckH + 5.85f, 0f, RoleParapet, h));
        list.Add(Piece("woodiron_beam", pu, 1.0f, deckH + 5.85f, 0f, RoleParapet, h));
        list.Add(Piece("wood_wall_log_4x0.5", pu, 0.0f, deckH + 4.0f, 0f, RoleParapet, h));

        list.Add(Piece("iron_floor_1x1_v2", pu + 0.5f, -1.5f, deckH + 6.40f, 0f, RoleParapet, h));
        list.Add(Piece("iron_floor_1x1_v2", pu + 0.5f, -0.5f, deckH + 6.40f, 0f, RoleParapet, h));
        list.Add(Piece("iron_floor_1x1_v2", pu + 0.5f, 0.5f, deckH + 6.40f, 0f, RoleParapet, h));
        list.Add(Piece("iron_floor_1x1_v2", pu + 0.5f, 1.5f, deckH + 6.40f, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 242, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_log_45", pu, -1.0f, deckH + 6.95f, 0f, RoleParapet, h));
            list.Add(Piece("wood_log_45", pu, 1.0f, deckH + 6.95f, 180f, RoleParapet, h));
            list.Add(Piece("wood_roof_45", pu, -2.0f, deckH + 6.0f, -90f, RoleFlair, h));
            list.Add(Piece("wood_roof_45", pu, 2.0f, deckH + 6.0f, 90f, RoleFlair, h));
            list.Add(Piece("wood_roof_top_45", pu, 0.0f, deckH + 7.0f, 90f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_green", pu, -2.0f, deckH + 2.5f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_green", pu, 2.0f, deckH + 2.5f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_green", pu, -BridgeLayout.DeckHalfWidth, deckH + 6.2f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_green", pu, BridgeLayout.DeckHalfWidth, deckH + 6.2f, 0f, RoleFlair, h));
        }
    }

    private static void AddSwampEntryGate(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 2f, 251);
        list.Add(Piece("wood_pole_log_4", pu, -2.0f, deckH + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log_4", pu, 2.0f, deckH + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_wall_log_4x0.5", pu, 0.0f, deckH + 3.9f, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 252, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_log_45", pu, -1.1f, deckH + 3.1f, 0f, RoleParapet, h));
            list.Add(Piece("wood_log_45", pu, 1.1f, deckH + 3.1f, 180f, RoleParapet, h));
            list.Add(Piece("piece_groundtorch_green", pu, -2.0f, deckH + 2.1f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_green", pu, 2.0f, deckH + 2.1f, 0f, RoleFlair, h));
        }
    }
}
