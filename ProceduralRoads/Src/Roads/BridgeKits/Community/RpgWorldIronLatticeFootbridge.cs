// Credit: Inspired by NineByte Adventure Map / RPGWorld (#82, #89, #79, #83, #88 Iron-Lattice Arched Timber Creek Footbridge).
// Adapted for ProceduralRoads ParametricBridgeKits with terrain-adaptive piers, ship clearance, and SupportGraph verification.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Community;

/// <summary>
/// Arched timber creek footbridge with wrought-iron <c>iron_wall_1x1</c> balustrades and <c>woodiron_beam</c> stringers,
/// inspired by NineByte Adventure Map (<c>RPGWorld</c> <c>#82</c> family — 5 stamped crossings).
/// Features a 1 m humpback arch on continuous spans &gt;= 12 m and a crisp level iron-lattice layout on short or ship-split spans.
/// </summary>
internal static class RpgWorldIronLatticeFootbridge
{
    public const string KitId = "rpgworld_iron_lattice_footbridge";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 10f, maxSpan: 28f, minClearance: 0f, maxPierHeight: 12f, weight: 1.0f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        var p = new CrossingParams(ctx);
        float len = (float)Math.Floor(p.Length / 2f + 0.001f) * 2f;
        if (len < 4f) return Array.Empty<BridgePieceSpec>();

        if (!p.OpenGap && !p.HasUnderDeckShipWay && len >= 12f)
            return SolveArched(p, len, ctx, groundAtUV);

