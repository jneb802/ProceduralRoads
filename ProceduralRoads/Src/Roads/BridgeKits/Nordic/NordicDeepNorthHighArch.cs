// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Deep_North_*).
// High-Arch Sailable Hero Bridge adapted for ProceduralRoads ParametricBridgeKits with full 3D Ships.RiverShip.Bands clearance.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Deep North High-Arch Sailable Hero Bridge (<c>nordic_deepnorth_high_arch</c>, <c>64..120 m</c>).
/// Stave Timberwood &amp; glowing Ice-Pier arch (<c>stave_pole_4m</c>, <c>stave_beam_4m</c>, <c>stave_beam_2m</c>,
/// <c>stave_beam_26</c>, <c>stave_deco_beam_2m</c>/<c>26</c>, <c>stave_wall_cross_45</c>, <c>scale_wall_2x2</c>,
/// grounded <c>piece_icecube</c> cutwater footings, <c>wood_floor</c> crown deck, <c>stone_stair</c> frost-stone
/// climb, <c>darkwood_roof_45</c>/<c>darkwood_roof_top_45</c> tower spires, <c>wood_dragon1</c>,
/// <c>piece_groundtorch_blue</c>, and <c>piece_groundtorch</c>) backed by hidden <c>woodiron_pole</c>/<c>woodiron_beam</c>
/// spanning continuously over the 3D ship lane at <c>&gt;= WaterLevel + 13.5 m</c>.
/// </summary>
internal static class NordicDeepNorthHighArch
{
    public const string KitId = "nordic_deepnorth_high_arch";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, HighArchMinSpan, HighArchMaxSpan, 0f, HighArchMaxPierHeight, HighArchWeight, Solve, isHighArch: true, fitFilter: Fits);

    public static bool Fits(in BridgeKitContext ctx) => FitsHighArchKit(ctx);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        s_shape.Solve(ctx, groundAtUV);

    private static readonly Shape s_shape = new();

    private sealed class Shape : HighArchKit
    {
        protected override int Tag => 1700;
        protected override string StepPrefab => "stone_stair";
        protected override float BankRailV => 1.9f;
        protected override float SplitFlankTopOverDeck => 8.5f;
        protected override float SplitFlankHalfU => 1.25f;

        protected override void Pier(List<BridgePieceSpec> list, float pu, float surfY, float capU, bool onRamp,
            Func<float, float, float> groundAtUV, float deckH, float hPier) =>
            AddDeepNorthPier(list, pu, surfY, capU, groundAtUV, deckH, hPier);

        protected override void Tower(List<BridgePieceSpec> list, in CrossingParams p, float pu, float y, int pierIndex) =>
            AddDeepNorthSpireTower(list, pu, y, p);

        protected override void Gate(List<BridgePieceSpec> list, in CrossingParams p, float pu, float deckH, int pierIndex) =>
            AddDeepNorthEntryGate(list, pu, deckH, p);

        protected override void BankRail(List<BridgePieceSpec> list, float pu, float deckH, float hPier)
        {
            SplitRail(list, pu, deckH, hPier);
            list.Add(Piece("piece_groundtorch_blue", pu, -1.9f, deckH + 2.15f, 0f, RoleFlair, hPier));
            list.Add(Piece("piece_groundtorch_blue", pu, 1.9f, deckH + 2.15f, 0f, RoleFlair, hPier));
        }

        protected override void SplitRail(List<BridgePieceSpec> list, float pu, float deckH, float hPier)
        {
            list.Add(Piece("stave_pole_4m", pu, -1.9f, deckH - 1.0f, 0f, RoleRailingPost, hPier));
            list.Add(Piece("stave_pole_4m", pu, 1.9f, deckH - 1.0f, 0f, RoleRailingPost, hPier));
        }

        protected override void Bay(List<BridgePieceSpec> list, in CrossingParams p, float u, float y, float h, bool crown) =>
            AddDeepNorthDeckBay(list, u, y, p, h, includeTransverse: crown, checkSideRail: !crown);

        protected override void Spine(List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, float h, int k) =>
            AddHighArchWoodIronStepSpine(list, uStep, stepY, isNear, h, outerV: 1.6f);

        protected override void RampRail(List<BridgePieceSpec> list, in CrossingParams p, float uStep, float stepY, bool isNear, int k, float h, int tag) =>
            AddDeepNorthRampRail(list, uStep, stepY, isNear, p, h, tag);

        protected override void CrownEnd(List<BridgePieceSpec> list, float cu, float topY, float h) =>
            BankRail(list, cu, topY, h);
    }

    private static void AddDeepNorthPier(
        List<BridgePieceSpec> list, float pu, float surfY, float capU,
        Func<float, float, float> groundAtUV, float fallbackDeckH, float hPier)
    {
        float gL = SampleMinGround(groundAtUV, pu, -1.6f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float gC = SampleMinGround(groundAtUV, pu, 0.0f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float gR = SampleMinGround(groundAtUV, pu, 1.6f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float minG = Math.Min(gC, Math.Min(gL, gR));

        AddIceCutwaterStack(list, pu, -1.6f, surfY - 0.5f, gL, hPier);
        AddIceCutwaterStack(list, pu, 1.6f, surfY - 0.5f, gR, hPier);

        AddWoodIronPoleStack(list, pu, -1.6f, surfY - 1.15f, gL, hPier);
        AddWoodIronPoleStack(list, pu, 0.0f, surfY - 1.15f, gC, hPier);
        AddWoodIronPoleStack(list, pu, 1.6f, surfY - 1.15f, gR, hPier);
        AddStavePoleStack(list, pu, -1.6f, surfY, gL, hPier);
        AddStavePoleStack(list, pu, 1.6f, surfY, gR, hPier);

        list.Add(Piece("woodiron_beam", capU, -1.0f, surfY - 0.20f, 0f, RoleBeam, hPier));
        list.Add(Piece("woodiron_beam", capU, 1.0f, surfY - 0.20f, 0f, RoleBeam, hPier));
        list.Add(Piece("stave_beam_4m", capU, 0.0f, surfY - 0.30f, 0f, RoleBeam, hPier));

        if (surfY - minG >= 4.5f)
        {
            list.Add(Piece("stave_wall_cross_45", pu, -0.8f, surfY - 2.3f, 0f, RoleBeam, hPier));
            list.Add(Piece("stave_wall_cross_45", pu, 0.8f, surfY - 2.3f, 0f, RoleBeam, hPier));
        }
    }

    private static void AddDeepNorthDeckBay(
        List<BridgePieceSpec> list, float u, float y, in CrossingParams p, float hDeck,
        bool includeTransverse, bool checkSideRail)
    {
        AddHighArchDeckStringers(list, u, y - 0.15f, "woodiron_beam", hDeck, 1.6f, includeTransverse);
        list.Add(Piece("stave_beam_2m", u, -1.6f, y - 0.25f, 90f, RoleBeam, hDeck));
        list.Add(Piece("stave_beam_2m", u, 1.6f, y - 0.25f, 90f, RoleBeam, hDeck));

        list.Add(Piece("wood_floor", u, -1.0f, y, 0f, RoleDeck, hDeck));
        list.Add(Piece("wood_floor", u, 1.0f, y, 0f, RoleDeck, hDeck));

        if (!checkSideRail || !p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -1.9f, 1712, 0.80f))
            {
                list.Add(Piece("stave_beam_2m", u, -1.9f, y + 0.45f, 90f, RoleParapet, hDeck));
                list.Add(Piece("stave_deco_beam_2m", u, -1.9f, y + 1.05f, 90f, RoleParapet, hDeck));
            }
            if (SurvivesWeathered(p, u, 1.9f, 1713, 0.80f))
            {
                list.Add(Piece("stave_beam_2m", u, 1.9f, y + 0.45f, 90f, RoleParapet, hDeck));
                list.Add(Piece("stave_deco_beam_2m", u, 1.9f, y + 1.05f, 90f, RoleParapet, hDeck));
            }
        }
    }

    private static void AddDeepNorthRampRail(
        List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, in CrossingParams p, float h, int tagBase)
    {
        float yaw = isNear ? -90f : 90f;
        float postU = isNear ? uStep - 1f : uStep + 1f;
        float decoY = stepY + 1.0f - 0.15f;
        if (SurvivesWeathered(p, uStep, -1.9f, tagBase, 0.82f))
        {
            list.Add(Piece("stave_beam_26", uStep, -1.9f, stepY + 0.10f, yaw, RoleParapet, h));
            list.Add(Piece("stave_deco_beam_26", uStep, -1.9f, decoY, yaw, RoleParapet, h));
            list.Add(Piece("stave_pole_2m", postU, -1.9f, stepY + 0.90f, 0f, RoleRailingPost, h));
        }
        if (SurvivesWeathered(p, uStep, 1.9f, tagBase + 1, 0.82f))
        {
            list.Add(Piece("stave_beam_26", uStep, 1.9f, stepY + 0.10f, yaw, RoleParapet, h));
            list.Add(Piece("stave_deco_beam_26", uStep, 1.9f, decoY, yaw, RoleParapet, h));
            list.Add(Piece("stave_pole_2m", postU, 1.9f, stepY + 0.90f, 0f, RoleRailingPost, h));
        }
    }

    private static void AddDeepNorthSpireTower(List<BridgePieceSpec> list, float pu, float surfY, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, surfY + 4f, 1741);

        for (float y = surfY + 1.0f; y <= surfY + 5.1f; y += 2f)
        {
            list.Add(Piece("woodiron_pole", pu, -1.75f, y, 0f, RoleRailingPost, h));
            list.Add(Piece("woodiron_pole", pu, 1.75f, y, 0f, RoleRailingPost, h));
        }
        list.Add(Piece("stave_pole_4m", pu, -BridgeLayout.DeckHalfWidth, surfY + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("stave_pole_4m", pu, BridgeLayout.DeckHalfWidth, surfY + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("stave_pole_4m", pu, -BridgeLayout.DeckHalfWidth, surfY + 3.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("stave_pole_4m", pu, BridgeLayout.DeckHalfWidth, surfY + 3.0f, 0f, RoleRailingPost, h));

        for (float y = surfY + 1.0f; y <= surfY + 5.1f; y += 2f)
        {
            list.Add(Piece("scale_wall_2x2", pu, -1.95f, y, 90f, RoleParapetSupport, h));
            list.Add(Piece("scale_wall_2x2", pu, 1.95f, y, 90f, RoleParapetSupport, h));
        }

        list.Add(Piece("woodiron_beam", pu, -1.0f, surfY + 5.75f, 0f, RoleParapet, h));
        list.Add(Piece("woodiron_beam", pu, 1.0f, surfY + 5.75f, 0f, RoleParapet, h));
        list.Add(Piece("stave_beam_4m", pu, 0.0f, surfY + 4.0f, 0f, RoleParapet, h));
        list.Add(Piece("stave_beam_4m", pu, 0.0f, surfY + 5.85f, 0f, RoleParapet, h));
        list.Add(Piece("stave_wall_cross_45", pu, -0.9f, surfY + 4.0f, 0f, RoleParapet, h));
        list.Add(Piece("stave_wall_cross_45", pu, 0.9f, surfY + 4.0f, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 1742, WeatheredKeepStandard))
        {
            list.Add(Piece("darkwood_beam_45", pu, -1.0f, surfY + 6.85f, 0f, RoleParapet, h));
            list.Add(Piece("darkwood_beam_45", pu, 1.0f, surfY + 6.85f, 180f, RoleParapet, h));
            list.Add(Piece("darkwood_roof_45", pu, -2.0f, surfY + 5.85f, -90f, RoleFlair, h));
            list.Add(Piece("darkwood_roof_45", pu, 2.0f, surfY + 5.85f, 90f, RoleFlair, h));
            list.Add(Piece("darkwood_roof_top_45", pu, 0.0f, surfY + 6.85f, 90f, RoleFlair, h));
            list.Add(Piece("wood_dragon1", pu, -1.9f, surfY + 6.0f, -90f, RoleFlair, h));
            list.Add(Piece("wood_dragon1", pu, 1.9f, surfY + 6.0f, 90f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_blue", pu, -BridgeLayout.DeckHalfWidth, surfY + 6.15f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_blue", pu, BridgeLayout.DeckHalfWidth, surfY + 6.15f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch", pu, -BridgeLayout.DeckHalfWidth, surfY + 2.2f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch", pu, BridgeLayout.DeckHalfWidth, surfY + 2.2f, 0f, RoleFlair, h));
        }
    }

    private static void AddDeepNorthEntryGate(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 2f, 1751);
        list.Add(Piece("stave_pole_4m", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("stave_pole_4m", pu, BridgeLayout.DeckHalfWidth, deckH + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("stave_beam_4m", pu, 0.0f, deckH + 3.9f, 0f, RoleParapet, h));
        list.Add(Piece("stave_wall_cross_45", pu, -0.9f, deckH + 3.0f, 0f, RoleParapet, h));
        list.Add(Piece("stave_wall_cross_45", pu, 0.9f, deckH + 3.0f, 0f, RoleParapet, h));
        if (SurvivesWeathered(p, pu, 0f, 1752, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_dragon1", pu, -1.85f, deckH + 4.1f, -90f, RoleFlair, h));
            list.Add(Piece("wood_dragon1", pu, 1.85f, deckH + 4.1f, 90f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_blue", pu, -BridgeLayout.DeckHalfWidth, deckH + 4.15f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_blue", pu, BridgeLayout.DeckHalfWidth, deckH + 4.15f, 0f, RoleFlair, h));
        }
    }
}
