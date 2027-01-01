// Credit: Inspired by NineByte Adventure Map / RPGWorld (#40, #43, #108, #35, #90 — 18 stamped crossings!).
// Adapted for ProceduralRoads ParametricBridgeKits with repeatable 4 m stone-pier bays, pitched rain-proof roof, and stair-end safety.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Community;

/// <summary>
/// Signature repeatable 4 m stone-pier covered timber truss bridge inspired by NineByte Adventure Map
/// (<c>RPGWorld</c> <c>#40</c> family).
/// Preserves the authentic original palette (<c>stone_pillar</c> + <c>stone_arch</c> foundations reinforced by
/// <c>woodiron_pole</c>/<c>woodiron_beam</c>, <c>wood_floor</c> roadway, <c>wood_beam</c>/<c>wood_beam_45</c>
/// lattice trusses, and pitched <c>darkwood_roof_45</c>/<c>darkwood_roof_top_45</c> rain-proof roof), gated
/// strictly to <c>Plains</c> (Tier 4 Tar/Darkwood era).
/// </summary>
internal static class RpgWorldCoveredStonePierBridge
{
    public const string KitId = "rpgworld_covered_stone_pier_bridge";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 16f, maxSpan: 56f, minClearance: 0f, maxPierHeight: 16f, weight: 1.0f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        var p = new CrossingParams(ctx);
        var segs = ComputeSegments(p, flankTopOverDeck: 7.0f, flankHalfU: 1.15f);
        if (segs.Count == 0) return Array.Empty<BridgePieceSpec>();

        var list = new List<BridgePieceSpec>(480);
        float deckH = p.DeckH;

