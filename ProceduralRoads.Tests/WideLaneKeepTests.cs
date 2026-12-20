using System;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>The lanes' keep-out a staircase's search is given, at every width (StairLayout.LaneKeep,
/// Route.LaneAllowed) reaches every leg of the search, and the road rule it reads keeps a lane off its road past the joining step.</summary>
public sealed class WideLaneKeepTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    public void Dispose() { StairLayout.LaneKeep = null; _scope.Dispose(); }

    private static readonly Func<float, float, float> Slope = (x, z) => 0.5f * z;

    /// <summary>A spot a lane of the free flight stands on, past its first rows, kept out: the search lays the flight round it
    /// (it still reaches, no walked piece there). Asked in the positive form: refused everywhere past y 6, the search ran its
    /// whole budget to show it could not reach.</summary>
    [Fact]
    public void ALaneKeptOutIsKeptOutOfTheSearch()
    {
        StairPlan free = StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 24f), Slope, 4f, StairKit.Stone);
        Assert.True(free.Reached, free.Reason);
        StairPiece lane = free.Pieces.Where(p => p.Kind == StairPieceKind.Stair).OrderBy(p => Mathf.Abs(p.Position.z - 17f)).First();
        var at = new Vector2(lane.Position.x, lane.Position.z);
        bool Off(StairPiece p) => Vector2.Distance(new Vector2(p.Position.x, p.Position.z), at) > 1.5f;
        Assert.False(free.Pieces.Where(p => p.Kind is StairPieceKind.Stair or StairPieceKind.Landing).All(Off));
        StairLayout.LaneKeep = p => Vector2.Distance(p, at) > 1.5f;
        StairPlan kept;
        try { kept = StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 24f), Slope, 4f, StairKit.Stone); }
        finally { StairLayout.LaneKeep = null; }
        Assert.True(kept.Reached, kept.Reason);
        Assert.True(kept.Pieces.Where(p => p.Kind is StairPieceKind.Stair or StairPieceKind.Landing).All(Off), $"a walked piece within 1.5 m of {at}");
    }

    [Fact]
    public void AWideTurnsFillersAreKeptOutOfTheLanesKeepOut()
    {
        // A climb across the slope: the flight turns, and its wedges are filled.
        StairPlan free = StairLayout.Build(new Vector2(0f, 0f), new Vector2(16f, 16f), Slope, 4f, StairKit.Stone);
        Assert.True(free.Reached, free.Reason);
        StairPiece? filler = free.Pieces.Find(p => p.Kind == StairPieceKind.Filler);
        Assert.NotNull(filler);
        var at = new Vector2(filler!.Position.x, filler.Position.z);
        bool Far(StairPiece p) => Vector2.Distance(new Vector2(p.Position.x, p.Position.z), at) > 0.5f;
        // No lane of the free layout stands there: the keep-out moves only the wedge's fillers.
        Assert.True(free.Pieces.FindAll(p => p.Kind != StairPieceKind.Filler).TrueForAll(Far));
        StairLayout.LaneKeep = p => Vector2.Distance(p, at) > 0.5f;
        StairPlan kept;
        try { kept = StairLayout.Build(new Vector2(0f, 0f), new Vector2(16f, 16f), Slope, 4f, StairKit.Stone); }
        finally { StairLayout.LaneKeep = null; }
        Assert.True(kept.Pieces.TrueForAll(Far));
    }

    [Fact]
    public void OffItsRoadKeepsALaneOffTheRoadPastTheJoiningStep()
    {
        // The stretch (0,0)-(0,24); its road before it comes in from (-20,0) along z = 0.
        var around = new[] { new Vector2(0f, 0f), new Vector2(0f, 24f), new Vector2(-20f, 0f), new Vector2(0f, 0f) };
        Assert.True(RoadStairRuns.OffItsRoad(new Vector2(-1f, 2f), around));      // within the joining step of the foot
        Assert.False(RoadStairRuns.OffItsRoad(new Vector2(-4f, 2f), around));     // on the road, past the joining step
        Assert.True(RoadStairRuns.OffItsRoad(new Vector2(-4f, 4f), around));      // a road's half-width and more off it
    }
}
