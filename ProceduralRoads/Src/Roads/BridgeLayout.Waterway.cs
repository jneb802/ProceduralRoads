using System;
using UnityEngine;

namespace ProceduralRoads;

public static partial class BridgeLayout
{
    /// <summary>Grid spacing (metres) of the coarse two-sided waterway connectivity probe (<see cref="IsNavigableWaterway"/>):
    /// finer than <see cref="Ships.NarrowestWay"/> so a narrow navigable channel never slips between grid points at any angle,
    /// and a whole number of metres so integer vertex reads hit <see cref="RoadNetworkGenerator.GroundBeforeRoads(float, float, WorldGenerator)"/>'s fast path.</summary>
    public const float WaterwayCellSize = 8f;

    /// <summary>Continuous navigable distance (metres) from the crossing on one side that counts as open water / a long navigable
    /// waterway (<see cref="IsNavigableWaterway"/>, Case 1).</summary>
    public const float WaterwayOpenReach = 300f;

    /// <summary>Minimum continuous navigable reach (metres) required on the smaller side of a sea- or open-water-connected crossing
    /// so a tiny dead-end cove or inlet does not open a navigation gap, and the minimum distance at which
    /// <see cref="RoadBiome.IsOcean"/> triggers open-sea exit (so a small deep crater pond whose centre dips into Ocean biome is
    /// not mistaken for the sea).</summary>
    public const float WaterwaySideMinReach = 120f;

    /// <summary>Minimum navigable <see cref="WaterwayCellSize"/> m cells required on the smaller side of a Case 1 crossing.</summary>
    public const int WaterwaySideMinCells = 12;

    /// <summary>Minimum continuous navigable distance (metres) required on BOTH sides of a crossing over a major inland lake or
    /// sound that does not reach the sea (<see cref="IsNavigableWaterway"/>, Case 2).</summary>
    public const float WaterwayLakeReach = 250f;

    /// <summary>The most navigable cells one side of <see cref="IsNavigableWaterway"/> takes. Only water counts: the banks read
    /// around it do not, so a narrow or winding channel keeps its whole reach. A side reads at most eight neighbours per cell
    /// taken, plus its seeds along the crossing.</summary>
    public const int WaterwayMaxCellsPerSide = 450;

    /// <summary>One side of a crossing as measured by <see cref="ProbeWaterway"/>.</summary>
    internal readonly struct WaterwaySide
    {
        public readonly bool ReachesOpenWater;
        public readonly float MaxDistance;
        public readonly int NavigableCells;
        public readonly int Samples;

        public WaterwaySide(bool reachesOpenWater, float maxDistance, int navigableCells, int samples)
        {
            ReachesOpenWater = reachesOpenWater;
            MaxDistance = maxDistance;
            NavigableCells = navigableCells;
            Samples = samples;
        }
    }

    /// <summary>
    /// Whether a crossing's afloat channel (<paramref name="runStart"/>..<paramref name="runEnd"/> metres from
    /// <see cref="RoadCrossing.FromBank"/>) is part of a genuinely navigable waterway that a ship can sail THROUGH, rather than
    /// an isolated inland pond or dead-end cove. Pure over the world's terrain (<see cref="RoadCrossingDetector.Ground"/>,
    /// <see cref="RoadCrossingDetector.Afloat"/>, <see cref="RoadBiome.IsOcean"/>): deterministic, thread-safe, and memoised per
    /// crossing in <see cref="ChannelScratch"/>.
    /// <list type="bullet">
    /// <item><b>Case 1 (Strait / River / Sea-connected Channel):</b> at least one side reaches open sea (<see cref="RoadBiome.IsOcean"/>
    /// at <see cref="WaterwaySideMinReach"/> or farther) or continuous navigable water to <see cref="WaterwayOpenReach"/>, AND the
    /// other side also has meaningful navigable water (reaches open water, or reaches <see cref="WaterwaySideMinReach"/> with at
    /// least <see cref="WaterwaySideMinCells"/> navigable cells).</item>
    /// <item><b>Case 2 (Major Navigable Inland Lake / Sound):</b> both sides extend at least <see cref="WaterwayLakeReach"/> of
    /// continuous navigable water.</item>
    /// </list>
    /// </summary>
    public static bool IsNavigableWaterway(RoadCrossing crossing, WorldGenerator world, float runStart, float runEnd)
    {
        if (crossing == null || world == null || crossing.Width <= 0f || runEnd <= runStart)
            return false;
        ChannelScratch scratch = ChannelScratch.Mine(0);
        var kept = scratch.WaterwaysOf(world);
        var key = (crossing.FromBank, crossing.Direction, crossing.Width, crossing.WaterLevel, runStart, runEnd);
        if (kept.TryGetValue(key, out bool navigable)) return navigable;

        WaterwaySide sideA = ProbeSide(scratch, crossing, world, runStart, runEnd, +1);
        if (!HasMeaningfulWater(sideA) && sideA.MaxDistance < WaterwayLakeReach)
        {
            kept[key] = false;
            return false;
        }
        WaterwaySide sideB = ProbeSide(scratch, crossing, world, runStart, runEnd, -1);
        navigable = IsNavigable(sideA, sideB);
        kept[key] = navigable;
        return navigable;
    }

