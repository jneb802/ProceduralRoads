// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Ashlands_*).
// High-Arch Sailable Hero Bridge adapted for ProceduralRoads ParametricBridgeKits with full 3D Ships.RiverShip.Bands clearance.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Ashlands High-Arch Sailable Hero Bridge (<c>nordic_ashlands_high_arch</c>, <c>64..120 m</c>).
/// 100% fireproof Gothic Grausten &amp; Flametal spire arch (<c>Piece_grausten_floor_2x2</c>,
/// <c>Piece_grausten_pillar_arch</c> oriented with <c>-X</c> arm inward, <c>piece_grausten_stonestair</c>,
/// <c>Piece_flametal_pillar</c>, <c>Piece_flametal_beam</c>, <c>piece_grausten_roof_45</c>,
/// <c>piece_brazierfloor02</c>, <c>piece_Lavalantern</c>) spanning continuously over the 3D ship lane at
/// <c>&gt;= WaterLevel + 13.5 m</c>. Zero wood.
/// </summary>
internal static class NordicAshlandsHighArch
{
    public const string KitId = "nordic_ashlands_high_arch";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, HighArchMinSpan, HighArchMaxSpan, 0f, HighArchMaxPierHeight, HighArchWeight, Solve, isHighArch: true, fitFilter: Fits);

    public static bool Fits(in BridgeKitContext ctx) => FitsHighArchKit(ctx);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        s_shape.Solve(ctx, groundAtUV);

    private static readonly Shape s_shape = new();

    private sealed class Shape : HighArchKit
    {
        protected override int Tag => 1600;
        protected override float? PlanFlankHalfU => 1.05f;
        protected override string StepPrefab => "piece_grausten_stonestair";
        protected override float BankRailV => 1.75f;
        protected override float SplitFlankTopOverDeck => 7.5f;
        protected override float SplitFlankHalfU => 1.05f;
        protected override float? SplitPierHalfU => 1.05f;

        protected override void Pier(List<BridgePieceSpec> list, float pu, float surfY, float capU, bool onRamp,
            Func<float, float, float> groundAtUV, float deckH, float hPier) =>
            AddAshlandsPier(list, pu, surfY, capU, onRamp, groundAtUV, deckH, hPier);

        protected override void Springs(List<BridgePieceSpec> list, in HighArchPlan plan, int pierIndex, float pu, float surfY, float hPier)
        {
            if (plan.CanSpringPlusU(pierIndex, 5.5f))
            {
                list.Add(Piece("Piece_grausten_pillar_arch", pu, -1.25f, surfY - 2.95f, 90f, RoleBeam, hPier));
                list.Add(Piece("Piece_grausten_pillar_arch", pu, 1.25f, surfY - 2.95f, 90f, RoleBeam, hPier));
            }
            if (plan.CanSpringMinusU(pierIndex, 5.5f))
            {
                list.Add(Piece("Piece_grausten_pillar_arch", pu, -1.25f, surfY - 2.95f, -90f, RoleBeam, hPier));
                list.Add(Piece("Piece_grausten_pillar_arch", pu, 1.25f, surfY - 2.95f, -90f, RoleBeam, hPier));
            }
        }

        protected override void Tower(List<BridgePieceSpec> list, in CrossingParams p, float pu, float y, int pierIndex) =>
            AddAshlandsGothicSpireGate(list, pu, y, p, tall: true);

        protected override void ArchTower(List<BridgePieceSpec> list, in CrossingParams p, float pu, float surfY, float deckH, float hPier,
            int pierIndex, Func<float, float, float> groundAtUV)
        {
            float gTL = SampleMinGround(groundAtUV, pu, -1.75f, 0.8f, 0.8f, deckH - 6f);
            float gTR = SampleMinGround(groundAtUV, pu, 1.75f, 0.8f, 0.8f, deckH - 6f);
            AddFlametalPillarStack(list, pu, -1.75f, surfY - 0.5f, gTL, hPier);
            AddFlametalPillarStack(list, pu, 1.75f, surfY - 0.5f, gTR, hPier);
            Tower(list, p, pu, surfY, pierIndex);
        }

        protected override void Gate(List<BridgePieceSpec> list, in CrossingParams p, float pu, float deckH, int pierIndex) =>
            AddAshlandsGothicSpireGate(list, pu, deckH, p, tall: false);

        protected override void BankRail(List<BridgePieceSpec> list, float pu, float deckH, float hPier)
        {
            list.Add(Piece("Piece_grausten_pillarbeam_medium", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapet, hPier));
            list.Add(Piece("Piece_grausten_pillarbeam_medium", pu, BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapet, hPier));
        }

        protected override void Bay(List<BridgePieceSpec> list, in CrossingParams p, float u, float y, float h, bool crown) =>
            AddAshlandsDeckBay(list, u, y, p, h, includeTransverse: crown, checkSideRail: !crown);

        protected override void Spine(List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, float h, int k) =>
            AddHighArchFlametalStepSpine(list, uStep, stepY, isNear, h, outerV: 1.75f, tieEntryBase: k == 0);

        protected override void RampRail(List<BridgePieceSpec> list, in CrossingParams p, float uStep, float stepY, bool isNear, int k, float h, int tag) =>
            AddAshlandsRampBattlement(list, uStep, stepY, isNear, p, h, tag);

        protected override void AfterCrown(List<BridgePieceSpec> list, in CrossingParams p, in HighArchPlan plan, Func<float, float, float> groundAtUV) =>
            LaySubPiers(list, p, plan, keepOutHalf: 0.30f, Tag + 38, groundAtUV, FlametalSubPier);

        private static void FlametalSubPier(List<BridgePieceSpec> list, float hu, float subSurfY, bool subOnRamp, float hSub, float deckH,
            Func<float, float, float> groundAtUV)
        {
            float subCapY = subOnRamp ? subSurfY - 0.25f : subSurfY - 0.65f;
            float gL = SampleMinGround(groundAtUV, hu, -1.75f, 0.6f, 0.6f, deckH - 6f);
            float gR = SampleMinGround(groundAtUV, hu, 1.75f, 0.6f, 0.6f, deckH - 6f);
            AddFlametalPillarStack(list, hu, -1.75f, subSurfY - 0.25f, gL, hSub);
            AddFlametalPillarStack(list, hu, 1.75f, subSurfY - 0.25f, gR, hSub);
            list.Add(Piece("Piece_flametal_beam", hu, -1.0f, subCapY, 0f, RoleBeam, hSub));
            list.Add(Piece("Piece_flametal_beam", hu, 1.0f, subCapY, 0f, RoleBeam, hSub));
        }

        protected override void CrownEnd(List<BridgePieceSpec> list, float cu, float topY, float h)
        {
            list.Add(Piece("Piece_grausten_pillarbeam_medium", cu, -BridgeLayout.DeckHalfWidth, topY + 1.5f, 0f, RoleParapet, h));
            list.Add(Piece("Piece_grausten_pillarbeam_medium", cu, BridgeLayout.DeckHalfWidth, topY + 1.5f, 0f, RoleParapet, h));
            list.Add(Piece("piece_brazierfloor02", cu, -BridgeLayout.DeckHalfWidth, topY + 3.20f, 0f, RoleFlair, h));
            list.Add(Piece("piece_brazierfloor02", cu, BridgeLayout.DeckHalfWidth, topY + 3.20f, 0f, RoleFlair, h));
        }
    }

    private static void AddAshlandsPier(
        List<BridgePieceSpec> list, float pu, float surfY, float capU, bool onRamp,
        Func<float, float, float> groundAtUV, float fallbackDeckH, float hPier)
    {
        float gL = SampleMinGround(groundAtUV, pu, -1.2f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float gR = SampleMinGround(groundAtUV, pu, 1.2f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float minG = Math.Min(gL, gR);

        float topFlametalY = onRamp ? surfY - 0.25f : surfY - 0.5f;
        float capY = onRamp ? surfY - 0.25f : surfY - 0.65f;

        AddFlametalPillarStack(list, pu, -1.0f, topFlametalY, gL, hPier);
        AddFlametalPillarStack(list, pu, 1.0f, topFlametalY, gR, hPier);

        list.Add(Piece("Piece_flametal_beam", capU, -1.0f, capY, 0f, RoleBeam, hPier));
        list.Add(Piece("Piece_flametal_beam", capU, 1.0f, capY, 0f, RoleBeam, hPier));

        list.Add(Piece("Piece_grausten_pillarbase_tapered_inverted", pu, -1.0f, surfY - 2.5f, 0f, RolePost, hPier));
        list.Add(Piece("Piece_grausten_pillarbase_tapered_inverted", pu, 1.0f, surfY - 2.5f, 0f, RolePost, hPier));

        for (float curTop = surfY - 2.5f; curTop > minG - 1.0f; curTop -= 2.0f)
        {
            list.Add(Piece("Piece_grausten_pillarbase_tapered", pu, -1.0f, curTop - 2.0f, 0f, RolePost, hPier));
            list.Add(Piece("Piece_grausten_pillarbase_tapered", pu, 1.0f, curTop - 2.0f, 0f, RolePost, hPier));
        }
    }

    private static void AddAshlandsDeckBay(
        List<BridgePieceSpec> list, float u, float y, in CrossingParams p, float hDeck,
        bool includeTransverse, bool checkSideRail)
    {
        AddHighArchDeckStringers(list, u, y - 0.65f, "Piece_flametal_beam", hDeck, 1.75f, includeTransverse);
        list.Add(Piece("Piece_flametal_beam", u, -1.75f, y - 0.20f, 90f, RoleBeam, hDeck));
        list.Add(Piece("Piece_flametal_beam", u, 1.75f, y - 0.20f, 90f, RoleBeam, hDeck));
        list.Add(Piece("Piece_grausten_floor_2x2", u, -1.0f, y - 0.25f, 0f, RoleDeck, hDeck));
        list.Add(Piece("Piece_grausten_floor_2x2", u, 1.0f, y - 0.25f, 0f, RoleDeck, hDeck));

        if (!checkSideRail || !p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -1.75f, 1612, 0.82f))
            {
                list.Add(Piece("Piece_grausten_pillarbeam_medium", u - 0.5f, -BridgeLayout.DeckHalfWidth, y + 0.5f, 0f, RoleParapet, hDeck));
                list.Add(Piece("Piece_grausten_pillarbeam_medium", u + 0.5f, -BridgeLayout.DeckHalfWidth, y + 0.5f, 0f, RoleParapet, hDeck));
            }
            if (SurvivesWeathered(p, u, 1.75f, 1613, 0.82f))
            {
                list.Add(Piece("Piece_grausten_pillarbeam_medium", u - 0.5f, BridgeLayout.DeckHalfWidth, y + 0.5f, 0f, RoleParapet, hDeck));
                list.Add(Piece("Piece_grausten_pillarbeam_medium", u + 0.5f, BridgeLayout.DeckHalfWidth, y + 0.5f, 0f, RoleParapet, hDeck));
            }
        }
    }

    private static void AddAshlandsRampBattlement(
        List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, in CrossingParams p, float h, int tagBase)
    {
        float lowU = isNear ? uStep - 0.5f : uStep + 0.5f;
        float highU = isNear ? uStep + 0.5f : uStep - 0.5f;
        if (SurvivesWeathered(p, uStep, -1.75f, tagBase, 0.82f))
        {
            list.Add(Piece("Piece_grausten_pillarbeam_medium", lowU, -BridgeLayout.DeckHalfWidth, stepY + 0.5f, 0f, RoleParapet, h));
            list.Add(Piece("Piece_grausten_pillarbeam_medium", highU, -BridgeLayout.DeckHalfWidth, stepY + 1.0f, 0f, RoleParapet, h));
        }
        if (SurvivesWeathered(p, uStep, 1.75f, tagBase + 1, 0.82f))
        {
            list.Add(Piece("Piece_grausten_pillarbeam_medium", lowU, BridgeLayout.DeckHalfWidth, stepY + 0.5f, 0f, RoleParapet, h));
            list.Add(Piece("Piece_grausten_pillarbeam_medium", highU, BridgeLayout.DeckHalfWidth, stepY + 1.0f, 0f, RoleParapet, h));
        }
    }

    private static void AddAshlandsGothicSpireGate(List<BridgePieceSpec> list, float pu, float surfY, in CrossingParams p, bool tall)
    {
        float h = PieceHealth(p, pu, 0f, surfY + 3f, 1641);

        list.Add(Piece("Piece_flametal_pillar", pu, -1.75f, surfY - 0.5f, 0f, RoleParapetSupport, h));
        list.Add(Piece("Piece_flametal_pillar", pu, 1.75f, surfY - 0.5f, 0f, RoleParapetSupport, h));
        list.Add(Piece("Piece_flametal_pillar", pu, -BridgeLayout.DeckHalfWidth, surfY + 1.5f, 0f, RoleParapetSupport, h));
        list.Add(Piece("Piece_flametal_pillar", pu, BridgeLayout.DeckHalfWidth, surfY + 1.5f, 0f, RoleParapetSupport, h));

        list.Add(Piece("Piece_grausten_pillarbase_tapered", pu, -BridgeLayout.DeckHalfWidth, surfY, 0f, RoleParapetSupport, h));
        list.Add(Piece("Piece_grausten_pillarbase_tapered", pu, BridgeLayout.DeckHalfWidth, surfY, 0f, RoleParapetSupport, h));
        list.Add(Piece("Piece_grausten_pillarbase_tapered_inverted", pu, -BridgeLayout.DeckHalfWidth, surfY + 2.0f, 0f, RoleParapetSupport, h));
        list.Add(Piece("Piece_grausten_pillarbase_tapered_inverted", pu, BridgeLayout.DeckHalfWidth, surfY + 2.0f, 0f, RoleParapetSupport, h));

        if (tall)
        {
            list.Add(Piece("Piece_flametal_pillar", pu, -BridgeLayout.DeckHalfWidth, surfY + 3.5f, 0f, RoleParapetSupport, h));
            list.Add(Piece("Piece_flametal_pillar", pu, BridgeLayout.DeckHalfWidth, surfY + 3.5f, 0f, RoleParapetSupport, h));

            list.Add(Piece("Piece_grausten_pillar_arch", pu, -BridgeLayout.DeckHalfWidth, surfY + 2.25f, 180f, RoleParapet, h));
            list.Add(Piece("Piece_grausten_pillar_arch", pu, BridgeLayout.DeckHalfWidth, surfY + 2.25f, 0f, RoleParapet, h));

            list.Add(Piece("Piece_flametal_beam", pu, -1.0f, surfY + 4.55f, 0f, RoleParapet, h));
            list.Add(Piece("Piece_flametal_beam", pu, 1.0f, surfY + 4.55f, 0f, RoleParapet, h));
            list.Add(Piece("Piece_flametal_beam", pu, 0.0f, surfY + 4.60f, 0f, RoleParapet, h));

            if (SurvivesWeathered(p, pu, 0f, 1642, WeatheredKeepStandard))
            {
                list.Add(Piece("piece_grausten_roof_45", pu, -1.0f, surfY + 5.20f, -90f, RoleFlair, h));
                list.Add(Piece("piece_grausten_roof_45", pu, 1.0f, surfY + 5.20f, 90f, RoleFlair, h));
                list.Add(Piece("Piece_grausten_pillarbeam_medium", pu, 0.0f, surfY + 5.20f, 0f, RoleFlair, h));
                list.Add(Piece("piece_brazierfloor02", pu, -BridgeLayout.DeckHalfWidth, surfY + 5.80f, 0f, RoleFlair, h));
                list.Add(Piece("piece_brazierfloor02", pu, BridgeLayout.DeckHalfWidth, surfY + 5.80f, 0f, RoleFlair, h));
                list.Add(Piece("piece_Lavalantern", pu, -BridgeLayout.DeckHalfWidth, surfY + 2.05f, 0f, RoleFlair, h));
                list.Add(Piece("piece_Lavalantern", pu, BridgeLayout.DeckHalfWidth, surfY + 2.05f, 0f, RoleFlair, h));
            }
        }
        else if (SurvivesWeathered(p, pu, 0f, 1643, WeatheredKeepStandard))
        {
            list.Add(Piece("piece_Lavalantern", pu, -BridgeLayout.DeckHalfWidth, surfY + 4.0f, 0f, RoleFlair, h));
            list.Add(Piece("piece_Lavalantern", pu, BridgeLayout.DeckHalfWidth, surfY + 4.0f, 0f, RoleFlair, h));
        }
    }
}
