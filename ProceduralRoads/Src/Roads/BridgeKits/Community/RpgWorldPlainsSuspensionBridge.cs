// Credit: Inspired by NineByte Adventure Map / RPGWorld (#12, #14, #464, #13 Plains Catenary Rope & Plank Suspension Bridge).
// Adapted for ProceduralRoads ParametricBridgeKits with tall darkwood/iron end-pylons, subtle catenary plank walk, and goblin_fence rope rails.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Community;

/// <summary>
/// Signature Plains suspension bridge inspired by NineByte Adventure Map (<c>RPGWorld</c> <c>#12</c>,
/// <c>#14</c>, <c>#464</c>, <c>#13</c>).
/// Features tall darkwood/wood-iron end anchor pylons with sweeping cable-stay diagonal braces, subtle catenary plank
/// sag (<c>&lt;= 0.20 m</c> so surface-lip stays cleanly within tolerance), hidden <c>woodiron_beam</c> suspension
/// spine spanning airy 12 m tower bays, and authentic <c>goblin_fence</c> woven rope-and-stake railings.
/// </summary>
internal static class RpgWorldPlainsSuspensionBridge
{
    public const string KitId = "rpgworld_plains_suspension_bridge";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 20f, maxSpan: 64f, minClearance: 0f, maxPierHeight: 18f, weight: 1.1f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        var p = new CrossingParams(ctx);
        var segs = ComputeSegments(p, flankTopOverDeck: 6.2f, flankHalfU: 0.75f);
        if (segs.Count == 0) return Array.Empty<BridgePieceSpec>();

        var list = new List<BridgePieceSpec>(460);
        float deckH = p.DeckH;

        for (int s = 0; s < segs.Count; s++)
        {
            Segment seg = segs[s];
            float span = seg.EndU - seg.StartU;
            // Airy 12 m suspension tower bays carried cleanly by the hidden woodiron_beam cable spine.
            List<float> piers = PlanSegmentPiers(seg, p, maxBay: 12f, pierHalfU: 0.55f);

            // Subtle catenary dip (max 0.16 m at segment midspan; wood_floor top stays within <= 0.12 m of deckH -> 0 lip warnings).
            float SagAt(float u)
            {
                if (span < 8f) return 0f;
                float t = (u - seg.StartU) / span;
                if (t <= 0f || t >= 1f) return 0f;
                return (float)(0.16 * Math.Sin(Math.PI * t));
            }

            // 1. Suspension anchor pylons & slender river/gorge support towers.
            for (int i = 0; i < piers.Count; i++)
            {
                float pu = piers[i];
                float surfY = deckH - SagAt(pu);
                float hPier = PieceHealth(p, pu, 0f, surfY, 2601);
                float gL = SampleMinGround(groundAtUV, pu, -1.8f, 0.9f, 0.9f, deckH - 8f);
                float gC = SampleMinGround(groundAtUV, pu, 0.0f, 0.9f, 0.9f, deckH - 8f);
                float gR = SampleMinGround(groundAtUV, pu, 1.8f, 0.9f, 0.9f, deckH - 8f);

                AddWoodIronPoleStack(list, pu, -1.8f, surfY - 1.15f, gL, hPier);
                AddWoodIronPoleStack(list, pu, 0.0f, surfY - 1.15f, gC, hPier);
                AddWoodIronPoleStack(list, pu, 1.8f, surfY - 1.15f, gR, hPier);

                AddCoreWoodPoleStack(list, pu, -2.0f, surfY, gL, hPier);
                AddCoreWoodPoleStack(list, pu, 2.0f, surfY, gR, hPier);

                float capU = InsetEndCapU(pu, seg);
                list.Add(Piece("woodiron_beam", capU, -1.0f, surfY - 0.20f, 0f, RoleBeam, hPier));
                list.Add(Piece("woodiron_beam", capU, 1.0f, surfY - 0.20f, 0f, RoleBeam, hPier));

                bool isGapFlank = (seg.NearEndIsGapEdge && i == 0) || (seg.FarEndIsGapEdge && i == piers.Count - 1);
                bool isEnd = i == 0 || i == piers.Count - 1;
                bool emitPylon = isGapFlank || (!p.BlockedForOverheadGate(pu));

                if (emitPylon)
                {
                    AddSuspensionPylon(list, pu, surfY, p, tall: isEnd || isGapFlank,
                        canStayPlusU: i + 1 < piers.Count && piers[i + 1] - pu >= 5.5f,
                        canStayMinusU: i > 0 && pu - piers[i - 1] >= 5.5f);
                }
                else if (!p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 2.0f, 2615, WeatheredKeepStandard))
                {
                    // Clean outer darkwood anchor posts on stair ends (keeps stair entry completely clear).
                    list.Add(Piece("darkwood_pole", pu, -2.0f, surfY + 1.0f, 0f, RoleRailingPost, hPier));
                    list.Add(Piece("darkwood_pole", pu, 2.0f, surfY + 1.0f, 0f, RoleRailingPost, hPier));
                    list.Add(Piece("piece_groundtorch", pu, -2.0f, surfY + 2.05f, 0f, RoleFlair, hPier));
                    list.Add(Piece("piece_groundtorch", pu, 2.0f, surfY + 2.05f, 0f, RoleFlair, hPier));
                }
            }

