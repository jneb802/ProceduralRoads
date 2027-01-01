// Shared pure geometry, pier-planning, high-arch planning, weathering, and SupportGraph-probing helpers
// for built-in parametric bridge & viaduct kits.

using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;

namespace ProceduralRoads.BridgeKits;

/// <summary>
/// Pure, stateless, thread-safe geometry, terrain-sampling, bay-planning, high-arch planning, ruin-weathering,
/// and <see cref="ParametricBridgeKits.EvaluateSupport"/> verification helpers shared by built-in parametric bridge &amp; viaduct kits.
/// </summary>
internal static class BridgeKitHelpers
{
    public const float HighArchMinSpan = 64f;
    public const float HighArchMaxSpan = 120f;
    public const float HighArchMaxPierHeight = 20f;
    public const float HighArchWeight = 1.6f;

    /// <summary>Default deterministic keep probability for weathered ornaments/portals.</summary>
    public const float WeatheredKeepStandard = 0.84f;

    public readonly struct CrossingParams
    {
        public readonly float Length;
        public readonly float DeckH;
        public readonly float WaterLevel;
        public readonly Heightmap.Biome Biome;
        public readonly float NavStart;
        public readonly float NavEnd;
        public readonly bool OpenGap;
        public readonly bool Weathered;
        public readonly bool NearHasStairs;
        public readonly bool FarHasStairs;
        public readonly bool NearRowStairs;
        public readonly bool FarRowStairs;
        public readonly bool IsViaduct;
        public readonly float PierDepth;
        public readonly float ShipWayCentre;
        public readonly float ShipWayDeckWidth;
        public readonly float ShipWayPierWidth;
        public readonly int RuinSeed;

        public CrossingParams(in BridgeKitContext ctx)
        {
            Length = ctx.BuiltLength;
            DeckH = ctx.DeckHeight;
            WaterLevel = ctx.WaterLevel;
            Biome = ctx.Biome;
            NavStart = ctx.NavGapStart;
            NavEnd = ctx.NavGapEnd;
            OpenGap = ctx.HasOpenNavGap;
            Weathered = ctx.Weathered;
            NearHasStairs = ctx.NearEndHasStairs;
            FarHasStairs = ctx.FarEndHasStairs;
            NearRowStairs = ctx.NearEndRowStairs;
            FarRowStairs = ctx.FarEndRowStairs;
            IsViaduct = ctx.IsViaduct;
            PierDepth = ctx.PierDepth;
            ShipWayCentre = ctx.ShipWayCentre;
            ShipWayDeckWidth = ctx.ShipWayDeckWidth;
            ShipWayPierWidth = ctx.ShipWayPierWidth;
            RuinSeed = ctx.RuinSeed != 0 ? ctx.RuinSeed : (ctx.CrossingSeed != 0 ? ctx.CrossingSeed : 1337);
        }

        /// <summary>True when a piece center at <paramref name="u"/> would intrude into the open ship fairway.</summary>
        public bool InOpenGap(float u) => OpenGap && u > NavStart - 0.01f && u < NavEnd + 0.01f;

        /// <summary>Additional safety margin for under-deck flanking piers so wide piers and yardarm clearance never clip.</summary>
        public const float UnderDeckMargin = 2.0f;

        /// <summary>True when an under-deck sailing fairway requires piers to stay clear of the ship lane.</summary>
        public bool HasUnderDeckShipWay =>
            !OpenGap && ShipWayCentre >= 0f && ShipWayDeckWidth == 0f && ShipWayPierWidth > 0f;

        /// <summary>Required half-clear distance from <see cref="ShipWayCentre"/> for under-deck piers rising to <see cref="DeckH"/>.</summary>
        public float GetUnderDeckHalfClear(float pierHalfU = 0.55f)
        {
            float baseHalf = ShipWayPierWidth * 0.5f + UnderDeckMargin;
            var (_, pierGap) = ComputeShipGapWidth(0f, Math.Max(0f, DeckH - WaterLevel));
            float bandHalf = pierGap > 0f
                ? pierGap * 0.5f + BridgeLayout.FairwayClearance + pierHalfU
                : 0f;
            return Math.Max(baseHalf, bandHalf);
        }

        /// <summary>Computes exact 2 m-aligned pier coordinates tightly bracketing an under-deck ship lane.</summary>
        public void GetUnderDeckFlanks(out float leftFlank, out float rightFlank, float pierHalfU = 0.55f)
        {
            float half = GetUnderDeckHalfClear(pierHalfU) + 0.05f;
            leftFlank = (float)Math.Floor((ShipWayCentre - half) / 2f) * 2f;
            rightFlank = (float)Math.Ceiling((ShipWayCentre + half) / 2f) * 2f;
        }

        /// <summary>True when <paramref name="u"/> is one of the two piers directly flanking an under-deck ship lane.</summary>
        public bool IsUnderDeckFlank(float u, float pierHalfU = 0.55f)
        {
            if (!HasUnderDeckShipWay) return false;
            GetUnderDeckFlanks(out float l, out float r, pierHalfU);
            return Math.Abs(u - l) < 0.1f || Math.Abs(u - r) < 0.1f;
        }

        /// <summary>True when an under-deck sailing fairway forbids piers at <paramref name="u"/>.</summary>
        public bool InUnderDeckPierKeepOut(float u, float pierHalfU = 0.55f)
        {
            if (OpenGap) return InOpenGap(u);
            if (HasUnderDeckShipWay)
            {
                float half = GetUnderDeckHalfClear(pierHalfU);
                return u > ShipWayCentre - half && u < ShipWayCentre + half;
            }
            return false;
        }

        /// <summary>True when overhead entry gates, tall portals, archways, or cantilevered roofs must be skipped at <paramref name="u"/> to leave stair entrances clear.</summary>
        public bool BlockedForOverheadGate(float u) =>
            (NearHasStairs && u <= 2.1f) || (FarHasStairs && u >= Length - 2.1f);

        /// <summary>True when side railings/parapets along the deck edges must be skipped at <paramref name="u"/> because a row-staircase exits laterally off that end bay.</summary>
        public bool BlockedForSideRail(float u) =>
            (NearRowStairs && u <= 2.1f) || (FarRowStairs && u >= Length - 2.1f);
    }

