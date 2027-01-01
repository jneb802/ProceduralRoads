// Credit: Inspired by the Nordic Biome Bridges PlanBuild pack (Nordic_Bridge_Plains_*).
// Adapted for ProceduralRoads ParametricBridgeKits with terrain-adaptive piers, ship-fairway clearance, and SupportGraph verification.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Nordic;

/// <summary>
/// Plains Nordic covered darkwood-arch bridge inspired by <c>Nordic_Bridge_Plains_*</c>.
/// Built with 100% native Plains prefabs: <c>woodiron_pole</c> and <c>woodiron_beam</c> hidden iron-timber core,
/// <c>wood_pole_log_4</c>/<c>wood_pole_log</c>/<c>wood_wall_log_4x0.5</c> harbour piles, <c>wood_floor</c> decking,
/// and a covered tarred-darkwood arch gallery (<c>darkwood_pole4</c>, <c>darkwood_beam</c>, <c>darkwood_beam_26</c>,
/// <c>darkwood_beam_45</c>, <c>darkwood_arch</c>, <c>darkwood_roof_45</c>, <c>darkwood_roof_top_45</c>,
/// <c>darkwood_raven</c>, <c>piece_groundtorch</c>, <c>piece_banner10</c>).
/// </summary>
internal static class NordicPlainsBridge
{
    public const string KitId = "nordic_plains_bridge";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 8f, maxSpan: 96f, minClearance: 0f, maxPierHeight: 22f, weight: 1.0f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        var p = new CrossingParams(ctx);
        var segs = ComputeSegments(p, flankTopOverDeck: 7.2f, flankHalfU: 1.15f);
        if (segs.Count == 0) return Array.Empty<BridgePieceSpec>();

        var list = new List<BridgePieceSpec>(520);
        float deckH = p.DeckH;

        for (int s = 0; s < segs.Count; s++)
        {
            Segment seg = segs[s];
            List<float> piers = PlanSegmentPiers(seg, p, maxBay: 6f);

            var candidateFrames = new List<(float u, bool isEndOrFlank, bool showBanner)>();
            for (int i = 0; i < piers.Count; i++)
            {
                float pu = piers[i];
                if (!p.BlockedForOverheadGate(pu))
                {
                    bool isEndOrFlank = i == 0 || i == piers.Count - 1 || p.IsUnderDeckFlank(pu);
                    candidateFrames.Add((pu, isEndOrFlank, !isEndOrFlank && (i % 2 == 0)));
                }
            }
            if (p.HasUnderDeckShipWay)
            {
                p.GetUnderDeckFlanks(out float lFlank, out float rFlank);
                for (float fu = lFlank + 4f; fu <= rFlank - 3.9f; fu += 4f)
                {
                    if (fu > seg.StartU + 1f && fu < seg.EndU - 1f && !p.BlockedForOverheadGate(fu))
                        candidateFrames.Add((fu, false, false));
                }
            }
            candidateFrames.Sort((a, b) => a.u.CompareTo(b.u));
            bool emitCoveredGallery = candidateFrames.Count >= 2;
            float galleryStartU = emitCoveredGallery ? candidateFrames[0].u : float.PositiveInfinity;
            float galleryEndU = emitCoveredGallery ? candidateFrames[candidateFrames.Count - 1].u : float.NegativeInfinity;

            for (int i = 0; i < piers.Count; i++)
            {
                float pu = piers[i];
                float hPier = PieceHealth(p, pu, 0f, deckH, 401);
                float gL = SampleMinGround(groundAtUV, pu, -1.8f, 1.0f, 1.0f, deckH - 6f);
                float gC = SampleMinGround(groundAtUV, pu, 0.0f, 1.0f, 1.0f, deckH - 6f);
                float gR = SampleMinGround(groundAtUV, pu, 1.8f, 1.0f, 1.0f, deckH - 6f);

                AddWoodIronPoleStack(list, pu, -1.8f, deckH - 1.1f, gL, hPier);
                AddWoodIronPoleStack(list, pu, 0.0f, deckH - 1.1f, gC, hPier);
                AddWoodIronPoleStack(list, pu, 1.8f, deckH - 1.1f, gR, hPier);

                AddCoreWoodPoleStack(list, pu, -2.0f, deckH, gL, hPier);
                AddCoreWoodPoleStack(list, pu, 2.0f, deckH, gR, hPier);

                float capU = InsetEndCapU(pu, seg);
                list.Add(Piece("woodiron_beam", capU, -1.0f, deckH - 0.20f, 0f, RoleBeam, hPier));
                list.Add(Piece("woodiron_beam", capU, 1.0f, deckH - 0.20f, 0f, RoleBeam, hPier));
                list.Add(Piece("wood_wall_log_4x0.5", capU, 0.0f, deckH - 0.30f, 0f, RoleBeam, hPier));

                if ((!emitCoveredGallery || p.BlockedForOverheadGate(pu)) && !p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 2.0f, 415, WeatheredKeepStandard))
                {
                    list.Add(Piece("wood_pole_log", pu, -2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
                    list.Add(Piece("wood_pole_log", pu, 2.0f, deckH + 1.0f, 0f, RoleRailingPost, hPier));
                    list.Add(Piece("piece_groundtorch", pu, -2.0f, deckH + 2.05f, 0f, RoleFlair, hPier));
                    list.Add(Piece("piece_groundtorch", pu, 2.0f, deckH + 2.05f, 0f, RoleFlair, hPier));
                }
            }

            if (emitCoveredGallery)
            {
                for (int i = 0; i < candidateFrames.Count; i++)
                {
                    var f = candidateFrames[i];
                    AddDarkwoodGalleryFrame(list, f.u, deckH, p, f.isEndOrFlank, f.showBanner);
                }
            }

            for (float u = seg.StartU + 1f; u < seg.EndU; u += 2f)
            {
                float hDeck = PieceHealth(p, u, 0f, deckH, 421);

                list.Add(Piece("woodiron_beam", u, -1.8f, deckH - 0.15f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, -1.0f, deckH - 0.15f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.0f, deckH - 0.15f, 90f, RoleBeam, hDeck));
                list.Add(Piece("woodiron_beam", u, 1.8f, deckH - 0.15f, 90f, RoleBeam, hDeck));

                list.Add(Piece("wood_floor", u, -1.0f, deckH, 0f, RoleDeck, hDeck));
                list.Add(Piece("wood_floor", u, 1.0f, deckH, 0f, RoleDeck, hDeck));

                if (!p.BlockedForSideRail(u))
                {
                    if (SurvivesWeathered(p, u, -2.0f, 431, 0.8f))
                    {
                        list.Add(Piece("darkwood_beam", u, -2.0f, deckH + 0.70f, 90f, RoleParapet, hDeck));
                        list.Add(Piece("wood_wall_log", u, -2.0f, deckH + 0.25f, 90f, RoleParapet, hDeck));
                    }
                    if (SurvivesWeathered(p, u, 2.0f, 432, 0.8f))
                    {
                        list.Add(Piece("darkwood_beam", u, 2.0f, deckH + 0.70f, 90f, RoleParapet, hDeck));
                        list.Add(Piece("wood_wall_log", u, 2.0f, deckH + 0.25f, 90f, RoleParapet, hDeck));
                    }
                }

                if (!p.BlockedForOverheadGate(u) && emitCoveredGallery && u > galleryStartU + 0.01f && u < galleryEndU - 0.01f)
                {
                    list.Add(Piece("darkwood_beam", u, -2.0f, deckH + 3.75f, 90f, RoleParapet, hDeck));
                    list.Add(Piece("darkwood_beam", u, 2.0f, deckH + 3.75f, 90f, RoleParapet, hDeck));

                    if (SurvivesWeathered(p, u, 0f, 433, 0.8f))
                    {
                        list.Add(Piece("darkwood_roof_45", u, -2.0f, deckH + 4.20f, -90f, RoleFlair, hDeck));
                        list.Add(Piece("darkwood_roof_45", u, 2.0f, deckH + 4.20f, 90f, RoleFlair, hDeck));
                        list.Add(Piece("darkwood_roof_top_45", u, 0.0f, deckH + 5.20f, 90f, RoleFlair, hDeck));
                    }
                }
            }
        }

        if (p.Weathered)
            PruneFailingOrnaments(list, ctx, groundAtUV, WeatheredOrnamentShare, out _);

        return list;
    }

