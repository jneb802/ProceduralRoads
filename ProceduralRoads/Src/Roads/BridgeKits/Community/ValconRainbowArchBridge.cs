// Credit: Inspired by Val-Con 2026 Showcase (#45 Ashwood & Darkwood Grand Sailing Arch "Rainbow Bridge").
// Adapted for ProceduralRoads ParametricBridgeKits as a continuous High-Arch sailable bridge clearing all 4 Ships.RiverShip.Bands.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Community;

/// <summary>
/// Sweeping high-arch filigree "Rainbow Bridge" inspired by Val-Con 2026 Showcase (<c>#45</c>).
/// Climbs continuously over <c>WaterLevel + 13.5 m</c> (0 open gap, 100% clear of 3D <c>Ships.RiverShip.Bands</c>)
/// with twin ceremonial <c>darkwood_arch</c> portals, Plains filigree balustrades (<c>darkwood_decowall</c>),
/// warm torches, and a vibrant multi-color Valheim banner sequence (<c>piece_banner02/04/05/08/09/10</c>)
/// mounted cleanly onto supported posts. Strictly Plains-only (flammable timber/banners never spawn in AshLands).
/// </summary>
internal static class ValconRainbowArchBridge
{
    public const string KitId = "valcon_rainbow_arch_bridge";
    private const float MinRainbowSpan = 56f;
    private const float MaxRainbowSpan = 104f;

