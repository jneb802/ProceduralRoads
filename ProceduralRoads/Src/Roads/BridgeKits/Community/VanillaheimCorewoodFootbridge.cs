// Credit: Inspired by Vanillaheim 2026 Season 1 (#183, #182, #153 Compact Core-Wood Arched Footbridge).
// Adapted for ProceduralRoads ParametricBridgeKits with terrain-adaptive core-wood bents, ship clearance, and SupportGraph verification.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;
using static ProceduralRoads.BridgeKits.BridgeKitLayouts;

namespace ProceduralRoads.BridgeKits.Community;

/// <summary>
/// Ultra-lean arched core-wood creek footbridge inspired by Vanillaheim 2026 Season 1 (<c>#183</c>, <c>#182</c>, <c>#153</c>).
/// Built with 100% Black Forest core-wood &amp; timber (<c>wood_pole_log</c>, <c>wood_pole_log_4</c>,
/// <c>wood_wall_log_4x0.5</c>, <c>wood_wall_log</c>, <c>wood_log_26</c>, <c>wood_floor</c>, <c>wood_stair</c>, zero Iron)
/// featuring a signature gentle 1 m humpback creek arch over continuous spans and clean level bank stubs over ship gaps.
/// </summary>
internal static class VanillaheimCorewoodFootbridge
{
    public const string KitId = "vanillaheim_corewood_footbridge";

    public static bool Register() =>
        RegisterKit(KitId, isViaduct: false, minSpan: 8f, maxSpan: 20f, minClearance: 0f, maxPierHeight: 10f, weight: 1.1f, Solve);

    public static IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        var p = new CrossingParams(ctx);
        float len = (float)Math.Floor(p.Length / 2f + 0.001f) * 2f;
        if (len < 4f) return Array.Empty<BridgePieceSpec>();

        // On continuous non-gap creek spans >= 10 m, build the signature 1 m humpback arched footbridge.
        if (!p.OpenGap && !p.HasUnderDeckShipWay && len >= 10f)
            return SolveArched(p, len, ctx, groundAtUV);

