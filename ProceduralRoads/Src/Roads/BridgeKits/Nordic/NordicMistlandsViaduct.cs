// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Mistlands_*).
// Adapted for ProceduralRoads ParametricBridgeKits with flexing bays, cliff_mistlands2 rock mounds, and SupportGraph verification.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Mistlands high Dvergr-Nordic viaduct (<c>isViaduct = true</c>, up to 36 m pier height).
/// Features flexing pier bay spacing (12 m -&gt; 10 m -&gt; 8 m) verified via <see cref="ParametricBridgeKits.EvaluateSupport"/>,
/// exact 4 m wide <c>blackmarble_floor</c> roadway (<c>y = deckH - 0.5</c>), <c>blackmarble_column_3</c> +
/// <c>blackmarble_2x2_enforced</c> piers with <c>woodiron_pole</c> cores, deep-canyon <c>cliff_mistlands2</c>
/// rock mounds (<c>RoleMound = 7</c>), and full under-deck &amp; open-gap ship clearance.
/// </summary>
internal static class NordicMistlandsViaduct
{
    public const string KitId = "nordic_mistlands_viaduct";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: true, minSpan: 16f, maxSpan: 140f, minClearance: 8f, maxPierHeight: 36f, weight: 1.25f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        var p = new CrossingParams(ctx);
        var segs = ComputeSegments(p, flankTopOverDeck: 3.0f, flankHalfU: 1.05f);
        if (segs.Count == 0) return Array.Empty<BridgePieceSpec>();

        return BestBaySpacing(ctx, groundAtUV, new[] { 12f, 10f, 8f }, bay => BuildViaduct(p, segs, groundAtUV, bay));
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
            List<float> piers = PlanSegmentPiers(seg, p, maxBay, pierHalfU: 1.05f);

