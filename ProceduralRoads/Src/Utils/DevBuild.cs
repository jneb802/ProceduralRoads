using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>The kinds of search whose time a developer's build adds up (<see cref="DevBuild.Searched"/>). A landing entry (the
/// way onto a placed location's landing, every start tried) includes the stair layouts it ran, which are also counted as stair
/// layouts.</summary>
public enum SearchKind { Pricing, Building, Joining, StairLayout, LandingEntry }

/// <summary>
/// The one owner of what only developers, the tests and the offline tools read: whether it is in the build at all. The symbol
/// ROADS_DIAGNOSTICS (<see cref="Symbol"/>) says so: the tests define it, and a game build for a developer's session asks for it
/// (dotnet build -p:RoadsDiagnostics=true). The released build has none of it, and pays nothing for it: not a branch, not a
/// string, not a counter.
/// <list type="bullet">
/// <item>Code and state of their own live in Src/Debug, which the released build does not compile.</item>
/// <item>A line, a tally or a record kept from the mod's own code goes through a [Conditional] method here: the released build
/// drops the call with everything worked out for it. So its arguments change nothing: what the mod needs done is done before the
/// call (test ReleasedBuildTests.ADroppedCallTakesNothingTheModNeedsWithIt).</item>
/// <item>The switches here are constants in the released build, so what stands behind them is not compiled in. The one switch the
/// released build reads has its own owner (<see cref="FixedLocationYaw.On"/>).</item>
/// </list>
/// What a server's owner needs to report a wrong or missing road or bridge is never here: errors, warnings and the Info lines go to
/// the log directly, one line a case, of the published network and never of a road a search only tries: the roads built and the destinations connected, a location given no road, a bridge
/// not built, a viaduct with pieces left out, a manual road's steep stretches. Support estimates,
/// mounds, railings' clips, refused trial routes, predictions and piece counts are a developer's. The build checks the released assembly for all this (ProceduralRoads.csproj, CheckReleasedAssembly).
/// </summary>
internal static partial class DevBuild
{
    /// <summary>The symbol that puts this in a build.</summary>
    internal const string Symbol = "ROADS_DIAGNOSTICS";

#if ROADS_DIAGNOSTICS
    /// <summary>Whether this is in the build: for work that is no single call.</summary>
    internal const bool Built = true;
    /// <summary>The clock as a timed stretch begins (<see cref="AddTime"/>).</summary>
    internal static long Began => Stopwatch.GetTimestamp();
    /// <summary>The same with <see cref="Timings"/> on, else 0: for the searches, too many to read a clock at each.</summary>
    internal static long TimedFrom => Timings ? Stopwatch.GetTimestamp() : 0;
#else
    internal const bool Built = false;
    internal const long Began = 0, TimedFrom = 0;
#endif

    // The suite run without the symbol (ProceduralRoads.Tests.csproj) still sets the switches.
#if ROADS_DIAGNOSTICS || ROADS_TESTS
    /// <summary>PROCEDURALROADS_ROADS_LOG: say where each road was refused for crossing or running beside another, how each
    /// staircase was chosen, and every destination left unconnected with how its last road attempt failed.</summary>
    internal static readonly bool RoadsLog = DebugSwitches.Flag("ROADS_LOG", false);
    /// <summary>PROCEDURALROADS_TIMINGS: time the searches and print the generation's timing and tally lines.</summary>
    internal static readonly bool Timings = DebugSwitches.Flag("TIMINGS", false);
    /// <summary>PROCEDURALROADS_DEV_COMMANDS: register the developer commands (Src/Debug).</summary>
    internal static readonly bool Commands = DebugSwitches.Flag("DEV_COMMANDS", false);
    /// <summary>PROCEDURALROADS_GENERATE_ROADS_ON_LOAD: whether a world without saved roads generates its network at load. Off, it
    /// stays road-free until road_generate or road_regen_islands asks. Read at the plugin's start.</summary>
    internal static bool GenerateOnLoad = true;
    /// <summary>PROCEDURALROADS_ISLAND_WORKERS: how many islands may be built at once, for measuring worker counts against each
    /// other. 0: decided from the machine; 1: the serial path, which the determinism tests run against. Read at the plugin's start.</summary>
    internal static int IslandWorkers;
    /// <summary>PROCEDURALROADS_MEMORY_LIMIT_MB, in bytes: a machine of this much memory in all, for measuring a small machine's
    /// island admission on a large one (GenerationMemory). 0: the machine as it is. Read at the plugin's start.</summary>
    internal static long MachineBytes;
#else
    internal const bool RoadsLog = false, Timings = false, Commands = false, GenerateOnLoad = true;
    internal const int IslandWorkers = 0;
    internal const long MachineBytes = 0;
#endif

    /// <summary>A debug line.</summary>
    [Conditional(Symbol)] internal static void Say(string line) => SayLine(line);
    static partial void SayLine(string line);

    /// <summary>A timing line: Info with <see cref="Timings"/> on so profiling needs no other switch, else Debug.</summary>
    [Conditional(Symbol)] internal static void SayTiming(string line) => SayTimingLine(line);
    static partial void SayTimingLine(string line);

