// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Swamp_*).
// High-Arch Sailable Hero Bridge adapted for ProceduralRoads ParametricBridgeKits with full 3D Ships.RiverShip.Bands clearance.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Swamp High-Arch Sailable Hero Bridge (<c>nordic_swamp_high_arch</c>, <c>64..120 m</c>).
/// Twin iron-caged Boat Towers (<c>woodiron_pole</c>, <c>iron_wall_1x1</c>, <c>iron_floor_1x1_v2</c>, peaked
/// <c>wood_roof_45</c>/<c>wood_roof_top_45</c>) framing the elevated iron-trussed core-wood arch deck at
/// <c>&gt;= WaterLevel + 13.5 m</c> with <c>woodiron_beam_26</c> ramp cheek-trusses and glowing
/// <c>piece_groundtorch_green</c> beacons.
/// </summary>
internal static class NordicSwampHighArch
{
    public const string KitId = "nordic_swamp_high_arch";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, HighArchMinSpan, HighArchMaxSpan, 0f, HighArchMaxPierHeight, HighArchWeight, Solve, isHighArch: true, fitFilter: Fits);

    public static bool Fits(in BridgeKitContext ctx) => FitsHighArchKit(ctx);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        s_shape.Solve(ctx, groundAtUV);

    private static readonly Shape s_shape = new();

    private sealed class Shape : HighArchKit
    {
        protected override int Tag => 1200;
        protected override string StepPrefab => "wood_stair";
        protected override float BankRailV => 2.0f;
        protected override float SplitFlankTopOverDeck => 9.8f;
        protected override float SplitFlankHalfU => 1.25f;

        protected override void Pier(List<BridgePieceSpec> list, float pu, float surfY, float capU, bool onRamp,
            Func<float, float, float> groundAtUV, float deckH, float hPier) =>
            AddSwampPier(list, pu, surfY, capU, groundAtUV, deckH, hPier);

        protected override void Tower(List<BridgePieceSpec> list, in CrossingParams p, float pu, float y, int pierIndex) =>
            AddSwampBoatTower(list, pu, y, p);

        protected override void Gate(List<BridgePieceSpec> list, in CrossingParams p, float pu, float deckH, int pierIndex) =>
            AddSwampEntryGate(list, pu, deckH, p);

        protected override void BankRail(List<BridgePieceSpec> list, float pu, float deckH, float hPier)
        {
            list.Add(Piece("wood_pole_log", pu, -2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
            list.Add(Piece("wood_pole_log", pu, 2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
        }

        protected override void Bay(List<BridgePieceSpec> list, in CrossingParams p, float u, float y, float h, bool crown) =>
            AddSwampDeckBay(list, u, y, p, h, includeTransverse: crown, checkSideRail: !crown);

        protected override void CrownBay(List<BridgePieceSpec> list, in CrossingParams p, float u, float topY, float h, int bayIndex)
        {
            Bay(list, p, u, topY, h, crown: true);
            if (SurvivesWeathered(p, u, 2.0f, Tag + 34, 0.80f))
            {
                list.Add(Piece("iron_wall_1x1", u, -2.0f, topY, 90f, RoleParapet, h));
                list.Add(Piece("iron_wall_1x1", u, 2.0f, topY, 90f, RoleParapet, h));
            }
        }

        protected override void Spine(List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, float h, int k) =>
            AddHighArchWoodIronStepSpine(list, uStep, stepY, isNear, h, outerV: 1.8f);

        protected override void RampRail(List<BridgePieceSpec> list, in CrossingParams p, float uStep, float stepY, bool isNear, int k, float h, int tag) =>
            AddSwampRampRail(list, uStep, stepY, isNear, p, h, tag);

        protected override void CrownEnd(List<BridgePieceSpec> list, float cu, float topY, float h)
        {
            BankRail(list, cu, topY, h);
            list.Add(Piece("piece_groundtorch_green", cu, -2.0f, topY + 2.1f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_green", cu, 2.0f, topY + 2.1f, 0f, RoleFlair, h));
        }
    }

    private static void AddSwampPier(
        List<BridgePieceSpec> list, float pu, float surfY, float capU,
        Func<float, float, float> groundAtUV, float fallbackDeckH, float hPier)
    {
        float gL = SampleMinGround(groundAtUV, pu, -1.8f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float gC = SampleMinGround(groundAtUV, pu, 0.0f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float gR = SampleMinGround(groundAtUV, pu, 1.8f, 1.0f, 1.0f, fallbackDeckH - 6f);

        AddWoodIronPoleStack(list, pu, -1.8f, surfY - 1.15f, gL, hPier);
        AddWoodIronPoleStack(list, pu, 0.0f, surfY - 1.15f, gC, hPier);
        AddWoodIronPoleStack(list, pu, 1.8f, surfY - 1.15f, gR, hPier);

        AddCoreWoodPoleStack(list, pu, -2.0f, surfY, gL, hPier);
        AddCoreWoodPoleStack(list, pu, 2.0f, surfY, gR, hPier);

        list.Add(Piece("woodiron_beam", capU, -1.0f, surfY - 0.20f, 0f, RoleBeam, hPier));
        list.Add(Piece("woodiron_beam", capU, 1.0f, surfY - 0.20f, 0f, RoleBeam, hPier));
        list.Add(Piece("wood_wall_log_4x0.5", capU, 0.0f, surfY - 0.30f, 0f, RoleBeam, hPier));
    }

    private static void AddSwampDeckBay(
        List<BridgePieceSpec> list, float u, float y, in CrossingParams p, float hDeck,
        bool includeTransverse, bool checkSideRail)
    {
        AddHighArchDeckStringers(list, u, y - 0.15f, "woodiron_beam", hDeck, 1.8f, includeTransverse);
        list.Add(Piece("wood_floor", u, -1.0f, y, 0f, RoleDeck, hDeck));
        list.Add(Piece("wood_floor", u, 1.0f, y, 0f, RoleDeck, hDeck));

        if (!checkSideRail || !p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -2.0f, 1212, 0.80f))
            {
                list.Add(Piece("wood_wall_log", u, -2.0f, y + 0.55f, 90f, RoleParapet, hDeck));
                list.Add(Piece("wood_wall_log", u, -2.0f, y + 1.15f, 90f, RoleParapet, hDeck));
            }
            if (SurvivesWeathered(p, u, 2.0f, 1213, 0.80f))
            {
                list.Add(Piece("wood_wall_log", u, 2.0f, y + 0.55f, 90f, RoleParapet, hDeck));
                list.Add(Piece("wood_wall_log", u, 2.0f, y + 1.15f, 90f, RoleParapet, hDeck));
            }
        }
    }

    private static void AddSwampRampRail(
        List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, in CrossingParams p, float h, int tagBase)
    {
        float yaw = isNear ? -90f : 90f;
        float postU = isNear ? uStep - 1f : uStep + 1f;
        if (SurvivesWeathered(p, uStep, -2.0f, tagBase, 0.82f))
        {
            list.Add(Piece("woodiron_beam_26", uStep, -2.0f, stepY + 0.55f, yaw, RoleParapet, h));
            list.Add(Piece("woodiron_beam_26", uStep, -2.0f, stepY + 1.35f, yaw, RoleParapet, h));
            list.Add(Piece("wood_pole_log", postU, -2.0f, stepY + 0.90f, 0f, RoleRailingPost, h));
        }
        if (SurvivesWeathered(p, uStep, 2.0f, tagBase + 1, 0.82f))
        {
            list.Add(Piece("woodiron_beam_26", uStep, 2.0f, stepY + 0.55f, yaw, RoleParapet, h));
            list.Add(Piece("woodiron_beam_26", uStep, 2.0f, stepY + 1.35f, yaw, RoleParapet, h));
            list.Add(Piece("wood_pole_log", postU, 2.0f, stepY + 0.90f, 0f, RoleRailingPost, h));
        }
    }

    private static void AddSwampBoatTower(List<BridgePieceSpec> list, float pu, float surfY, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, surfY + 4f, 1241);

        for (float y = surfY + 1.0f; y <= surfY + 5.1f; y += 2f)
        {
            list.Add(Piece("woodiron_pole", pu, -1.8f, y, 0f, RoleRailingPost, h));
            list.Add(Piece("woodiron_pole", pu, 1.8f, y, 0f, RoleRailingPost, h));
        }
        list.Add(Piece("wood_pole_log_4", pu, -2.05f, surfY + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log_4", pu, 2.05f, surfY + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log", pu, -2.05f, surfY + 5.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log", pu, 2.05f, surfY + 5.0f, 0f, RoleRailingPost, h));

        for (float y = surfY + 1.0f; y <= surfY + 5.01f; y += 1f)
        {
            list.Add(Piece("iron_wall_1x1", pu, -1.9f, y, 90f, RoleParapetSupport, h));
            list.Add(Piece("iron_wall_1x1", pu, 1.9f, y, 90f, RoleParapetSupport, h));
        }

        list.Add(Piece("woodiron_beam", pu, -1.0f, surfY + 5.85f, 0f, RoleParapet, h));
        list.Add(Piece("woodiron_beam", pu, 1.0f, surfY + 5.85f, 0f, RoleParapet, h));
        list.Add(Piece("wood_wall_log_4x0.5", pu, 0.0f, surfY + 4.0f, 0f, RoleParapet, h));

        list.Add(Piece("iron_floor_1x1_v2", pu + 0.5f, -1.5f, surfY + 6.40f, 0f, RoleParapet, h));
        list.Add(Piece("iron_floor_1x1_v2", pu + 0.5f, -0.5f, surfY + 6.40f, 0f, RoleParapet, h));
        list.Add(Piece("iron_floor_1x1_v2", pu + 0.5f, 0.5f, surfY + 6.40f, 0f, RoleParapet, h));
        list.Add(Piece("iron_floor_1x1_v2", pu + 0.5f, 1.5f, surfY + 6.40f, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 1242, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_log_45", pu, -1.0f, surfY + 6.95f, 0f, RoleParapet, h));
            list.Add(Piece("wood_log_45", pu, 1.0f, surfY + 6.95f, 180f, RoleParapet, h));
            list.Add(Piece("wood_roof_45", pu, -2.0f, surfY + 6.0f, -90f, RoleFlair, h));
            list.Add(Piece("wood_roof_45", pu, 2.0f, surfY + 6.0f, 90f, RoleFlair, h));
            list.Add(Piece("wood_roof_top_45", pu, 0.0f, surfY + 7.0f, 90f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_green", pu, -2.0f, surfY + 2.5f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_green", pu, 2.0f, surfY + 2.5f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_green", pu, -BridgeLayout.DeckHalfWidth, surfY + 6.2f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_green", pu, BridgeLayout.DeckHalfWidth, surfY + 6.2f, 0f, RoleFlair, h));
        }
    }

    private static void AddSwampEntryGate(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 2f, 1251);
        list.Add(Piece("wood_pole_log_4", pu, -2.0f, deckH + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log_4", pu, 2.0f, deckH + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_wall_log_4x0.5", pu, 0.0f, deckH + 3.9f, 0f, RoleParapet, h));
        if (SurvivesWeathered(p, pu, 0f, 1252, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_log_45", pu, -1.1f, deckH + 3.1f, 0f, RoleParapet, h));
            list.Add(Piece("wood_log_45", pu, 1.1f, deckH + 3.1f, 180f, RoleParapet, h));
            list.Add(Piece("piece_groundtorch_green", pu, -2.0f, deckH + 2.1f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_green", pu, 2.0f, deckH + 2.1f, 0f, RoleFlair, h));
        }
    }
}
