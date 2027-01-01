// Credit: Inspired by Val-Con 2026 Showcase (#77 & #160 Grausten Grand Viaduct).
// Adapted for ProceduralRoads ParametricBridgeKits as a 100% fireproof Ashstone + Flametal pierced Gothic viaduct.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Community;

/// <summary>
/// Monumental pierced Grausten Grand Viaduct-style bridge inspired by Val-Con 2026 Showcase (<c>#77</c> &amp; <c>#160</c>).
/// 100% fireproof Ashlands Ashstone + Flametal architecture: ultra-efficient <c>Piece_grausten_floor_4x4</c> /
/// <c>Piece_grausten_floor_2x2</c> 4 m roadway (<c>y = deckH - 0.25</c>), pierced Gothic
/// <c>Piece_grausten_window_2x2</c> gallery balustrades, <c>Piece_grausten_pillar_arch</c> haunches
/// (<c>-X</c> arm oriented cleanly), <c>Piece_flametal_pillar</c>/<c>Piece_flametal_beam</c> cores,
/// and glowing <c>piece_Lavalantern</c> beacons (zero Mistlands rock mounds, zero flammable wood).
/// </summary>
internal static class ValconGraustenViaduct
{
    public const string KitId = "valcon_grausten_viaduct";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 20f, maxSpan: 120f, minClearance: 0f, maxPierHeight: 24f, weight: 1.2f, Solve);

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
        var list = new List<BridgePieceSpec>(950);
        float deckH = p.DeckH;

        for (int s = 0; s < segs.Count; s++)
        {
            Segment seg = segs[s];
            List<float> piers = PlanSegmentPiers(seg, p, maxBay, pierHalfU: 1.05f);

            // 1. Monumental fireproof Flametal-cored Grausten piers (100% native AshLands prefabs, zero Mistlands rocks).
            for (int i = 0; i < piers.Count; i++)
            {
                float pu = piers[i];
                float hPier = PieceHealth(p, pu, 0f, deckH, 2901);

                float gL = SampleMinGround(groundAtUV, pu, -1.0f, 1.2f, 1.2f, deckH - 12f);
                float gR = SampleMinGround(groundAtUV, pu, 1.0f, 1.2f, 1.2f, deckH - 12f);
                float minG = Math.Min(gL, gR);

                // Twin Flametal structural pier cores (strictly inside 4 m envelope).
                AddFlametalPillarStack(list, pu, -1.0f, deckH - 0.5f, gL, hPier);
                AddFlametalPillarStack(list, pu, 1.0f, deckH - 0.5f, gR, hPier);

                float capU = InsetEndCapU(pu, seg);
                list.Add(Piece("Piece_flametal_beam", capU, -1.0f, deckH - 0.65f, 0f, RoleBeam, hPier));
                list.Add(Piece("Piece_flametal_beam", capU, 1.0f, deckH - 0.65f, 0f, RoleBeam, hPier));

                // Flared Grausten capital + tapered column shafts wrapping the Flametal cores.
                list.Add(Piece("Piece_grausten_pillarbase_tapered_inverted", pu, -1.0f, deckH - 2.5f, 0f, RolePost, hPier));
                list.Add(Piece("Piece_grausten_pillarbase_tapered_inverted", pu, 1.0f, deckH - 2.5f, 0f, RolePost, hPier));

                for (float curTop = deckH - 2.5f; curTop > minG - 1.0f; curTop -= 2.0f)
                {
                    list.Add(Piece("Piece_grausten_pillarbase_tapered", pu, -1.0f, curTop - 2.0f, 0f, RolePost, hPier));
                    list.Add(Piece("Piece_grausten_pillarbase_tapered", pu, 1.0f, curTop - 2.0f, 0f, RolePost, hPier));
                }

                // Springing Piece_grausten_pillar_arch haunches (-X arm: yaw=+90 springs +u, yaw=-90 springs -u).
                if (i + 1 < piers.Count && piers[i + 1] - pu >= 5.5f)
                {
                    list.Add(Piece("Piece_grausten_pillar_arch", pu, -1.25f, deckH - 2.95f, 90f, RoleBeam, hPier));
                    list.Add(Piece("Piece_grausten_pillar_arch", pu, 1.25f, deckH - 2.95f, 90f, RoleBeam, hPier));
                }
                if (i > 0 && pu - piers[i - 1] >= 5.5f)
                {
                    list.Add(Piece("Piece_grausten_pillar_arch", pu, -1.25f, deckH - 2.95f, -90f, RoleBeam, hPier));
                    list.Add(Piece("Piece_grausten_pillar_arch", pu, 1.25f, deckH - 2.95f, -90f, RoleBeam, hPier));
                }

                // Pier-top Grausten plinths & warm volcanic Lava Lanterns (omitted over stair entries).
                if (!p.BlockedForOverheadGate(pu) && SurvivesWeathered(p, pu, BridgeLayout.DeckHalfWidth, 2911, 0.80f))
                {
                    list.Add(Piece("Piece_grausten_pillarbeam_medium", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.25f, 0f, RoleParapet, hPier));
                    list.Add(Piece("Piece_grausten_pillarbeam_medium", pu, BridgeLayout.DeckHalfWidth, deckH + 2.25f, 0f, RoleParapet, hPier));
                    if (SurvivesWeathered(p, pu, -BridgeLayout.DeckHalfWidth, 2912, 0.75f))
                    {
                        list.Add(Piece("piece_Lavalantern", pu, -BridgeLayout.DeckHalfWidth, deckH + 2.75f, 0f, RoleFlair, hPier));
                        list.Add(Piece("piece_Lavalantern", pu, BridgeLayout.DeckHalfWidth, deckH + 2.75f, 0f, RoleFlair, hPier));
                    }
                }
            }

            // 2. Ultra-efficient 4 m wide Grausten deck using Piece_grausten_floor_4x4 (plus 2x2 remainder if needed).
            float floorCursor = seg.StartU;
            while (floorCursor + 3.99f <= seg.EndU)
            {
                float uMid = floorCursor + 2f;
                float hFloor = PieceHealth(p, uMid, 0f, deckH, 2920);
                list.Add(Piece("Piece_grausten_floor_4x4", uMid, 0.0f, deckH - 0.25f, 0f, RoleDeck, hFloor));
                floorCursor += 4f;
            }
            while (floorCursor + 1.99f <= seg.EndU)
            {
                float uMid = floorCursor + 1f;
                float hFloor = PieceHealth(p, uMid, 0f, deckH, 2920);
                list.Add(Piece("Piece_grausten_floor_2x2", uMid, -1.0f, deckH - 0.25f, 0f, RoleDeck, hFloor));
                list.Add(Piece("Piece_grausten_floor_2x2", uMid, 1.0f, deckH - 0.25f, 0f, RoleDeck, hFloor));
                floorCursor += 2f;
            }

            // 3. Continuous Flametal longitudinal spine & pierced Gothic Piece_grausten_window_2x2 gallery parapets.
            for (float u = seg.StartU + 1f; u < seg.EndU; u += 2f)
            {
                float hDeck = PieceHealth(p, u, 0f, deckH, 2921);

                list.Add(Piece("Piece_flametal_beam", u, -1.75f, deckH - 0.65f, 90f, RoleBeam, hDeck));
                list.Add(Piece("Piece_flametal_beam", u, -1.0f, deckH - 0.65f, 90f, RoleBeam, hDeck));
                list.Add(Piece("Piece_flametal_beam", u, 1.0f, deckH - 0.65f, 90f, RoleBeam, hDeck));
                list.Add(Piece("Piece_flametal_beam", u, 1.75f, deckH - 0.65f, 90f, RoleBeam, hDeck));
                // Upper edge Flametal beams flush beneath pierced window balustrades for direct vertical Iron transfer.
                list.Add(Piece("Piece_flametal_beam", u, -1.8f, deckH - 0.20f, 90f, RoleBeam, hDeck));
                list.Add(Piece("Piece_flametal_beam", u, 1.8f, deckH - 0.20f, 90f, RoleBeam, hDeck));

                if (!p.BlockedForSideRail(u))
                {
                    if (SurvivesWeathered(p, u, -1.8f, 2931, 0.78f))
                        list.Add(Piece("Piece_grausten_window_2x2", u, -1.8f, deckH, 90f, RoleParapet, hDeck));
                    if (SurvivesWeathered(p, u, 1.8f, 2932, 0.78f))
                        list.Add(Piece("Piece_grausten_window_2x2", u, 1.8f, deckH, 90f, RoleParapet, hDeck));
                }
            }
        }

        return list;
    }
}