    public readonly struct Segment
    {
        public readonly float StartU;
        public readonly float EndU;
        public readonly bool NearEndIsGapEdge;
        public readonly bool FarEndIsGapEdge;

        public Segment(float startU, float endU, bool nearGapEdge, bool farGapEdge)
        {
            StartU = startU;
            EndU = endU;
            NearEndIsGapEdge = nearGapEdge;
            FarEndIsGapEdge = farGapEdge;
        }
    }

    /// <summary>
    /// Splits <c>[0, p.Length]</c> into 1 (continuous) or 2 (split around open ship fairway) 2 m-aligned segments.
    /// Widens the opening automatically via <see cref="ComputeShipGapWidth"/> whenever flanking
    /// towers/portals or high viaduct piers rise into the 8..9 m Longship yardarm band.
    /// </summary>
    public static List<Segment> ComputeSegments(
        in CrossingParams p,
        float flankTopOverDeck = 0f,
        float flankHalfU = 0.5f)
    {
        var segs = new List<Segment>(2);
        float len = (float)Math.Floor(p.Length / 2f + 0.001f) * 2f;
        if (len < 2f) return segs;

        if (!p.OpenGap)
        {
            segs.Add(new Segment(0f, len, nearGapEdge: false, farGapEdge: false));
            return segs;
        }

        float navStart = p.NavStart;
        float navEnd = p.NavEnd;
        float centre = p.ShipWayCentre >= 0f ? p.ShipWayCentre : (navStart + navEnd) * 0.5f;

        float topOverWater = Math.Max(0f, p.DeckH + flankTopOverDeck - p.WaterLevel);
        var (_, reqPierGap) = ComputeShipGapWidth(0f, topOverWater);
        if (reqPierGap > 0f)
        {
            float reqHalf = reqPierGap * 0.5f + BridgeLayout.FairwayClearance + flankHalfU;
            navStart = Math.Min(navStart, centre - reqHalf);
            navEnd = Math.Max(navEnd, centre + reqHalf);
        }

        float nearEnd = (float)Math.Floor((navStart - 0.05f) / 2f) * 2f;
        float farStart = (float)Math.Ceiling((navEnd + 0.05f) / 2f) * 2f;

        if (nearEnd >= 2f)
            segs.Add(new Segment(0f, Math.Min(nearEnd, len), nearGapEdge: false, farGapEdge: true));
        if (len - farStart >= 2f)
            segs.Add(new Segment(Math.Max(0f, farStart), len, nearGapEdge: true, farGapEdge: false));
        return segs;
    }

    /// <summary>
    /// Computes evenly-spaced 2 m-aligned pier <c>u</c> positions covering <paramref name="seg"/> at most
    /// <paramref name="maxBay"/> metres apart, always placing piers at <c>StartU</c> and <c>EndU</c> and
    /// tightly bracketing any under-deck ship fairway without intruding into it.
    /// </summary>
    public static List<float> PlanSegmentPiers(in Segment seg, in CrossingParams p, float maxBay, float pierHalfU = 0.55f)
    {
        var piers = new List<float>();
        float span = seg.EndU - seg.StartU;
        if (span < 1.5f) return piers;

        if (p.HasUnderDeckShipWay)
        {
            p.GetUnderDeckFlanks(out float leftFlank, out float rightFlank, pierHalfU);
            if (leftFlank > seg.StartU + 0.5f && rightFlank < seg.EndU - 0.5f)
            {
                AppendEvenPiers(piers, seg.StartU, leftFlank, maxBay);
                AppendEvenPiers(piers, rightFlank, seg.EndU, maxBay);
                return piers;
            }
        }

        AppendEvenPiers(piers, seg.StartU, seg.EndU, maxBay);
        return piers;
    }

