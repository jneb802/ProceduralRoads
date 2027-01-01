// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Mountain_*).
// Adapted for ProceduralRoads ParametricBridgeKits with terrain-adaptive piers, ship-fairway clearance, and SupportGraph verification.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Mountain Nordic stone-and-woodiron Alpine drawbridge-tower bridge inspired by <c>Nordic_Bridge_Mountain_*</c>.
/// Combines native <c>stone_wall_4x2</c> monolithic piers, <c>stone_floor_2x2</c> roadway (<c>y = deckH - 0.5</c>),
/// <c>stone_wall_2x1</c>, <c>stone_pillar</c>, <c>stone_arch</c>, and <c>stone_wall_1x1</c> masonry backed by
/// native <c>woodiron_pole</c>/<c>woodiron_beam</c> canyon reinforcement, plus core-wood Alpine drawbridge towers,
/// <c>wood_roof_67</c> spires, <c>crystal_wall_1x1</c>, <c>piece_banner04</c>, <c>wood_dragon1</c>, and <c>piece_brazierfloor01</c>.
/// </summary>
internal static class NordicMountainBridge
{
    public const string KitId = "nordic_mountain_bridge";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 8f, maxSpan: 96f, minClearance: 0f, maxPierHeight: 22f, weight: 1.0f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        Segmented(ctx, new CrossingParams(ctx), groundAtUV, flankTopOverDeck: 10.8f, flankHalfU: 1.25f, maxBay: 6f, pierHalfU: null, LayPier, LayBay);

