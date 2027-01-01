// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Plains_*).
// High-Arch Sailable Hero Bridge adapted for ProceduralRoads ParametricBridgeKits with full 3D Ships.RiverShip.Bands clearance.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Plains High-Arch Sailable Hero Bridge (<c>nordic_plains_high_arch</c>, <c>64..120 m</c>).
/// Tiered tarred-darkwood pagoda arch (<c>darkwood_pole4</c>, <c>darkwood_beam</c>, <c>darkwood_arch</c>,
/// <c>darkwood_beam_26</c>/<c>45</c>, properly oriented <c>darkwood_roof_45</c>/<c>darkwood_roof_top_45</c>,
/// <c>darkwood_raven</c>, <c>piece_banner10</c>, <c>piece_groundtorch</c>) sweeping continuously over the
/// 3D ship lane at <c>&gt;= WaterLevel + 13.5 m</c> on authentic <c>wood_stair</c> ramps.
/// </summary>
internal static class NordicPlainsHighArch
{
    public const string KitId = "nordic_plains_high_arch";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, HighArchMinSpan, HighArchMaxSpan, 0f, HighArchMaxPierHeight, HighArchWeight, Solve, isHighArch: true, fitFilter: Fits);

    public static bool Fits(in BridgeKitContext ctx) => FitsHighArchKit(ctx);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        s_shape.Solve(ctx, groundAtUV);

    private static readonly Shape s_shape = new();

    private sealed class Shape : HighArchKit
    {
        protected override int Tag => 1400;
        protected override string StepPrefab => "wood_stair";
        protected override float BankRailV => 2.0f;
        protected override float SplitFlankTopOverDeck => 7.2f;
        protected override float SplitFlankHalfU => 1.25f;

        protected override void Pier(List<BridgePieceSpec> list, float pu, float surfY, float capU, bool onRamp,
            Func<float, float, float> groundAtUV, float deckH, float hPier) =>
            AddPlainsPier(list, pu, surfY, capU, groundAtUV, deckH, hPier);

        protected override void Tower(List<BridgePieceSpec> list, in CrossingParams p, float pu, float y, int pierIndex) =>
            AddDarkwoodPagodaFrame(list, pu, y, p, isPortal: true, addRoofCap: true, showBanner: false);

        protected override void Gate(List<BridgePieceSpec> list, in CrossingParams p, float pu, float deckH, int pierIndex) =>
            AddDarkwoodPagodaFrame(list, pu, deckH, p, isPortal: true, addRoofCap: false, showBanner: false);

        protected override void BankRail(List<BridgePieceSpec> list, float pu, float deckH, float hPier)
        {
            SplitRail(list, pu, deckH, hPier);
            list.Add(Piece("piece_groundtorch", pu, -2.0f, deckH + 2.05f, 0f, RoleFlair, hPier));
            list.Add(Piece("piece_groundtorch", pu, 2.0f, deckH + 2.05f, 0f, RoleFlair, hPier));
        }

        protected override void SplitRail(List<BridgePieceSpec> list, float pu, float deckH, float hPier)
        {
            list.Add(Piece("wood_pole_log", pu, -2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
            list.Add(Piece("wood_pole_log", pu, 2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
        }

        protected override void Bay(List<BridgePieceSpec> list, in CrossingParams p, float u, float y, float h, bool crown) =>
            AddPlainsDeckBay(list, u, y, p, h, includeTransverse: crown, checkSideRail: !crown, emitPagodaRoof: crown);

        protected override void Spine(List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, float h, int k) =>
            AddHighArchWoodIronStepSpine(list, uStep, stepY, isNear, h, outerV: 1.8f);

        protected override void RampRail(List<BridgePieceSpec> list, in CrossingParams p, float uStep, float stepY, bool isNear, int k, float h, int tag) =>
            AddPlainsRampRail(list, uStep, stepY, isNear, p, h, tag);

        /// <summary>The crown's pagoda frames every 4 m, where no tower or gate frame stands.</summary>
        protected override void BeforeCrown(List<BridgePieceSpec> list, in CrossingParams p, in HighArchPlan plan)
        {
            var placedFrames = new List<float>(16);
            foreach (float pu in plan.Piers)
                if (plan.IsFlankTower(pu) || (plan.IsBankEnd(pu) && !p.BlockedForOverheadGate(pu)))
                    placedFrames.Add(pu);
            bool HasFrameNear(float u)
            {
                for (int i = 0; i < placedFrames.Count; i++)
                    if (Math.Abs(placedFrames[i] - u) < 0.5f) return true;
                return false;
            }

            float topY = plan.TopY;
            int crownFrameIndex = 0;
            for (float fu = plan.NearRampEnd; fu <= plan.FarRampStart + 0.01f; fu += 4f)
            {
                float snapped = Math.Abs(fu - plan.FarRampStart) < 2f ? plan.FarRampStart : fu;
                if (!HasFrameNear(snapped))
                {
                    bool isEnd = Math.Abs(snapped - plan.NearRampEnd) < 0.1f || Math.Abs(snapped - plan.FarRampStart) < 0.1f;
                    AddDarkwoodPagodaFrame(list, snapped, topY, p, isPortal: isEnd, addRoofCap: false, showBanner: !isEnd && (crownFrameIndex % 2 == 0));
                    placedFrames.Add(snapped);
                }
                crownFrameIndex++;
            }
            if (!HasFrameNear(plan.FarRampStart))
                AddDarkwoodPagodaFrame(list, plan.FarRampStart, topY, p, isPortal: true, addRoofCap: false, showBanner: false);
        }
    }

    private static void AddPlainsPier(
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

    private static void AddPlainsDeckBay(
        List<BridgePieceSpec> list, float u, float y, in CrossingParams p, float hDeck,
        bool includeTransverse, bool checkSideRail, bool emitPagodaRoof)
    {
        AddHighArchDeckStringers(list, u, y - 0.15f, "woodiron_beam", hDeck, 1.8f, includeTransverse);
        list.Add(Piece("wood_floor", u, -1.0f, y, 0f, RoleDeck, hDeck));
        list.Add(Piece("wood_floor", u, 1.0f, y, 0f, RoleDeck, hDeck));

        if (!checkSideRail || !p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -2.0f, 1412, 0.80f))
            {
                list.Add(Piece("darkwood_beam", u, -2.0f, y + 0.70f, 90f, RoleParapet, hDeck));
                list.Add(Piece("wood_wall_log", u, -2.0f, y + 0.25f, 90f, RoleParapet, hDeck));
            }
            if (SurvivesWeathered(p, u, 2.0f, 1413, 0.80f))
            {
                list.Add(Piece("darkwood_beam", u, 2.0f, y + 0.70f, 90f, RoleParapet, hDeck));
                list.Add(Piece("wood_wall_log", u, 2.0f, y + 0.25f, 90f, RoleParapet, hDeck));
            }
        }

        if (emitPagodaRoof)
        {
            list.Add(Piece("darkwood_beam", u, -2.0f, y + 3.75f, 90f, RoleParapet, hDeck));
            list.Add(Piece("darkwood_beam", u, 2.0f, y + 3.75f, 90f, RoleParapet, hDeck));
            if (SurvivesWeathered(p, u, 0f, 1433, 0.82f))
            {
                list.Add(Piece("darkwood_roof_45", u, -2.0f, y + 4.20f, -90f, RoleFlair, hDeck));
                list.Add(Piece("darkwood_roof_45", u, 2.0f, y + 4.20f, 90f, RoleFlair, hDeck));
                list.Add(Piece("darkwood_roof_top_45", u, 0.0f, y + 5.20f, 90f, RoleFlair, hDeck));
            }
        }
    }

    private static void AddPlainsRampRail(
        List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, in CrossingParams p, float h, int tagBase)
    {
        float yaw = isNear ? -90f : 90f;
        float postU = isNear ? uStep - 1f : uStep + 1f;
        if (SurvivesWeathered(p, uStep, -2.0f, tagBase, 0.82f))
        {
            list.Add(Piece("darkwood_beam_26", uStep, -2.0f, stepY + 0.30f, yaw, RoleParapet, h));
            list.Add(Piece("darkwood_beam_26", uStep, -2.0f, stepY + 1.15f, yaw, RoleParapet, h));
            list.Add(Piece("darkwood_pole", postU, -2.0f, stepY + 0.90f, 0f, RoleRailingPost, h));
        }
        if (SurvivesWeathered(p, uStep, 2.0f, tagBase + 1, 0.82f))
        {
            list.Add(Piece("darkwood_beam_26", uStep, 2.0f, stepY + 0.30f, yaw, RoleParapet, h));
            list.Add(Piece("darkwood_beam_26", uStep, 2.0f, stepY + 1.15f, yaw, RoleParapet, h));
            list.Add(Piece("darkwood_pole", postU, 2.0f, stepY + 0.90f, 0f, RoleRailingPost, h));
        }
    }

    private static void AddDarkwoodPagodaFrame(
        List<BridgePieceSpec> list, float pu, float surfY, in CrossingParams p,
        bool isPortal, bool addRoofCap, bool showBanner)
    {
        float h = PieceHealth(p, pu, 0f, surfY + 2f, 1441);
        list.Add(Piece("woodiron_pole", pu, -1.9f, surfY + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("woodiron_pole", pu, 1.9f, surfY + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("darkwood_pole4", pu, -2.0f, surfY + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("darkwood_pole4", pu, 2.0f, surfY + 2.0f, 0f, RoleRailingPost, h));

        list.Add(Piece("darkwood_beam", pu, -1.0f, surfY + 3.75f, 0f, RoleParapet, h));
        list.Add(Piece("darkwood_beam", pu, 1.0f, surfY + 3.75f, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 1442, WeatheredKeepStandard))
        {
            list.Add(Piece("darkwood_arch", pu, -2.0f, surfY + 1.85f, 0f, RoleParapet, h));
            list.Add(Piece("darkwood_arch", pu, 2.0f, surfY + 1.85f, 180f, RoleParapet, h));
            list.Add(Piece("darkwood_beam_26", pu, -0.95f, surfY + 4.15f, 0f, RoleParapet, h));
            list.Add(Piece("darkwood_beam_26", pu, 0.95f, surfY + 4.15f, 180f, RoleParapet, h));
            list.Add(Piece("darkwood_beam_45", pu, -1.0f, surfY + 5.20f, 0f, RoleParapet, h));
            list.Add(Piece("darkwood_beam_45", pu, 1.0f, surfY + 5.20f, 180f, RoleParapet, h));

            if (addRoofCap)
            {
                list.Add(Piece("darkwood_roof_45", pu, -2.0f, surfY + 4.20f, -90f, RoleFlair, h));
                list.Add(Piece("darkwood_roof_45", pu, 2.0f, surfY + 4.20f, 90f, RoleFlair, h));
                list.Add(Piece("darkwood_roof_top_45", pu, 0.0f, surfY + 5.20f, 90f, RoleFlair, h));
            }

            if (isPortal)
            {
                list.Add(Piece("darkwood_raven", pu, -1.95f, surfY + 4.05f, -90f, RoleFlair, h));
                list.Add(Piece("darkwood_raven", pu, 1.95f, surfY + 4.05f, 90f, RoleFlair, h));
                list.Add(Piece("piece_groundtorch", pu, -2.0f, surfY + 2.0f, 0f, RoleFlair, h));
                list.Add(Piece("piece_groundtorch", pu, 2.0f, surfY + 2.0f, 0f, RoleFlair, h));
            }
            if (showBanner || isPortal)
            {
                list.Add(Piece("piece_banner10", pu, -2.05f, surfY + 3.0f, 0f, RoleFlair, h));
                list.Add(Piece("piece_banner10", pu, 2.05f, surfY + 3.0f, 180f, RoleFlair, h));
            }
        }
    }
}
