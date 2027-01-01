// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Deep_North_*).
// Adapted for ProceduralRoads ParametricBridgeKits with terrain-adaptive piers, ship-fairway clearance, and SupportGraph verification.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Deep North Nordic glacial-ice and stave-timberwood drawbridge inspired by <c>Nordic_Bridge_Deep_North_*</c>.
/// Built with 100% native Deep North prefabs: <c>stave_pole_4m</c>, <c>stave_beam_4m</c>, <c>stave_beam_2m</c>,
/// <c>stave_deco_beam_2m</c>, <c>stave_wall_cross_45</c>, <c>scale_wall_2x2</c>, grounded <c>piece_icecube</c>
/// glacial cutwaters, <c>wood_floor</c> decking, <c>darkwood_roof_45</c> tower spires, <c>wood_dragon1</c>,
/// and <c>piece_groundtorch_blue</c> frost-blue torches (live WearNTear-stable on elevated stave posts).
/// </summary>
internal static class NordicDeepNorthBridge
{
    public const string KitId = "nordic_deepnorth_bridge";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 8f, maxSpan: 96f, minClearance: 0f, maxPierHeight: 22f, weight: 1.0f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        Segmented(ctx, new CrossingParams(ctx), groundAtUV, flankTopOverDeck: 8.5f, flankHalfU: 1.25f, maxBay: 6f, pierHalfU: 0.25f, LayPier, LayBay);

