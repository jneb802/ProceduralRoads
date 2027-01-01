// Credit: Inspired by Val-Con 2026 Showcase (#36, #37, #46 Pure Vaulted Stone-Arch Creek Footbridge).
// Adapted for ProceduralRoads ParametricBridgeKits with hidden woodiron tension spine, vaulted stone_arch underside, and SupportGraph verification.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Community;

/// <summary>
/// Vaulted stone-arch masonry creek bridge inspired by Val-Con 2026 Showcase (<c>#36</c>, <c>#37</c>, <c>#46</c>).
/// Preserves the authentic original palette (<c>stone_arch</c> scalloped vaults, <c>stone_wall_4x2</c> abutments,
/// <c>stone_wall_2x1</c> curb walls, and <c>stone_floor_2x2</c> roadway at <c>y = deckH - 0.5</c> over a hidden
/// <c>woodiron_beam</c>/<c>woodiron_pole</c> tension spine clearing creeks up to 16 m pierlessly), gated strictly
/// to Iron-era biomes (<c>Swamp,Mountain,Plains</c>).
/// </summary>
internal static class ValconStoneArchFootbridge
{
    public const string KitId = "valcon_stone_arch_footbridge";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 10f, maxSpan: 26f, minClearance: 0f, maxPierHeight: 12f, weight: 1.0f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        var p = new CrossingParams(ctx);
        var segs = ComputeSegments(p, flankTopOverDeck: 2.2f, flankHalfU: 1.05f);
        if (segs.Count == 0) return Array.Empty<BridgePieceSpec>();

        var list = new List<BridgePieceSpec>(260);
        float deckH = p.DeckH;

