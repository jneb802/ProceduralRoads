// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Black_Forest_*).
// High-Arch Sailable Hero Bridge adapted for ProceduralRoads ParametricBridgeKits with full 3D Ships.RiverShip.Bands clearance.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Black Forest High-Arch Sailable Hero Bridge (<c>nordic_blackforest_high_arch</c>, <c>64..120 m</c>).
/// Stepped stone-crib &amp; core-wood log arch with flanking stone-and-thatch gatehouses outside the 3D ship lane,
/// continuous elevated crown deck at <c>&gt;= WaterLevel + 13.5 m</c>, <c>stone_stair</c> climb with core-wood
/// <c>wood_log_26</c> cheek-rails, springing <c>stone_arch</c> pier ribs, <c>wood_dragon1</c> gables, and
/// <c>piece_groundtorch</c> lamps.
/// </summary>
internal static class NordicBlackForestHighArch
{
    public const string KitId = "nordic_blackforest_high_arch";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, HighArchMinSpan, HighArchMaxSpan, 0f, HighArchMaxPierHeight, HighArchWeight, Solve, isHighArch: true, fitFilter: Fits);

    public static bool Fits(in BridgeKitContext ctx) => FitsHighArchKit(ctx);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        s_shape.Solve(ctx, groundAtUV);

    private static readonly Shape s_shape = new();

    private sealed class Shape : HighArchKit
    {
        protected override int Tag => 1100;
        protected override string StepPrefab => "stone_stair";
        protected override float BankRailV => 1.8f;
        protected override float SplitFlankTopOverDeck => 7.5f;
        protected override float SplitFlankHalfU => 1.25f;

        protected override void Pier(List<BridgePieceSpec> list, float pu, float surfY, float capU, bool onRamp,
            Func<float, float, float> groundAtUV, float deckH, float hPier) =>
            AddBlackForestPier(list, pu, surfY, capU, groundAtUV, deckH, hPier);

        protected override void Springs(List<BridgePieceSpec> list, in HighArchPlan plan, int pierIndex, float pu, float surfY, float hPier)
        {
            if (plan.CanSpringPlusU(pierIndex, 5.5f))
            {
                list.Add(Piece("stone_arch", pu + 0.8f, -1.5f, surfY - 1.0f, 90f, RoleBeam, hPier));
                list.Add(Piece("stone_arch", pu + 0.8f, 1.5f, surfY - 1.0f, 90f, RoleBeam, hPier));
            }
            if (plan.CanSpringMinusU(pierIndex, 5.5f))
            {
                list.Add(Piece("stone_arch", pu - 0.8f, -1.5f, surfY - 1.0f, -90f, RoleBeam, hPier));
                list.Add(Piece("stone_arch", pu - 0.8f, 1.5f, surfY - 1.0f, -90f, RoleBeam, hPier));
            }
        }

        protected override void Tower(List<BridgePieceSpec> list, in CrossingParams p, float pu, float y, int pierIndex) =>
            AddBlackForestGatehouse(list, pu, y, p);

        protected override void Gate(List<BridgePieceSpec> list, in CrossingParams p, float pu, float deckH, int pierIndex) =>
            AddBlackForestEntryPortal(list, pu, deckH, p);

        protected override void BankRail(List<BridgePieceSpec> list, float pu, float deckH, float hPier)
        {
            list.Add(Piece("wood_pole_log", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleRailingPost, hPier));
            list.Add(Piece("wood_pole_log", pu, BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleRailingPost, hPier));
        }

        protected override void Bay(List<BridgePieceSpec> list, in CrossingParams p, float u, float y, float h, bool crown) =>
            AddBlackForestDeckBay(list, u, y, p, h, includeTransverse: crown, checkSideRail: !crown);

        protected override void Spine(List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, float h, int k) =>
            AddHighArchWoodIronStepSpine(list, uStep, stepY, isNear, h, outerV: 1.5f);

        protected override void RampRail(List<BridgePieceSpec> list, in CrossingParams p, float uStep, float stepY, bool isNear, int k, float h, int tag) =>
            AddBlackForestRampRail(list, uStep, stepY, isNear, p, h, tag);

        protected override void CrownEnd(List<BridgePieceSpec> list, float cu, float topY, float h)
        {
            list.Add(Piece("stone_wall_1x1", cu, -BridgeLayout.DeckHalfWidth, topY + 0.5f, 0f, RoleParapetSupport, h));
            list.Add(Piece("stone_wall_1x1", cu, BridgeLayout.DeckHalfWidth, topY + 0.5f, 0f, RoleParapetSupport, h));
            list.Add(Piece("wood_pole_log", cu, -BridgeLayout.DeckHalfWidth, topY + 2.0f, 0f, RoleRailingPost, h));
            list.Add(Piece("wood_pole_log", cu, BridgeLayout.DeckHalfWidth, topY + 2.0f, 0f, RoleRailingPost, h));
            list.Add(Piece("piece_groundtorch_wood", cu, -BridgeLayout.DeckHalfWidth, topY + 3.05f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_wood", cu, BridgeLayout.DeckHalfWidth, topY + 3.05f, 0f, RoleFlair, h));
        }
    }

    private static void AddBlackForestPier(
        List<BridgePieceSpec> list, float pu, float surfY, float capU,
        Func<float, float, float> groundAtUV, float fallbackDeckH, float hPier)
    {
        float gL = SampleMinGround(groundAtUV, pu, -1.5f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float gC = SampleMinGround(groundAtUV, pu, 0.0f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float gR = SampleMinGround(groundAtUV, pu, 1.5f, 1.0f, 1.0f, fallbackDeckH - 6f);

        AddWoodIronPoleStack(list, pu, -1.5f, surfY - 1.15f, gL, hPier);
        AddWoodIronPoleStack(list, pu, 0.0f, surfY - 1.15f, gC, hPier);
        AddWoodIronPoleStack(list, pu, 1.5f, surfY - 1.15f, gR, hPier);

        AddStonePillarStack(list, pu, -1.5f, surfY - 1.5f, gL, hPier);
        AddStonePillarStack(list, pu, 1.5f, surfY - 1.5f, gR, hPier);

        list.Add(Piece("woodiron_beam", capU, -1.0f, surfY - 0.20f, 0f, RoleBeam, hPier));
        list.Add(Piece("woodiron_beam", capU, 1.0f, surfY - 0.20f, 0f, RoleBeam, hPier));
        list.Add(Piece("wood_wall_log_4x0.5", capU, 0.0f, surfY - 0.30f, 0f, RoleBeam, hPier));
    }

    private static void AddBlackForestDeckBay(
        List<BridgePieceSpec> list, float u, float y, in CrossingParams p, float hDeck,
        bool includeTransverse, bool checkSideRail)
    {
        AddHighArchDeckStringers(list, u, y - 0.15f, "woodiron_beam", hDeck, 1.5f, includeTransverse);
        list.Add(Piece("wood_floor", u, -1.0f, y, 0f, RoleDeck, hDeck));
        list.Add(Piece("wood_floor", u, 1.0f, y, 0f, RoleDeck, hDeck));

        if (!checkSideRail || !p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -1.8f, 1112, 0.80f))
            {
                list.Add(Piece("wood_wall_log", u, -BridgeLayout.DeckHalfWidth, y + 0.55f, 90f, RoleParapet, hDeck));
                list.Add(Piece("wood_wall_log", u, -BridgeLayout.DeckHalfWidth, y + 1.15f, 90f, RoleParapet, hDeck));
            }
            if (SurvivesWeathered(p, u, 1.8f, 1113, 0.80f))
            {
                list.Add(Piece("wood_wall_log", u, BridgeLayout.DeckHalfWidth, y + 0.55f, 90f, RoleParapet, hDeck));
                list.Add(Piece("wood_wall_log", u, BridgeLayout.DeckHalfWidth, y + 1.15f, 90f, RoleParapet, hDeck));
            }
        }
    }

    private static void AddBlackForestRampRail(
        List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, in CrossingParams p, float h, int tagBase)
    {
        float yaw = isNear ? -90f : 90f;
        float postU = isNear ? uStep - 1f : uStep + 1f;
        if (SurvivesWeathered(p, uStep, -1.8f, tagBase, 0.82f))
        {
            list.Add(Piece("wood_log_26", uStep, -BridgeLayout.DeckHalfWidth, stepY + 0.10f, yaw, RoleParapet, h));
            list.Add(Piece("wood_log_26", uStep, -BridgeLayout.DeckHalfWidth, stepY + 1.00f, yaw, RoleParapet, h));
            list.Add(Piece("wood_pole_log", postU, -BridgeLayout.DeckHalfWidth, stepY + 0.90f, 0f, RoleRailingPost, h));
        }
        if (SurvivesWeathered(p, uStep, 1.8f, tagBase + 1, 0.82f))
        {
            list.Add(Piece("wood_log_26", uStep, BridgeLayout.DeckHalfWidth, stepY + 0.10f, yaw, RoleParapet, h));
            list.Add(Piece("wood_log_26", uStep, BridgeLayout.DeckHalfWidth, stepY + 1.00f, yaw, RoleParapet, h));
            list.Add(Piece("wood_pole_log", postU, BridgeLayout.DeckHalfWidth, stepY + 0.90f, 0f, RoleRailingPost, h));
        }
    }

    private static void AddBlackForestGatehouse(List<BridgePieceSpec> list, float pu, float surfY, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, surfY + 3f, 1141);
        list.Add(Piece("woodiron_pole", pu, -BridgeLayout.DeckHalfWidth, surfY + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("woodiron_pole", pu, BridgeLayout.DeckHalfWidth, surfY + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("woodiron_pole", pu, -BridgeLayout.DeckHalfWidth, surfY + 3.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("woodiron_pole", pu, BridgeLayout.DeckHalfWidth, surfY + 3.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("stone_pillar", pu, -BridgeLayout.DeckHalfWidth, surfY + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("stone_pillar", pu, BridgeLayout.DeckHalfWidth, surfY + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("wood_pole_log_4", pu, -BridgeLayout.DeckHalfWidth, surfY + 2.5f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log_4", pu, BridgeLayout.DeckHalfWidth, surfY + 2.5f, 0f, RoleRailingPost, h));

        float lintelY = surfY + 4.25f;
        list.Add(Piece("woodiron_beam", pu, -1.0f, lintelY - 0.15f, 0f, RoleParapet, h));
        list.Add(Piece("woodiron_beam", pu, 1.0f, lintelY - 0.15f, 0f, RoleParapet, h));
        list.Add(Piece("wood_wall_log_4x0.5", pu, 0.0f, lintelY, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 1142, WeatheredKeepStandard))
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
            list.Add(Piece("piece_groundtorch_wood", pu, -BridgeLayout.DeckHalfWidth, surfY + 2.2f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_wood", pu, BridgeLayout.DeckHalfWidth, surfY + 2.2f, 0f, RoleFlair, h));
        }
    }

    private static void AddBlackForestEntryPortal(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 2f, 1151);
        list.Add(Piece("stone_pillar", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("stone_pillar", pu, BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("wood_pole_log_4", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.5f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log_4", pu, BridgeLayout.DeckHalfWidth, deckH + 2.5f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_wall_log_4x0.5", pu, 0.0f, deckH + 4.2f, 0f, RoleParapet, h));
        if (SurvivesWeathered(p, pu, 0f, 1152, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_log_45", pu, -1.1f, deckH + 3.35f, 0f, RoleParapet, h));
            list.Add(Piece("wood_log_45", pu, 1.1f, deckH + 3.35f, 180f, RoleParapet, h));
            list.Add(Piece("piece_groundtorch_wood", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.2f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_wood", pu, BridgeLayout.DeckHalfWidth, deckH + 2.2f, 0f, RoleFlair, h));
        }
    }
}