    private static void LayPier(List<BridgePieceSpec> list, in CrossingParams p, in PierSite site, Func<float, float, float> groundAtUV)
    {
        float pu = site.U;
        float deckH = p.DeckH;
        float hPier = PieceHealth(p, pu, 0f, deckH, 801);
        float gL = SampleMinGround(groundAtUV, pu, -1.6f, 1.0f, 1.0f, deckH - 6f);
        float gC = SampleMinGround(groundAtUV, pu, 0.0f, 1.0f, 1.0f, deckH - 6f);
        float gR = SampleMinGround(groundAtUV, pu, 1.6f, 1.0f, 1.0f, deckH - 6f);
        float minG = Math.Min(gC, Math.Min(gL, gR));

        AddIceCutwaterStack(list, pu, -1.6f, deckH - 0.5f, gL, hPier);
        AddIceCutwaterStack(list, pu, 1.6f, deckH - 0.5f, gR, hPier);

        AddStavePoleStack(list, pu, -1.6f, deckH, gL, hPier);
        AddStavePoleStack(list, pu, 0.0f, deckH, gC, hPier);
        AddStavePoleStack(list, pu, 1.6f, deckH, gR, hPier);

        float capU = site.CapU;
        list.Add(Piece("stave_beam_4m", capU, 0.0f, deckH - 0.25f, 0f, RoleBeam, hPier));

        if (deckH - minG >= 4.0f)
        {
            list.Add(Piece("stave_wall_cross_45", pu, -0.8f, deckH - 2.3f, 0f, RoleBeam, hPier));
            list.Add(Piece("stave_wall_cross_45", pu, 0.8f, deckH - 2.3f, 0f, RoleBeam, hPier));
        }

        bool isUnderFlank = p.IsUnderDeckFlank(pu, pierHalfU: 0.25f);
        bool isMidTower = site.IsMidTower(p);

        if (site.IsGapFlank || isUnderFlank || isMidTower)
        {
            AddDeepNorthDrawbridgeTower(list, pu, deckH, p);
        }
        else if (site.IsEntry && !p.BlockedForOverheadGate(pu))
        {
            AddDeepNorthEntryGate(list, pu, deckH, p);
        }
        else if (!p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 1.9f, 811, WeatheredKeepStandard))
        {
            list.Add(Piece("stave_pole_4m", pu, -1.9f, deckH - 1.0f, 0f, RoleRailingPost, hPier));
            list.Add(Piece("stave_pole_4m", pu, 1.9f, deckH - 1.0f, 0f, RoleRailingPost, hPier));
            if (SurvivesWeathered(p, pu, -1.9f, 812, 0.75f))
            {
                list.Add(Piece("piece_groundtorch_blue", pu, -1.9f, deckH + 2.15f, 0f, RoleFlair, hPier));
                list.Add(Piece("piece_groundtorch_blue", pu, 1.9f, deckH + 2.15f, 0f, RoleFlair, hPier));
            }
        }
    }

    private static void LayBay(List<BridgePieceSpec> list, in CrossingParams p, float u)
    {
        float deckH = p.DeckH;
        float hDeck = PieceHealth(p, u, 0f, deckH, 821);

        list.Add(Piece("stave_beam_2m", u, -1.6f, deckH - 0.20f, 90f, RoleBeam, hDeck));
        list.Add(Piece("stave_beam_2m", u, -1.0f, deckH - 0.20f, 90f, RoleBeam, hDeck));
        list.Add(Piece("stave_beam_2m", u, 0.0f, deckH - 0.20f, 90f, RoleBeam, hDeck));
        list.Add(Piece("stave_beam_2m", u, 1.0f, deckH - 0.20f, 90f, RoleBeam, hDeck));
        list.Add(Piece("stave_beam_2m", u, 1.6f, deckH - 0.20f, 90f, RoleBeam, hDeck));

        list.Add(Piece("wood_floor", u, -1.0f, deckH, 0f, RoleDeck, hDeck));
        list.Add(Piece("wood_floor", u, 1.0f, deckH, 0f, RoleDeck, hDeck));

        if (!p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -1.9f, 831, 0.8f))
            {
                list.Add(Piece("stave_beam_2m", u, -1.9f, deckH + 0.45f, 90f, RoleParapet, hDeck));
                list.Add(Piece("stave_deco_beam_2m", u, -1.9f, deckH + 1.05f, 90f, RoleParapet, hDeck));
            }
            if (SurvivesWeathered(p, u, 1.9f, 832, 0.8f))
            {
                list.Add(Piece("stave_beam_2m", u, 1.9f, deckH + 0.45f, 90f, RoleParapet, hDeck));
                list.Add(Piece("stave_deco_beam_2m", u, 1.9f, deckH + 1.05f, 90f, RoleParapet, hDeck));
            }
        }
    }

    private static void AddDeepNorthDrawbridgeTower(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 4f, 841);

        list.Add(Piece("stave_pole_4m", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("stave_pole_4m", pu, BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("stave_pole_4m", pu, -BridgeLayout.DeckHalfWidth, deckH + 3.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("stave_pole_4m", pu, BridgeLayout.DeckHalfWidth, deckH + 3.0f, 0f, RoleRailingPost, h));

        for (float y = deckH + 1.0f; y <= deckH + 5.1f; y += 2f)
        {
            list.Add(Piece("scale_wall_2x2", pu, -1.95f, y, 90f, RoleParapetSupport, h));
            list.Add(Piece("scale_wall_2x2", pu, 1.95f, y, 90f, RoleParapetSupport, h));
        }

        list.Add(Piece("stave_beam_4m", pu, 0.0f, deckH + 4.0f, 0f, RoleParapet, h));
        list.Add(Piece("stave_beam_4m", pu, 0.0f, deckH + 5.85f, 0f, RoleParapet, h));
        list.Add(Piece("stave_wall_cross_45", pu, -0.9f, deckH + 4.0f, 0f, RoleParapet, h));
        list.Add(Piece("stave_wall_cross_45", pu, 0.9f, deckH + 4.0f, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 842, WeatheredKeepStandard))
        {
            list.Add(Piece("darkwood_beam_45", pu, -1.0f, deckH + 6.85f, 0f, RoleParapet, h));
            list.Add(Piece("darkwood_beam_45", pu, 1.0f, deckH + 6.85f, 180f, RoleParapet, h));
            list.Add(Piece("darkwood_roof_45", pu, -2.0f, deckH + 5.85f, -90f, RoleFlair, h));
            list.Add(Piece("darkwood_roof_45", pu, 2.0f, deckH + 5.85f, 90f, RoleFlair, h));
            list.Add(Piece("darkwood_roof_top_45", pu, 0.0f, deckH + 6.85f, 90f, RoleFlair, h));
            list.Add(Piece("wood_dragon1", pu, -1.9f, deckH + 6.0f, -90f, RoleFlair, h));
            list.Add(Piece("wood_dragon1", pu, 1.9f, deckH + 6.0f, 90f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_blue", pu, -BridgeLayout.DeckHalfWidth, deckH + 6.15f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_blue", pu, BridgeLayout.DeckHalfWidth, deckH + 6.15f, 0f, RoleFlair, h));
        }
    }

    private static void AddDeepNorthEntryGate(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 2f, 851);
        list.Add(Piece("stave_pole_4m", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("stave_pole_4m", pu, BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("stave_beam_4m", pu, 0.0f, deckH + 3.9f, 0f, RoleParapet, h));
        list.Add(Piece("stave_wall_cross_45", pu, -0.9f, deckH + 3.0f, 0f, RoleParapet, h));
        list.Add(Piece("stave_wall_cross_45", pu, 0.9f, deckH + 3.0f, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 852, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_dragon1", pu, -1.85f, deckH + 4.1f, -90f, RoleFlair, h));
            list.Add(Piece("wood_dragon1", pu, 1.85f, deckH + 4.1f, 90f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_blue", pu, -BridgeLayout.DeckHalfWidth, deckH + 4.15f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_blue", pu, BridgeLayout.DeckHalfWidth, deckH + 4.15f, 0f, RoleFlair, h));
        }
    }
}
