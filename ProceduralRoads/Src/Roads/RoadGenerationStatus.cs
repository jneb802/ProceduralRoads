using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ProceduralRoads;

/// <summary>High-level state of world road generation for the F2 panel and console status commands.</summary>
public enum RoadGenerationStatusKind : byte
{
    NoNetwork = 0,
    Generating = 1,
    StagedPreparing = 2,
    StagedBackground = 3,
    Complete = 4,
    /// <summary>A client the server has not answered (it may run without this mod or an older version of it).</summary>
    NoAnswer = 5,
}

/// <summary>Live per-island activity entry included in a <see cref="RoadGenerationStatusSnapshot"/>.</summary>
public sealed class ActiveIslandStatus
{
    public int IslandNumber { get; }
    public string Stage { get; }
    public int Processed { get; }
    public int Destinations { get; }
    public int Reached { get; }
    public int PricesCompleted { get; }
    public int PricesTotal { get; }
    public double Kilometres { get; }
    public int Bridges { get; }
    public int Staircases { get; }
    public double ElapsedSeconds { get; }
    public string? Destination { get; }
    public double DestinationMetres { get; }
    public bool Background { get; }
    /// <summary>Why it stops, where it was told to (it pauses, or goes back to a checkpoint), or null.</summary>
    public string? Stopping { get; }

    public ActiveIslandStatus(
        int islandNumber,
        string stage,
        int processed,
        int destinations,
        int reached,
        int pricesCompleted,
        int pricesTotal,
        double kilometres,
        int bridges,
        int staircases,
        double elapsedSeconds,
        string? destination = null,
        double destinationMetres = 0,
        bool background = true,
        string? stopping = null)
    {
        IslandNumber = islandNumber;
        Stage = stage ?? string.Empty;
        Processed = processed;
        Destinations = destinations;
        Reached = reached;
        PricesCompleted = pricesCompleted;
        PricesTotal = pricesTotal;
        Kilometres = kilometres;
        Bridges = bridges;
        Staircases = staircases;
        ElapsedSeconds = elapsedSeconds;
        Destination = destination;
        DestinationMetres = destinationMetres;
        Background = background;
        Stopping = stopping;
    }
}

/// <summary>
/// Immutable, wire-serializable snapshot of road generation progress, worker/memory throttling,
/// terrain bake progress, and live per-island activity.
/// The one owner of player-facing F2 and console generation status reporting (docs/OWNERS.md).
/// </summary>
public sealed class RoadGenerationStatusSnapshot
{
    public const int FormatVersion = 1;

    public RoadGenerationStatusKind Kind { get; init; }
    public string Phase { get; init; } = "Idle";
    public bool FromRemoteServer { get; init; }
    public int TotalIslands { get; init; }
    public int CompletedIslands { get; init; }
    public int LeftIslands { get; init; }
    public int FailedIslands { get; init; }
    public double NetworkKilometres { get; init; }
    public int NetworkVersion { get; init; }
    public double SessionElapsedSeconds { get; init; }
    public int SessionCompletedIslands { get; init; }
    public double SessionCompletedSecondsSum { get; init; }
    public int ActiveWorkers { get; init; }
    public int MaxWorkers { get; init; }
    public bool PausedForFps { get; init; }
    public bool HeldForMemory { get; init; }
    public bool PausedForManualRoad { get; init; }
    public bool CheckpointStalled { get; init; }
    public int WaitingForPlayersCount { get; init; }
    public string? ResumeStage { get; init; }
    public long? ProcessMemoryBytes { get; init; }
    public long? AvailableMemoryBytes { get; init; }
    public int BakeDoneZones { get; init; }
    public int BakeTotalZones { get; init; }
    public int BakePendingZones { get; init; }
    public bool BakePaused { get; init; }
    public IReadOnlyList<ActiveIslandStatus> ActiveIslands { get; init; } = Array.Empty<ActiveIslandStatus>();

    /// <summary>Whole-number completion percentage (0..100) across chosen islands.</summary>
    public int PercentComplete => TotalIslands > 0
        ? Math.Max(0, Math.Min(100, (int)Math.Round(100.0 * CompletedIslands / TotalIslands)))
        : (Kind == RoadGenerationStatusKind.Complete ? 100 : 0);

