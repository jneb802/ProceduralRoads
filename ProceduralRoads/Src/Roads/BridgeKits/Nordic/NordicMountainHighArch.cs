// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Mountain_*).
// High-Arch Sailable Hero Bridge adapted for ProceduralRoads ParametricBridgeKits with full 3D Ships.RiverShip.Bands clearance.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Mountain High-Arch Sailable Hero Bridge (<c>nordic_mountain_high_arch</c>, <c>64..120 m</c>).
/// Monumental <c>stone_wall_4x2</c> / <c>stone_pillar</c> / <c>stone_arch</c> mountain arch with steep
/// <c>wood_roof_67</c> Alpine gatehouse towers, continuous <c>stone_floor_2x2</c> elevated crown deck at
/// <c>&gt;= WaterLevel + 13.5 m</c>, <c>stone_stair</c> climb with stepped stone cheek-parapets, and warming
/// <c>piece_brazierfloor01</c> / <c>piece_groundtorch</c> beacons.
/// </summary>
internal static class NordicMountainHighArch
{
    public const string KitId = "nordic_mountain_high_arch";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, HighArchMinSpan, HighArchMaxSpan, 0f, HighArchMaxPierHeight, HighArchWeight, Solve, isHighArch: true, fitFilter: Fits);

    public static bool Fits(in BridgeKitContext ctx) => FitsHighArchKit(ctx);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        s_shape.Solve(ctx, groundAtUV);

    private static readonly Shape s_shape = new();

    private sealed class Shape : HighArchKit
    {
        protected override int Tag => 1300;
        protected override string StepPrefab => "stone_stair";
        protected override float BankRailV => 1.75f;
        protected override float SplitFlankTopOverDeck => 10.8f;
        protected override float SplitFlankHalfU => 1.25f;

        protected override void Pier(List<BridgePieceSpec> list, float pu, float surfY, float capU, bool onRamp,
            Func<float, float, float> groundAtUV, float deckH, float hPier) =>
            AddMountainPier(list, pu, surfY, capU, onRamp, groundAtUV, deckH, hPier);

        protected override void Springs(List<BridgePieceSpec> list, in HighArchPlan plan, int pierIndex, float pu, float surfY, float hPier)
        {
            if (plan.CanSpringPlusU(pierIndex, 5.5f))
            {
                list.Add(Piece("woodiron_beam", pu + 1.0f, -1.5f, surfY - 2.0f, 90f, RoleBeam, hPier));
                list.Add(Piece("woodiron_beam", pu + 1.0f, 1.5f, surfY - 2.0f, 90f, RoleBeam, hPier));
                list.Add(Piece("stone_arch", pu + 1.0f, -1.5f, surfY - 1.5f, 90f, RoleBeam, hPier));
                list.Add(Piece("stone_arch", pu + 1.0f, 1.5f, surfY - 1.5f, 90f, RoleBeam, hPier));
            }
            if (plan.CanSpringMinusU(pierIndex, 5.5f))
            {
                list.Add(Piece("woodiron_beam", pu - 1.0f, -1.5f, surfY - 2.0f, 90f, RoleBeam, hPier));
                list.Add(Piece("woodiron_beam", pu - 1.0f, 1.5f, surfY - 2.0f, 90f, RoleBeam, hPier));
                list.Add(Piece("stone_arch", pu - 1.0f, -1.5f, surfY - 1.5f, -90f, RoleBeam, hPier));
                list.Add(Piece("stone_arch", pu - 1.0f, 1.5f, surfY - 1.5f, -90f, RoleBeam, hPier));
            }
        }

        protected override void Tower(List<BridgePieceSpec> list, in CrossingParams p, float pu, float y, int pierIndex) =>
            AddAlpineGatehouseTower(list, pu, y, p);

        protected override void Gate(List<BridgePieceSpec> list, in CrossingParams p, float pu, float deckH, int pierIndex) =>
            AddAlpineEntryBastion(list, pu, deckH, p);

        protected override void BankRail(List<BridgePieceSpec> list, float pu, float deckH, float hPier)
        {
            list.Add(Piece("stone_wall_1x1", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapet, hPier));
            list.Add(Piece("stone_wall_1x1", pu, BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapet, hPier));
        }

        protected override void Bay(List<BridgePieceSpec> list, in CrossingParams p, float u, float y, float h, bool crown) =>
            AddMountainDeckBay(list, u, y, p, h, includeTransverse: crown, checkSideRail: !crown);

        protected override void Spine(List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, float h, int k) =>
            AddHighArchWoodIronStepSpine(list, uStep, stepY, isNear, h, outerV: 1.75f, tieEntryBase: k == 0);

        protected override void RampRail(List<BridgePieceSpec> list, in CrossingParams p, float uStep, float stepY, bool isNear, int k, float h, int tag) =>
            AddMountainRampParapet(list, uStep, stepY, isNear, p, h, tag);

        protected override void AfterCrown(List<BridgePieceSpec> list, in CrossingParams p, in HighArchPlan plan, Func<float, float, float> groundAtUV) =>
            LaySubPiers(list, p, plan, keepOutHalf: 0.25f, Tag + 38, groundAtUV, WoodIronSubPier);

        protected override void CrownEnd(List<BridgePieceSpec> list, float cu, float topY, float h)
        {
            BankRail(list, cu, topY, h);
            list.Add(Piece("piece_brazierfloor01", cu, -BridgeLayout.DeckHalfWidth, topY + 3.20f, 0f, RoleFlair, h));
            list.Add(Piece("piece_brazierfloor01", cu, BridgeLayout.DeckHalfWidth, topY + 3.20f, 0f, RoleFlair, h));
        }
    }

    private static void AddMountainPier(
        List<BridgePieceSpec> list, float pu, float surfY, float capU, bool onRamp,
        Func<float, float, float> groundAtUV, float fallbackDeckH, float hPier)
    {
        float gL = SampleMinGround(groundAtUV, pu, -1.5f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float gC = SampleMinGround(groundAtUV, pu, 0.0f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float gR = SampleMinGround(groundAtUV, pu, 1.5f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float minG = Math.Min(gC, Math.Min(gL, gR));

        float capY = onRamp ? surfY - 0.20f : surfY - 1.0f;
        float topPoleY = onRamp ? surfY - 1.15f : surfY - 2.0f;

        AddWoodIronPoleStack(list, pu, -1.5f, topPoleY, gL, hPier);
        AddWoodIronPoleStack(list, pu, 0.0f, topPoleY, gC, hPier);
        AddWoodIronPoleStack(list, pu, 1.5f, topPoleY, gR, hPier);

        list.Add(Piece("woodiron_beam", capU, -1.0f, capY, 0f, RoleBeam, hPier));
        list.Add(Piece("woodiron_beam", capU, 1.0f, capY, 0f, RoleBeam, hPier));

        for (float y = surfY - 2.0f; y >= minG - 1.5f; y -= 2f)
            list.Add(Piece("stone_wall_4x2", pu, 0.0f, y, 0f, RolePost, hPier));
    }

    private static void AddMountainDeckBay(
        List<BridgePieceSpec> list, float u, float y, in CrossingParams p, float hDeck,
        bool includeTransverse, bool checkSideRail)
    {
        AddHighArchDeckStringers(list, u, y - 1.0f, "woodiron_beam", hDeck, 1.75f, includeTransverse);
        list.Add(Piece("woodiron_beam", u, -1.75f, y - 0.15f, 90f, RoleBeam, hDeck));
        list.Add(Piece("woodiron_beam", u, 1.75f, y - 0.15f, 90f, RoleBeam, hDeck));
        list.Add(Piece("stone_floor_2x2", u, -1.0f, y - 0.5f, 0f, RoleDeck, hDeck));
        list.Add(Piece("stone_floor_2x2", u, 1.0f, y - 0.5f, 0f, RoleDeck, hDeck));

        if (!checkSideRail || !p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -1.75f, 1312, 0.82f))
                list.Add(Piece("stone_wall_2x1", u, -BridgeLayout.DeckHalfWidth, y + 0.5f, 90f, RoleParapet, hDeck));
            if (SurvivesWeathered(p, u, 1.75f, 1313, 0.82f))
                list.Add(Piece("stone_wall_2x1", u, BridgeLayout.DeckHalfWidth, y + 0.5f, 90f, RoleParapet, hDeck));
        }
    }

    private static void AddMountainRampParapet(
        List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, in CrossingParams p, float h, int tagBase)
    {
        float yaw = isNear ? -90f : 90f;
        float railY = stepY + 1.0f - 0.15f;
        if (SurvivesWeathered(p, uStep, -1.75f, tagBase, 0.82f))
        {
            list.Add(Piece("stone_wall_1x1", uStep, -BridgeLayout.DeckHalfWidth, stepY + 0.5f, 0f, RoleParapet, h));
            list.Add(Piece("wood_beam_26", uStep, -1.75f, railY, yaw, RoleParapet, h));
        }
        if (SurvivesWeathered(p, uStep, 1.75f, tagBase + 1, 0.82f))
        {
            list.Add(Piece("stone_wall_1x1", uStep, BridgeLayout.DeckHalfWidth, stepY + 0.5f, 0f, RoleParapet, h));
            list.Add(Piece("wood_beam_26", uStep, 1.75f, railY, yaw, RoleParapet, h));
        }
    }

    private static void AddAlpineGatehouseTower(List<BridgePieceSpec> list, float pu, float surfY, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, surfY + 3f, 1341);
        for (float y = surfY; y <= surfY + 4.1f; y += 2f)
        {
            list.Add(Piece("woodiron_pole", pu, -1.75f, y, 0f, RoleParapetSupport, h));
            list.Add(Piece("woodiron_pole", pu, 1.75f, y, 0f, RoleParapetSupport, h));
        }

        list.Add(Piece("stone_pillar", pu, -BridgeLayout.DeckHalfWidth, surfY + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("stone_pillar", pu, BridgeLayout.DeckHalfWidth, surfY + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("stone_pillar", pu, -BridgeLayout.DeckHalfWidth, surfY + 3.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("stone_pillar", pu, BridgeLayout.DeckHalfWidth, surfY + 3.0f, 0f, RoleParapetSupport, h));

        list.Add(Piece("woodiron_beam", pu, -1.0f, surfY + 4.0f, 0f, RoleParapet, h));
        list.Add(Piece("woodiron_beam", pu, 1.0f, surfY + 4.0f, 0f, RoleParapet, h));
        list.Add(Piece("stone_wall_2x1", pu, -1.0f, surfY + 4.5f, 0f, RoleParapet, h));
        list.Add(Piece("stone_wall_2x1", pu, 1.0f, surfY + 4.5f, 0f, RoleParapet, h));
        list.Add(Piece("wood_wall_log_4x0.5", pu, 0.0f, surfY + 5.15f, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 1342, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_roof_67", pu, -2.0f, surfY + 5.20f, -90f, RoleFlair, h));
            list.Add(Piece("wood_roof_67", pu, 2.0f, surfY + 5.20f, 90f, RoleFlair, h));
            list.Add(Piece("wood_roof_top_67", pu, 0.0f, surfY + 8.20f, 90f, RoleFlair, h));
            list.Add(Piece("crystal_wall_1x1", pu, -BridgeLayout.DeckHalfWidth, surfY + 2.5f, 0f, RoleFlair, h));
            list.Add(Piece("crystal_wall_1x1", pu, BridgeLayout.DeckHalfWidth, surfY + 2.5f, 0f, RoleFlair, h));
            list.Add(Piece("wood_dragon1", pu, -1.85f, surfY + 5.25f, -90f, RoleFlair, h));
            list.Add(Piece("wood_dragon1", pu, 1.85f, surfY + 5.25f, 90f, RoleFlair, h));
            list.Add(Piece("piece_brazierfloor01", pu, -BridgeLayout.DeckHalfWidth, surfY + 6.20f, 0f, RoleFlair, h));
            list.Add(Piece("piece_brazierfloor01", pu, BridgeLayout.DeckHalfWidth, surfY + 6.20f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch", pu, -BridgeLayout.DeckHalfWidth, surfY + 2.2f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch", pu, BridgeLayout.DeckHalfWidth, surfY + 2.2f, 0f, RoleFlair, h));
        }
    }

    private static void AddAlpineEntryBastion(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 2f, 1351);
        list.Add(Piece("stone_pillar", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("stone_pillar", pu, BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("stone_wall_1x1", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.5f, 0f, RoleParapet, h));
        list.Add(Piece("stone_wall_1x1", pu, BridgeLayout.DeckHalfWidth, deckH + 2.5f, 0f, RoleParapet, h));
        if (SurvivesWeathered(p, pu, 0f, 1352, WeatheredKeepStandard))
        {
            list.Add(Piece("piece_brazierfloor01", pu, -BridgeLayout.DeckHalfWidth, deckH + 4.20f, 0f, RoleFlair, h));
            list.Add(Piece("piece_brazierfloor01", pu, BridgeLayout.DeckHalfWidth, deckH + 4.20f, 0f, RoleFlair, h));
        }
    }
}