            // 2. Hidden iron suspension spine, subtle catenary plank deck & woven goblin_fence rope guardrails.
            for (float u = seg.StartU + 1f; u < seg.EndU; u += 2f)
            {
                float plankY = deckH - SagAt(u);
                float hDeck = PieceHealth(p, u, 0f, plankY, 2621);

                // Continuous hidden woodiron_beam suspension cables directly beneath the plank deck.
                list.Add(Piece("woodiron_beam", u, -1.8f, plankY - 0.15f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, -1.0f, plankY - 0.15f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.0f, plankY - 0.15f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.8f, plankY - 0.15f, 90f, RoleBeam, hDeck));

                // Plank deck (wood_floor at plankY + transverse curb timber accents).
                list.Add(Piece("wood_floor", u, -1.0f, plankY, 0f, RoleDeck, hDeck));
                list.Add(Piece("wood_floor", u, 1.0f, plankY, 0f, RoleDeck, hDeck));

                if (!p.BlockedForSideRail(u))
                {
                    // Authentic Plains goblin_fence woven rope-and-stake railings (bottom-origin Y = 0..2.5; recessed 0.85 m so top rises 1.65 m above planks).
                    float fenceY = plankY - 0.80f;
                    if (SurvivesWeathered(p, u, -2.0f, 2631, 0.80f))
                    {
                        list.Add(Piece("goblin_fence", u, -2.0f, fenceY, 90f, RoleParapet, hDeck));
                        list.Add(Piece("wood_beam", u, -2.0f, plankY + 0.95f, 90f, RoleParapet, hDeck));
                    }
                    if (SurvivesWeathered(p, u, 2.0f, 2632, 0.80f))
                    {
                        list.Add(Piece("goblin_fence", u, 2.0f, fenceY, 90f, RoleParapet, hDeck));
                        list.Add(Piece("wood_beam", u, 2.0f, plankY + 0.95f, 90f, RoleParapet, hDeck));
                    }
                }
            }
        }

        if (p.Weathered)
            PruneFailingOrnaments(list, ctx, groundAtUV, WeatheredOrnamentShare, out _);

        return list;
    }

    private static void AddSuspensionPylon(
        List<BridgePieceSpec> list, float pu, float surfY, in CrossingParams p,
        bool tall, bool canStayPlusU, bool canStayMinusU)
    {
        float h = PieceHealth(p, pu, 0f, surfY + 3f, 2641);

        // Tall darkwood/iron suspension anchor pylon legs (v = ±2.0, 4 m or 6 m tall).
        list.Add(Piece("woodiron_pole", pu, -1.9f, surfY + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("woodiron_pole", pu, 1.9f, surfY + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("woodiron_pole", pu, -1.9f, surfY + 3.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("woodiron_pole", pu, 1.9f, surfY + 3.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("darkwood_pole4", pu, -2.0f, surfY + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("darkwood_pole4", pu, 2.0f, surfY + 2.0f, 0f, RoleRailingPost, h));

        if (tall)
        {
            list.Add(Piece("woodiron_pole", pu, -1.9f, surfY + 4.8f, 0f, RoleRailingPost, h));
            list.Add(Piece("woodiron_pole", pu, 1.9f, surfY + 4.8f, 0f, RoleRailingPost, h));
            list.Add(Piece("darkwood_pole", pu, -2.0f, surfY + 5.0f, 0f, RoleRailingPost, h));
            list.Add(Piece("darkwood_pole", pu, 2.0f, surfY + 5.0f, 0f, RoleRailingPost, h));
        }

        // Overhead darkwood crosshead portal beam + corner darkwood_arch brackets (leaves > 3.5 m headroom).
        float crossY = tall ? surfY + 4.65f : surfY + 3.75f;
        list.Add(Piece("darkwood_beam4x4", pu, 0.0f, crossY, 0f, RoleParapet, h));
        if (SurvivesWeathered(p, pu, 0f, 2642, WeatheredKeepStandard))
        {
            list.Add(Piece("darkwood_arch", pu, -2.0f, crossY - 1.85f, 0f, RoleParapet, h));
            list.Add(Piece("darkwood_arch", pu, 2.0f, crossY - 1.85f, 180f, RoleParapet, h));
            list.Add(Piece("piece_groundtorch", pu, -2.0f, surfY + 2.1f, 0f, RoleFlair, h));
            list.Add(Piece("piece_groundtorch", pu, 2.0f, surfY + 2.1f, 0f, RoleFlair, h));

            // Sweeping cable-stay diagonal braces descending from pylon head toward midspan along v = ±2.0.
            // darkwood_beam_26 rises toward local +X: yaw=+90 rises -u (slopes DOWN toward +u), yaw=-90 rises +u (slopes DOWN toward -u).
            if (canStayPlusU)
            {
                list.Add(Piece("darkwood_beam_26", pu + 1.0f, -2.0f, crossY - 1.0f, 90f, RoleParapet, h));
                list.Add(Piece("darkwood_beam_26", pu + 1.0f, 2.0f, crossY - 1.0f, 90f, RoleParapet, h));
            }
            if (canStayMinusU)
            {
                list.Add(Piece("darkwood_beam_26", pu - 1.0f, -2.0f, crossY - 1.0f, -90f, RoleParapet, h));
                list.Add(Piece("darkwood_beam_26", pu - 1.0f, 2.0f, crossY - 1.0f, -90f, RoleParapet, h));
            }
        }
    }
}
