using System;
using System.Collections.Generic;
using Xunit;

namespace ProceduralRoads.Tests;

public sealed class RoadGenerationStatusTests
{
    [Fact]
    public void SnapshotRoundTripsBinaryCodecFaithfully()
    {
        var original = new RoadGenerationStatusSnapshot
        {
            Kind = RoadGenerationStatusKind.StagedBackground,
            Phase = "Staged",
            TotalIslands = 52,
            CompletedIslands = 18,
            LeftIslands = 34,
            FailedIslands = 1,
            NetworkKilometres = 41.25,
            NetworkVersion = 123456,
            SessionElapsedSeconds = 4440,
            SessionCompletedIslands = 12,
            SessionCompletedSecondsSum = 5160,
            ActiveWorkers = 2,
            MaxWorkers = 4,
            PausedForFps = false,
            HeldForMemory = true,
            PausedForManualRoad = false,
            CheckpointStalled = false,
            WaitingForPlayersCount = 2,
            ProcessMemoryBytes = (long)(8.4 * 1024 * 1024 * 1024),
            AvailableMemoryBytes = (long)(6.2 * 1024 * 1024 * 1024),
            BakeDoneZones = 410,
            BakeTotalZones = 500,
            BakePendingZones = 90,
            BakePaused = false,
            ActiveIslands = new[]
            {
                new ActiveIslandStatus(19, "Connecting", 4, 7, 3, 0, 0, 2.35, 1, 2, 192, "Haldor", 420, background: true, pausingForManual: false),
                new ActiveIslandStatus(21, "Pricing", 0, 5, 0, 12, 40, 0, 0, 0, 48, null, 0, background: true, pausingForManual: true),
            },
        };

        byte[] wire = original.Serialize();
        RoadGenerationStatusSnapshot decoded = RoadGenerationStatusSnapshot.Deserialize(wire, markRemote: true);

        Assert.True(decoded.FromRemoteServer);
        Assert.Equal(original.Kind, decoded.Kind);
        Assert.Equal(original.Phase, decoded.Phase);
        Assert.Equal(52, decoded.TotalIslands);
        Assert.Equal(18, decoded.CompletedIslands);
        Assert.Equal(34, decoded.LeftIslands);
        Assert.Equal(1, decoded.FailedIslands);
        Assert.Equal(35, decoded.PercentComplete);
        Assert.Equal(41.25, decoded.NetworkKilometres, 3);
        Assert.Equal(123456, decoded.NetworkVersion);
        Assert.Equal(4440, decoded.SessionElapsedSeconds, 1);
        Assert.Equal(12, decoded.SessionCompletedIslands);
        Assert.Equal(5160, decoded.SessionCompletedSecondsSum, 1);
        Assert.Equal(2, decoded.ActiveWorkers);
        Assert.Equal(4, decoded.MaxWorkers);
        Assert.True(decoded.HeldForMemory);
        Assert.Equal(2, decoded.WaitingForPlayersCount);
        Assert.Equal(original.ProcessMemoryBytes, decoded.ProcessMemoryBytes);
        Assert.Equal(original.AvailableMemoryBytes, decoded.AvailableMemoryBytes);
        Assert.Equal(410, decoded.BakeDoneZones);
        Assert.Equal(500, decoded.BakeTotalZones);
        Assert.Equal(90, decoded.BakePendingZones);
        Assert.Equal(2, decoded.ActiveIslands.Count);
        Assert.Equal(19, decoded.ActiveIslands[0].IslandNumber);
        Assert.Equal("Haldor", decoded.ActiveIslands[0].Destination);
        Assert.Equal(21, decoded.ActiveIslands[1].IslandNumber);
        Assert.True(decoded.ActiveIslands[1].PausingForManual);
    }