    public static void AppendEvenPiers(List<float> piers, float startU, float endU, float maxBay)
    {
        float span = endU - startU;
        if (span < 0.5f)
        {
            if (piers.Count == 0 || Math.Abs(piers[piers.Count - 1] - startU) > 0.5f)
                piers.Add(startU);
            return;
        }

        int bayCount = Math.Max(1, (int)Math.Ceiling(span / maxBay - 1e-4f));
        float prev = startU;
        if (piers.Count == 0 || Math.Abs(piers[piers.Count - 1] - startU) > 0.5f)
            piers.Add(startU);

        for (int i = 1; i < bayCount; i++)
        {
            float raw = startU + span * i / bayCount;
            float snapped = (float)Math.Round(raw / 2f) * 2f;
            if (snapped <= prev + 1.5f || snapped >= endU - 1.5f) continue;
            piers.Add(snapped);
            prev = snapped;
        }

        if (endU > prev + 0.5f)
            piers.Add(endU);
    }

    /// <summary>Insets a bank-end transverse pier cap inside <c>[seg.StartU, seg.EndU]</c> by <paramref name="inset"/> metres.</summary>
    public static float InsetEndCapU(float pu, in Segment seg, float inset = 0.25f)
    {
        if (!seg.NearEndIsGapEdge && Math.Abs(pu - seg.StartU) < 0.05f) return pu + inset;
        if (!seg.FarEndIsGapEdge && Math.Abs(pu - seg.EndU) < 0.05f) return pu - inset;
        return pu;
    }

    /// <summary>Insets a bank-end transverse pier cap inside <c>[0, len]</c> by <paramref name="inset"/> metres.</summary>
    public static float InsetEndCapU(float pu, float len, float inset = 0.25f)
    {
        if (Math.Abs(pu) < 0.05f) return pu + inset;
        if (Math.Abs(pu - len) < 0.05f) return pu - inset;
        return pu;
    }

    /// <summary>Samples the lowest terrain elevation across a pier footprint centered at <c>(u, v)</c>.</summary>
    public static float SampleMinGround(
        Func<float, float, float> groundAtUV,
        float u, float v, float halfU, float halfV, float fallbackY)
    {
        float minG = float.PositiveInfinity;
        for (int iu = -1; iu <= 1; iu++)
        {
            for (int iv = -1; iv <= 1; iv++)
            {
                float g = groundAtUV(u + iu * halfU, v + iv * halfV);
                if (!float.IsNaN(g) && !float.IsInfinity(g) && g < minG)
                    minG = g;
            }
        }
        return float.IsPositiveInfinity(minG) ? fallbackY : minG;
    }

    /// <summary>Ruin roles of a custom kit's weathered health and of whether its ornaments stand (<see cref="BridgeLayout.Ruin"/>,
    /// apart from every other kit's).</summary>
    public const int RoleCustomWeathering = 38, RoleCustomSurvival = 39;

    /// <summary>A custom kit's roll in [0, 1) of <paramref name="role"/> for a piece at <c>(u, v)</c> and <paramref name="height"/>
    /// (half metres), keyed as every kit's ruin is
    /// (<see cref="BridgeLayout.Ruin"/>: the crossing's ruin seed, the place, the kit's <paramref name="tag"/>).</summary>
    private static float WeatheringRoll(in CrossingParams p, int role, float u, float v, int height, int tag) =>
        new BridgeLayout.Ruin(p.RuinSeed).Roll((int)Math.Round(u * 2f), (int)Math.Round(v * 2f), role, unchecked(tag * 4096 + height));

    /// <summary>A weathered piece's health, as every weathered piece's (<see cref="BridgeLayout.LocationHealth"/>, vanilla's
    /// location damage) on its roll; 1 when not weathered.</summary>
    public static float PieceHealth(in CrossingParams p, float u, float v, float y, int tag) =>
        p.Weathered ? BridgeLayout.LocationHealth(WeatheringRoll(p, RoleCustomWeathering, u, v, (int)Math.Round(y * 2f), tag)) : 1f;

    /// <summary>True if a weathered decorative/railing piece survives deterministic ruin attrition.</summary>
    public static bool SurvivesWeathered(in CrossingParams p, float u, float v, int tag, float keepChance) =>
        !p.Weathered || WeatheringRoll(p, RoleCustomSurvival, u, v, 0, tag) < keepChance;

    /// <summary>Creates a zero-allocation <see cref="BridgePieceSpec"/> record (unit scale).</summary>
    public static BridgePieceSpec Piece(
        string prefab, float u, float v, float y,
        float yaw, byte role, float health = 1f,
        float pitch = 0f, float roll = 0f) =>
        new(prefab, u, v, y, yaw, role, health, pitch, roll, 1f);

    /// <summary>Creates a zero-allocation uniformly scaled upright <c>cliff_mistlands2</c> rock mound record.</summary>
    public static BridgePieceSpec RockMound(float u, float v, float y, float scale, float yaw = 0f) =>
        new("cliff_mistlands2", u, v, y, yaw, RoleMound, 1f, 0f, 0f, scale);