    private static void AddDarkwoodGalleryFrame(
        List<BridgePieceSpec> list, float pu, float deckH, in CrossingParams p, bool isEndOrFlank, bool showBanner)
    {
        float h = PieceHealth(p, pu, 0f, deckH + 2f, 410);

        list.Add(Piece("woodiron_pole", pu, -1.9f, deckH + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("woodiron_pole", pu, 1.9f, deckH + 1.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("darkwood_pole4", pu, -2.0f, deckH + 2.0f, 0f, RoleRailingPost, h));
        list.Add(Piece("darkwood_pole4", pu, 2.0f, deckH + 2.0f, 0f, RoleRailingPost, h));

        list.Add(Piece("darkwood_beam", pu, -1.0f, deckH + 3.75f, 0f, RoleParapet, h));
        list.Add(Piece("darkwood_beam", pu, 1.0f, deckH + 3.75f, 0f, RoleParapet, h));

        if (SurvivesWeathered(p, pu, 0f, 411, WeatheredKeepStandard))
        {
            list.Add(Piece("darkwood_arch", pu, -2.0f, deckH + 1.85f, 0f, RoleParapet, h));
            list.Add(Piece("darkwood_arch", pu, 2.0f, deckH + 1.85f, 180f, RoleParapet, h));

            list.Add(Piece("darkwood_beam_26", pu, -0.95f, deckH + 4.15f, 0f, RoleParapet, h));
            list.Add(Piece("darkwood_beam_26", pu, 0.95f, deckH + 4.15f, 180f, RoleParapet, h));
            list.Add(Piece("darkwood_beam_45", pu, -1.0f, deckH + 5.20f, 0f, RoleParapet, h));
            list.Add(Piece("darkwood_beam_45", pu, 1.0f, deckH + 5.20f, 180f, RoleParapet, h));

            if (isEndOrFlank)
            {
                list.Add(Piece("darkwood_raven", pu, -1.95f, deckH + 4.05f, -90f, RoleFlair, h));
                list.Add(Piece("darkwood_raven", pu, 1.95f, deckH + 4.05f, 90f, RoleFlair, h));
                list.Add(Piece("piece_groundtorch", pu, -2.0f, deckH + 2.0f, 0f, RoleFlair, h));
                list.Add(Piece("piece_groundtorch", pu, 2.0f, deckH + 2.0f, 0f, RoleFlair, h));
            }
            else if (showBanner)
            {
                list.Add(Piece("piece_banner10", pu, -2.10f, deckH + 3.0f, 0f, RoleFlair, h));
                list.Add(Piece("piece_banner10", pu, 2.10f, deckH + 3.0f, 180f, RoleFlair, h));
            }
        }
    }
}