    [Fact]
    public void FormatF2AndConsoleShowStagedProgressEtaMemoryAndActiveIslands()
    {
        var snap = new RoadGenerationStatusSnapshot
        {
            Kind = RoadGenerationStatusKind.StagedBackground,
            Phase = "Staged",
            TotalIslands = 52,
            CompletedIslands = 18,
            LeftIslands = 34,
            FailedIslands = 1,
            NetworkKilometres = 41.2,
            SessionElapsedSeconds = 3600,
            SessionCompletedIslands = 10,
            SessionCompletedSecondsSum = 5400,
            ActiveWorkers = 2,
            MaxWorkers = 6,
            HeldForMemory = true,
            ProcessMemoryBytes = 8L * 1024 * 1024 * 1024,
            AvailableMemoryBytes = 4L * 1024 * 1024 * 1024,
            BakeDoneZones = 300,
            BakeTotalZones = 350,
            BakePendingZones = 50,
            ActiveIslands = new[]
            {
                new ActiveIslandStatus(19, "Connecting", 4, 7, 3, 0, 0, 1.85, 1, 2, 192, "StoneTower1", 310),
            },
        };

        string f2 = RoadGenerationStatus.FormatF2Panel(snap);
        Assert.Contains("17/52", f2);
        Assert.Contains("35%", f2);
        Assert.Contains("34 left", f2);
        Assert.Contains("1 failed", f2);
        Assert.Contains("#19 (Connecting 4/7, 3m 12s)", f2);
        Assert.Contains("41.2 km", f2);
        Assert.Contains("Est. left: ~3h 24m", f2);
        Assert.Contains("Workers: 2/6", f2);
        Assert.Contains("8.0 GB used", f2);
        Assert.Contains("waiting for RAM", f2);

        List<string> console = RoadGenerationStatus.FormatConsoleDetailed(snap);
        string joined = string.Join("\n", console);
        Assert.Contains("Background staged generation", joined);
        Assert.Contains("17/52 islands built (35%, 34 left, 1 failed)", joined);
        Assert.Contains("avg 9m/island", joined);
        Assert.Contains("est. remaining ~3h 24m", joined);
        Assert.Contains("Process RAM: 8.0 GB", joined);
        Assert.Contains("Available RAM: 4.0 GB", joined);
        Assert.Contains("Throttle: waiting for RAM", joined);
        Assert.Contains("Terrain bake: 300/350 zones settled (50 pending)", joined);
        Assert.Contains("Island #19: Connecting 4/7 locations (3 reached)", joined);
        Assert.Contains("-> StoneTower1 (310 m)", joined);

        string? summary = RoadGenerationStatus.FormatProgressSummaryLine(snap);
        Assert.NotNull(summary);
        Assert.Contains("17/52 islands (35%, 34 left", summary!);
        Assert.Contains("road_status", summary!);
    }

    [Fact]
    public void FormatF2CompleteIsCompactAndDurationAndBytesFormatCleanly()
    {
        var complete = new RoadGenerationStatusSnapshot
        {
            Kind = RoadGenerationStatusKind.Complete,
            Phase = "Complete",
            TotalIslands = 52,
            CompletedIslands = 52,
            LeftIslands = 0,
            FailedIslands = 0,
            NetworkKilometres = 118.4,
        };

        string f2 = RoadGenerationStatus.FormatF2Panel(complete);
        Assert.DoesNotContain("\n", f2);
        Assert.Contains("Complete — 52/52 islands (118.4 km)", f2);
        Assert.Null(RoadGenerationStatus.FormatProgressSummaryLine(complete));

        Assert.Equal("45s", RoadGenerationStatus.FormatDuration(45));
        Assert.Equal("3m 12s", RoadGenerationStatus.FormatDuration(192));
        Assert.Equal("2h 15m", RoadGenerationStatus.FormatDuration(8100));
        Assert.Equal("512 MB", RoadGenerationStatus.FormatBytes(512L * 1024 * 1024));
        Assert.Equal("8.5 GB", RoadGenerationStatus.FormatBytes((long)(8.5 * 1024 * 1024 * 1024)));
    }
}
