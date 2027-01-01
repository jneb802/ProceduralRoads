// Credit: Inspired by NineByte Adventure Map / RPGWorld (#84, #18, #80, #145, #492 Scalable Multi-Arch Roman Stone Viaduct).
// Adapted for ProceduralRoads ParametricBridgeKits with flexing multi-arch bays, woodiron cores, and SupportGraph verification.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Community;

/// <summary>
/// Scalable multi-arch Roman stone viaduct-style bridge inspired by NineByte Adventure Map (<c>RPGWorld</c> <c>#84</c> family —
/// 5 proven lengths across water and deep rivers).
/// Brings a grand multi-arch <c>stone_floor_2x2</c> / <c>stone_wall_2x1</c> / <c>stone_pillar</c> / <c>stone_arch</c>
/// bridge reinforced internally by <c>woodiron_pole</c>/<c>woodiron_beam</c> to Swamp, Mountain, and Plains
/// river crossings (with flexing 8 m -&gt; 6 m -&gt; 4 m bays verified via <see cref="ParametricBridgeKits.EvaluateSupport"/>).
/// </summary>
internal static class RpgWorldStoneViaduct
{
    public const string KitId = "rpgworld_stone_viaduct";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 16f, maxSpan: 110f, minClearance: 0f, maxPierHeight: 24f, weight: 1.1f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        var p = new CrossingParams(ctx);
        var segs = ComputeSegments(p, flankTopOverDeck: 3.0f, flankHalfU: 0.75f);
        if (segs.Count == 0) return Array.Empty<BridgePieceSpec>();