    /// <summary>Adds a vertical stack of native Valheim <c>woodiron_pole</c> columns.</summary>
    public static void AddWoodIronPoleStack(
        List<BridgePieceSpec> list, float u, float v, float topCenterY, float bottomY, float health)
    {
        for (float y = topCenterY; y >= bottomY - 1.5f; y -= 2f)
            list.Add(Piece("woodiron_pole", u, v, y, 0f, RolePost, health));
    }

    /// <summary>Adds a vertical stack of native core-wood log piles (<c>wood_pole_log_4</c> + <c>wood_pole_log</c>).</summary>
    public static void AddCoreWoodPoleStack(
        List<BridgePieceSpec> list, float u, float v, float topY, float bottomY, float health)
    {
        float curTop = topY;
        while (curTop > bottomY - 1.0f)
        {
            float remaining = curTop - bottomY;
            if (remaining >= 3.5f)
            {
                list.Add(Piece("wood_pole_log_4", u, v, curTop - 2.0f, 0f, RolePost, health));
                curTop -= 4.0f;
            }
            else
            {
                list.Add(Piece("wood_pole_log", u, v, curTop - 1.0f, 0f, RolePost, health));
                curTop -= 2.0f;
            }
        }
    }

    /// <summary>Adds a vertical stack of native Ashlands <c>Piece_flametal_pillar</c> columns.</summary>
    public static void AddFlametalPillarStack(
        List<BridgePieceSpec> list, float u, float v, float topY, float bottomY, float health)
    {
        for (float curTop = topY; curTop > bottomY - 1.0f; curTop -= 2.0f)
            list.Add(Piece("Piece_flametal_pillar", u, v, curTop - 2.0f, 0f, RolePost, health));
    }

    /// <summary>Adds a vertical stack of native Deep North <c>stave_pole_4m</c> columns.</summary>
    public static void AddStavePoleStack(
        List<BridgePieceSpec> list, float u, float v, float topY, float bottomY, float health)
    {
        for (float curTop = topY; curTop > bottomY - 1.0f; curTop -= 4.0f)
            list.Add(Piece("stave_pole_4m", u, v, curTop - 3.0f, 0f, RolePost, health));
    }

    /// <summary>Adds a grounded glacial ice cutwater footing of native Deep North <c>piece_icecube</c> blocks.</summary>
    public static void AddIceCutwaterStack(
        List<BridgePieceSpec> list, float u, float v, float maxTopY, float groundY, float health)
    {
        float startY = (float)Math.Floor(groundY) - 0.5f;
        for (int k = 0; k < 4; k++)
        {
            float y = startY + k;
            if (y + 0.95f > maxTopY) break;
            list.Add(Piece("piece_icecube", u, v, y, 0f, RolePost, health));
        }
    }

    /// <summary>Adds a vertical stack of 2 m <c>stone_pillar</c> columns.</summary>
    public static void AddStonePillarStack(
        List<BridgePieceSpec> list, float u, float v, float topCenterY, float bottomY, float health)
    {
        for (float y = topCenterY; y >= bottomY - 1.5f; y -= 2f)
            list.Add(Piece("stone_pillar", u, v, y, 0f, RolePost, health));
    }

    /// <summary>
    /// Runs <see cref="EvaluateSupport"/> on <paramref name="list"/> and iteratively prunes any failing
    /// non-deck ornament/railing pieces and the supports under a parapet (a ruined parapet's column falls with it).
    /// </summary>
    public static bool PruneFailingOrnaments(
        List<BridgePieceSpec> list,
        in BridgeKitContext ctx,
        Func<float, float, float> groundAtUV,
        float targetMinShare,
        out float minShare)
    {
        minShare = float.PositiveInfinity;
        if (list.Count == 0)
            return true;

        for (int round = 0; round < 3; round++)
        {
            float[] scores = EvaluateSupport(list, ctx, groundAtUV, out int[] statuses, out string? err, omitBuried: round == 0);
            if (err != null || statuses.Length != list.Count)
                return false;

            List<int>? toRemove = null;
            float localMin = float.PositiveInfinity;
            bool structuralFailed = false;

            for (int i = 0; i < statuses.Length; i++)
            {
                int st = statuses[i];
                if (st == SupportStatusFalls || (st == SupportStatusHeld && scores[i] < targetMinShare))
                {
                    byte role = list[i].Role;
                    if (role == RoleParapet || role == RoleParapetSupport || role == RoleRailingPost || role == RoleFlair)
                    {
                        toRemove ??= new List<int>();
                        toRemove.Add(i);
                    }
                    else if (st == SupportStatusFalls)
                    {
                        structuralFailed = true;
                    }
                }
                if (st == SupportStatusHeld && !float.IsNaN(scores[i]) && scores[i] < localMin)
                    localMin = scores[i];
            }

            minShare = localMin;
            if (toRemove == null || toRemove.Count == 0)
                return !structuralFailed && (float.IsPositiveInfinity(localMin) || localMin >= targetMinShare);

            for (int i = toRemove.Count - 1; i >= 0; i--)
                list.RemoveAt(toRemove[i]);
        }
        return true;
    }