        for (int s = 0; s < segs.Count; s++)
        {
            Segment seg = segs[s];
            float span = seg.EndU - seg.StartU;

            // Leave a dramatic pierless vaulted center arch over the creek (up to 16 m clear span via woodiron_beam spine).
            var piers = new List<float>();
            if (p.HasUnderDeckShipWay)
            {
                piers = PlanSegmentPiers(seg, p, maxBay: 8f, pierHalfU: 1.05f);
            }
            else if (span <= 14.5f)
            {
                piers.Add(seg.StartU);
                piers.Add(seg.EndU);
            }
            else
            {
                // Bank abutments + inset arch-spring piers leaving a clear central vaulted span over water.
                piers.Add(seg.StartU);
                piers.Add(seg.StartU + 4f);
                piers.Add(seg.EndU - 4f);
                piers.Add(seg.EndU);
            }

            // 1. Stone abutments & arch-spring piers reinforced internally by woodiron_pole.
            for (int i = 0; i < piers.Count; i++)
            {
                float pu = piers[i];
                float hPier = PieceHealth(p, pu, 0f, deckH, 2301);
                float gL = SampleMinGround(groundAtUV, pu, -1.5f, 1.0f, 1.0f, deckH - 5f);
                float gC = SampleMinGround(groundAtUV, pu, 0.0f, 1.0f, 1.0f, deckH - 5f);
                float gR = SampleMinGround(groundAtUV, pu, 1.5f, 1.0f, 1.0f, deckH - 5f);
                float minG = Math.Min(gC, Math.Min(gL, gR));

                AddWoodIronPoleStack(list, pu, -1.5f, deckH - 2.0f, gL, hPier);
                AddWoodIronPoleStack(list, pu, 0.0f, deckH - 2.0f, gC, hPier);
                AddWoodIronPoleStack(list, pu, 1.5f, deckH - 2.0f, gR, hPier);

                float capU = InsetEndCapU(pu, seg);
                list.Add(Piece("woodiron_beam", capU, -1.0f, deckH - 1.0f, 0f, RoleBeam, hPier));
                list.Add(Piece("woodiron_beam", capU, 1.0f, deckH - 1.0f, 0f, RoleBeam, hPier));

                for (float y = deckH - 2.0f; y >= minG - 1.5f; y -= 2f)
                    list.Add(Piece("stone_wall_4x2", pu, 0.0f, y, 0f, RolePost, hPier));

                // Springing stone_arch vaults (+X tall end: yaw=+90 springs +u, yaw=-90 springs -u).
                if (i + 1 < piers.Count)
                {
                    float bayLen = piers[i + 1] - pu;
                    if (bayLen >= 3.5f)
                    {
                        list.Add(Piece("woodiron_beam", pu + 1.0f, -1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
                        list.Add(Piece("woodiron_beam", pu + 1.0f, 1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
                        list.Add(Piece("stone_arch", pu + 1.0f, -1.5f, deckH - 1.5f, 90f, RoleBeam, hPier));
                        list.Add(Piece("stone_arch", pu + 1.0f, 1.5f, deckH - 1.5f, 90f, RoleBeam, hPier));
                        if (bayLen >= 7.5f)
                        {
                            // Second scalloped vault course extending the graceful stone arch curve over the center span.
                            list.Add(Piece("stone_arch", pu + 2.5f, -1.5f, deckH - 1.5f, 90f, RoleBeam, hPier));
                            list.Add(Piece("stone_arch", pu + 2.5f, 1.5f, deckH - 1.5f, 90f, RoleBeam, hPier));
                        }
                    }
                }
                if (i > 0)
                {
                    float bayLen = pu - piers[i - 1];
                    if (bayLen >= 3.5f)
                    {
                        list.Add(Piece("woodiron_beam", pu - 1.0f, -1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
                        list.Add(Piece("woodiron_beam", pu - 1.0f, 1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
                        list.Add(Piece("stone_arch", pu - 1.0f, -1.5f, deckH - 1.5f, -90f, RoleBeam, hPier));
                        list.Add(Piece("stone_arch", pu - 1.0f, 1.5f, deckH - 1.5f, -90f, RoleBeam, hPier));
                        if (bayLen >= 7.5f)
                        {
                            list.Add(Piece("stone_arch", pu - 2.5f, -1.5f, deckH - 1.5f, -90f, RoleBeam, hPier));
                            list.Add(Piece("stone_arch", pu - 2.5f, 1.5f, deckH - 1.5f, -90f, RoleBeam, hPier));
                        }
                    }
                }

                // Low corner plinths on piers (strictly inside 4 m envelope, never blocking stair entry).
                bool isEnd = i == 0 || i == piers.Count - 1;
                if (!p.BlockedForSideRail(pu) && (!isEnd || !p.BlockedForOverheadGate(pu)) && SurvivesWeathered(p, pu, 1.75f, 2311, WeatheredKeepStandard))
                {
                    list.Add(Piece("stone_wall_1x1", pu, -BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapet, hPier));
                    list.Add(Piece("stone_wall_1x1", pu, BridgeLayout.DeckHalfWidth, deckH + 1.5f, 0f, RoleParapet, hPier));
                }
            }

            // 2. Wood-iron tension spine, stone_floor_2x2 roadway (y = deckH - 0.5 -> 0.00 m lip), and stone curb walls.
            for (float u = seg.StartU + 1f; u < seg.EndU; u += 2f)
            {
                float hDeck = PieceHealth(p, u, 0f, deckH, 2321);

                list.Add(Piece("woodiron_beam", u, -1.75f, deckH - 1.0f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, -1.0f, deckH - 1.0f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.0f, deckH - 1.0f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.75f, deckH - 1.0f, 90f, RoleBeam, hDeck));
                // Upper edge iron beams embedded flush at deck edge so masonry curbs draw direct Iron support across clear center arch.
                list.Add(Piece("woodiron_beam", u, -1.75f, deckH - 0.15f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.75f, deckH - 0.15f, 90f, RoleBeam, hDeck));

                list.Add(Piece("stone_floor_2x2", u, -1.0f, deckH - 0.5f, 0f, RoleDeck, hDeck));
                list.Add(Piece("stone_floor_2x2", u, 1.0f, deckH - 0.5f, 0f, RoleDeck, hDeck));

                if (!p.BlockedForSideRail(u))
                {
                    if (SurvivesWeathered(p, u, -1.75f, 2331, 0.82f))
                        list.Add(Piece("stone_wall_2x1", u, -BridgeLayout.DeckHalfWidth, deckH + 0.5f, 90f, RoleParapet, hDeck));
                    if (SurvivesWeathered(p, u, 1.75f, 2332, 0.82f))
                        list.Add(Piece("stone_wall_2x1", u, BridgeLayout.DeckHalfWidth, deckH + 0.5f, 90f, RoleParapet, hDeck));
                }
            }
        }

        if (p.Weathered)
            PruneFailingOrnaments(list, ctx, groundAtUV, WeatheredOrnamentShare, out _);

        return list;
    }
}