    /// <summary>Mean build duration (seconds) of islands finished in this session, or null before the first finishes.</summary>
    public double? AverageIslandSeconds => SessionCompletedIslands > 0 && SessionCompletedSecondsSum > 0
        ? SessionCompletedSecondsSum / SessionCompletedIslands
        : null;

    /// <summary>
    /// Rough wall-clock ETA (seconds) for remaining islands based on this session's observed throughput
    /// (<see cref="SessionElapsedSeconds"/> / <see cref="SessionCompletedIslands"/>, accounting for concurrency).
    /// Null until <see cref="EstimatesAfter"/> islands are done this session (islands differ many times over in size, and the nearest,
    /// not the average, are built first), and while none is being built: nothing says how long the queue waits.
    /// </summary>
    public double? EstimatedRemainingSeconds
    {
        get
        {
            if (LeftIslands <= 0 || SessionCompletedIslands < EstimatesAfter || ActiveIslands.Count == 0) return null;
            double wallPerIsland = SessionElapsedSeconds > 0
                ? SessionElapsedSeconds / SessionCompletedIslands
                : (SessionCompletedSecondsSum / SessionCompletedIslands);
            if (wallPerIsland <= 0 || double.IsNaN(wallPerIsland) || double.IsInfinity(wallPerIsland)) return null;
            return wallPerIsland * LeftIslands;
        }
    }

    /// <summary>The islands done this session before the time left is guessed.</summary>
    public const int EstimatesAfter = 3;