    // ---- Shared High-Arch Sailable Hero Kit Geometry & Fit Helpers ----

    /// <summary>How far a high arch's step clears the top of the ship's band it climbs over, metres.</summary>
    public const float HighArchStepOverBand = 0.35f;

    /// <summary>How far a high arch's crown, where its flanking watchtowers seat, stands over the ship's top, metres.</summary>
    public const float HighArchCrownOverShip = 1.25f;

    /// <summary>The top of the ship's widest band over the water (<see cref="Ships.RiverShip"/>'s yardarm), metres.</summary>
    private static float YardTop()
    {
        Ships.Band[] bands = Ships.RiverShip.Bands;
        Ships.Band widest = bands[0];
        for (int i = 1; i < bands.Length; i++)
            if (bands[i].Width > widest.Width) widest = bands[i];
        return widest.Top;
    }

    /// <summary>
    /// Minimum horizontal distance needed on each side of <c>ShipWayCentre</c> for a 1:2 stair ramp
    /// to climb above both the ship's yardarm and its masthead (<see cref="Ships.RiverShip"/>'s bands) AND seat both flanking
    /// watchtowers cleanly on the flat crown outside the 3D ship lane.
    /// </summary>
    public static float RequiredHighArchSideRun(float deckH, float waterLevel)
    {
        int stepsToYardarm = Math.Max(0, (int)Math.Ceiling(waterLevel + YardTop() + HighArchStepOverBand - deckH));
        int stepsToMasthead = Math.Max(0, (int)Math.Ceiling(waterLevel + Ships.RiverShip.Top + HighArchStepOverBand - deckH));
        int minCrownSteps = HighArchCrownSteps(deckH, waterLevel);
        float needYard = 2f + 2f * stepsToYardarm + 8.0f;
        float needMast = 2f + 2f * stepsToMasthead + 4.0f;
        float needFlank = 2f + 2f * minCrownSteps + 9.0f;
        return Math.Max(needFlank, Math.Max(needYard, needMast));
    }

/// <summary>The fewest steps a high arch climbs to its crown over the ship (<see cref="HighArchCrownOverShip"/> over    /// <see cref="Ships.RiverShip"/>'s top), never fewer than 4.</summary>    public static int HighArchCrownSteps(float deckH, float waterLevel) =>        Math.Max(4, (int)Math.Ceiling(waterLevel + Ships.RiverShip.Top + HighArchCrownOverShip - deckH));
    /// <summary>The fewest steps a high arch climbs to its crown over the ship (<see cref="HighArchCrownOverShip"/> over
    /// <see cref="Ships.RiverShip"/>'s top), never fewer than 4.</summary>
    public static int HighArchCrownSteps(float deckH, float waterLevel) =>
        Math.Max(4, (int)Math.Ceiling(waterLevel + Ships.RiverShip.Top + HighArchCrownOverShip - deckH));

    /// <summary>True when both banks around <paramref name="centre"/> have enough span to arch continuously over a Longship.</summary>
    public static bool CanArchContinuouslyOverShip(float len, float centre, float deckH, float waterLevel)
    {
        float need = RequiredHighArchSideRun(deckH, waterLevel);
        return centre >= need && (len - centre) >= need;
    }

    /// <summary>
    /// Shared crossing fit filter for High-Arch Sailable Hero Kits (evaluated ONLY during kit selection, NEVER in A*):
    /// activates on wide navigable crossings with <c>BuiltLength &gt;= minSpan</c>, enough run on both banks to arch
    /// continuously over the 3D Longship silhouette, and watchtower crown height within <see cref="IronPierCeiling"/>.
    /// </summary>
    public static bool FitsHighArchKit(in BridgeKitContext ctx, float minSpan = HighArchMinSpan)
    {
        var p = new CrossingParams(ctx);
        bool hasShipWay = p.OpenGap || p.HasUnderDeckShipWay
            || (p.ShipWayCentre >= 0f && (p.ShipWayDeckWidth >= 6f || p.ShipWayPierWidth >= 6f));
        if (!hasShipWay || p.Length < minSpan)
            return false;

        float centre = p.ShipWayCentre >= 0f ? p.ShipWayCentre : p.Length * 0.5f;
        if (!CanArchContinuouslyOverShip(p.Length, centre, p.DeckH, p.WaterLevel))
            return false;

        if (HighArchEffectivePierDepth(p.PierDepth, p.DeckH, p.WaterLevel, hasShipWay: true) > IronPierCeiling)
            return false;

        return true;
    }