    /// <summary>Probes both sides of <paramref name="crossing"/>'s afloat channel (<paramref name="runStart"/>..<paramref name="runEnd"/>)
    /// without short-circuiting or reading the memo, for diagnostics and tests.</summary>
    internal static (WaterwaySide sideA, WaterwaySide sideB) ProbeWaterway(RoadCrossing crossing, WorldGenerator world, float runStart, float runEnd)
    {
        ChannelScratch scratch = ChannelScratch.Mine(0);
        return (ProbeSide(scratch, crossing, world, runStart, runEnd, +1),
                ProbeSide(scratch, crossing, world, runStart, runEnd, -1));
    }

    /// <summary>Whether one side has meaningful navigable water behind the bridge (not a tiny dead-end cove).</summary>
    private static bool HasMeaningfulWater(WaterwaySide side) =>
        side.ReachesOpenWater || (side.MaxDistance >= WaterwaySideMinReach && side.NavigableCells >= WaterwaySideMinCells);

    /// <summary>Combines the two sides' probe results under Case 1 (open-water channel) and Case 2 (major inland lake).</summary>
    internal static bool IsNavigable(WaterwaySide sideA, WaterwaySide sideB)
    {
        if ((sideA.ReachesOpenWater && HasMeaningfulWater(sideB)) || (sideB.ReachesOpenWater && HasMeaningfulWater(sideA)))
            return true;
        return sideA.MaxDistance >= WaterwayLakeReach && sideB.MaxDistance >= WaterwayLakeReach;
    }

    /// <summary>
    /// Bounded coarse 2D max-distance-first search on one side (<paramref name="sign"/> = +1 or -1 along the crossing's right
    /// normal) of the crossing's afloat run, blocked by the crossing barrier line itself so flood-fill cannot wrap straight
    /// through the bridge opening. Distance is measured to the crossing segment [FromBank, ToBank], so a wide bridge over a
    /// shallow bay cannot inflate reach along the bridge's own span.
    /// </summary>
    private static WaterwaySide ProbeSide(ChannelScratch scratch, RoadCrossing crossing, WorldGenerator world,
        float runStart, float runEnd, int sign)
    {
        Vector2 dir = crossing.Direction;
        Vector2 right = new(-dir.y, dir.x);
        float runMid = (runStart + runEnd) * 0.5f;
        Vector2 origin = crossing.FromBank + dir * runMid;
        float waterLevel = crossing.WaterLevel;

        float uBankMin = -runMid;
        float uBankMax = crossing.Width - runMid;
        int barrierMinU = Mathf.FloorToInt(uBankMin / WaterwayCellSize) - 1;
        int barrierMaxU = Mathf.CeilToInt(uBankMax / WaterwayCellSize) + 1;
        int seedMinU = Mathf.FloorToInt((runStart - runMid) / WaterwayCellSize);
        int seedMaxU = Mathf.CeilToInt((runEnd - runMid) / WaterwayCellSize);

        float openReachSq = WaterwayOpenReach * WaterwayOpenReach;
        float sideMinReachSq = WaterwaySideMinReach * WaterwaySideMinReach;

        float DistSq(int iu, int iv)
        {
            float u = iu * WaterwayCellSize;
            float v = iv * WaterwayCellSize;
            float du = u < uBankMin ? uBankMin - u : (u > uBankMax ? u - uBankMax : 0f);
            return du * du + v * v;
        }

        RoadPathfinder.OpenHeap open = scratch.ProbeOpen;
        CellSet seen = scratch.ProbeSeen;
        scratch.BeginProbe();
        for (int iu = seedMinU; iu <= seedMaxU; iu++)
        {
            var seed = new Vector2i(iu, sign);
            if (seen.Add(seed)) open.Push((-DistSq(iu, sign), seed));
        }

        float maxDistSq = 0f;
        int navigableCells = 0;
        int samples = 0;

        while (open.Count > 0 && navigableCells < WaterwayMaxCellsPerSide)
        {
            var (negDistSq, cell) = open.Pop();
            float distSq = -negDistSq;
            float wx = origin.x + dir.x * (cell.x * WaterwayCellSize) + right.x * (cell.y * WaterwayCellSize);
            float wz = origin.y + dir.y * (cell.x * WaterwayCellSize) + right.y * (cell.y * WaterwayCellSize);
            int ix = Mathf.RoundToInt(wx), iz = Mathf.RoundToInt(wz);
            if (!RoadConstants.InWorld(new Vector2(ix, iz))) continue;

            samples++;
            float ground = RoadCrossingDetector.Ground(ix, iz, world);
            if (!RoadCrossingDetector.Afloat(waterLevel, ground)) continue;

            navigableCells++;
            if (distSq > maxDistSq) maxDistSq = distSq;

            if (distSq >= openReachSq || (distSq >= sideMinReachSq && RoadBiome.IsOcean(world, ix, iz)))
                return new WaterwaySide(true, Mathf.Sqrt(maxDistSq), navigableCells, samples);

            for (int dv = -1; dv <= 1; dv++)
            {
                int nv = cell.y + dv;
                for (int du = -1; du <= 1; du++)
                {
                    if (du == 0 && dv == 0) continue;
                    int nu = cell.x + du;
                    if (nv == 0 && nu >= barrierMinU && nu <= barrierMaxU) continue;
                    var next = new Vector2i(nu, nv);
                    if (seen.Add(next)) open.Push((-DistSq(nu, nv), next));
                }
            }
        }

        return new WaterwaySide(false, Mathf.Sqrt(maxDistSq), navigableCells, samples);
    }
}
