using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

internal static partial class DevBuild
{
    static partial void SayLine(string line) => ProceduralRoadsPlugin.ProceduralRoadsLogger?.LogDebug(line);

    static partial void SayTimingLine(string line)
    {
        if (Timings) ProceduralRoadsPlugin.ProceduralRoadsLogger?.LogInfo(line);
        else SayLine(line);
    }

    static partial void ReadThem()
    {
        GenerateOnLoad = DebugSwitches.Flag("GENERATE_ROADS_ON_LOAD", true);
        IslandWorkers = DebugSwitches.Count("ISLAND_WORKERS", 0, 0, 256);
        MachineBytes = DebugSwitches.Count("MEMORY_LIMIT_MB", 0, 0, 1 << 22) * (1L << 20);
    }

    static partial void SurveyStairEnds(RoadRules rules) => RoadNetworkGenerator.LogStairEnds(rules);

    static partial void ClearSearches(bool island)
    {
        if (!island) SearchStats.Reset();
        else if (Timings) SearchStats.ResetThread();
    }

    static partial void AddSearch(SearchKind kind, bool found, bool maxed, long iterations, long began)
    {
        if (Timings) SearchStats.Record(kind, found, maxed, iterations, began);
    }

    static partial void AddRow(bool meander, bool isNew)
    {
        if (!Timings || !isNew) return;
        if (meander) SearchStats.MeanderRowKept();
        else SearchStats.CellRowKept();
    }

    static partial void AddSolve(RoadCrossing crossing, BridgeStructures.Kit? kit, long began)
    {
        if (Timings) SolveTimes.Record(crossing, kit, System.Diagnostics.Stopwatch.GetTimestamp() - began);
    }

    static partial void SearchLines(int? island)
    {
        if (!Timings) return;
        if (island is int number) SayTimingLine($"  island {number}: {SearchStats.BriefThread()}; so far {SearchStats.Brief()}");
        else foreach (string line in SearchStats.Describe()) SayTimingLine("  " + line);
    }

    static partial void SolveLines()
    {
        if (Timings) SayTimingLine($"[BRIDGES] site solves: {SolveTimes.Summary()}");
    }

    static partial void AddStored(string? road, string kind, IReadOnlyList<Vector2> points) => RoadOwners.Record(road, kind, points);

    static partial void AddPad(string? road, RoadSpatialGrid.PlannedPath pad)
    {
        RoadOwners.Record(road, "start pad", pad.Points);
        // Its points under its staircase's walked pieces, as FinishedRefusal reads them (OffItsWalkedPieces): the offline gate's too.
        if (RoadOwners.Enabled && pad.UnderAWalkedPiece is List<bool> under)
            RoadOwners.Record(road, RoadOwners.PadUnderAWalkedPiece, pad.Points.Where((_, i) => i < under.Count && under[i]).ToList());
    }

    static partial void ForgetStored(string? road, IReadOnlyCollection<Vector2>? gone)
    {
        if (gone == null) RoadOwners.Clear();
        else RoadOwners.Forget(road, gone);
    }

    private static int s_storedBefore;
    static partial void MarkStored(bool takeBack)
    {
        // Laid again, its viaducts are said again.
        if (takeBack) { RoadOwners.TakeBack(s_storedBefore); DvergrViaduct.ForgetSaid(); }
        else s_storedBefore = RoadOwners.Count;
    }
}