    /// <summary>Pre-computed ramp, crown, flank-tower, and pier-grid geometry shared by High-Arch kits.</summary>
    public readonly struct HighArchPlan
    {
        public readonly float Length;
        public readonly float DeckH;
        public readonly float WaterLevel;
        public readonly float Centre;
        public readonly int Steps;
        public readonly float TopY;
        public readonly float NearRampStart;
        public readonly float NearRampEnd;
        public readonly float FarRampStart;
        public readonly float FarRampEnd;
        public readonly float LeftFlank;
        public readonly float RightFlank;
        public readonly List<float> Piers;

        public HighArchPlan(
            float length, float deckH, float waterLevel, float centre, int steps, float topY,
            float nearRampStart, float nearRampEnd, float farRampStart, float farRampEnd,
            float leftFlank, float rightFlank, List<float> piers)
        {
            Length = length;
            DeckH = deckH;
            WaterLevel = waterLevel;
            Centre = centre;
            Steps = steps;
            TopY = topY;
            NearRampStart = nearRampStart;
            NearRampEnd = nearRampEnd;
            FarRampStart = farRampStart;
            FarRampEnd = farRampEnd;
            LeftFlank = leftFlank;
            RightFlank = rightFlank;
            Piers = piers;
        }

        /// <summary>Exact walking-surface elevation (stepped on ramps, flat on bank entries &amp; crown) at bridge-local <paramref name="u"/>.</summary>
        public float SurfaceAt(float u)
        {
            if (u <= NearRampStart) return DeckH;
            if (u >= FarRampEnd) return DeckH;
            if (u < NearRampEnd) return DeckH + (float)Math.Floor((u - NearRampStart) / 2f + 1e-4f);
            if (u > FarRampStart) return DeckH + (float)Math.Floor((FarRampEnd - u) / 2f + 1e-4f);
            return TopY;
        }

        public bool IsFlankTower(float pu) =>
            Math.Abs(pu - LeftFlank) < 0.1f || Math.Abs(pu - RightFlank) < 0.1f;

        public bool IsBankEnd(float pu) =>
            Math.Abs(pu) < 0.1f || Math.Abs(pu - Length) < 0.1f;

        /// <summary>True if a pier at <paramref name="pu"/> may spring a longitudinal arch toward <c>+u</c> without intruding into the ship fairway.</summary>
        public bool CanSpringPlusU(int pierIndex, float minGap)
        {
            if (pierIndex + 1 >= Piers.Count) return false;
            float pu = Piers[pierIndex];
            if (Math.Abs(pu - LeftFlank) < 0.1f) return false;
            return Piers[pierIndex + 1] - pu >= minGap;
        }

        /// <summary>True if a pier at <paramref name="pu"/> may spring a longitudinal arch toward <c>-u</c> without intruding into the ship fairway.</summary>
        public bool CanSpringMinusU(int pierIndex, float minGap)
        {
            if (pierIndex <= 0) return false;
            float pu = Piers[pierIndex];
            if (Math.Abs(pu - RightFlank) < 0.1f) return false;
            return pu - Piers[pierIndex - 1] >= minGap;
        }
    }