            for (int i = 0; i < piers.Count; i++)
            {
                float pu = piers[i];
                float hPier = PieceHealth(p, pu, 0f, deckH, 601);

                float gL = SampleMinGround(groundAtUV, pu, -1.0f, 1.2f, 1.2f, deckH - 12f);
                float gR = SampleMinGround(groundAtUV, pu, 1.0f, 1.2f, 1.2f, deckH - 12f);
                float minG = Math.Min(gL, gR);
                float drop = deckH - minG;

                bool hasMound = false;
                float rockU = 0f, rockV = 0f, rockY = 0f, rockScale = 1f;
                if (drop > 20f)
                {
                    rockScale = drop >= 27.0f ? 1.15f : (drop >= 23.5f ? 1.0f : 0.75f);
                    if (TryGetPierRockPeakOffset(rockScale, out float peakX, out float peakZ, out _))
                    {
                        rockU = pu - peakZ;
                        rockV = -peakX;
                        rockY = minG - 1.0f;
                        list.Add(RockMound(rockU, rockV, rockY, rockScale, yaw: 0f));
                        hasMound = true;
                    }
                }

                float EffectiveGround(float su, float sv, float baseG)
                {
                    float g = baseG;
                    if (hasMound)
                    {
                        float top = SamplePierRockTop(sv - rockV, su - rockU, rockScale);
                        if (!float.IsNaN(top))
                            g = Math.Max(g, rockY + top);
                    }
                    return g;
                }

                float effL = EffectiveGround(pu, -1.0f, gL);
                float effR = EffectiveGround(pu, 1.0f, gR);
                float effMin = Math.Min(effL, effR);

                AddWoodIronPoleStack(list, pu, -1.0f, deckH - 2.0f, effL, hPier);
                AddWoodIronPoleStack(list, pu, 1.0f, deckH - 2.0f, effR, hPier);

                float capU = InsetEndCapU(pu, seg);
                list.Add(Piece("woodiron_beam", capU, -1.0f, deckH - 1.0f, 0f, RoleBeam, hPier));
                list.Add(Piece("woodiron_beam", capU, 1.0f, deckH - 1.0f, 0f, RoleBeam, hPier));

                float topBlockY = deckH - 2.0f;
                list.Add(Piece("blackmarble_2x2_enforced", pu, -1.0f, topBlockY, 0f, RolePost, hPier));
                list.Add(Piece("blackmarble_2x2_enforced", pu, 1.0f, topBlockY, 0f, RolePost, hPier));

                float curTop = topBlockY - 1.0f;
                while (curTop > effMin - 1.0f)
                {
                    float remaining = curTop - effMin;
                    if (remaining >= 7.5f)
                    {
                        float colCenterY = curTop - 4.0f;
                        list.Add(Piece("blackmarble_column_3", pu, -1.0f, colCenterY, 0f, RolePost, hPier));
                        list.Add(Piece("blackmarble_column_3", pu, 1.0f, colCenterY, 0f, RolePost, hPier));
                        curTop -= 8.0f;
                    }
                    else
                    {
                        float blkCenterY = curTop - 1.0f;
                        string prefab = ((int)Math.Round(deckH - blkCenterY) % 8 == 0) ? "blackmarble_2x2_enforced" : "blackmarble_2x2x2";
                        list.Add(Piece(prefab, pu, -1.0f, blkCenterY, 0f, RolePost, hPier));
                        list.Add(Piece(prefab, pu, 1.0f, blkCenterY, 0f, RolePost, hPier));
                        curTop -= 2.0f;
                    }
                }

                if (i + 1 < piers.Count && piers[i + 1] - pu >= 5.5f)
                {
                    list.Add(Piece("woodiron_beam", pu + 1.0f, -1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
                    list.Add(Piece("woodiron_beam", pu + 1.0f, 1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
                    list.Add(Piece("blackmarble_arch", pu + 1.75f, -1.5f, deckH - 2.0f, -90f, RoleBeam, hPier));
                    list.Add(Piece("blackmarble_arch", pu + 1.75f, 1.5f, deckH - 2.0f, -90f, RoleBeam, hPier));
                }
                if (i > 0 && pu - piers[i - 1] >= 5.5f)
                {
                    list.Add(Piece("woodiron_beam", pu - 1.0f, -1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
                    list.Add(Piece("woodiron_beam", pu - 1.0f, 1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
                    list.Add(Piece("blackmarble_arch", pu - 1.75f, -1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
                    list.Add(Piece("blackmarble_arch", pu - 1.75f, 1.5f, deckH - 2.0f, 90f, RoleBeam, hPier));
                }

                bool isEndPier = i == 0 || i == piers.Count - 1;
                if (!p.BlockedForOverheadGate(pu) && SurvivesWeathered(p, pu, 2.0f, 611, 0.8f))
                {
                    list.Add(Piece("blackmarble_column_1", pu, -2.0f, deckH + 1.5f, 0f, RoleParapet, hPier));
                    list.Add(Piece("blackmarble_column_1", pu, 2.0f, deckH + 1.5f, 0f, RoleParapet, hPier));
                    if (!isEndPier)
                    {
                        list.Add(Piece("blackmarble_head_big01", pu, -2.5f, deckH - 1.5f, 0f, RoleParapet, hPier));
                        list.Add(Piece("blackmarble_head_big02", pu, 2.5f, deckH - 1.5f, 180f, RoleParapet, hPier));
                    }
                    if (SurvivesWeathered(p, pu, -2.0f, 612, 0.7f))
                    {
                        list.Add(Piece("piece_groundtorch_mist", pu, -2.0f, deckH + 2.05f, 0f, RoleFlair, hPier));
                        list.Add(Piece("piece_groundtorch_mist", pu, 2.0f, deckH + 2.05f, 0f, RoleFlair, hPier));
                    }
                }
            }

            for (float u = seg.StartU + 1f; u < seg.EndU; u += 2f)
            {
                float hDeck = PieceHealth(p, u, 0f, deckH, 621);

                list.Add(Piece("woodiron_beam", u, -1.75f, deckH - 1.0f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, -1.0f, deckH - 1.0f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.0f, deckH - 1.0f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.75f, deckH - 1.0f, 90f, RoleBeam, hDeck));

                list.Add(Piece("blackmarble_floor", u, -1.0f, deckH - 0.5f, 0f, RoleDeck, hDeck));
                list.Add(Piece("blackmarble_floor", u, 1.0f, deckH - 0.5f, 0f, RoleDeck, hDeck));

                if (!p.BlockedForSideRail(u))
                {
                    if (SurvivesWeathered(p, u, -2.0f, 631, 0.78f))
                        list.Add(Piece("blackmarble_2x1x1", u, -2.0f, deckH + 0.5f, 90f, RoleParapet, hDeck));
                    if (SurvivesWeathered(p, u, 2.0f, 632, 0.78f))
                        list.Add(Piece("blackmarble_2x1x1", u, 2.0f, deckH + 0.5f, 90f, RoleParapet, hDeck));
                }
            }
        }

        return list;
    }
}
