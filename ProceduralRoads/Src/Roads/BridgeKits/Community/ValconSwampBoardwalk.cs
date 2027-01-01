// Credit: Inspired by Val-Con 2026 Showcase (#219 family — 34 modular Swamp boardwalks) & NineByte Adventure Map / RPGWorld (#521).
// Adapted for ProceduralRoads ParametricBridgeKits with bog pilings, rot-proof woodiron stringers, and green-flame markers.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Community;

/// <summary>
/// Low modular sunken swamp timber &amp; wood-iron boardwalk inspired by Val-Con 2026 Showcase (<c>#219</c> family)
/// and NineByte Adventure Map (<c>RPGWorld</c> <c>#521</c>).
/// Features bog pilings (<c>woodiron_pole</c> + <c>wood_pole_log</c>), rot-proof <c>woodiron_beam</c> runners,
/// <c>wood_wall_log</c> curb sills, low <c>iron_wall_1x1</c> drainage/marsh balustrades, and eerie
/// <c>piece_groundtorch_green</c> beacon markers with zero towering overhead structures.
/// </summary>
internal static class ValconSwampBoardwalk
{
    public const string KitId = "valcon_swamp_boardwalk";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 8f, maxSpan: 40f, minClearance: 0f, maxPierHeight: 12f, weight: 1.1f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        var p = new CrossingParams(ctx);
        var segs = ComputeSegments(p, flankTopOverDeck: 2.5f, flankHalfU: 0.55f);
        if (segs.Count == 0) return Array.Empty<BridgePieceSpec>();

        var list = new List<BridgePieceSpec>(320);
        float deckH = p.DeckH;

        for (int s = 0; s < segs.Count; s++)
        {
            Segment seg = segs[s];
            List<float> piers = PlanSegmentPiers(seg, p, maxBay: 4f);

            for (int i = 0; i < piers.Count; i++)
            {
                float pu = piers[i];
                float hPier = PieceHealth(p, pu, 0f, deckH, 2401);
                float gL = SampleMinGround(groundAtUV, pu, -1.8f, 0.9f, 0.9f, deckH - 5f);
                float gC = SampleMinGround(groundAtUV, pu, 0.0f, 0.9f, 0.9f, deckH - 5f);
                float gR = SampleMinGround(groundAtUV, pu, 1.8f, 0.9f, 0.9f, deckH - 5f);

                // Wood-iron bog pilings wrapped by weathered core-wood posts.
                AddWoodIronPoleStack(list, pu, -1.8f, deckH - 1.1f, gL, hPier);
                AddWoodIronPoleStack(list, pu, 0.0f, deckH - 1.1f, gC, hPier);
                AddWoodIronPoleStack(list, pu, 1.8f, deckH - 1.1f, gR, hPier);
                AddCoreWoodPoleStack(list, pu, -2.0f, deckH, gL, hPier);
                AddCoreWoodPoleStack(list, pu, 2.0f, deckH, gR, hPier);

                float capU = InsetEndCapU(pu, seg);
                list.Add(Piece("woodiron_beam", capU, -1.0f, deckH - 0.20f, 0f, RoleBeam, hPier));
                list.Add(Piece("woodiron_beam", capU, 1.0f, deckH - 0.20f, 0f, RoleBeam, hPier));
                list.Add(Piece("wood_wall_log_4x0.5", capU, 0.0f, deckH - 0.30f, 0f, RoleBeam, hPier));

                bool isGapFlank = (seg.NearEndIsGapEdge && i == 0) || (seg.FarEndIsGapEdge && i == piers.Count - 1);
                bool showTorch = isGapFlank || (i % 2 == 0);
                if (!p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 2.0f, 2411, WeatheredKeepStandard))
                {
                    list.Add(Piece("wood_pole_log", pu, -2.0f, deckH + 0.95f, 0f, RoleRailingPost, hPier));
                    list.Add(Piece("wood_pole_log", pu, 2.0f, deckH + 0.95f, 0f, RoleRailingPost, hPier));
                    if (showTorch && SurvivesWeathered(p, pu, -2.0f, 2412, 0.76f))
                    {
                        list.Add(Piece("piece_groundtorch_green", pu, -2.0f, deckH + 2.00f, 0f, RoleFlair, hPier));
                        list.Add(Piece("piece_groundtorch_green", pu, 2.0f, deckH + 2.00f, 0f, RoleFlair, hPier));
                    }
                }
            }

            for (float u = seg.StartU + 1f; u < seg.EndU; u += 2f)
            {
                float hDeck = PieceHealth(p, u, 0f, deckH, 2421);

                list.Add(Piece("woodiron_beam", u, -1.8f, deckH - 0.15f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, -1.0f, deckH - 0.15f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.0f, deckH - 0.15f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.8f, deckH - 0.15f, 90f, RoleBeam, hDeck));

                list.Add(Piece("wood_floor", u, -1.0f, deckH, 0f, RoleDeck, hDeck));
                list.Add(Piece("wood_floor", u, 1.0f, deckH, 0f, RoleDeck, hDeck));

                if (!p.BlockedForSideRail(u))
                {
                    if (SurvivesWeathered(p, u, -2.0f, 2431, 0.78f))
                    {
                        list.Add(Piece("wood_wall_log", u, -1.95f, deckH + 0.15f, 90f, RoleParapet, hDeck));
                        list.Add(Piece("iron_wall_1x1", u - 0.5f, -2.0f, deckH, 90f, RoleParapet, hDeck));
                        list.Add(Piece("iron_wall_1x1", u + 0.5f, -2.0f, deckH, 90f, RoleParapet, hDeck));
                        list.Add(Piece("wood_beam", u, -2.0f, deckH + 1.05f, 90f, RoleParapet, hDeck));
                    }
                    if (SurvivesWeathered(p, u, 2.0f, 2432, 0.78f))
                    {
                        list.Add(Piece("wood_wall_log", u, 1.95f, deckH + 0.15f, 90f, RoleParapet, hDeck));
                        list.Add(Piece("iron_wall_1x1", u - 0.5f, 2.0f, deckH, 90f, RoleParapet, hDeck));
                        list.Add(Piece("iron_wall_1x1", u + 0.5f, 2.0f, deckH, 90f, RoleParapet, hDeck));
                        list.Add(Piece("wood_beam", u, 2.0f, deckH + 1.05f, 90f, RoleParapet, hDeck));
                    }
                }
            }
        }

        if (p.Weathered)
            PruneFailingOrnaments(list, ctx, groundAtUV, WeatheredOrnamentShare, out _);

        return list;
    }
}