        return SolveLevel(p, ctx, groundAtUV);
    }

    private static IReadOnlyList<BridgePieceSpec> SolveArched(in CrossingParams p, float len, in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        var list = new List<BridgePieceSpec>(240);
        float deckH = p.DeckH;
        float crownY = deckH + 1.0f;

        float SurfaceAt(float u)
        {
            if (u <= 2.01f || u >= len - 2.01f) return deckH;
            if (u >= 3.99f && u <= len - 3.99f) return crownY;
            return deckH;
        }

        var piers = new List<float>();
        void AddPierU(float u)
        {
            if (u < -0.01f || u > len + 0.01f) return;
            for (int i = 0; i < piers.Count; i++)
                if (Math.Abs(piers[i] - u) < 0.5f) return;
            piers.Add(u);
        }

        AddPierU(0f);
        AddPierU(2f);
        AddPierU(4f);
        for (float u = 8f; u <= len - 6f; u += 4f) AddPierU(u);
        AddPierU(len - 4f);
        AddPierU(len - 2f);
        AddPierU(len);
        piers.Sort();

        for (int i = 0; i < piers.Count; i++)
        {
            float pu = piers[i];
            float surfY = SurfaceAt(pu);
            float hPier = PieceHealth(p, pu, 0f, surfY, 2201);
            AddPier(list, pu, surfY, InsetEndCapU(pu, len), groundAtUV, deckH, hPier);

            bool isShoulder = Math.Abs(pu - 4f) < 0.1f || Math.Abs(pu - (len - 4f)) < 0.1f;
            if (!p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 2.0f, 2205, WeatheredKeepStandard))
            {
                list.Add(Piece("wood_pole2", pu, -2.0f, surfY + 1.0f, 0f, RoleRailingPost, hPier));
                list.Add(Piece("wood_pole2", pu, 2.0f, surfY + 1.0f, 0f, RoleRailingPost, hPier));
                if (isShoulder && SurvivesWeathered(p, pu, -2.0f, 2206, 0.78f))
                {
                    list.Add(Piece("piece_groundtorch", pu, -2.0f, surfY + 2.05f, 0f, RoleFlair, hPier));
                    list.Add(Piece("piece_groundtorch", pu, 2.0f, surfY + 2.05f, 0f, RoleFlair, hPier));
                }
            }
        }

        foreach (float u in new[] { 1f, len - 1f })
        {
            float hDeck = PieceHealth(p, u, 0f, deckH, 2211);
            AddDeckBay(list, u, deckH, p, hDeck, checkSideRail: true);
        }

        AddRampBay(list, 3f, deckH, isNear: true, p, PieceHealth(p, 3f, 0f, deckH, 2221));
        AddRampBay(list, len - 3f, deckH, isNear: false, p, PieceHealth(p, len - 3f, 0f, deckH, 2222));

        for (float u = 5f; u < len - 4f; u += 2f)
        {
            float hCrown = PieceHealth(p, u, 0f, crownY, 2231);
            AddDeckBay(list, u, crownY, p, hCrown, checkSideRail: false);
        }

        if (p.Weathered)
            PruneFailingOrnaments(list, ctx, groundAtUV, WeatheredOrnamentShare, out _);

        return list;
    }

    private static void AddPier(
        List<BridgePieceSpec> list, float pu, float surfY, float capU,
        Func<float, float, float> groundAtUV, float fallbackDeckH, float hPier)
    {
        float gL = SampleMinGround(groundAtUV, pu, -1.8f, 0.9f, 0.9f, fallbackDeckH - 5f);
        float gC = SampleMinGround(groundAtUV, pu, 0.0f, 0.9f, 0.9f, fallbackDeckH - 5f);
        float gR = SampleMinGround(groundAtUV, pu, 1.8f, 0.9f, 0.9f, fallbackDeckH - 5f);

        AddWoodIronPoleStack(list, pu, -1.8f, surfY - 1.1f, gL, hPier);
        AddWoodIronPoleStack(list, pu, 0.0f, surfY - 1.1f, gC, hPier);
        AddWoodIronPoleStack(list, pu, 1.8f, surfY - 1.1f, gR, hPier);

        // Timber outer sheathing poles hugging the woodiron_pole core.
        for (float y = surfY - 1.0f; y >= gL - 1.5f; y -= 2f)
            list.Add(Piece("wood_pole2", pu, -2.0f, y, 0f, RolePost, hPier));
        for (float y = surfY - 1.0f; y >= gR - 1.5f; y -= 2f)
            list.Add(Piece("wood_pole2", pu, 2.0f, y, 0f, RolePost, hPier));

        list.Add(Piece("woodiron_beam", capU, -1.0f, surfY - 0.20f, 0f, RoleBeam, hPier));
        list.Add(Piece("woodiron_beam", capU, 1.0f, surfY - 0.20f, 0f, RoleBeam, hPier));
    }

    private static void AddDeckBay(List<BridgePieceSpec> list, float u, float y, in CrossingParams p, float h, bool checkSideRail)
    {
        list.Add(Piece("woodiron_beam", u, -1.8f, y - 0.15f, 90f, RoleBeam, h));
        list.Add(Piece("woodiron_beam", u, -1.0f, y - 0.15f, 90f, RoleBeam, h));
        list.Add(Piece("woodiron_beam", u, 1.0f, y - 0.15f, 90f, RoleBeam, h));
        list.Add(Piece("woodiron_beam", u, 1.8f, y - 0.15f, 90f, RoleBeam, h));

        list.Add(Piece("wood_floor", u, -1.0f, y, 0f, RoleDeck, h));
        list.Add(Piece("wood_floor", u, 1.0f, y, 0f, RoleDeck, h));

        if (!checkSideRail || !p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -2.0f, 2241, 0.80f))
            {
                // Wrought-iron iron_wall_1x1 lattice balustrade (bottom-origin Y = 0..1 m) capped by wood_beam top rail.
                list.Add(Piece("iron_wall_1x1", u - 0.5f, -2.0f, y, 90f, RoleParapet, h));
                list.Add(Piece("iron_wall_1x1", u + 0.5f, -2.0f, y, 90f, RoleParapet, h));
                list.Add(Piece("wood_beam", u, -2.0f, y + 1.05f, 90f, RoleParapet, h));
            }
            if (SurvivesWeathered(p, u, 2.0f, 2242, 0.80f))
            {
                list.Add(Piece("iron_wall_1x1", u - 0.5f, 2.0f, y, 90f, RoleParapet, h));
                list.Add(Piece("iron_wall_1x1", u + 0.5f, 2.0f, y, 90f, RoleParapet, h));
                list.Add(Piece("wood_beam", u, 2.0f, y + 1.05f, 90f, RoleParapet, h));
            }
        }
    }

    private static void AddRampBay(List<BridgePieceSpec> list, float uStep, float baseY, bool isNear, in CrossingParams p, float h)
    {
        AddHighArchWoodIronStepSpine(list, uStep, baseY, isNear, h, outerV: 1.8f);

        float stairYaw = isNear ? 180f : 0f;
        list.Add(Piece("wood_stair", uStep, -1.0f, baseY, stairYaw, RoleDeck, h));
        list.Add(Piece("wood_stair", uStep, 1.0f, baseY, stairYaw, RoleDeck, h));

        float railYaw = isNear ? -90f : 90f;
        if (SurvivesWeathered(p, uStep, -2.0f, 2251, 0.82f))
        {
            list.Add(Piece("wood_beam_26", uStep, -2.0f, baseY + 0.05f, railYaw, RoleParapet, h));
            list.Add(Piece("wood_beam_26", uStep, -2.0f, baseY + 1.00f, railYaw, RoleParapet, h));
        }
        if (SurvivesWeathered(p, uStep, 2.0f, 2252, 0.82f))
        {
            list.Add(Piece("wood_beam_26", uStep, 2.0f, baseY + 0.05f, railYaw, RoleParapet, h));
            list.Add(Piece("wood_beam_26", uStep, 2.0f, baseY + 1.00f, railYaw, RoleParapet, h));
        }
    }

    private static IReadOnlyList<BridgePieceSpec> SolveLevel(in CrossingParams p, in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        var segs = ComputeSegments(p, flankTopOverDeck: 2.5f, flankHalfU: 0.55f);
        if (segs.Count == 0) return Array.Empty<BridgePieceSpec>();

        var list = new List<BridgePieceSpec>(200);
        float deckH = p.DeckH;

        for (int s = 0; s < segs.Count; s++)
        {
            Segment seg = segs[s];
            List<float> piers = PlanSegmentPiers(seg, p, maxBay: 4f);

            for (int i = 0; i < piers.Count; i++)
            {
                float pu = piers[i];
                float hPier = PieceHealth(p, pu, 0f, deckH, 2261);
                AddPier(list, pu, deckH, InsetEndCapU(pu, seg), groundAtUV, deckH, hPier);

                if (!p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 2.0f, 2265, WeatheredKeepStandard))
                {
                    list.Add(Piece("wood_pole2", pu, -2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
                    list.Add(Piece("wood_pole2", pu, 2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
                    bool isGapFlank = (seg.NearEndIsGapEdge && i == 0) || (seg.FarEndIsGapEdge && i == piers.Count - 1);
                    if (isGapFlank && SurvivesWeathered(p, pu, -2.0f, 2266, 0.78f))
                    {
                        list.Add(Piece("piece_groundtorch", pu, -2.0f, deckH + 2.05f, 0f, RoleFlair, hPier));
                        list.Add(Piece("piece_groundtorch", pu, 2.0f, deckH + 2.05f, 0f, RoleFlair, hPier));
                    }
                }
            }

            for (float u = seg.StartU + 1f; u < seg.EndU; u += 2f)
            {
                float hDeck = PieceHealth(p, u, 0f, deckH, 2271);
                AddDeckBay(list, u, deckH, p, hDeck, checkSideRail: true);
            }
        }

        if (p.Weathered)
            PruneFailingOrnaments(list, ctx, groundAtUV, WeatheredOrnamentShare, out _);

        return list;
    }
}