        return BestBaySpacing(ctx, groundAtUV, new[] { 8f, 6f, 4f }, bay => BuildViaduct(p, segs, groundAtUV, bay));
    }

    private static List<BridgePieceSpec> BuildViaduct(
        in CrossingParams p,
        List<Segment> segs,
        Func<float, float, float> groundAtUV,
        float maxBay)
    {
        var list = new List<BridgePieceSpec>(900);
        float deckH = p.DeckH;

        for (int s = 0; s < segs.Count; s++)
        {
            Segment seg = segs[s];
            List<float> piers = PlanSegmentPiers(seg, p, maxBay, pierHalfU: 0.75f);

            // 1. Multi-arch Roman stone_pillar piers cored internally by woodiron_pole.
            for (int i = 0; i < piers.Count; i++)
            {
                float pu = piers[i];
                float hPier = PieceHealth(p, pu, 0f, deckH, 2701);
                float gL = SampleMinGround(groundAtUV, pu, -1.25f, 1.0f, 1.0f, deckH - 10f);
                float gC = SampleMinGround(groundAtUV, pu, 0.0f, 1.0f, 1.0f, deckH - 10f);
                float gR = SampleMinGround(groundAtUV, pu, 1.25f, 1.0f, 1.0f, deckH - 10f);

                // Wood-iron vertical cores embedded directly inside the 3 stone_pillar shafts (strictly inside |v| <= 1.75).
                AddWoodIronPoleStack(list, pu, -1.25f, deckH - 2.0f, gL, hPier);
                AddWoodIronPoleStack(list, pu, 0.0f, deckH - 2.0f, gC, hPier);
                AddWoodIronPoleStack(list, pu, 1.25f, deckH - 2.0f, gR, hPier);

                float capU = InsetEndCapU(pu, seg);
                list.Add(Piece("woodiron_beam", capU, -1.0f, deckH - 1.0f, 0f, RoleBeam, hPier));
                list.Add(Piece("woodiron_beam", capU, 1.0f, deckH - 1.0f, 0f, RoleBeam, hPier));

                // Roman stone_pillar columns (1x2x1 m at v = -1.25, 0, +1.25 -> outer |v| = 1.75 <= 2.0).
                AddStonePillarStack(list, pu, -1.25f, deckH - 2.0f, gL, hPier);
                AddStonePillarStack(list, pu, 0.0f, deckH - 2.0f, gC, hPier);
                AddStonePillarStack(list, pu, 1.25f, deckH - 2.0f, gR, hPier);

                // Springing Roman semicircular stone_arch ribs into adjacent interior bays (never into ship gap).
                if (i + 1 < piers.Count && piers[i + 1] - pu >= 3.5f)
                {
                    list.Add(Piece("woodiron_beam", pu + 1.0f, -1.25f, deckH - 2.0f, 90f, RoleBeam, hPier));
                    list.Add(Piece("woodiron_beam", pu + 1.0f, 1.25f, deckH - 2.0f, 90f, RoleBeam, hPier));
                    list.Add(Piece("stone_arch", pu + 1.0f, -1.25f, deckH - 1.5f, 90f, RoleBeam, hPier));
                    list.Add(Piece("stone_arch", pu + 1.0f, 1.25f, deckH - 1.5f, 90f, RoleBeam, hPier));
                }
                if (i > 0 && pu - piers[i - 1] >= 3.5f)
                {
                    list.Add(Piece("woodiron_beam", pu - 1.0f, -1.25f, deckH - 2.0f, 90f, RoleBeam, hPier));
                    list.Add(Piece("woodiron_beam", pu - 1.0f, 1.25f, deckH - 2.0f, 90f, RoleBeam, hPier));
                    list.Add(Piece("stone_arch", pu - 1.0f, -1.25f, deckH - 1.5f, -90f, RoleBeam, hPier));
                    list.Add(Piece("stone_arch", pu - 1.0f, 1.25f, deckH - 1.5f, -90f, RoleBeam, hPier));
                }

                // Rhythmic pier-top stone bollards & torches (omitted over stair entries).
                if (!p.BlockedForOverheadGate(pu) && SurvivesWeathered(p, pu, 1.75f, 2711, 0.80f))
                {
                    list.Add(Piece("stone_wall_1x1", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapet, hPier));
                    list.Add(Piece("stone_wall_1x1", pu, BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapet, hPier));
                    if ((i % 2 == 0) && SurvivesWeathered(p, pu, -1.75f, 2712, 0.72f))
                    {
                        list.Add(Piece("piece_groundtorch", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.05f, 0f, RoleFlair, hPier));
                        list.Add(Piece("piece_groundtorch", pu, BridgeLayout.DeckHalfWidth, deckH + 2.05f, 0f, RoleFlair, hPier));
                    }
                }
            }

            // 2. Exact 4 m wide stone roadway (stone_floor_2x2 at deckH - 0.5 -> 0.00 m lip) + crenellated stone parapets.
            for (float u = seg.StartU + 1f; u < seg.EndU; u += 2f)
            {
                float hDeck = PieceHealth(p, u, 0f, deckH, 2721);

                list.Add(Piece("woodiron_beam", u, -1.75f, deckH - 1.0f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, -1.0f, deckH - 1.0f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.0f, deckH - 1.0f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.75f, deckH - 1.0f, 90f, RoleBeam, hDeck));
                // Upper edge iron beams flush at deck edges so parapet walls draw direct Iron support across every bay.
                list.Add(Piece("woodiron_beam", u, -1.75f, deckH - 0.15f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.75f, deckH - 0.15f, 90f, RoleBeam, hDeck));

                list.Add(Piece("stone_floor_2x2", u, -1.0f, deckH - 0.5f, 0f, RoleDeck, hDeck));
                list.Add(Piece("stone_floor_2x2", u, 1.0f, deckH - 0.5f, 0f, RoleDeck, hDeck));

                if (!p.BlockedForSideRail(u))
                {
                    if (SurvivesWeathered(p, u, -1.75f, 2731, 0.78f))
                        list.Add(Piece("stone_wall_2x1", u, -BridgeLayout.DeckHalfWidth, deckH + 0.5f, 90f, RoleParapet, hDeck));
                    if (SurvivesWeathered(p, u, 1.75f, 2732, 0.78f))
                        list.Add(Piece("stone_wall_2x1", u, BridgeLayout.DeckHalfWidth, deckH + 0.5f, 90f, RoleParapet, hDeck));
                }
            }
        }

        return list;
    }
}