    /// <summary>
    /// Computes the shared continuous high-arch geometry for <paramref name="p"/>.
    /// Sets <paramref name="needsSplitFallback"/> when an extreme off-center open-gap or deep-channel scenario
    /// would exceed ramp run or <see cref="IronPierCeiling"/>, so the caller can invoke its split fallback.
    /// </summary>
    public static bool TryComputeHighArchPlan(
        in CrossingParams p,
        Func<float, float, float> groundAtUV,
        out HighArchPlan plan,
        out bool needsSplitFallback,
        float flankHalfU = 1.25f,
        float maxBay = 6f)
    {
        plan = default;
        needsSplitFallback = false;

        float len = (float)Math.Floor(p.Length / 2f + 0.001f) * 2f;
        if (len < 16f) return false;

        bool hasShip = p.OpenGap || p.HasUnderDeckShipWay;
        float rawCentre = p.ShipWayCentre >= 0f ? p.ShipWayCentre : len * 0.5f;
        float centre = (float)Math.Round(rawCentre / 2f) * 2f;

        float deckH = p.DeckH;
        float water = p.WaterLevel;

        // Minimum horizontal half-clear from rawCentre so flanking watchtower piers clear all 4 3D Ships.RiverShip.Bands.
        float minFlankClear = 10f;
        if (hasShip)
        {
            var (_, reqPierGap) = ComputeShipGapWidth(0f, Math.Max(HighArchCrownOverWater, deckH + 14f - water));
            float bandHalf = reqPierGap > 0f
                ? reqPierGap * 0.5f + BridgeLayout.FairwayClearance + flankHalfU
                : 9.0f;
            minFlankClear = p.HasUnderDeckShipWay
                ? Math.Max(bandHalf, p.GetUnderDeckHalfClear(flankHalfU) + 0.5f)
                : bandHalf;
        }

        float reqLeftFlank = (float)Math.Floor((rawCentre - minFlankClear) / 2f) * 2f;
        float reqRightFlank = (float)Math.Ceiling((rawCentre + minFlankClear) / 2f) * 2f;

        float midGround = SampleMinGround(groundAtUV, centre, 0f, 4f, 2f, deckH - 6f);
        float desiredTop = (!hasShip && deckH - midGround > 12f)
            ? deckH + HighArchMinCrownRise
            : Math.Max(deckH + HighArchMinCrownRise, water + HighArchCrownOverWater);
        int desiredSteps = Math.Max(4, (int)Math.Ceiling(desiredTop - deckH));
        int minShipSteps = hasShip
            ? HighArchCrownSteps(deckH, water)
            : 4;

        int maxStepsBySpan = hasShip
            ? (int)Math.Floor(Math.Min(reqLeftFlank - 2f, len - 2f - reqRightFlank) / 2f)
            : Math.Max(2, (int)Math.Floor((len - 12f) / 4f));

        if (p.OpenGap && (!CanArchContinuouslyOverShip(len, rawCentre, deckH, water)
            || maxStepsBySpan < minShipSteps
            || reqLeftFlank < 4f
            || reqRightFlank > len - 4f))
        {
            needsSplitFallback = true;
            return false;
        }

        int steps = Math.Max(2, Math.Min(desiredSteps, maxStepsBySpan));
        if (hasShip && steps < minShipSteps)
        {
            if (p.OpenGap)
            {
                needsSplitFallback = true;
                return false;
            }
            steps = Math.Max(2, Math.Min(desiredSteps, Math.Max(2, (int)Math.Floor((len - 12f) / 4f))));
        }

        float topY = deckH + steps;
        float rampRun = 2f * steps;
        float minNearRampEnd = 2f + rampRun;
        float maxFarRampStart = len - 2f - rampRun;

        float leftFlank;
        float rightFlank;
        if (hasShip)
        {
            float prefClear = Math.Max(10f, minFlankClear);
            float prefLeft = (float)Math.Floor((rawCentre - prefClear) / 2f) * 2f;
            float prefRight = (float)Math.Ceiling((rawCentre + prefClear) / 2f) * 2f;

            leftFlank = Math.Max(minNearRampEnd, Math.Min(reqLeftFlank, prefLeft));
            rightFlank = Math.Min(maxFarRampStart, Math.Max(reqRightFlank, prefRight));

            float tightHalf = Math.Min(rawCentre - leftFlank, rightFlank - rawCentre);
            float symLeft = (float)Math.Floor((rawCentre - tightHalf) / 2f) * 2f;
            float symRight = (float)Math.Ceiling((rawCentre + tightHalf) / 2f) * 2f;
            if (symLeft >= minNearRampEnd && symRight <= maxFarRampStart
                && symLeft <= reqLeftFlank && symRight >= reqRightFlank)
            {
                leftFlank = symLeft;
                rightFlank = symRight;
            }

            if (leftFlank > reqLeftFlank || rightFlank < reqRightFlank || leftFlank < minNearRampEnd || rightFlank > maxFarRampStart)
            {
                if (p.OpenGap)
                {
                    needsSplitFallback = true;
                    return false;
                }
                leftFlank = Math.Max(4f, Math.Min(reqLeftFlank, leftFlank));
                rightFlank = Math.Min(len - 4f, Math.Max(reqRightFlank, rightFlank));
            }
        }
        else
        {
            float halfCrown = Math.Min(10f, Math.Max(4f, (maxFarRampStart - minNearRampEnd) * 0.5f));
            leftFlank = (float)Math.Floor((centre - halfCrown) / 2f) * 2f;
            rightFlank = (float)Math.Ceiling((centre + halfCrown) / 2f) * 2f;
            if (leftFlank < minNearRampEnd) leftFlank = minNearRampEnd;
            if (rightFlank > maxFarRampStart) rightFlank = maxFarRampStart;
        }

        // Guard against deep-river watchtower collapse: if raised crown height over flank riverbed exceeds IronPierCeiling,
        // decline continuous crown and fall back to the flat split bridge (whose piers stop at deckH).
        float leftFlankG = SampleMinGround(groundAtUV, leftFlank, 0f, 1.0f, 1.8f, deckH - 6f);
        float rightFlankG = SampleMinGround(groundAtUV, rightFlank, 0f, 1.0f, 1.8f, deckH - 6f);
        if (topY - Math.Min(leftFlankG, rightFlankG) > IronPierCeiling - 0.5f)
        {
            needsSplitFallback = true;
            return false;
        }

        float flankHalfSpan = Math.Max(4f, Math.Max(centre - leftFlank, rightFlank - centre));
        float symCrownHalf = Math.Max(0f, Math.Min(centre - minNearRampEnd, maxFarRampStart - centre));
        float crownHalf = Math.Max(flankHalfSpan, symCrownHalf);

        float nearRampEnd = (float)Math.Floor((centre - crownHalf) / 2f) * 2f;
        float farRampStart = (float)Math.Ceiling((centre + crownHalf) / 2f) * 2f;
        if (nearRampEnd < minNearRampEnd) nearRampEnd = minNearRampEnd;
        if (farRampStart > maxFarRampStart) farRampStart = maxFarRampStart;
        if (nearRampEnd > leftFlank) nearRampEnd = leftFlank;
        if (farRampStart < rightFlank) farRampStart = rightFlank;

        float nearRampStart = nearRampEnd - rampRun;
        float farRampEnd = farRampStart + rampRun;
        if (nearRampStart < 2f)
        {
            nearRampStart = 2f;
            nearRampEnd = 2f + rampRun;
        }
        if (farRampEnd > len - 2f)
        {
            farRampEnd = len - 2f;
            farRampStart = farRampEnd - rampRun;
        }

        if (!hasShip)
        {
            if (leftFlank < nearRampEnd) leftFlank = nearRampEnd;
            if (rightFlank > farRampStart) rightFlank = farRampStart;
        }

        var piers = new List<float>();
        if (hasShip)
        {
            AppendEvenPiers(piers, 0f, leftFlank, maxBay);
            AppendEvenPiers(piers, rightFlank, len, maxBay);
        }
        else
        {
            AppendEvenPiers(piers, 0f, leftFlank, maxBay);
            AppendEvenPiers(piers, leftFlank, rightFlank, maxBay);
            AppendEvenPiers(piers, rightFlank, len, maxBay);
        }

        plan = new HighArchPlan(
            len, deckH, water, centre, steps, topY,
            nearRampStart, nearRampEnd, farRampStart, farRampEnd,
            leftFlank, rightFlank, piers);
        return true;
    }