    public byte[] Serialize()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        w.Write(FormatVersion);
        w.Write((byte)Kind);
        w.Write(Phase ?? string.Empty);
        w.Write(TotalIslands);
        w.Write(CompletedIslands);
        w.Write(LeftIslands);
        w.Write(FailedIslands);
        w.Write(NetworkKilometres);
        w.Write(NetworkVersion);
        w.Write(SessionElapsedSeconds);
        w.Write(SessionCompletedIslands);
        w.Write(SessionCompletedSecondsSum);
        w.Write(ActiveWorkers);
        w.Write(MaxWorkers);
        w.Write(PausedForFps);
        w.Write(HeldForMemory);
        w.Write(PausedForManualRoad);
        w.Write(CheckpointStalled);
        w.Write(WaitingForPlayersCount);
        w.Write(ResumeStage ?? string.Empty);
        w.Write(ProcessMemoryBytes ?? -1L);
        w.Write(AvailableMemoryBytes ?? -1L);
        w.Write(BakeDoneZones);
        w.Write(BakeTotalZones);
        w.Write(BakePendingZones);
        w.Write(BakePaused);
        int count = Math.Min(ActiveIslands?.Count ?? 0, 32);
        w.Write(count);
        for (int i = 0; i < count; i++)
        {
            ActiveIslandStatus a = ActiveIslands![i];
            w.Write(a.IslandNumber);
            w.Write(a.Stage ?? string.Empty);
            w.Write(a.Processed);
            w.Write(a.Destinations);
            w.Write(a.Reached);
            w.Write(a.PricesCompleted);
            w.Write(a.PricesTotal);
            w.Write(a.Kilometres);
            w.Write(a.Bridges);
            w.Write(a.Staircases);
            w.Write(a.ElapsedSeconds);
            w.Write(a.Destination ?? string.Empty);
            w.Write(a.DestinationMetres);
            w.Write(a.Background);
            w.Write(a.Stopping ?? string.Empty);
        }
        w.Flush();
        return ms.ToArray();
    }

    public static RoadGenerationStatusSnapshot Deserialize(byte[] data, bool markRemote = false)
    {
        if (data == null || data.Length == 0)
            throw new InvalidDataException("Empty road generation status payload");
        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms, Encoding.UTF8);
        int fmt = r.ReadInt32();
        if (fmt != FormatVersion)
            throw new InvalidDataException($"Unsupported RoadGenerationStatus format {fmt}");
        var kind = (RoadGenerationStatusKind)r.ReadByte();
        string phase = r.ReadString();
        int total = r.ReadInt32();
        int completed = r.ReadInt32();
        int left = r.ReadInt32();
        int failed = r.ReadInt32();
        double km = r.ReadDouble();
        int netVer = r.ReadInt32();
        double sessElapsed = r.ReadDouble();
        int sessCompleted = r.ReadInt32();
        double sessSecSum = r.ReadDouble();
        int workers = r.ReadInt32();
        int maxWorkers = r.ReadInt32();
        bool pausedFps = r.ReadBoolean();
        bool heldMem = r.ReadBoolean();
        bool pausedManual = r.ReadBoolean();
        bool ckStalled = r.ReadBoolean();
        int waitPlayers = r.ReadInt32();
        string resumeStage = r.ReadString();
        long procMem = r.ReadInt64();
        long availMem = r.ReadInt64();
        int bakeDone = r.ReadInt32();
        int bakeTotal = r.ReadInt32();
        int bakePending = r.ReadInt32();
        bool bakePaused = r.ReadBoolean();
        int count = r.ReadInt32();
        if (count < 0 || count > 32)
            throw new InvalidDataException($"Invalid active island count {count}");
        var active = new ActiveIslandStatus[count];
        for (int i = 0; i < count; i++)
        {
            int num = r.ReadInt32();
            string stage = r.ReadString();
            int proc = r.ReadInt32();
            int dests = r.ReadInt32();
            int reached = r.ReadInt32();
            int pDone = r.ReadInt32();
            int pTot = r.ReadInt32();
            double ikm = r.ReadDouble();
            int bridges = r.ReadInt32();
            int stairs = r.ReadInt32();
            double elapsed = r.ReadDouble();
            string dest = r.ReadString();
            double destM = r.ReadDouble();
            bool bg = r.ReadBoolean();
            string stopping = r.ReadString();
            active[i] = new ActiveIslandStatus(
                num, stage, proc, dests, reached, pDone, pTot, ikm, bridges, stairs, elapsed,
                string.IsNullOrEmpty(dest) ? null : dest, destM, bg, string.IsNullOrEmpty(stopping) ? null : stopping);
        }
        return new RoadGenerationStatusSnapshot
        {
            Kind = kind,
            Phase = phase,
            FromRemoteServer = markRemote,
            TotalIslands = total,
            CompletedIslands = completed,
            LeftIslands = left,
            FailedIslands = failed,
            NetworkKilometres = km,
            NetworkVersion = netVer,
            SessionElapsedSeconds = sessElapsed,
            SessionCompletedIslands = sessCompleted,
            SessionCompletedSecondsSum = sessSecSum,
            ActiveWorkers = workers,
            MaxWorkers = maxWorkers,
            PausedForFps = pausedFps,
            HeldForMemory = heldMem,
            PausedForManualRoad = pausedManual,
            CheckpointStalled = ckStalled,
            WaitingForPlayersCount = waitPlayers,
            ResumeStage = string.IsNullOrEmpty(resumeStage) ? null : resumeStage,
            ProcessMemoryBytes = procMem >= 0 ? procMem : null,
            AvailableMemoryBytes = availMem >= 0 ? availMem : null,
            BakeDoneZones = bakeDone,
            BakeTotalZones = bakeTotal,
            BakePendingZones = bakePending,
            BakePaused = bakePaused,
            ActiveIslands = active,
        };
    }
}

/// <summary>
/// Pure formatting helpers for the F2 menu panel (<see cref="FormatF2Panel"/>) and detailed console commands
/// (<see cref="FormatConsoleDetailed"/>, <see cref="FormatProgressSummaryLine"/>).
/// The one owner of player-facing F2 and console generation status text (docs/OWNERS.md).
/// </summary>
public static class RoadGenerationStatus
{
    private const double BytesPerGiB = 1024.0 * 1024.0 * 1024.0;
    private const double BytesPerMiB = 1024.0 * 1024.0;