    /// <summary>One more, or <paramref name="more"/>, for a debug line's tally. From any thread.</summary>
    [Conditional(Symbol)] internal static void Count(ref int tally, int more = 1) => System.Threading.Interlocked.Add(ref tally, more);
    [Conditional(Symbol)] internal static void Count(ref long tally, long more = 1) => System.Threading.Interlocked.Add(ref tally, more);

    /// <summary>The same for a tally only one thread writes.</summary>
    [Conditional(Symbol)] internal static void Add(ref int tally, int more = 1) => tally += more;
    [Conditional(Symbol)] internal static void Add(ref long tally, long more = 1) => tally += more;

    /// <summary>One more, or <paramref name="more"/>, of <paramref name="what"/> in a debug line's tally by kind. From any thread.</summary>
    [Conditional(Symbol)] internal static void Tally<T>(System.Collections.Concurrent.ConcurrentDictionary<T, int> tally, T what, int more = 1) where T : notnull =>
        tally.AddOrUpdate(what, more, (_, n) => n + more);

    /// <summary>A step's time: from <paramref name="mark"/> to <paramref name="now"/>, from where the next step is timed.</summary>
    [Conditional(Symbol)] internal static void Lap(ref double step, ref double mark, double now) { step = now - mark; mark = now; }

    /// <summary>The time since <paramref name="began"/> (<see cref="Began"/>) added to a tally only one thread writes.</summary>
    [Conditional(Symbol)] internal static void AddTime(ref long ticks, long began) => ticks += Stopwatch.GetTimestamp() - began;

    /// <summary>Keeps what a later line says.</summary>
    [Conditional(Symbol)] internal static void Note<T>(ref T kept, T said) => kept = said;

    /// <summary>The validation switches the plugin reads once, at its start.</summary>
    [Conditional(Symbol)] internal static void ReadSwitches() => ReadThem();
    static partial void ReadThem();

    /// <summary>The developer commands, with their switch on.</summary>
    [Conditional(Symbol)] internal static void RegisterCommands() => RegisterThem();
    static partial void RegisterThem();

    /// <summary>Every staircase end of the network and its ways into locations, surveyed (RoadNetworkGenerator.LogStairEnds).</summary>
    [Conditional(Symbol)] internal static void SayStairEnds(RoadRules rules) => SurveyStairEnds(rules);
    static partial void SurveyStairEnds(RoadRules rules);

    // Where the searches' time goes (SearchStats), with Timings.

    /// <summary>A generation, or this thread's next island, starts: its tallies from nothing.</summary>
    [Conditional(Symbol)] internal static void SearchesFromNothing(bool island) => ClearSearches(island);
    static partial void ClearSearches(bool island);

    /// <summary>One search ended, begun at the timestamp <paramref name="began"/>.</summary>
    [Conditional(Symbol)] internal static void Searched(SearchKind kind, bool found, bool maxed, long iterations, long began) =>
        AddSearch(kind, found, maxed, iterations, began);
    static partial void AddSearch(SearchKind kind, bool found, bool maxed, long iterations, long began);

    /// <summary>A pathfinder kept a new cell row, or a row's meander fields.</summary>
    [Conditional(Symbol)] internal static void RowKept(bool meander, bool isNew = true) => AddRow(meander, isNew);
    static partial void AddRow(bool meander, bool isNew);

    /// <summary>A crossing's structure was solved whole, begun at the timestamp <paramref name="began"/>.</summary>
    [Conditional(Symbol)] internal static void Solved(RoadCrossing crossing, BridgeStructures.Kit? kit, long began) => AddSolve(crossing, kit, began);
    static partial void AddSolve(RoadCrossing crossing, BridgeStructures.Kit? kit, long began);

    /// <summary>The lines of this thread's island, or of the whole generation.</summary>
    [Conditional(Symbol)] internal static void SaySearches(int? island) => SearchLines(island);
    static partial void SearchLines(int? island);

    /// <summary>The lines of the structures' solves.</summary>
    [Conditional(Symbol)] internal static void SaySolves() => SolveLines();
    static partial void SolveLines();

    // Which road stored which points (RoadOwners), with RoadsLog.

    /// <summary>The road <paramref name="road"/> stored <paramref name="points"/> as a <paramref name="kind"/>.</summary>
    [Conditional(Symbol)] internal static void Stored(string? road, string kind, IReadOnlyList<Vector2> points) => AddStored(road, kind, points);
    static partial void AddStored(string? road, string kind, IReadOnlyList<Vector2> points);

    /// <summary>The road <paramref name="road"/> stored a start pad.</summary>
    [Conditional(Symbol)] internal static void StoredPad(string? road, RoadSpatialGrid.PlannedPath pad) => AddPad(road, pad);
    static partial void AddPad(string? road, RoadSpatialGrid.PlannedPath pad);

    /// <summary>The points <paramref name="gone"/> of road <paramref name="road"/> are no longer stored; with neither, no road's are.</summary>
    [Conditional(Symbol)] internal static void NotStored(string? road = null, IReadOnlyCollection<Vector2>? gone = null) => ForgetStored(road, gone);
    static partial void ForgetStored(string? road, IReadOnlyCollection<Vector2>? gone);

    /// <summary>What is stored from here is a manual road's, and goes again if it is refused (<paramref name="takeBack"/>). One
    /// manual road is appended at a time.</summary>
    [Conditional(Symbol)] internal static void StoredFromHere(bool takeBack) => MarkStored(takeBack);
    static partial void MarkStored(bool takeBack);
}
