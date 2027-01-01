// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Meadows_*).
// Adapted for ProceduralRoads ParametricBridgeKits with terrain-adaptive piers, ship-fairway clearance, and SupportGraph verification.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Meadows Nordic core-wood timber bridge inspired by <c>Nordic_Bridge_Meadows_*</c>.
/// Preserves the authentic original core-wood (<c>HardWood</c>: <c>wood_pole_log_4</c>, <c>wood_pole_log</c>,
/// <c>wood_wall_log_4x0.5</c>, <c>wood_wall_log</c>, <c>wood_log_45</c>) pier bents, stringers, rails, and
/// gabled boat-arch portals with <c>wood_floor</c> decking, <c>wood_roof_45</c>/<c>wood_roof_top_45</c> gable
/// thatch, and <c>piece_groundtorch_wood</c> torches (zero stone, zero iron, zero tar), distance-gated to
/// Ring 2+ (<c>&gt;= 600 m</c> from world center where Black Forest / Pine core wood unlocks) so Ring 1 inner
/// starting Meadows stays 100% pure regular Wood.
/// </summary>
internal static class NordicMeadowsBridge
{
    public const string KitId = "nordic_meadows_bridge";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 8f, maxSpan: 84f, minClearance: 0f, maxPierHeight: 14f, weight: 1.0f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        Segmented(ctx, new CrossingParams(ctx), groundAtUV, flankTopOverDeck: 7.0f, flankHalfU: 1.15f, maxBay: 4f, pierHalfU: null, LayPier, LayBay);

    private static void LayPier(List<BridgePieceSpec> list, in CrossingParams p, in PierSite site, Func<float, float, float> groundAtUV)
    {
        float pu = site.U;
        float deckH = p.DeckH;
        float hPier = PieceHealth(p, pu, 0f, deckH, 11);
        float gL = SampleMinGround(groundAtUV, pu, -1.8f, 0.8f, 0.8f, deckH - 4f);
        float gR = SampleMinGround(groundAtUV, pu, 1.8f, 0.8f, 0.8f, deckH - 4f);
        float gC = SampleMinGround(groundAtUV, pu, 0f, 0.8f, 0.8f, deckH - 4f);

        AddCoreWoodPoleStack(list, pu, -1.8f, deckH, gL, hPier);
        AddCoreWoodPoleStack(list, pu, 1.8f, deckH, gR, hPier);
        if (deckH - gC > 4.5f)
            AddCoreWoodPoleStack(list, pu, 0f, deckH, gC, hPier);

        float capU = site.CapU;
        list.Add(Piece("wood_wall_log_4x0.5", capU, 0f, deckH - 0.20f, 0f, RoleBeam, hPier));

        float minG = Math.Min(gL, gR);
        if (deckH - minG >= 4.0f)
        {
            list.Add(Piece("wood_wall_log_4x0.5", pu, 0f, deckH - 2.15f, 0f, RoleBeam, hPier));
            list.Add(Piece("wood_log_45", pu, -1.0f, deckH - 1.15f, 0f, RoleBeam, hPier));
            list.Add(Piece("wood_log_45", pu, 1.0f, deckH - 1.15f, 180f, RoleBeam, hPier));
        }

        bool emitPortal = site.IsGapFlank || (site.IsEntry && !p.BlockedForOverheadGate(pu));

        if (emitPortal)
        {
            AddMeadowsPortal(list, pu, deckH, p, site.IsGapFlank);
        }
        else if (!p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 1.8f, 21, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_pole_log", pu, -2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
            list.Add(Piece("wood_pole_log", pu, 2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));

            if ((site.Index % 2 == 0) && SurvivesWeathered(p, pu, -2.0f, 22, 0.7f))
            {
                list.Add(Piece("wood_beam_1", pu, -2.0f, deckH + 2.05f, 0f, RoleParapet, hPier));
                list.Add(Piece("wood_beam_1", pu, 2.0f, deckH + 2.05f, 0f, RoleParapet, hPier));
                list.Add(Piece("piece_groundtorch_wood", pu, -2.0f, deckH + 2.15f, 0f, RoleFlair, hPier));
                list.Add(Piece("piece_groundtorch_wood", pu, 2.0f, deckH + 2.15f, 0f, RoleFlair, hPier));
            }
        }
    }

    private static void LayBay(List<BridgePieceSpec> list, in CrossingParams p, float u)
    {
        float deckH = p.DeckH;
        float hDeck = PieceHealth(p, u, 0f, deckH, 31);

        list.Add(Piece("wood_wall_log", u, -1.8f, deckH - 0.15f, 90f, RoleBeam, hDeck));
        list.Add(Piece("wood_wall_log", u, 0.0f, deckH - 0.15f, 90f, RoleBeam, hDeck));
        list.Add(Piece("wood_wall_log", u, 1.8f, deckH - 0.15f, 90f, RoleBeam, hDeck));
        list.Add(Piece("wood_wall_log_4x0.5", u, 0.0f, deckH - 0.15f, 0f, RoleBeam, hDeck));

        list.Add(Piece("wood_floor", u, -1.0f, deckH, 0f, RoleDeck, hDeck));
        list.Add(Piece("wood_floor", u, 1.0f, deckH, 0f, RoleDeck, hDeck));

        if (!p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -2.0f, 41, 0.78f))
            {
                list.Add(Piece("wood_wall_log", u, -2.0f, deckH + 0.55f, 90f, RoleParapet, hDeck));
                list.Add(Piece("wood_wall_log", u, -2.0f, deckH + 1.10f, 90f, RoleParapet, hDeck));
            }
            if (SurvivesWeathered(p, u, 2.0f, 42, 0.78f))
            {
                list.Add(Piece("wood_wall_log", u, 2.0f, deckH + 0.55f, 90f, RoleParapet, hDeck));
                list.Add(Piece("wood_wall_log", u, 2.0f, deckH + 1.10f, 90f, RoleParapet, hDeck));
            }
        }
    }

    private static void AddMeadowsPortal(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p, bool tall)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 2f, 51);
        float topY = tall ? deckH + 4.2f : deckH + 3.8f;

        list.Add(Piece("wood_pole_log_4", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log_4", pu, BridgeLayout.DeckHalfWidth, deckH + 2.0f, 0f, RoleRailingPost, h));

        float lintelY = topY - 0.15f;
        list.Add(Piece("wood_wall_log_4x0.5", pu, 0.0f, lintelY, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 52, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_log_45", pu, -1.1f, lintelY - 0.70f, 0f, RoleParapet, h));
            list.Add(Piece("wood_log_45", pu, 1.1f, lintelY - 0.70f, 180f, RoleParapet, h));
            list.Add(Piece("wood_log_45", pu, -1.0f, lintelY + 1.25f, 0f, RoleParapet, h));
            list.Add(Piece("wood_log_45", pu, 1.0f, lintelY + 1.25f, 180f, RoleParapet, h));

            list.Add(Piece("wood_roof_45", pu, -2.0f, lintelY + 0.25f, -90f, RoleFlair, h));
            list.Add(Piece("wood_roof_45", pu, 2.0f, lintelY + 0.25f, 90f, RoleFlair, h));
            list.Add(Piece("wood_roof_top_45", pu, 0.0f, lintelY + 1.25f, 90f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_wood", pu, -2.0f, deckH + 2.1f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_wood", pu, 2.0f, deckH + 2.1f, 0f, RoleFlair, h));
        }
    }
}