    private static readonly string[] RainbowBanners =
    {
        "piece_banner02",
        "piece_banner04",
        "piece_banner05",
        "piece_banner08",
        "piece_banner09",
        "piece_banner10",
    };

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: MinRainbowSpan, maxSpan: MaxRainbowSpan, minClearance: 0f, maxPierHeight: 20f, weight: 1.2f, Solve, isHighArch: true, fitFilter: Fits);

    public static bool Fits(in BridgeKitContext ctx) => FitsHighArchKit(ctx, minSpan: MinRainbowSpan);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV) =>
        s_shape.Solve(ctx, groundAtUV);

    private static readonly Shape s_shape = new();

    private sealed class Shape : HighArchKit
    {
        protected override int Tag => 2800;
        protected override float? PlanFlankHalfU => 1.15f;
        protected override string StepPrefab => "wood_stair";
        protected override float BankRailV => 2.0f;
        protected override float SplitFlankTopOverDeck => 6.2f;
        protected override float SplitFlankHalfU => 1.15f;

        protected override void Pier(List<BridgePieceSpec> list, float pu, float surfY, float capU, bool onRamp,
            Func<float, float, float> groundAtUV, float deckH, float hPier) =>
            AddPier(list, pu, surfY, capU, groundAtUV, deckH, hPier);

        protected override void Tower(List<BridgePieceSpec> list, in CrossingParams p, float pu, float y, int pierIndex) =>
            AddCeremonialArchPortal(list, pu, y, p, bannerIndex: pierIndex, tall: true);

        protected override void Gate(List<BridgePieceSpec> list, in CrossingParams p, float pu, float deckH, int pierIndex) =>
            AddCeremonialArchPortal(list, pu, deckH, p, bannerIndex: pierIndex, tall: false);

        protected override void BankRail(List<BridgePieceSpec> list, float pu, float deckH, float hPier)
        {
            SplitRail(list, pu, deckH, hPier);
            list.Add(Piece("piece_groundtorch", pu, -2.0f, deckH + 2.05f, 0f, RoleFlair, hPier));
            list.Add(Piece("piece_groundtorch", pu, 2.0f, deckH + 2.05f, 0f, RoleFlair, hPier));
        }

        protected override void SplitRail(List<BridgePieceSpec> list, float pu, float deckH, float hPier)
        {
            list.Add(Piece("darkwood_pole", pu, -2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
            list.Add(Piece("darkwood_pole", pu, 2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
        }

        protected override void Bay(List<BridgePieceSpec> list, in CrossingParams p, float u, float y, float h, bool crown) =>
            AddDeckBay(list, u, y, p, h, includeTransverse: crown, checkSideRail: !crown);

        /// <summary>A crown bay, with a banner pair on darkwood posts every second bay.</summary>
        protected override void CrownBay(List<BridgePieceSpec> list, in CrossingParams p, float u, float topY, float h, int bayIndex)
        {
            Bay(list, p, u, topY, h, crown: true);
            if (bayIndex % 2 == 0 && SurvivesWeathered(p, u, 2.0f, Tag + 34, 0.80f))
            {
                string banner = RainbowBanners[(bayIndex / 2) % RainbowBanners.Length];
                SplitRail(list, u, topY, h);
                list.Add(Piece(banner, u, -2.05f, topY + 1.45f, 0f, RoleFlair, h));
                list.Add(Piece(banner, u, 2.05f, topY + 1.45f, 180f, RoleFlair, h));
            }
        }

        protected override void Spine(List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, float h, int k) =>
            AddHighArchWoodIronStepSpine(list, uStep, stepY, isNear, h, outerV: 1.8f);

        protected override void RampRail(List<BridgePieceSpec> list, in CrossingParams p, float uStep, float stepY, bool isNear, int k, float h, int tag) =>
            AddRampRail(list, uStep, stepY, isNear, k, p, h, tag);

        protected override void CrownEnd(List<BridgePieceSpec> list, float cu, float topY, float h) =>
            BankRail(list, cu, topY, h);
    }

    private static void AddPier(
        List<BridgePieceSpec> list, float pu, float surfY, float capU,
        Func<float, float, float> groundAtUV, float fallbackDeckH, float hPier)
    {
        float gL = SampleMinGround(groundAtUV, pu, -1.8f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float gC = SampleMinGround(groundAtUV, pu, 0.0f, 1.0f, 1.0f, fallbackDeckH - 6f);
        float gR = SampleMinGround(groundAtUV, pu, 1.8f, 1.0f, 1.0f, fallbackDeckH - 6f);

        AddWoodIronPoleStack(list, pu, -1.8f, surfY - 1.15f, gL, hPier);
        AddWoodIronPoleStack(list, pu, 0.0f, surfY - 1.15f, gC, hPier);
        AddWoodIronPoleStack(list, pu, 1.8f, surfY - 1.15f, gR, hPier);

        // Darkwood outer pilings hugging the iron shafts.
        for (float y = surfY - 2.0f; y >= gL - 1.5f; y -= 4f)
            list.Add(Piece("darkwood_pole4", pu, -2.0f, y, 0f, RolePost, hPier));
        for (float y = surfY - 2.0f; y >= gR - 1.5f; y -= 4f)
            list.Add(Piece("darkwood_pole4", pu, 2.0f, y, 0f, RolePost, hPier));

        list.Add(Piece("woodiron_beam", capU, -1.0f, surfY - 0.20f, 0f, RoleBeam, hPier));
        list.Add(Piece("woodiron_beam", capU, 1.0f, surfY - 0.20f, 0f, RoleBeam, hPier));
        list.Add(Piece("darkwood_beam4x4", capU, 0.0f, surfY - 0.45f, 0f, RoleBeam, hPier));
    }

    private static void AddDeckBay(
        List<BridgePieceSpec> list, float u, float y, in CrossingParams p, float hDeck,
        bool includeTransverse, bool checkSideRail)
    {
        AddHighArchDeckStringers(list, u, y - 0.15f, "woodiron_beam", hDeck, 1.8f, includeTransverse);
        list.Add(Piece("wood_floor", u, -1.0f, y, 0f, RoleDeck, hDeck));
        list.Add(Piece("wood_floor", u, 1.0f, y, 0f, RoleDeck, hDeck));

        if (!checkSideRail || !p.BlockedForSideRail(u))
        {
            // Plains biome-clean filigree balustrade: darkwood_decowall (1 m wide, bottom-origin Y = 0..2 m -> sits cleanly at y).
            if (SurvivesWeathered(p, u, -2.0f, 2812, 0.80f))
            {
                list.Add(Piece("darkwood_decowall", u - 0.5f, -2.0f, y, 90f, RoleParapet, hDeck));
                list.Add(Piece("darkwood_decowall", u + 0.5f, -2.0f, y, 90f, RoleParapet, hDeck));
                list.Add(Piece("darkwood_beam", u, -2.0f, y + 1.75f, 90f, RoleParapet, hDeck));
            }
            if (SurvivesWeathered(p, u, 2.0f, 2813, 0.80f))
            {
                list.Add(Piece("darkwood_decowall", u - 0.5f, 2.0f, y, 90f, RoleParapet, hDeck));
                list.Add(Piece("darkwood_decowall", u + 0.5f, 2.0f, y, 90f, RoleParapet, hDeck));
                list.Add(Piece("darkwood_beam", u, 2.0f, y + 1.75f, 90f, RoleParapet, hDeck));
            }
        }
    }

    private static void AddRampRail(
        List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, int stepIdx, in CrossingParams p, float h, int tagBase)
    {
        float yaw = isNear ? -90f : 90f;
        float postU = isNear ? uStep - 1f : uStep + 1f;
        if (SurvivesWeathered(p, uStep, -2.0f, tagBase, 0.82f))
        {
            list.Add(Piece("darkwood_beam_26", uStep, -2.0f, stepY + 0.30f, yaw, RoleParapet, h));
            list.Add(Piece("darkwood_beam_26", uStep, -2.0f, stepY + 1.15f, yaw, RoleParapet, h));
            list.Add(Piece("darkwood_pole", postU, -2.0f, stepY + 0.90f, 0f, RoleRailingPost, h));
            if (stepIdx % 3 == 1)
                list.Add(Piece(RainbowBanners[stepIdx % RainbowBanners.Length], postU, -2.05f, stepY + 1.30f, 0f, RoleFlair, h));
        }
        if (SurvivesWeathered(p, uStep, 2.0f, tagBase + 1, 0.82f))
        {
            list.Add(Piece("darkwood_beam_26", uStep, 2.0f, stepY + 0.30f, yaw, RoleParapet, h));
            list.Add(Piece("darkwood_beam_26", uStep, 2.0f, stepY + 1.15f, yaw, RoleParapet, h));
            list.Add(Piece("darkwood_pole", postU, 2.0f, stepY + 0.90f, 0f, RoleRailingPost, h));
            if (stepIdx % 3 == 1)
                list.Add(Piece(RainbowBanners[stepIdx % RainbowBanners.Length], postU, 2.05f, stepY + 1.30f, 180f, RoleFlair, h));
        }
    }

    private static void AddCeremonialArchPortal(
        List<BridgePieceSpec> list, float pu, float surfY, in CrossingParams p, int bannerIndex, bool tall)
    {
        float h = PieceHealth(p, pu, 0f, surfY + 2f, 2841);

        list.Add(Piece("woodiron_pole", pu, -1.9f, surfY + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("woodiron_pole", pu, 1.9f, surfY + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("woodiron_pole", pu, -1.9f, surfY + 3.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("woodiron_pole", pu, 1.9f, surfY + 3.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("darkwood_pole4", pu, -2.0f, surfY + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("darkwood_pole4", pu, 2.0f, surfY + 2.0f, 0f, RoleRailingPost, h));

        if (tall)
        {
            list.Add(Piece("darkwood_pole", pu, -2.0f, surfY + 4.5f, 0f, RoleRailingPost, h));
            list.Add(Piece("darkwood_pole", pu, 2.0f, surfY + 4.5f, 0f, RoleRailingPost, h));
        }

        // Ceremonial twin darkwood_arch gateway (arm extends +X -> yaw=0 left inward, yaw=180 right inward).
        float lintelY = tall ? surfY + 4.45f : surfY + 3.75f;
        list.Add(Piece("darkwood_beam4x4", pu, 0.0f, lintelY, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 2842, WeatheredKeepStandard))
        {
            list.Add(Piece("darkwood_arch", pu, -2.0f, lintelY - 1.90f, 0f, RoleParapet, h));
            list.Add(Piece("darkwood_arch", pu, 2.0f, lintelY - 1.90f, 180f, RoleParapet, h));
            list.Add(Piece("darkwood_raven", pu, -1.95f, lintelY + 0.30f, -90f, RoleFlair, h));
            list.Add(Piece("darkwood_raven", pu, 1.95f, lintelY + 0.30f, 90f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch", pu, -2.0f, surfY + 2.05f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch", pu, 2.0f, surfY + 2.05f, 0f, RoleFlair, h));

            string banner = RainbowBanners[Math.Abs(bannerIndex) % RainbowBanners.Length];
            list.Add(Piece(banner, pu, -2.05f, surfY + 3.0f, 0f, RoleFlair, h));
            list.Add(Piece(banner, pu, 2.05f, surfY + 3.0f, 180f, RoleFlair, h));
        }
    }
}
