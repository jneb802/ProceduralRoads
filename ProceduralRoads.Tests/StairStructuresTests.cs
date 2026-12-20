using System.Collections.Generic;
using System;
using System.IO;
using System.Linq;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// Staircases as the second structure source (a run's pieces reach the shared per-zone plans,
/// its walked pieces keep vegetation off and rock out, and the run survives
/// a save.
/// </summary>
public class StairStructuresTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    /// <summary>The flight's own ground (<see cref="Ground"/>), so its kit lays its supports over the dip on it.</summary>
    private sealed class FlightWorld : SyntheticWorld
    {
        public override float GetHeight(float x, float z) => Ground(x, z);
    }

    public StairStructuresTests()
    {
        _scope.WithWorld(new FlightWorld());
        StairStructures.Reset();
        StructurePlans.Reset();
    }

    public void Dispose()
    {
        StairStructures.Reset();
        StructurePlans.Reset();
        _scope.Dispose();
    }

    /// <summary>A slope a flight climbs, with a 3 m dip it crosses.</summary>
    private static float Ground(float x, float z) => 0.5f * z - (z > 10f && z < 16f ? 3f : 0f);

    private static StairRun Flight()
    {
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 40), Ground);
        Assert.True(plan.Reached, plan.Reason);
        return StairRun.FromPlan(new Vector2(0, 0), new Vector2(0, 40), 2f, plan);
    }

    /// <summary>Asking once for every point finds exactly the pieces asking point by point finds
    /// (the overlap check's one lock per layout).</summary>
    [Fact]
    public void PiecesNearAnyIsPiecesNearForEachPointTogether()
    {
        StairStructures.Add(Flight());
        StairPlan plan = StairLayout.Build(new Vector2(30, 0), new Vector2(30, 40), (x, z) => 0.5f * z);
        Assert.True(plan.Reached, plan.Reason);
        StairStructures.Add(StairRun.FromPlan(new Vector2(30, 0), new Vector2(30, 40), 2f, plan));
        var points = new List<Vector2> { new(0, 5), new(1, 20), new(29, 33), new(15, 15), new(500, 500) };

        var together = StairStructures.PiecesNearAny(points, 1.5f);
        var oneByOne = new HashSet<StructurePiece>();
        foreach (Vector2 q in points)
            foreach (StructurePiece p in StairStructures.PiecesNear(new Vector3(q.x, 0f, q.y), 1.5f)) oneByOne.Add(p);

        Assert.NotEmpty(oneByOne);
        Assert.True(oneByOne.SetEquals(together), $"one by one {oneByOne.Count}, together {together.Count}");
        Assert.Equal(together.Count, new HashSet<StructurePiece>(together).Count);
        Assert.Empty(StairStructures.PiecesNearAny(new List<Vector2>(), 1.5f));
    }

    [Fact]
    public void ARunsPiecesReachThePerZonePlans()
    {
        StairRun run = Flight();
        StairStructures.Add(run);

        // The kit's pieces laid over the layout (StairKit.Dress): each walking piece as it is, and the supports it lays
        // under them (StairSupport); the layout itself carries none.
        List<StructurePiece> laid = StairStructures.PiecesOf(run, WorldGenerator.instance!);
        Assert.Equal(laid.Count, StructurePlans.TotalPlannedPieces);
        foreach (StructurePiece piece in laid)
            Assert.Contains(StructureAppendQueue.Key(piece), StructurePlans.PlanFor(ZoneSystem.GetZone(piece.Position))!.Select(StructureAppendQueue.Key));
        foreach (StructurePiece piece in run.Pieces)
            Assert.Contains(StructureAppendQueue.Key(piece), laid.Select(StructureAppendQueue.Key));
        Assert.Contains(laid, p => p.Kind == StructurePieceKind.StairStep && p.Prefab == StairKit.Stone.Stair);
        Assert.DoesNotContain(run.Pieces, p => p.Kind == StructurePieceKind.StairSupport);
        Assert.Contains(laid, p => p.Kind == StructurePieceKind.StairSupport && p.Prefab.StartsWith("stone_wall_"));
    }

    [Fact]
    public void WalkedPiecesKeepVegetationOffButPillarsDoNot()
    {
        StairRun run = Flight();
        StairStructures.Add(run);
        Vector2s zone = ZoneSystem.GetZone(run.Pieces[0].Position);

        var areas = StructurePlans.ClearAreas(zone);
        int walked = StructurePlans.PlanFor(zone)!.Count(p => p.Kind != StructurePieceKind.StairSupport);
        Assert.Equal(walked, areas.Count);
    }

    [Fact]
    public void RockClearanceIsTheRunsBoxesNearAPoint()
    {
        StairRun run = Flight();
        StairStructures.Add(run);
        StairClearance first = run.Clearances[0];

        var near = StructurePlans.ClearancesNear(first.Centre, 3f);
        // The row box over it (StairStructures.RowsOf: a row's lanes abreast as one box, its walker's corridor centred on the row).
        Assert.Contains(near, c => c.YawDegrees == first.YawDegrees && Mathf.Abs(c.Half.z - first.Half.z) < 1e-4f && c.Half.x >= first.Half.x - 1e-4f
            && Mathf.Abs(Vector2.Dot(new Vector2(first.Centre.x - c.Centre.x, first.Centre.z - c.Centre.z), StairLayout.Right(c.YawDegrees))) <= c.Half.x - first.Half.x + 1e-3f
            && Mathf.Abs(Vector2.Dot(new Vector2(first.Centre.x - c.Centre.x, first.Centre.z - c.Centre.z), StairLayout.Forward(c.YawDegrees))) < 1e-3f
            && c.CorridorHalf == RoadRockPolicy.MinOpening * 0.5f);
        Assert.All(near, c => Assert.False(c.WholeOnly));
        Assert.Empty(StructurePlans.ClearancesNear(first.Centre + new Vector3(500f, 0f, 0f), 3f));
    }

    [Fact]
    public void RunsSurviveASave()
    {
        StairRun run = Flight();
        StairStructures.Add(run);
        byte[] saved = StairStructures.Serialize();

        StairStructures.Reset();
        StairStructures.Load(saved);

        StairRun loaded = Assert.Single(StairStructures.Runs);
        Assert.Equal(run.From, loaded.From);
        Assert.Equal(run.To, loaded.To);
        Assert.Equal(run.Pieces.Select(p => (p.Kind, p.Prefab, p.Position, p.YawDegrees)), loaded.Pieces.Select(p => (p.Kind, p.Prefab, p.Position, p.YawDegrees)));
        Assert.Equal(run.Clearances.Select(c => (c.Centre, c.Half, c.YawDegrees, c.Surface)), loaded.Clearances.Select(c => (c.Centre, c.Half, c.YawDegrees, c.Surface)));
        Assert.Equal(saved, StairStructures.Serialize());
    }

    [Fact]
    public void DamagedSaveDataIsRefusedAndChangesNothing()
    {
        StairRun run = Flight();
        StairStructures.Add(run);
        byte[] saved = StairStructures.Serialize();

        Assert.Throws<EndOfStreamException>(() => StairStructures.Load(saved.Take(saved.Length - 1).ToArray()));
        Assert.Single(StairStructures.Runs);
        Assert.Throws<InvalidDataException>(() => StairStructures.Load(saved.Concat(new byte[] { 0 }).ToArray()));
        Assert.Single(StairStructures.Runs);

        StairStructures.Load(null);
        Assert.Empty(StairStructures.Runs);
    }

    /// <summary>Refreshing support cells after BuiltStairs.Load registers cantilevered dressed supports in FlightsOver.</summary>
    [Fact]
    public void RefreshSupportCellsIndexesDressedSupportsAfterBuiltStairsLoad()
    {
        StairRun run = Flight();
        StairStructures.Add(run);
        var pieces = new List<StructurePiece>(run.Pieces)
        {
            new() { Kind = StructurePieceKind.StairSupport, Prefab = BridgeLayout.StonePierBlock, Position = new Vector3(12f, 10f, 20f), YawDegrees = 0f },
        };
        BuiltStairs.Store.Keep(run.From, run.To, StairKit.Stone.Number, pieces, new List<GroundPin>());
        byte[] savedRuns = StairStructures.Serialize();
        byte[] savedBuilt = BuiltStairs.Serialize();

        int cx = Mathf.RoundToInt(12f / RoadPathfinder.CellSize);
        int cz = Mathf.RoundToInt(20f / RoadPathfinder.CellSize);

        StairStructures.Reset();
        BuiltStairs.Reset();
        StairStructures.Load(savedRuns);
        Assert.Null(StairStructures.FlightsOver(cx, cz));

        BuiltStairs.Load(savedBuilt);
        StairStructures.RefreshSupportCells();
        List<StairRun>? over = StairStructures.FlightsOver(cx, cz);
        Assert.NotNull(over);
        Assert.Single(over!);
    }

    /// <summary>Swapping one standing run removes only its own standing entries and keeps another run on a shared cell.</summary>
    [Fact]
    public void SwapPreservesOtherRunOnSharedStandingCell()
    {
        StairRun first = Flight();
        StairRun second = Flight();
        StairStructures.Add(first);
        StairStructures.MarkStanding(first, RoadRules.Default);
        StairStructures.Add(second);
        StairStructures.MarkStanding(second, RoadRules.Default);

        StairPlan trimmedPlan = StairLayout.Build(new Vector2(0f, 20f), new Vector2(0f, 40f), Ground);
        Assert.True(trimmedPlan.Reached, trimmedPlan.Reason);
        StairRun trimmed = StairRun.FromPlan(new Vector2(0f, 20f), new Vector2(0f, 40f), 2f, trimmedPlan);

        Assert.True(StairStructures.Swap(first, trimmed, RoadRules.Default));

        int cx = Mathf.RoundToInt(0f / RoadPathfinder.CellSize);
        int cz = Mathf.RoundToInt(8f / RoadPathfinder.CellSize);
        Assert.True(StairStructures.Standing(cx, cz));
        List<StairRun>? over = StairStructures.FlightsOver(cx, cz);
        Assert.NotNull(over);
        Assert.Contains(second, over!);
        Assert.DoesNotContain(first, over!);
    }
}