    /// <summary>Adds 4 longitudinal iron/flametal stringers (plus optional transverse tie) under a 2 m deck bay.</summary>
    public static void AddHighArchDeckStringers(
        List<BridgePieceSpec> list, float u, float beamY, string beamPrefab, float health,
        float outerV = 1.6f, bool includeTransverse = false)
    {
        list.Add(Piece(beamPrefab, u, -outerV, beamY, 90f, RoleBeam, health));
        list.Add(Piece(beamPrefab, u, -1.0f, beamY, 90f, RoleBeam, health));
        list.Add(Piece(beamPrefab, u, 1.0f, beamY, 90f, RoleBeam, health));
        list.Add(Piece(beamPrefab, u, outerV, beamY, 90f, RoleBeam, health));
        if (includeTransverse)
        {
            list.Add(Piece(beamPrefab, u, -1.0f, beamY, 0f, RoleBeam, health));
            list.Add(Piece(beamPrefab, u, 1.0f, beamY, 0f, RoleBeam, health));
        }
    }

    /// <summary>Adds the stepped <c>woodiron_beam</c> + <c>woodiron_pole</c> structural spine for one 2 m ramp step.</summary>
    public static void AddHighArchWoodIronStepSpine(
        List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, float health,
        float outerV = 1.6f, bool tieEntryBase = false)
    {
        AddHighArchDeckStringers(list, uStep, stepY - 0.15f, "woodiron_beam", health, outerV);

        float upperEdgeU = isNear ? uStep + 1f : uStep - 1f;
        float upperBeamY = stepY + 1.0f - 0.15f;
        list.Add(Piece("woodiron_beam", upperEdgeU, -1.0f, upperBeamY, 0f, RoleBeam, health));
        list.Add(Piece("woodiron_beam", upperEdgeU, 1.0f, upperBeamY, 0f, RoleBeam, health));
        list.Add(Piece("woodiron_pole", upperEdgeU, -outerV, stepY - 0.15f, 0f, RoleBeam, health));
        list.Add(Piece("woodiron_pole", upperEdgeU, outerV, stepY - 0.15f, 0f, RoleBeam, health));

        if (tieEntryBase)
        {
            float lowerEdgeU = isNear ? uStep - 1f : uStep + 1f;
            list.Add(Piece("woodiron_pole", lowerEdgeU, -outerV, stepY - 0.95f, 0f, RoleBeam, health));
            list.Add(Piece("woodiron_pole", lowerEdgeU, outerV, stepY - 0.95f, 0f, RoleBeam, health));
        }
    }

    /// <summary>Adds the stepped <c>Piece_flametal_beam</c> + bottom-origin <c>Piece_flametal_pillar</c> structural spine for one 2 m Ashlands ramp step.</summary>
    public static void AddHighArchFlametalStepSpine(
        List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, float health,
        float outerV = 1.75f, bool tieEntryBase = false)
    {
        AddHighArchDeckStringers(list, uStep, stepY - 0.25f, "Piece_flametal_beam", health, outerV);

        float upperEdgeU = isNear ? uStep + 1f : uStep - 1f;
        list.Add(Piece("Piece_flametal_beam", upperEdgeU, -1.0f, stepY + 0.75f, 0f, RoleBeam, health));
        list.Add(Piece("Piece_flametal_beam", upperEdgeU, 1.0f, stepY + 0.75f, 0f, RoleBeam, health));
        list.Add(Piece("Piece_flametal_pillar", upperEdgeU, -outerV, stepY - 1.25f, 0f, RoleBeam, health));
        list.Add(Piece("Piece_flametal_pillar", upperEdgeU, outerV, stepY - 1.25f, 0f, RoleBeam, health));

        if (tieEntryBase)
        {
            float lowerEdgeU = isNear ? uStep - 1f : uStep + 1f;
            list.Add(Piece("Piece_flametal_pillar", lowerEdgeU, -outerV, stepY - 2.00f, 0f, RoleBeam, health));
            list.Add(Piece("Piece_flametal_pillar", lowerEdgeU, outerV, stepY - 2.00f, 0f, RoleBeam, health));
        }
    }
}
