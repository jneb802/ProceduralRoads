// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Mistlands_*).
// High-Arch Sailable Hero Bridge adapted for ProceduralRoads ParametricBridgeKits with full 3D Ships.RiverShip.Bands clearance.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Mistlands High-Arch Sailable Hero Bridge (<c>nordic_mistlands_high_arch</c>, <c>64..120 m</c>).
/// Stepped Black Marble arch (<c>blackmarble_2x2x2</c>, <c>blackmarble_column_3</c>, <c>blackmarble_arch</c>,
/// <c>blackmarble_stair</c>, <c>blackmarble_floor</c>, <c>blackmarble_head_big01</c>/<c>02</c>,
/// <c>piece_dvergr_lantern_pole</c>/<c>piece_groundtorch_mist</c>) backed by native <c>woodiron_pole</c>/
/// <c>woodiron_beam</c> spanning continuously over the 3D ship fairway at <c>&gt;= WaterLevel + 13.5 m</c>.
/// </summary>
internal static class NordicMistlandsHighArch
{
    public const string KitId = "nordic_mistlands_high_arch";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, HighArchMinSpan, HighArchMaxSpan, 0f, HighArchMaxPierHeight, HighArchWeight, Solve, isHighArch: true, fitFilter: Fits);

    public static bool Fits(in BridgeKitContext ctx) => FitsHighArchKit(ctx);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        s_shape.Solve(ctx, groundAtUV);

    private static readonly Shape s_shape = new();

    private sealed class Shape : HighArchKit
    {
        protected override int Tag => 1500;
        protected override float? PlanFlankHalfU => 1.05f;
        protected override string StepPrefab => "blackmarble_stair";
        protected override float BankRailV => 1.75f;
        protected override float SplitFlankTopOverDeck => 6.5f;
        protected override float SplitFlankHalfU => 1.05f;
        protected override float? SplitPierHalfU => 1.05f;

        protected override void Pier(List<BridgePieceSpec> list, float pu, float surfY, float capU, bool onRamp,
            Func<float, float, float> groundAtUV, float deckH, float hPier) =>
            AddMistlandsPier(list, pu, surfY, capU, onRamp, groundAtUV, deckH, hPier);

        protected override void Springs(List<BridgePieceSpec> list, in HighArchPlan plan, int pierIndex, float pu, float surfY, float hPier)
        {
            if (plan.CanSpringPlusU(pierIndex, 5.5f))
            {
                list.Add(Piece("woodiron_beam", pu + 1.0f, -1.0f, surfY - 2.0f, 90f, RoleBeam, hPier));
                list.Add(Piece("woodiron_beam", pu + 1.0f, 1.0f, surfY - 2.0f, 90f, RoleBeam, hPier));
                list.Add(Piece("blackmarble_arch", pu + 1.5f, -1.25f, surfY - 2.0f, -90f, RoleBeam, hPier));
                list.Add(Piece("blackmarble_arch", pu + 1.5f, 1.25f, surfY - 2.0f, -90f, RoleBeam, hPier));
            }
            if (plan.CanSpringMinusU(pierIndex, 5.5f))
            {
                list.Add(Piece("woodiron_beam", pu - 1.0f, -1.0f, surfY - 2.0f, 90f, RoleBeam, hPier));
                list.Add(Piece("woodiron_beam", pu - 1.0f, 1.0f, surfY - 2.0f, 90f, RoleBeam, hPier));
                list.Add(Piece("blackmarble_arch", pu - 1.5f, -1.25f, surfY - 2.0f, 90f, RoleBeam, hPier));
                list.Add(Piece("blackmarble_arch", pu - 1.5f, 1.25f, surfY - 2.0f, 90f, RoleBeam, hPier));
            }
        }

        protected override void Tower(List<BridgePieceSpec> list, in CrossingParams p, float pu, float y, int pierIndex) =>
            AddMistlandsMonolithPortal(list, pu, y, p, tall: true);

        protected override void Gate(List<BridgePieceSpec> list, in CrossingParams p, float pu, float deckH, int pierIndex) =>
            AddMistlandsMonolithPortal(list, pu, deckH, p, tall: false);

        protected override void BankRail(List<BridgePieceSpec> list, float pu, float deckH, float hPier)
        {
            list.Add(Piece("blackmarble_column_1", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapetSupport, hPier));
            list.Add(Piece("blackmarble_column_1", pu, BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapetSupport, hPier));
        }

        protected override void Bay(List<BridgePieceSpec> list, in CrossingParams p, float u, float y, float h, bool crown) =>
            AddMistlandsDeckBay(list, u, y, p, h, includeTransverse: crown, checkSideRail: !crown);

        protected override void Spine(List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, float h, int k) =>
            AddHighArchWoodIronStepSpine(list, uStep, stepY, isNear, h, outerV: 1.75f, tieEntryBase: k == 0);

        protected override void RampRail(List<BridgePieceSpec> list, in CrossingParams p, float uStep, float stepY, bool isNear, int k, float h, int tag) =>
            AddMistlandsRampParapet(list, uStep, stepY, k, p, h, tag);

        protected override void AfterCrown(List<BridgePieceSpec> list, in CrossingParams p, in HighArchPlan plan, Func<float, float, float> groundAtUV) =>
            LaySubPiers(list, p, plan, keepOutHalf: 0.25f, Tag + 38, groundAtUV, WoodIronSubPier);

        protected override void CrownEnd(List<BridgePieceSpec> list, float cu, float topY, float h)
        {
            BankRail(list, cu, topY, h);
            list.Add(Piece("blackmarble_1x1", cu, -BridgeLayout.DeckHalfWidth, topY + 2.5f, 0f, RoleParapet, h));
            list.Add(Piece("blackmarble_1x1", cu, BridgeLayout.DeckHalfWidth, topY + 2.5f, 0f, RoleParapet, h));
            list.Add(Piece("piece_groundtorch_mist", cu, -BridgeLayout.DeckHalfWidth, topY + 3.05f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch_mist", cu, BridgeLayout.DeckHalfWidth, topY + 3.05f, 0f, RoleFlair, h));
        }
    }

    private static void AddMistlandsPier(
        List<BridgePieceSpec> list, float pu, float surfY, float capU, bool onRamp,
        Func<float, float, float> groundAtUV, float fallbackDeckH, float hPier)
    {
        float gL = SampleMinGround(groundAtUV, pu, -1.0f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float gR = SampleMinGround(groundAtUV, pu, 1.0f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float minG = Math.Min(gL, gR);

        float capY = onRamp ? surfY - 0.20f : surfY - 1.0f;
        float topPoleY = onRamp ? surfY - 1.15f : surfY - 2.0f;

        AddWoodIronPoleStack(list, pu, -1.0f, topPoleY, gL, hPier);
        AddWoodIronPoleStack(list, pu, 1.0f, topPoleY, gR, hPier);

        list.Add(Piece("woodiron_beam", capU, -1.0f, capY, 0f, RoleBeam, hPier));
        list.Add(Piece("woodiron_beam", capU, 1.0f, capY, 0f, RoleBeam, hPier));

        float curTop = surfY - 1.0f;
        while (curTop > minG - 1.0f)
        {
            float remaining = curTop - minG;
            if (remaining >= 8.5f)
            {
                float colY = curTop - 4.0f;
                list.Add(Piece("blackmarble_column_3", pu, -1.0f, colY, 0f, RolePost, hPier));
                list.Add(Piece("blackmarble_column_3", pu, 1.0f, colY, 0f, RolePost, hPier));
                curTop -= 8.0f;
            }
            else
            {
                float blkY = curTop - 1.0f;
                list.Add(Piece("blackmarble_2x2x2", pu, -1.0f, blkY, 0f, RolePost, hPier));
                list.Add(Piece("blackmarble_2x2x2", pu, 1.0f, blkY, 0f, RolePost, hPier));
                curTop -= 2.0f;
            }
        }
    }

    private static void AddMistlandsDeckBay(
        List<BridgePieceSpec> list, float u, float y, in CrossingParams p, float hDeck,
        bool includeTransverse, bool checkSideRail)
    {
        AddHighArchDeckStringers(list, u, y - 1.0f, "woodiron_beam", hDeck, 1.75f, includeTransverse);
        list.Add(Piece("woodiron_beam", u, -1.75f, y - 0.15f, 90f, RoleBeam, hDeck));
        list.Add(Piece("woodiron_beam", u, 1.75f, y - 0.15f, 90f, RoleBeam, hDeck));
        list.Add(Piece("blackmarble_floor", u, -1.0f, y - 0.5f, 0f, RoleDeck, hDeck));
        list.Add(Piece("blackmarble_floor", u, 1.0f, y - 0.5f, 0f, RoleDeck, hDeck));

        if (!checkSideRail || !p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -1.75f, 1512, 0.82f))
                list.Add(Piece("blackmarble_2x1x1", u, -BridgeLayout.DeckHalfWidth, y + 0.5f, 90f, RoleParapet, hDeck));
            if (SurvivesWeathered(p, u, 1.75f, 1513, 0.82f))
                list.Add(Piece("blackmarble_2x1x1", u, BridgeLayout.DeckHalfWidth, y + 0.5f, 90f, RoleParapet, hDeck));
        }
    }

    private static void AddMistlandsRampParapet(
        List<BridgePieceSpec> list, float uStep, float stepY, int stepIdx, in CrossingParams p, float h, int tagBase)
    {
        if (SurvivesWeathered(p, uStep, -1.75f, tagBase, 0.82f))
        {
            list.Add(Piece("blackmarble_1x1", uStep, -BridgeLayout.DeckHalfWidth, stepY + 0.5f, 0f, RoleParapet, h));
            if (stepIdx % 2 == 0)
                list.Add(Piece("blackmarble_column_1", uStep, -BridgeLayout.DeckHalfWidth, stepY + 1.5f, 0f, RoleParapet, h));
        }
        if (SurvivesWeathered(p, uStep, 1.75f, tagBase + 1, 0.82f))
        {
            list.Add(Piece("blackmarble_1x1", uStep, BridgeLayout.DeckHalfWidth, stepY + 0.5f, 0f, RoleParapet, h));
            if (stepIdx % 2 == 0)
                list.Add(Piece("blackmarble_column_1", uStep, BridgeLayout.DeckHalfWidth, stepY + 1.5f, 0f, RoleParapet, h));
        }
    }

    private static void AddMistlandsMonolithPortal(List<BridgePieceSpec> list, float pu, float surfY, in CrossingParams p, bool tall)
    {
        float h = PieceHealth(p, pu, 0f, surfY + 3f, 1541);
        // Keep pylon inner faces at |v| >= 1.25 m (2.5 m clear cart walkway) using 1 m-thick blackmarble_2x1x1 (yaw=90) at v = ±1.75.
        list.Add(Piece("woodiron_pole", pu, -1.75f, surfY, 0f, RoleParapetSupport, h));
        list.Add(Piece("woodiron_pole", pu, 1.75f, surfY, 0f, RoleParapetSupport, h));
        list.Add(Piece("woodiron_pole", pu, -BridgeLayout.DeckHalfWidth, surfY + 2.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("woodiron_pole", pu, BridgeLayout.DeckHalfWidth, surfY + 2.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("blackmarble_2x1x1", pu, -BridgeLayout.DeckHalfWidth, surfY + 0.5f, 90f, RoleParapetSupport, h));
        list.Add(Piece("blackmarble_2x1x1", pu, BridgeLayout.DeckHalfWidth, surfY + 0.5f, 90f, RoleParapetSupport, h));
        list.Add(Piece("blackmarble_2x1x1", pu, -BridgeLayout.DeckHalfWidth, surfY + 1.5f, 90f, RoleParapetSupport, h));
        list.Add(Piece("blackmarble_2x1x1", pu, BridgeLayout.DeckHalfWidth, surfY + 1.5f, 90f, RoleParapetSupport, h));

        if (tall)
        {
            list.Add(Piece("woodiron_pole", pu, -BridgeLayout.DeckHalfWidth, surfY + 3.5f, 0f, RoleParapetSupport, h));
            list.Add(Piece("woodiron_pole", pu, BridgeLayout.DeckHalfWidth, surfY + 3.5f, 0f, RoleParapetSupport, h));
            list.Add(Piece("blackmarble_2x1x1", pu, -BridgeLayout.DeckHalfWidth, surfY + 2.5f, 90f, RoleParapetSupport, h));
            list.Add(Piece("blackmarble_2x1x1", pu, BridgeLayout.DeckHalfWidth, surfY + 2.5f, 90f, RoleParapetSupport, h));
            list.Add(Piece("blackmarble_2x1x1", pu, -BridgeLayout.DeckHalfWidth, surfY + 3.5f, 90f, RoleParapetSupport, h));
            list.Add(Piece("blackmarble_2x1x1", pu, BridgeLayout.DeckHalfWidth, surfY + 3.5f, 90f, RoleParapetSupport, h));
            list.Add(Piece("woodiron_beam", pu, -1.0f, surfY + 3.85f, 0f, RoleParapet, h));
            list.Add(Piece("woodiron_beam", pu, 1.0f, surfY + 3.85f, 0f, RoleParapet, h));
            list.Add(Piece("blackmarble_arch", pu, -1.0f, surfY + 3.85f, 0f, RoleParapet, h));
            list.Add(Piece("blackmarble_arch", pu, 1.0f, surfY + 3.85f, 180f, RoleParapet, h));
            list.Add(Piece("blackmarble_head_big01", pu, -BridgeLayout.DeckHalfWidth, surfY + 4.85f, 0f, RoleParapet, h));
            list.Add(Piece("blackmarble_head_big02", pu, BridgeLayout.DeckHalfWidth, surfY + 4.85f, 180f, RoleParapet, h));
        }
        else
        {
            list.Add(Piece("blackmarble_column_1", pu, -BridgeLayout.DeckHalfWidth, surfY + 2.5f, 0f, RoleParapet, h));
            list.Add(Piece("blackmarble_column_1", pu, BridgeLayout.DeckHalfWidth, surfY + 2.5f, 0f, RoleParapet, h));
        }

        if (SurvivesWeathered(p, pu, 0f, 1542, WeatheredKeepStandard))
        {
            float lanternY = tall ? surfY + 4.2f : surfY + 3.1f;
            // piece_dvergr_lantern_pole includes its own glowing lantern and extends along local -X: yaw=0 on -v and yaw=180 on +v mirror cleanly outward.
            list.Add(Piece("piece_dvergr_lantern_pole", pu, -1.75f, lanternY, 0f, RoleFlair, h));
            list.Add(Piece("piece_dvergr_lantern_pole", pu, 1.75f, lanternY, 180f, RoleFlair, h));
        }
    }
}
