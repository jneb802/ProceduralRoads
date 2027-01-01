// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Meadows_*).
// High-Arch Sailable Hero Bridge adapted for ProceduralRoads ParametricBridgeKits with full 3D Ships.RiverShip.Bands clearance.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Meadows High-Arch Sailable Hero Bridge (<c>nordic_meadows_high_arch</c>, <c>64..120 m</c>, Ring 4 distance-gated
/// <c>&gt;= 3000 m</c> from world center — 1,000 m past Valheim's 2,000 m Swamp ring so inner Meadows never gets Iron).
/// Preserves the authentic original core-wood &amp; timber truss boat arch (<c>wood_pole_log_4</c>, <c>wood_pole_log</c>,
/// <c>wood_wall_log_4x0.5</c>, <c>wood_wall_log</c>, <c>wood_log_45</c>, <c>wood_beam_26</c>, <c>wood_pole</c>,
/// <c>wood_floor</c>, <c>wood_stair</c>, <c>wood_roof_45</c>/<c>wood_roof_top_45</c>, <c>wood_dragon1</c>,
/// <c>piece_groundtorch_wood</c>) backed by hidden <c>woodiron_beam</c>/<c>woodiron_pole</c> spines clearing all 4
/// <c>Ships.RiverShip.Bands</c> with zero open gap.
/// </summary>
internal static class NordicMeadowsHighArch
{
    public const string KitId = "nordic_meadows_high_arch";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, HighArchMinSpan, HighArchMaxSpan, 0f, HighArchMaxPierHeight, HighArchWeight, Solve, isHighArch: true, fitFilter: Fits);

    public static bool Fits(in BridgeKitContext ctx) => FitsHighArchKit(ctx);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        s_shape.Solve(ctx, groundAtUV);

    private static readonly Shape s_shape = new();

    private sealed class Shape : HighArchKit
    {
        protected override int Tag => 1000;
        protected override string StepPrefab => "wood_stair";
        protected override float BankRailV => 2.0f;
        protected override float SplitFlankTopOverDeck => 7.5f;
        protected override float SplitFlankHalfU => 1.25f;

        protected override void Pier(List<BridgePieceSpec> list, float pu, float surfY, float capU, bool onRamp,
            Func<float, float, float> groundAtUV, float deckH, float hPier) =>
            AddMeadowsPier(list, pu, surfY, capU, groundAtUV, deckH, hPier);

        protected override void Tower(List<BridgePieceSpec> list, in CrossingParams p, float pu, float y, int pierIndex) =>
            AddMeadowsWatchtower(list, pu, y, p);

        protected override void Gate(List<BridgePieceSpec> list, in CrossingParams p, float pu, float deckH, int pierIndex) =>
            AddMeadowsEntryPortal(list, pu, deckH, p);

        protected override void BankRail(List<BridgePieceSpec> list, float pu, float deckH, float hPier)
        {
            list.Add(Piece("wood_pole_log", pu, -2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
            list.Add(Piece("wood_pole_log", pu, 2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
        }

        protected override void Bay(List<BridgePieceSpec> list, in CrossingParams p, float u, float y, float h, bool crown) =>
            AddMeadowsDeckBay(list, u, y, p, h, includeTransverse: crown, checkSideRail: !crown);

        protected override void Spine(List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, float h, int k) =>
            AddHighArchWoodIronStepSpine(list, uStep, stepY, isNear, h);

        protected override void RampRail(List<BridgePieceSpec> list, in CrossingParams p, float uStep, float stepY, bool isNear, int k, float h, int tag) =>
            AddMeadowsRampRail(list, uStep, stepY, isNear, p, h, tag);

        protected override void CrownEnd(List<BridgePieceSpec> list, float cu, float topY, float h)
        {
            list.Add(Piece("wood_pole_log", cu, -2.0f, topY + 1.0f, 0f, RoleRailingPost, h));
            list.Add(Piece("wood_pole_log", cu, 2.0f, topY + 1.0f, 0f, RoleRailingPost, h));
            list.Add(Piece("piece_groundtorch_wood", cu, -2.0f, topY + 2.05f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_wood", cu, 2.0f, topY + 2.05f, 0f, RoleFlair, h));
        }
    }

    private static void AddMeadowsPier(
        List<BridgePieceSpec> list, float pu, float surfY, float capU,
        Func<float, float, float> groundAtUV, float fallbackDeckH, float hPier)
    {
        float gL = SampleMinGround(groundAtUV, pu, -1.6f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float gC = SampleMinGround(groundAtUV, pu, 0.0f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float gR = SampleMinGround(groundAtUV, pu, 1.6f, 1.0f, 1.0f, fallbackDeckH - 6f);

        AddWoodIronPoleStack(list, pu, -1.6f, surfY - 1.15f, gL, hPier);
        AddWoodIronPoleStack(list, pu, 0.0f, surfY - 1.15f, gC, hPier);
        AddWoodIronPoleStack(list, pu, 1.6f, surfY - 1.15f, gR, hPier);

        AddCoreWoodPoleStack(list, pu, -1.8f, surfY, gL, hPier);
        AddCoreWoodPoleStack(list, pu, 1.8f, surfY, gR, hPier);

        list.Add(Piece("woodiron_beam", capU, -1.0f, surfY - 0.20f, 0f, RoleBeam, hPier));
        list.Add(Piece("woodiron_beam", capU, 1.0f, surfY - 0.20f, 0f, RoleBeam, hPier));
        list.Add(Piece("wood_wall_log_4x0.5", capU, 0.0f, surfY - 0.30f, 0f, RoleBeam, hPier));

        float minG = Math.Min(gL, gR);
        if (surfY - minG >= 4.5f)
        {
            list.Add(Piece("wood_wall_log_4x0.5", pu, 0.0f, surfY - 2.25f, 0f, RoleBeam, hPier));
            list.Add(Piece("wood_log_45", pu, -0.95f, surfY - 1.25f, 0f, RoleBeam, hPier));
            list.Add(Piece("wood_log_45", pu, 0.95f, surfY - 1.25f, 180f, RoleBeam, hPier));
        }
    }

    private static void AddMeadowsDeckBay(
        List<BridgePieceSpec> list, float u, float y, in CrossingParams p, float hDeck,
        bool includeTransverse, bool checkSideRail)
    {
        AddHighArchDeckStringers(list, u, y - 0.15f, "woodiron_beam", hDeck, 1.6f, includeTransverse);
        list.Add(Piece("wood_floor", u, -1.0f, y, 0f, RoleDeck, hDeck));
        list.Add(Piece("wood_floor", u, 1.0f, y, 0f, RoleDeck, hDeck));

        if (!checkSideRail || !p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -2.0f, 1012, 0.80f))
            {
                list.Add(Piece("wood_wall_log", u, -2.0f, y + 0.55f, 90f, RoleParapet, hDeck));
                list.Add(Piece("wood_wall_log", u, -2.0f, y + 1.10f, 90f, RoleParapet, hDeck));
            }
            if (SurvivesWeathered(p, u, 2.0f, 1013, 0.80f))
            {
                list.Add(Piece("wood_wall_log", u, 2.0f, y + 0.55f, 90f, RoleParapet, hDeck));
                list.Add(Piece("wood_wall_log", u, 2.0f, y + 1.10f, 90f, RoleParapet, hDeck));
            }
        }
    }

    private static void AddMeadowsRampRail(
        List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, in CrossingParams p, float h, int tagBase)
    {
        float yaw = isNear ? -90f : 90f;
        float postU = isNear ? uStep - 1f : uStep + 1f;
        if (SurvivesWeathered(p, uStep, -2.0f, tagBase, 0.82f))
        {
            list.Add(Piece("wood_beam_26", uStep, -2.0f, stepY + 0.05f, yaw, RoleParapet, h));
            list.Add(Piece("wood_beam_26", uStep, -2.0f, stepY + 1.00f, yaw, RoleParapet, h));
            list.Add(Piece("wood_pole", postU, -2.0f, stepY + 0.50f, 0f, RoleRailingPost, h));
        }
        if (SurvivesWeathered(p, uStep, 2.0f, tagBase + 1, 0.82f))
        {
            list.Add(Piece("wood_beam_26", uStep, 2.0f, stepY + 0.05f, yaw, RoleParapet, h));
            list.Add(Piece("wood_beam_26", uStep, 2.0f, stepY + 1.00f, yaw, RoleParapet, h));
            list.Add(Piece("wood_pole", postU, 2.0f, stepY + 0.50f, 0f, RoleRailingPost, h));
        }
    }

    private static void AddMeadowsWatchtower(List<BridgePieceSpec> list, float pu, float surfY, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, surfY + 3f, 1041);
        list.Add(Piece("woodiron_pole", pu, -BridgeLayout.DeckHalfWidth, surfY + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("woodiron_pole", pu, BridgeLayout.DeckHalfWidth, surfY + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("woodiron_pole", pu, -BridgeLayout.DeckHalfWidth, surfY + 3.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("woodiron_pole", pu, BridgeLayout.DeckHalfWidth, surfY + 3.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log_4", pu, -2.0f, surfY + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log_4", pu, 2.0f, surfY + 2.0f, 0f, RoleRailingPost, h));

        float lintelY = surfY + 4.0f;
        list.Add(Piece("woodiron_beam", pu, -1.0f, lintelY, 0f, RoleParapet, h));
        list.Add(Piece("woodiron_beam", pu, 1.0f, lintelY, 0f, RoleParapet, h));
        list.Add(Piece("wood_wall_log_4x0.5", pu, 0.0f, lintelY + 0.15f, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 1042, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_log_45", pu, -1.1f, lintelY - 0.86f, 0f, RoleParapet, h));
            list.Add(Piece("wood_log_45", pu, 1.1f, lintelY - 0.86f, 180f, RoleParapet, h));
            list.Add(Piece("wood_log_45", pu, -1.0f, lintelY + 1.35f, 0f, RoleParapet, h));
            list.Add(Piece("wood_log_45", pu, 1.0f, lintelY + 1.35f, 180f, RoleParapet, h));
            list.Add(Piece("wood_roof_45", pu, -2.0f, lintelY + 0.35f, -90f, RoleFlair, h));
            list.Add(Piece("wood_roof_45", pu, 2.0f, lintelY + 0.35f, 90f, RoleFlair, h));
            list.Add(Piece("wood_roof_top_45", pu, 0.0f, lintelY + 1.35f, 90f, RoleFlair, h));
            list.Add(Piece("wood_dragon1", pu, -1.85f, lintelY + 0.40f, -90f, RoleFlair, h));
            list.Add(Piece("wood_dragon1", pu, 1.85f, lintelY + 0.40f, 90f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_wood", pu, -2.0f, surfY + 2.1f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_wood", pu, 2.0f, surfY + 2.1f, 0f, RoleFlair, h));
        }
    }

    private static void AddMeadowsEntryPortal(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 2f, 1051);
        list.Add(Piece("wood_pole_log_4", pu, -2.0f, deckH + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log_4", pu, 2.0f, deckH + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_wall_log_4x0.5", pu, 0.0f, deckH + 3.9f, 0f, RoleParapet, h));
        if (SurvivesWeathered(p, pu, 0f, 1052, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_log_45", pu, -1.0f, deckH + 3.1f, 0f, RoleParapet, h));
            list.Add(Piece("wood_log_45", pu, 1.0f, deckH + 3.1f, 180f, RoleParapet, h));
            list.Add(Piece("piece_groundtorch_wood", pu, -2.0f, deckH + 2.1f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_wood", pu, 2.0f, deckH + 2.1f, 0f, RoleFlair, h));
        }
    }
}