        for (int s = 0; s < segs.Count; s++)
        {
            Segment seg = segs[s];
            List<float> piers = PlanSegmentPiers(seg, p, maxBay: 4f, pierHalfU: 0.60f);

            // Compute eligible gallery frame positions (never over stair entrances; require >= 2 frames for roof).
            var candidateFrames = new List<(float u, bool isEndOrFlank)>();
            for (int i = 0; i < piers.Count; i++)
            {
                float pu = piers[i];
                if (!p.BlockedForOverheadGate(pu))
                {
                    bool isEndOrFlank = i == 0 || i == piers.Count - 1 || p.IsUnderDeckFlank(pu, 0.60f);
                    candidateFrames.Add((pu, isEndOrFlank));
                }
            }
            if (p.HasUnderDeckShipWay)
            {
                p.GetUnderDeckFlanks(out float lFlank, out float rFlank, 0.60f);
                for (float fu = lFlank + 4f; fu <= rFlank - 3.9f; fu += 4f)
                {
                    if (fu > seg.StartU + 1f && fu < seg.EndU - 1f && !p.BlockedForOverheadGate(fu))
                        candidateFrames.Add((fu, false));
                }
            }
            candidateFrames.Sort((a, b) => a.u.CompareTo(b.u));
            bool emitRoofGallery = candidateFrames.Count >= 2;
            float galleryStartU = emitRoofGallery ? candidateFrames[0].u : float.PositiveInfinity;
            float galleryEndU = emitRoofGallery ? candidateFrames[candidateFrames.Count - 1].u : float.NegativeInfinity;

            // 1. Repeatable 4 m stone-pier foundations (stone_pillar + stone_arch backed by woodiron_pole).
            for (int i = 0; i < piers.Count; i++)
            {
                float pu = piers[i];
                float hPier = PieceHealth(p, pu, 0f, deckH, 2501);
                float gL = SampleMinGround(groundAtUV, pu, -1.5f, 0.9f, 0.9f, deckH - 6f);
                float gC = SampleMinGround(groundAtUV, pu, 0.0f, 0.9f, 0.9f, deckH - 6f);
                float gR = SampleMinGround(groundAtUV, pu, 1.5f, 0.9f, 0.9f, deckH - 6f);

                AddWoodIronPoleStack(list, pu, -1.5f, deckH - 1.1f, gL, hPier);
                AddWoodIronPoleStack(list, pu, 0.0f, deckH - 1.1f, gC, hPier);
                AddWoodIronPoleStack(list, pu, 1.5f, deckH - 1.1f, gR, hPier);

                AddStonePillarStack(list, pu, -1.5f, deckH - 1.2f, gL, hPier);
                AddStonePillarStack(list, pu, 0.0f, deckH - 1.2f, gC, hPier);
                AddStonePillarStack(list, pu, 1.5f, deckH - 1.2f, gR, hPier);

                float capU = InsetEndCapU(pu, seg);
                list.Add(Piece("woodiron_beam", capU, -1.0f, deckH - 0.20f, 0f, RoleBeam, hPier));
                list.Add(Piece("woodiron_beam", capU, 1.0f, deckH - 0.20f, 0f, RoleBeam, hPier));

                if (i + 1 < piers.Count && piers[i + 1] - pu >= 3.5f)
                {
                    list.Add(Piece("stone_arch", pu + 0.85f, -1.5f, deckH - 1.15f, 90f, RoleBeam, hPier));
                    list.Add(Piece("stone_arch", pu + 0.85f, 1.5f, deckH - 1.15f, 90f, RoleBeam, hPier));
                }
                if (i > 0 && pu - piers[i - 1] >= 3.5f)
                {
                    list.Add(Piece("stone_arch", pu - 0.85f, -1.5f, deckH - 1.15f, -90f, RoleBeam, hPier));
                    list.Add(Piece("stone_arch", pu - 0.85f, 1.5f, deckH - 1.15f, -90f, RoleBeam, hPier));
                }

                if ((!emitRoofGallery || p.BlockedForOverheadGate(pu)) && !p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 2.0f, 2515, WeatheredKeepStandard))
                {
                    list.Add(Piece("wood_pole_log", pu, -2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
                    list.Add(Piece("wood_pole_log", pu, 2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
                    list.Add(Piece("piece_groundtorch", pu, -2.0f, deckH + 2.05f, 0f, RoleFlair, hPier));
                    list.Add(Piece("piece_groundtorch", pu, 2.0f, deckH + 2.05f, 0f, RoleFlair, hPier));
                }
            }

            if (emitRoofGallery)
            {
                for (int i = 0; i < candidateFrames.Count; i++)
                    AddTrussGalleryFrame(list, candidateFrames[i].u, deckH, p, candidateFrames[i].isEndOrFlank);
            }

            // 2. Deck bays, lattice timber truss side railings, and pitched rain-proof roof strictly between gallery frames.
            for (float u = seg.StartU + 1f; u < seg.EndU; u += 2f)
            {
                float hDeck = PieceHealth(p, u, 0f, deckH, 2521);

                list.Add(Piece("woodiron_beam", u, -1.8f, deckH - 0.15f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, -1.0f, deckH - 0.15f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.0f, deckH - 0.15f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.8f, deckH - 0.15f, 90f, RoleBeam, hDeck));

                list.Add(Piece("wood_floor", u, -1.0f, deckH, 0f, RoleDeck, hDeck));
                list.Add(Piece("wood_floor", u, 1.0f, deckH, 0f, RoleDeck, hDeck));

                if (!p.BlockedForSideRail(u))
                {
                    if (SurvivesWeathered(p, u, -2.0f, 2531, 0.80f))
                    {
                        list.Add(Piece("wood_beam", u, -2.0f, deckH + 0.35f, 90f, RoleParapet, hDeck));
                        list.Add(Piece("wood_beam", u, -2.0f, deckH + 1.05f, 90f, RoleParapet, hDeck));
                        list.Add(Piece("wood_beam_45", u, -2.0f, deckH + 0.65f, 90f, RoleParapet, hDeck));
                    }
                    if (SurvivesWeathered(p, u, 2.0f, 2532, 0.80f))
                    {
                        list.Add(Piece("wood_beam", u, 2.0f, deckH + 0.35f, 90f, RoleParapet, hDeck));
                        list.Add(Piece("wood_beam", u, 2.0f, deckH + 1.05f, 90f, RoleParapet, hDeck));
                        list.Add(Piece("wood_beam_45", u, 2.0f, deckH + 0.65f, 90f, RoleParapet, hDeck));
                    }
                }

                if (!p.BlockedForOverheadGate(u) && emitRoofGallery && u > galleryStartU + 0.01f && u < galleryEndU - 0.01f)
                {
                    // Continuous eaves stringers + pitched darkwood shingle roof peaking inward toward centerline.
                    list.Add(Piece("wood_beam", u, -2.0f, deckH + 3.85f, 90f, RoleParapet, hDeck));
                    list.Add(Piece("wood_beam", u, 2.0f, deckH + 3.85f, 90f, RoleParapet, hDeck));

                    if (SurvivesWeathered(p, u, 0f, 2533, 0.82f))
                    {
                        list.Add(Piece("darkwood_roof_45", u, -2.0f, deckH + 4.15f, -90f, RoleFlair, hDeck));
                        list.Add(Piece("darkwood_roof_45", u, 2.0f, deckH + 4.15f, 90f, RoleFlair, hDeck));
                        list.Add(Piece("darkwood_roof_top_45", u, 0.0f, deckH + 5.15f, 90f, RoleFlair, hDeck));
                    }
                }
            }
        }

        if (p.Weathered)
            PruneFailingOrnaments(list, ctx, groundAtUV, WeatheredOrnamentShare, out _);

        return list;
    }

    private static void AddTrussGalleryFrame(List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p, bool isEndOrFlank)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 2f, 2541);

        list.Add(Piece("woodiron_pole", pu, -1.9f, deckH + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("woodiron_pole", pu, 1.9f, deckH + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log_4", pu, -2.0f, deckH + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("wood_pole_log_4", pu, 2.0f, deckH + 2.0f, 0f, RoleRailingPost, h));

        // Overhead timber tie beam & diagonal knee braces (leaves > 2.6 m headroom over central corridor).
        list.Add(Piece("wood_beam", pu, -1.0f, deckH + 3.85f, 0f, RoleParapet, h));
        list.Add(Piece("wood_beam", pu, 1.0f, deckH + 3.85f, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 2542, WeatheredKeepStandard))
        {
            list.Add(Piece("wood_beam_45", pu, -1.25f, deckH + 3.10f, 0f, RoleParapet, h));
            list.Add(Piece("wood_beam_45", pu, 1.25f, deckH + 3.10f, 180f, RoleParapet, h));
            list.Add(Piece("wood_beam_45", pu, -1.0f, deckH + 5.15f, 0f, RoleParapet, h));
            list.Add(Piece("wood_beam_45", pu, 1.0f, deckH + 5.15f, 180f, RoleParapet, h));
            list.Add(Piece("wood_wall_roof_top_45", pu, 0.0f, deckH + 3.90f, 0f, RoleParapet, h));

            if (isEndOrFlank)
            {
                list.Add(Piece("piece_groundtorch", pu, -2.0f, deckH + 2.15f, 0f, RoleFlair, h));
                list.Add(Piece("piece_groundtorch", pu, 2.0f, deckH + 2.15f, 0f, RoleFlair, h));
            }
        }
    }
}