    /// <summary>Formats a duration in seconds cleanly for players (e.g. "45s", "3m 12s", "1h 24m").</summary>
    public static string FormatDuration(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "0s";
        long total = (long)Math.Round(seconds);
        if (total < 60) return string.Format(CultureInfo.InvariantCulture, "{0}s", total);
        long minutes = total / 60;
        long secs = total % 60;
        if (minutes < 60)
            return secs > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0}m {1}s", minutes, secs)
                : string.Format(CultureInfo.InvariantCulture, "{0}m", minutes);
        long hours = minutes / 60;
        long remMin = minutes % 60;
        return remMin > 0
            ? string.Format(CultureInfo.InvariantCulture, "{0}h {1}m", hours, remMin)
            : string.Format(CultureInfo.InvariantCulture, "{0}h", hours);
    }

    /// <summary>Formats a byte count as GiB (≥ 1 GiB) or MiB.</summary>
    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "n/a";
        if (bytes >= 1024L * 1024L * 1024L)
            return string.Format(CultureInfo.InvariantCulture, "{0:F1} GB", bytes / BytesPerGiB);
        return string.Format(CultureInfo.InvariantCulture, "{0:F0} MB", bytes / BytesPerMiB);
    }

    /// <summary>Compact rich-text block rendered inside Valheim's F2 panel (<c>ConnectPanel</c>).</summary>
    public static string FormatF2Panel(RoadGenerationStatusSnapshot s)
    {
        if (s == null) return string.Empty;
        var sb = new StringBuilder(256);
        string scope = s.FromRemoteServer ? "Server " : string.Empty;
        string failedPart = s.FailedIslands > 0
            ? string.Format(CultureInfo.InvariantCulture, ", <color=#FF8866>{0} failed</color>", s.FailedIslands)
            : string.Empty;

        switch (s.Kind)
        {
            case RoadGenerationStatusKind.NoNetwork:
                sb.Append("<color=#FFCC66><b>Procedural Roads</b></color>: No road network loaded");
                return sb.ToString();

            case RoadGenerationStatusKind.NoAnswer:
                sb.Append("<color=#FFCC66><b>Procedural Roads</b></color>: The server has not said how far its roads are");
                return sb.ToString();

            case RoadGenerationStatusKind.Complete:
                sb.Append("<color=#88EE99><b>Procedural Roads</b></color>: Complete");
                if (s.TotalIslands > 0)
                    sb.Append(string.Format(CultureInfo.InvariantCulture, " — {0}/{1} islands{2}",
                        s.CompletedIslands - s.FailedIslands, s.TotalIslands, failedPart));
                if (s.NetworkKilometres > 0.05)
                    sb.Append(string.Format(CultureInfo.InvariantCulture, " ({0:F1} km)", s.NetworkKilometres));
                if (s.BakePendingZones > 0)
                    sb.Append(string.Format(CultureInfo.InvariantCulture, "\nTerrain bake: {0}/{1} zones ({2} left)",
                        s.BakeDoneZones, s.BakeTotalZones, s.BakePendingZones));
                return sb.ToString();

            case RoadGenerationStatusKind.StagedPreparing:
                sb.Append(string.Format(CultureInfo.InvariantCulture,
                    "<color=#FFCC66><b>Procedural Roads</b></color>: Resuming background generation ({0} island(s) left)",
                    s.LeftIslands));
                if (!string.IsNullOrEmpty(s.ResumeStage))
                    sb.Append($"\nStage: {s.ResumeStage}");
                AppendF2ResourceLine(sb, s, scope);
                return sb.ToString();

            case RoadGenerationStatusKind.Generating:
            case RoadGenerationStatusKind.StagedBackground:
            default:
                string mode = s.Kind == RoadGenerationStatusKind.StagedBackground
                    ? "Background gen"
                    : (string.IsNullOrEmpty(s.Phase) ? "Generating" : s.Phase);
                int built = Math.Max(0, s.CompletedIslands - s.FailedIslands);
                sb.Append(string.Format(CultureInfo.InvariantCulture,
                    "<color=#FFCC66><b>Procedural Roads</b></color>: {0} — <b>{1}/{2}</b> islands ({3}%, {4} left{5})",
                    mode, built, s.TotalIslands, s.PercentComplete, s.LeftIslands, failedPart));

                // Line 2: Active islands or throttle/pause reason.
                sb.Append('\n');
                if (s.ActiveIslands.Count > 0)
                {
                    sb.Append("Building: ");
                    int shown = Math.Min(s.ActiveIslands.Count, 3);
                    for (int i = 0; i < shown; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(FormatCompactIsland(s.ActiveIslands[i]));
                    }
                    if (s.ActiveIslands.Count > shown)
                        sb.Append(string.Format(CultureInfo.InvariantCulture, " (+{0} more)", s.ActiveIslands.Count - shown));
                }
                else
                {
                    sb.Append("State: ").Append(DescribeThrottleOrIdle(s));
                }

                // Line 3: Road length, elapsed time, and rough ETA.
                sb.Append(string.Format(CultureInfo.InvariantCulture, "\nBuilt: {0:F1} km  |  {1}: {2}",
                    s.NetworkKilometres, s.Kind == RoadGenerationStatusKind.StagedBackground ? "Building for" : "Elapsed", FormatDuration(s.SessionElapsedSeconds)));
                if (s.EstimatedRemainingSeconds is double eta)
                    sb.Append($"  |  Est. left: ~{FormatDuration(eta)}");
                else if (s.LeftIslands > 0 && s.ActiveIslands.Count > 0)
                    sb.Append("  |  Est. left: estimating...");

                // Line 4: Workers, RAM usage (so players understand why RAM is elevated during generation), and throttle flags.
                AppendF2ResourceLine(sb, s, scope);
                return sb.ToString();
        }
    }

    /// <summary>Multi-line diagnostic report for <c>road_status</c> and detailed <c>road_staged</c> console output.</summary>
    public static List<string> FormatConsoleDetailed(RoadGenerationStatusSnapshot s)
    {
        var lines = new List<string>(10);
        if (s == null) return lines;
        string source = s.FromRemoteServer ? " (server)" : string.Empty;

        if (s.Kind == RoadGenerationStatusKind.NoNetwork)
        {
            lines.Add($"Road status{source}: No road network is loaded.");
            return lines;
        }

        if (s.Kind == RoadGenerationStatusKind.NoAnswer)
        {
            lines.Add("Road status: the server has not answered (it may run without this mod, or with an older version of it).");
            return lines;
        }

        if (s.Kind == RoadGenerationStatusKind.Complete)
        {
            string islands = s.TotalIslands > 0
                ? $"{s.CompletedIslands - s.FailedIslands}/{s.TotalIslands} islands" + (s.FailedIslands > 0 ? $" ({s.FailedIslands} failed)" : "")
                : "network loaded";
            lines.Add(string.Format(CultureInfo.InvariantCulture,
                "Road status{0}: Complete — {1}, {2:F1} km total (network {3}).",
                source, islands, s.NetworkKilometres, s.NetworkVersion));
            if (s.BakeTotalZones > 0)
            {
                lines.Add(string.Format(CultureInfo.InvariantCulture,
                    "  Terrain bake: {0}/{1} zones settled ({2} pending{3}).",
                    s.BakeDoneZones, s.BakeTotalZones, s.BakePendingZones, s.BakePaused ? ", PAUSED" : ""));
            }
            if (s.ProcessMemoryBytes is long pm || s.AvailableMemoryBytes is long am)
            {
                lines.Add(FormatMemoryConsoleLine(s));
            }
            return lines;
        }

        if (s.Kind == RoadGenerationStatusKind.StagedPreparing)
        {
            lines.Add(string.Format(CultureInfo.InvariantCulture,
                "Road status{0}: Resuming staged generation — {1} island(s) left (stage: {2}).",
                source, s.LeftIslands, string.IsNullOrEmpty(s.ResumeStage) ? "preparing" : s.ResumeStage));
            lines.Add(FormatMemoryConsoleLine(s));
            return lines;
        }

        int builtCount = Math.Max(0, s.CompletedIslands - s.FailedIslands);
        string stateLabel = s.Kind == RoadGenerationStatusKind.StagedBackground
            ? "Background staged generation"
            : $"Generating ({s.Phase})";
        lines.Add(string.Format(CultureInfo.InvariantCulture,
            "Road status{0}: {1} — {2}/{3} islands built ({4}%, {5} left{6}), {7:F1} km laid.",
            source,
            stateLabel,
            builtCount,
            s.TotalIslands,
            s.PercentComplete,
            s.LeftIslands,
            s.FailedIslands > 0 ? $", {s.FailedIslands} failed" : "",
            s.NetworkKilometres));

        // Timing & ETA line.
        var timing = new StringBuilder();
        timing.Append($"  Session: {FormatDuration(s.SessionElapsedSeconds)} {(s.Kind == RoadGenerationStatusKind.StagedBackground ? "building" : "elapsed")}, {s.SessionCompletedIslands} island(s) finished this session");
        if (s.AverageIslandSeconds is double avg)
            timing.Append($", avg {FormatDuration(avg)}/island");
        if (s.EstimatedRemainingSeconds is double eta)
            timing.Append($", est. remaining ~{FormatDuration(eta)}");
        else if (s.LeftIslands > 0 && s.ActiveIslands.Count > 0)
            timing.Append($", est. remaining: once {RoadGenerationStatusSnapshot.EstimatesAfter} islands are done");
        lines.Add(timing.ToString());

        // Workers, RAM, and throttle state.
        lines.Add(FormatMemoryConsoleLine(s));

        // Terrain bake summary if active.
        if (s.BakeTotalZones > 0)
        {
            lines.Add(string.Format(CultureInfo.InvariantCulture,
                "  Terrain bake: {0}/{1} zones settled ({2} pending{3}).",
                s.BakeDoneZones, s.BakeTotalZones, s.BakePendingZones, s.BakePaused ? ", PAUSED" : ""));
        }

        // Per-island active breakdown.
        if (s.ActiveIslands.Count > 0)
        {
            lines.Add($"  Active islands ({s.ActiveIslands.Count}):");
            for (int i = 0; i < s.ActiveIslands.Count; i++)
            {
                ActiveIslandStatus a = s.ActiveIslands[i];
                var row = new StringBuilder();
                row.Append(string.Format(CultureInfo.InvariantCulture,
                    "    - Island #{0}: {1}", a.IslandNumber, string.IsNullOrEmpty(a.Stage) ? "Working" : a.Stage));
                if (a.Stage == "Pricing" && a.PricesTotal > 0)
                    row.Append(string.Format(CultureInfo.InvariantCulture, " {0}/{1}", a.PricesCompleted, a.PricesTotal));
                else if (a.Destinations > 0)
                    row.Append(string.Format(CultureInfo.InvariantCulture, " {0}/{1} locations ({2} reached)", a.Processed, a.Destinations, a.Reached));
                row.Append(string.Format(CultureInfo.InvariantCulture,
                    " | {0:F2} km | {1} bridges, {2} stairs | {3}",
                    a.Kilometres, a.Bridges, a.Staircases, FormatDuration(a.ElapsedSeconds)));
                if (!string.IsNullOrEmpty(a.Destination))
                    row.Append(string.Format(CultureInfo.InvariantCulture, " | -> {0} ({1:F0} m)", a.Destination, a.DestinationMetres));
                if (a.Stopping != null)
                    row.Append($" [{a.Stopping}]");
                lines.Add(row.ToString());
            }
        }
        else
        {
            lines.Add($"  Active islands: none ({DescribeThrottleOrIdle(s)}).");
        }

        return lines;
    }

    /// <summary>Compact secondary summary line appended to <c>road_progress</c> while background staged generation is active.</summary>
    public static string? FormatProgressSummaryLine(RoadGenerationStatusSnapshot s)
    {
        if (s == null) return null;
        if (s.Kind != RoadGenerationStatusKind.StagedBackground && s.Kind != RoadGenerationStatusKind.StagedPreparing)
            return null;
        if (s.Kind == RoadGenerationStatusKind.StagedPreparing)
            return $"Staged background: resuming ({s.LeftIslands} left; stage={s.ResumeStage ?? "preparing"}). Use road_status for details.";
        string eta = s.EstimatedRemainingSeconds is double e ? $"~{FormatDuration(e)}" : "estimating";
        return string.Format(CultureInfo.InvariantCulture,
            "Staged background: {0}/{1} islands ({2}%, {3} left, {4} active, est. {5}, {6:F1} km). Use road_status for full breakdown.",
            Math.Max(0, s.CompletedIslands - s.FailedIslands), s.TotalIslands, s.PercentComplete,
            s.LeftIslands, s.ActiveIslands.Count, eta, s.NetworkKilometres);
    }

    private static string FormatCompactIsland(ActiveIslandStatus a)
    {
        string detail;
        if (a.Stage == "Pricing" && a.PricesTotal > 0)
            detail = string.Format(CultureInfo.InvariantCulture, "Pricing {0}/{1}", a.PricesCompleted, a.PricesTotal);
        else if (a.Destinations > 0)
            detail = string.Format(CultureInfo.InvariantCulture, "{0} {1}/{2}",
                string.IsNullOrEmpty(a.Stage) ? "Building" : a.Stage, a.Processed, a.Destinations);
        else
            detail = string.IsNullOrEmpty(a.Stage) ? "Building" : a.Stage;
        return string.Format(CultureInfo.InvariantCulture, "#{0} ({1}, {2})",
            a.IslandNumber, a.Stopping ?? detail, FormatDuration(a.ElapsedSeconds));
    }

    private static void AppendF2ResourceLine(StringBuilder sb, RoadGenerationStatusSnapshot s, string scope)
    {
        var parts = new List<string>(3);
        if (s.MaxWorkers > 0)
            parts.Add(string.Format(CultureInfo.InvariantCulture, "Workers: {0}/{1}", s.ActiveWorkers, s.MaxWorkers));
        if (s.ProcessMemoryBytes is long used && s.AvailableMemoryBytes is long avail)
            parts.Add($"{scope}RAM: {FormatBytes(used)} used, {FormatBytes(avail)} free");
        else if (s.ProcessMemoryBytes is long usedOnly)
            parts.Add($"{scope}RAM: {FormatBytes(usedOnly)} used");
        else if (s.AvailableMemoryBytes is long availOnly)
            parts.Add($"{scope}RAM: {FormatBytes(availOnly)} free");

        string? throttle = DescribeThrottleTag(s);
        if (!string.IsNullOrEmpty(throttle))
            parts.Add($"<color=#FFAA55>{throttle}</color>");

        if (parts.Count > 0)
            sb.Append('\n').Append(string.Join("  |  ", parts));
    }

    private static string FormatMemoryConsoleLine(RoadGenerationStatusSnapshot s)
    {
        var parts = new List<string>(4);
        if (s.MaxWorkers > 0)
            parts.Add(string.Format(CultureInfo.InvariantCulture, "Workers: {0}/{1}", s.ActiveWorkers, s.MaxWorkers));
        if (s.ProcessMemoryBytes is long used)
            parts.Add($"Process RAM: {FormatBytes(used)}");
        if (s.AvailableMemoryBytes is long avail)
            parts.Add($"Available RAM: {FormatBytes(avail)}");
        string? throttle = DescribeThrottleTag(s);
        if (!string.IsNullOrEmpty(throttle))
            parts.Add($"Throttle: {throttle}");
        return parts.Count > 0 ? "  " + string.Join(" | ", parts) : "  Resources: unavailable";
    }

    private static string? DescribeThrottleTag(RoadGenerationStatusSnapshot s)
    {
        var reasons = new List<string>(3);
        if (s.PausedForFps) reasons.Add("paused for low FPS");
        if (s.HeldForMemory) reasons.Add("next island waits for RAM");
        if (s.PausedForManualRoad) reasons.Add("paused for manual road");
        if (s.CheckpointStalled) reasons.Add("checkpoint write stalled");
        if (s.WaitingForPlayersCount > 0) reasons.Add($"{s.WaitingForPlayersCount} wait while players explore them");
        return reasons.Count > 0 ? string.Join(", ", reasons) : null;
    }

    private static string DescribeThrottleOrIdle(RoadGenerationStatusSnapshot s)
    {
        string? tag = DescribeThrottleTag(s);
        if (!string.IsNullOrEmpty(tag)) return tag!;
        if (s.LeftIslands > 0) return "queued (starting next island)";
        return "idle";
    }
}