    private static void LayPier(List<BridgePieceSpec> list, in CrossingParams p, in PierSite site, Func<float, float, float> groundAtUV)
    {
        float pu = site.U;
        float deckH = p.DeckH;
        float hPier = PieceHealth(p, pu, 0f, deckH, 301);
        float gL = SampleMinGround(groundAtUV, pu, -1.8f, 1.0f, 1.0f, deckH - 6f);
        float gC = SampleMinGround(groundAtUV, pu, 0.0f, 1.0f, 1.0f, deckH - 6f);
        float gR = SampleMinGround(groundAtUV, pu, 1.8f, 1.0f, 1.0f, deckH - 6f);
        float minG = Math.Min(gC, Math.Min(gL, gR));

        AddWoodIronPoleStack(list, pu, -1.5f, deckH - 2.0f, gL, hPier);
        AddWoodIronPoleStack(list, pu, 0.0f, deckH - 2.0f, gC, hPier);
        AddWoodIronPoleStack(list, pu, 1.5f, deckH - 2.0f, gR, hPier);

        float capU = site.CapU;
        list.Add(Piece("woodiron_beam", capU, -1.0f, deckH - 1.0f, 0f, RoleBeam, hPier));
        list.Add(Piece("woodiron_beam", capU, 1.0f, deckH - 1.0f, 0f, RoleBeam, hPier));

        for (float y = deckH - 2.0f; y >= minG - 1.5f; y -= 2f)
            list.Add(Piece("stone_wall_4x2", pu, 0.0f, y, 0f, RolePost, hPier));

        if (site.HasBayAfter(3.5f))
        {
            list.Add(Piece("woodiron_beam", pu + 1.0f, -1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
            list.Add(Piece("woodiron_beam", pu + 1.0f, 1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
            list.Add(Piece("stone_arch", pu + 1.0f, -1.5f, deckH - 1.5f, 90f, RoleBeam, hPier));
            list.Add(Piece("stone_arch", pu + 1.0f, 1.5f, deckH - 1.5f, 90f, RoleBeam, hPier));
        }
        if (site.HasBayBefore(3.5f))
        {
            list.Add(Piece("woodiron_beam", pu - 1.0f, -1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
            list.Add(Piece("woodiron_beam", pu - 1.0f, 1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
            list.Add(Piece("stone_arch", pu - 1.0f, -1.5f, deckH - 1.5f, -90f, RoleBeam, hPier));
            list.Add(Piece("stone_arch", pu - 1.0f, 1.5f, deckH - 1.5f, -90f, RoleBeam, hPier));
        }

        bool isUnderFlank = p.IsUnderDeckFlank(pu);
        bool isMidTower = site.IsMidTower(p);

        if (site.IsGapFlank || isUnderFlank || isMidTower)
        {
            AddAlpineDrawbridgeTower(list, pu, deckH, p);
        }
        else if (site.IsEntry && !p.BlockedForOverheadGate(pu))
        {
            AddAlpineEntryBastion(list, pu, deckH, p);
        }
        else if (!p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 2.0f, 311, WeatheredKeepStandard))
        {
            list.Add(Piece("stone_wall_1x1", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapet, hPier));
            list.Add(Piece("stone_wall_1x1", pu, BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapet, hPier));
            if (SurvivesWeathered(p, pu, -1.75f, 312, 0.7f))
            {
                list.Add(Piece("piece_brazierfloor01", pu, -BridgeLayout.DeckHalfWidth, deckH + 3.20f, 0f, RoleFlair, hPier));
                list.Add(Piece("piece_brazierfloor01", pu, BridgeLayout.DeckHalfWidth, deckH + 3.20f, 0f, RoleFlair, hPier));
            }
        }
    }

    private static void LayBay(List<BridgePieceSpec> list, in CrossingParams p, float u)
    {
        float deckH = p.DeckH;
        float hDeck = PieceHealth(p, u, 0f, deckH, 321);

        list.Add(Piece("woodiron_beam", u, -1.0f, deckH - 1.0f, 90f, RoleBeam, hDeck));
        list.Add(Piece("woodiron_beam", u, 1.0f, deckH - 1.0f, 90f, RoleBeam, hDeck));
        list.Add(Piece("woodiron_beam", u, -1.5f, deckH - 1.0f, 90f, RoleBeam, hDeck));
        list.Add(Piece("woodiron_beam", u, 1.5f, deckH - 1.0f, 90f, RoleBeam, hDeck));

        list.Add(Piece("stone_floor_2x2", u, -1.0f, deckH - 0.5f, 0f, RoleDeck, hDeck));
        list.Add(Piece("stone_floor_2x2", u, 1.0f, deckH - 0.5f, 0f, RoleDeck, hDeck));

        if (!p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -1.75f, 331, 0.82f))
                list.Add(Piece("stone_wall_2x1", u, -BridgeLayout.DeckHalfWidth, deckH + 0.5f, 90f, RoleParapet, hDeck));
            if (SurvivesWeathered(p, u, 1.75f, 332, 0.82f))
                list.Add(Piece("stone_wall_2x1", u, BridgeLayout.DeckHalfWidth, deckH + 0.5f, 90f, RoleParapet, hDeck));
        }
    }

    private static void AddAlpineDrawbridgeTower(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 3f, 341);

        for (float y = deckH; y <= deckH + 4.1f; y += 2f)
        {
            list.Add(Piece("woodiron_pole", pu, -1.8f, y, 0f, RoleParapetSupport, h));
            list.Add(Piece("woodiron_pole", pu, 1.8f, y, 0f, RoleParapetSupport, h));
        }

        list.Add(Piece("stone_pillar", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("stone_pillar", pu, BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("stone_pillar", pu, -BridgeLayout.DeckHalfWidth, deckH + 3.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("stone_pillar", pu, BridgeLayout.DeckHalfWidth, deckH + 3.0f, 0f, RoleParapetSupport, h));

        list.Add(Piece("wood_pole_log", pu, -2.05f, deckH + 3.5f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log", pu, 2.05f, deckH + 3.5f, 0f, RoleRailingPost, h));

        list.Add(Piece("woodiron_beam", pu, -1.0f, deckH + 4.0f, 0f, RoleParapet, h));
        list.Add(Piece("woodiron_beam", pu, 1.0f, deckH + 4.0f, 0f, RoleParapet, h));
        list.Add(Piece("stone_wall_2x1", pu, -1.0f, deckH + 4.5f, 0f, RoleParapet, h));
        list.Add(Piece("stone_wall_2x1", pu, 1.0f, deckH + 4.5f, 0f, RoleParapet, h));
        list.Add(Piece("wood_wall_log_4x0.5", pu, 0.0f, deckH + 5.15f, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 342, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_roof_67", pu, -2.0f, deckH + 5.20f, -90f, RoleFlair, h));
            list.Add(Piece("wood_roof_67", pu, 2.0f, deckH + 5.20f, 90f, RoleFlair, h));
            list.Add(Piece("wood_roof_top_67", pu, 0.0f, deckH + 8.20f, 90f, RoleFlair, h));
            list.Add(Piece("crystal_wall_1x1", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.5f, 0f, RoleFlair, h));
            list.Add(Piece("crystal_wall_1x1", pu, BridgeLayout.DeckHalfWidth, deckH + 2.5f, 0f, RoleFlair, h));
            list.Add(Piece("piece_banner04", pu, -2.15f, deckH + 3.5f, 0f, RoleFlair, h));
            list.Add(Piece("piece_banner04", pu, 2.15f, deckH + 3.5f, 180f, RoleFlair, h));
            list.Add(Piece("wood_dragon1", pu, -1.85f, deckH + 5.25f, -90f, RoleFlair, h));
            list.Add(Piece("wood_dragon1", pu, 1.85f, deckH + 5.25f, 90f, RoleFlair, h));
            list.Add(Piece("piece_brazierfloor01", pu, -BridgeLayout.DeckHalfWidth, deckH + 6.20f, 0f, RoleFlair, h));
            list.Add(Piece("piece_brazierfloor01", pu, BridgeLayout.DeckHalfWidth, deckH + 6.20f, 0f, RoleFlair, h));
        }
    }

    private static void AddAlpineEntryBastion(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 2f, 351);
        list.Add(Piece("stone_pillar", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("stone_pillar", pu, BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("stone_wall_1x1", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.5f, 0f, RoleParapet, h));
        list.Add(Piece("stone_wall_1x1", pu, BridgeLayout.DeckHalfWidth, deckH + 2.5f, 0f, RoleParapet, h));
        list.Add(Piece("wood_pole_log", pu, -2.05f, deckH + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log", pu, 2.05f, deckH + 1.0f, 0f, RoleRailingPost, h));

        if (SurvivesWeathered(p, pu, 0f, 352, WeatheredKeepStandard))
        {
            list.Add(Piece("piece_brazierfloor01", pu, -BridgeLayout.DeckHalfWidth, deckH + 4.20f, 0f, RoleFlair, h));
            list.Add(Piece("piece_brazierfloor01", pu, BridgeLayout.DeckHalfWidth, deckH + 4.20f, 0f, RoleFlair, h));
        }
    }
}