        return SolveLevel(p, ctx, groundAtUV);
    }

    private static IReadOnlyList<BridgePieceSpec> SolveArched(in CrossingParams p, float len, in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        var list = new List<BridgePieceSpec>(160);
        float deckH = p.DeckH;
        float crownY = deckH + 1.0f;

        float SurfaceAt(float u)
        {
            if (u <= 2.01f || u >= len - 2.01f) return deckH;
            if (u >= 3.99f && u <= len - 3.99f) return crownY;
            return deckH;
        }

        // Plan 2 m-aligned piers at bank ends, ramp shoulders (u = 2, 4, len - 4, len - 2), and <= 4 m along crown.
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
            float hPier = PieceHealth(p, pu, 0f, surfY, 2101);
            float gL = SampleMinGround(groundAtUV, pu, -1.8f, 0.8f, 0.8f, deckH - 4f);
            float gR = SampleMinGround(groundAtUV, pu, 1.8f, 0.8f, 0.8f, deckH - 4f);
            float gC = SampleMinGround(groundAtUV, pu, 0f, 0.8f, 0.8f, deckH - 4f);

            AddCoreWoodPoleStack(list, pu, -1.8f, surfY, gL, hPier);
            AddCoreWoodPoleStack(list, pu, 1.8f, surfY, gR, hPier);
            if (surfY - gC > 3.5f)
                AddCoreWoodPoleStack(list, pu, 0f, surfY, gC, hPier);

            float capU = InsetEndCapU(pu, len);
            list.Add(Piece("wood_wall_log_4x0.5", capU, 0f, surfY - 0.20f, 0f, RoleBeam, hPier));

            bool isEnd = Math.Abs(pu) < 0.1f || Math.Abs(pu - len) < 0.1f;
            bool isShoulder = Math.Abs(pu - 4f) < 0.1f || Math.Abs(pu - (len - 4f)) < 0.1f;
            if ((isEnd || isShoulder) && !p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 2.0f, 2105, WeatheredKeepStandard))
            {
                list.Add(Piece("wood_pole_log", pu, -2.0f, surfY + 0.65f, 0f, RoleRailingPost, hPier));
                list.Add(Piece("wood_pole_log", pu, 2.0f, surfY + 0.65f, 0f, RoleRailingPost, hPier));
            }
        }

        // Flat bank entry bays (u = 1 and len - 1, flush with deckH -> 0.00 m lip).
        foreach (float u in new[] { 1f, len - 1f })
        {
            float hDeck = PieceHealth(p, u, 0f, deckH, 2111);
            AddDeckBay(list, u, deckH, p, hDeck, checkSideRail: true);
        }

        // Single-step arched wood_stair ramps (u = 3 climbs +u at yaw=180; u = len - 3 climbs -u at yaw=0).
        AddRampBay(list, 3f, deckH, isNear: true, p, PieceHealth(p, 3f, 0f, deckH, 2121));
        AddRampBay(list, len - 3f, deckH, isNear: false, p, PieceHealth(p, len - 3f, 0f, deckH, 2122));

        // Elevated crown deck (u = 4..len-4 at deckH + 1.0).
        for (float u = 5f; u < len - 4f; u += 2f)
        {
            float hCrown = PieceHealth(p, u, 0f, crownY, 2131);
            AddDeckBay(list, u, crownY, p, hCrown, checkSideRail: false);
        }

        if (p.Weathered)
            PruneFailingOrnaments(list, ctx, groundAtUV, WeatheredOrnamentShare, out _);

        return list;
    }

    private static void AddDeckBay(List<BridgePieceSpec> list, float u, float y, in CrossingParams p, float h, bool checkSideRail)
    {
        list.Add(Piece("wood_wall_log", u, -1.8f, y - 0.15f, 90f, RoleBeam, h));
        list.Add(Piece("wood_wall_log", u, 0.0f, y - 0.15f, 90f, RoleBeam, h));
        list.Add(Piece("wood_wall_log", u, 1.8f, y - 0.15f, 90f, RoleBeam, h));

        list.Add(Piece("wood_floor", u, -1.0f, y, 0f, RoleDeck, h));
        list.Add(Piece("wood_floor", u, 1.0f, y, 0f, RoleDeck, h));

        if (!checkSideRail || !p.BlockedForSideRail(u))
        {
            if (SurvivesWeathered(p, u, -2.0f, 2141, 0.80f))
            {
                list.Add(Piece("wood_wall_log", u, -2.0f, y + 0.35f, 90f, RoleParapet, h));
                list.Add(Piece("wood_wall_log", u, -2.0f, y + 0.95f, 90f, RoleParapet, h));
            }
            if (SurvivesWeathered(p, u, 2.0f, 2142, 0.80f))
            {
                list.Add(Piece("wood_wall_log", u, 2.0f, y + 0.35f, 90f, RoleParapet, h));
                list.Add(Piece("wood_wall_log", u, 2.0f, y + 0.95f, 90f, RoleParapet, h));
            }
        }
    }

    private static void AddRampBay(List<BridgePieceSpec> list, float uStep, float baseY, bool isNear, in CrossingParams p, float h)
    {
        // Core-wood stringers strictly below the stair tread.
        list.Add(Piece("wood_wall_log", uStep, -1.8f, baseY - 0.15f, 90f, RoleBeam, h));
        list.Add(Piece("wood_wall_log", uStep, 0.0f, baseY - 0.15f, 90f, RoleBeam, h));
        list.Add(Piece("wood_wall_log", uStep, 1.8f, baseY - 0.15f, 90f, RoleBeam, h));

        float stairYaw = isNear ? 180f : 0f;
        list.Add(Piece("wood_stair", uStep, -1.0f, baseY, stairYaw, RoleDeck, h));
        list.Add(Piece("wood_stair", uStep, 1.0f, baseY, stairYaw, RoleDeck, h));

        // Signature Vanillaheim arched core-wood cheek rails (wood_log_26 rises toward local +X).
        float railYaw = isNear ? -90f : 90f;
        if (SurvivesWeathered(p, uStep, -2.0f, 2151, 0.82f))
        {
            list.Add(Piece("wood_log_26", uStep, -2.0f, baseY + 0.05f, railYaw, RoleParapet, h));
            list.Add(Piece("wood_log_26", uStep, -2.0f, baseY + 0.95f, railYaw, RoleParapet, h));
        }
        if (SurvivesWeathered(p, uStep, 2.0f, 2152, 0.82f))
        {
            list.Add(Piece("wood_log_26", uStep, 2.0f, baseY + 0.05f, railYaw, RoleParapet, h));
            list.Add(Piece("wood_log_26", uStep, 2.0f, baseY + 0.95f, railYaw, RoleParapet, h));
        }
    }

    private static IReadOnlyList<BridgePieceSpec> SolveLevel(in CrossingParams p, in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        var segs = ComputeSegments(p, flankTopOverDeck: 2.2f, flankHalfU: 0.55f);
        if (segs.Count == 0) return Array.Empty<BridgePieceSpec>();

        var list = new List<BridgePieceSpec>(140);
        float deckH = p.DeckH;

        for (int s = 0; s < segs.Count; s++)
        {
            Segment seg = segs[s];
            List<float> piers = PlanSegmentPiers(seg, p, maxBay: 4f);

            for (int i = 0; i < piers.Count; i++)
            {
                float pu = piers[i];
                float hPier = PieceHealth(p, pu, 0f, deckH, 2161);
                float gL = SampleMinGround(groundAtUV, pu, -1.8f, 0.8f, 0.8f, deckH - 4f);
                float gR = SampleMinGround(groundAtUV, pu, 1.8f, 0.8f, 0.8f, deckH - 4f);
                float gC = SampleMinGround(groundAtUV, pu, 0f, 0.8f, 0.8f, deckH - 4f);

                AddCoreWoodPoleStack(list, pu, -1.8f, deckH, gL, hPier);
                AddCoreWoodPoleStack(list, pu, 1.8f, deckH, gR, hPier);
                if (deckH - gC > 3.5f)
                    AddCoreWoodPoleStack(list, pu, 0f, deckH, gC, hPier);

                float capU = InsetEndCapU(pu, seg);
                list.Add(Piece("wood_wall_log_4x0.5", capU, 0f, deckH - 0.20f, 0f, RoleBeam, hPier));

                if (!p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, 2.0f, 2165, WeatheredKeepStandard))
                {
                    list.Add(Piece("wood_pole_log", pu, -2.0f, deckH + 0.65f, 0f, RoleRailingPost, hPier));
                    list.Add(Piece("wood_pole_log", pu, 2.0f, deckH + 0.65f, 0f, RoleRailingPost, hPier));
                }
            }

            for (float u = seg.StartU + 1f; u < seg.EndU; u += 2f)
            {
                float hDeck = PieceHealth(p, u, 0f, deckH, 2171);
                AddDeckBay(list, u, deckH, p, hDeck, checkSideRail: true);
            }
        }

        if (p.Weathered)
            PruneFailingOrnaments(list, ctx, groundAtUV, WeatheredOrnamentShare, out _);

        return list;
    }
}
