using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Islands build as separate networks: an island's worker does not see what another island's worker committed, whichever
/// finished first, and sees untagged work (laid before the islands, or loaded) and its own. Off an island worker everything
/// is seen.
/// </summary>
[Collection("RoadStatics")]
public sealed class CrossIslandReadsTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private sealed class FlatWorld : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 30f;
        public override int GetSeed() => 77;
    }

    public CrossIslandReadsTests()
    {
        _scope.WithWorld(new FlatWorld());
        RoadSpatialGrid.Clear(); StairStructures.Reset(); CrossIslandReads.Reset();
        CrossIslandReads.Current = 0;
    }

    public void Dispose()
    {
        CrossIslandReads.Current = 0; CrossIslandReads.Reset(); CrossIslandReads.EndStaging();
        RoadSpatialGrid.Clear(); StairStructures.Reset();
        _scope.Dispose();
    }

    private static void CommitAs(int island, Vector2 at)
    {
        CrossIslandReads.Current = island;
        try { RoadSpatialGrid.CommitLevelled(new[] { at }, new[] { 30f }, 4f); }
        finally { CrossIslandReads.Current = 0; }
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(255, 256)]
    [InlineData(256, 1)]
    [InlineData(256, 257)]
    [InlineData(int.MaxValue, 1)]
    public void AnotherIslandsRoadPointIsNotSeenButAnUntaggedOneIs(int writer, int reader)
    {
        CommitAs(writer, new Vector2(0f, 0f));       // island A's road, 10 m from where island B asks
        CommitAs(0, new Vector2(40f, 0f));      // laid before the islands: untagged, 30 m away
        var asked = new Vector2(10f, 0f);

        CrossIslandReads.Current = reader;
        Assert.False(RoadSpatialGrid.TryGetRoadWithin(asked, 20f, out _));
        Assert.True(RoadSpatialGrid.TryGetRoadWithin(asked, 50f, out Vector2 nearest));
        Assert.Equal(new Vector2(40f, 0f), nearest);
        Assert.True(RoadSpatialGrid.TryGetRoadHeightWithin(asked, 50f, out _, out float distance, out _));
        Assert.Equal(30f, distance, 3);
        Assert.False(RoadSpatialGrid.TryGetRoadAtGradeWithin(asked, 20f, 30f, 1f, out _));
        Assert.All(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(10f, 0f, 0f), 50f), p => Assert.Equal(0, p.island));
        Assert.False(RoadSpatialGrid.AnyRoadAt(0f, 0f));
        Assert.True(CrossIslandReads.Total > 0);
        Assert.Contains($"of island {writer} passed over by island {reader}", CrossIslandReads.Describe());

        // Island A sees its own; off an island worker, everything is seen and nothing counted.
        CrossIslandReads.Current = writer;
        Assert.True(RoadSpatialGrid.TryGetRoadWithin(asked, 20f, out nearest));
        Assert.Equal(new Vector2(0f, 0f), nearest);
        CrossIslandReads.Current = 0;
        long counted = CrossIslandReads.Total;
        Assert.True(RoadSpatialGrid.TryGetRoadWithin(asked, 20f, out nearest));
        Assert.Equal(new Vector2(0f, 0f), nearest);
        Assert.True(RoadSpatialGrid.AnyRoadAt(0f, 0f));
        Assert.Equal(counted, CrossIslandReads.Total);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(255, 256)]
    [InlineData(256, 1)]
    [InlineData(256, 257)]
    [InlineData(int.MaxValue, 1)]
    public void AnotherIslandsStaircaseIsNotSeen(int writer, int reader)
    {
        var run = new StairRun { From = new Vector2(0f, 0f), To = new Vector2(8f, 0f), Width = StairWidth.TwoStairsMetres };
        foreach (float lane in new[] { -1f, 1f }) run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Position = new Vector3(2f, 30f, lane) });
        foreach (float lane in new[] { -1f, 1f }) run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Position = new Vector3(6f, 31f, lane) });
        CrossIslandReads.Current = writer;
        StairStructures.Add(run);
        StairStructures.MarkLaid(new[] { new Vector2(2f, 0f) });

        CrossIslandReads.Current = reader;
        Assert.Empty(StairStructures.PiecesNear(new Vector3(3f, 0f, 0f), 5f));
        Assert.Empty(StairStructures.PiecesNearAny(new[] { new Vector2(3f, 0f) }, 5f));
        Assert.Null(StairStructures.Carrying(new Vector2(2f, 0f), new Vector2(6f, 0f), 2f));
        Assert.Null(StairStructures.Between(new Vector2(0f, 0f), new Vector2(8f, 0f), 1f));
        Assert.Empty(StairStructures.Runs);
        int cellX = Mathf.RoundToInt(2f / RoadPathfinder.CellSize);
        Assert.False(StairStructures.OnLaidStair(cellX, 0));

        CrossIslandReads.Current = writer;
        Assert.Equal(4, StairStructures.PiecesNear(new Vector3(3f, 0f, 0f), 5f).Count);
        Assert.True(StairStructures.OnLaidStair(cellX, 0));
        CrossIslandReads.Current = 0;
        Assert.Single(StairStructures.Runs);
        Assert.NotNull(StairStructures.Carrying(new Vector2(2f, 0f), new Vector2(6f, 0f), 2f));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(300)]
    [InlineData(int.MaxValue)]
    public void EveryIslandKeepsItsTag(int island)
    {
        CrossIslandReads.Current = island;
        Assert.Equal(island, CrossIslandReads.Tag);
        Assert.False(CrossIslandReads.Sees((byte)(island == 1 ? 2 : 1)));
        Assert.True(CrossIslandReads.Sees(0));
        Assert.True(CrossIslandReads.Sees(CrossIslandReads.Tag));
    }

    /// <summary>A publish's canonical sort while other islands are still hidden (several built at once) sorts only
    /// what is shown and leaves the hidden islands' entries after it in the order their workers wrote them, so what an island
    /// being built reads of its own never moves under it; with nothing hidden it is the one sort it always was.</summary>
    [Fact]
    public void ACanonicalSortLeavesTheIslandsStillHiddenInTheOrderTheyWereWritten()
    {
        var written = new List<(int tag, int key)> { (2, 9), (5, 4), (0, 7), (2, 1), (5, 2), (3, 3) };
        var list = new List<(int tag, int key)>(written);
        CrossIslandReads.Hide(5);
        CrossIslandReads.SortShown(list, e => e.tag, (x, y) => x.key.CompareTo(y.key));
        Assert.Equal(new[] { (2, 1), (3, 3), (0, 7), (2, 9), (5, 4), (5, 2) }, list);
        CrossIslandReads.Show(5);
        CrossIslandReads.SortShown(list, e => e.tag, (x, y) => x.key.CompareTo(y.key));
        Assert.Equal(written.OrderBy(e => e.key), list);
    }

    /// <summary>An island hidden while a staged run builds it is unseen off a worker, and only there: its own worker sees it,
    /// another worker sees it as before (not at all), untagged work and the kept network stay seen, and a view held over a
    /// show keeps what it saw. Nothing hidden: every tag is seen off a worker.</summary>
    [Fact]
    public void AHiddenIslandIsUnseenOnlyOffAWorkerUntilItIsShown()
    {
        const int a = 3, b = 7, c = 9;
        Assert.True(CrossIslandReads.Sees(0, b));
        Assert.True(CrossIslandReads.Capture().SeesAll);
        Assert.Throws<ArgumentOutOfRangeException>(() => CrossIslandReads.Hide(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => CrossIslandReads.Hide(CrossIslandReads.Kept));

        CrossIslandReads.Hide(b);
        CrossIslandReads.Hide(c);
        CrossIslandReads.Hide(b);
        Assert.True(CrossIslandReads.IsHidden(b) && CrossIslandReads.IsHidden(c) && !CrossIslandReads.IsHidden(a));
        Assert.False(CrossIslandReads.IsHidden(0) || CrossIslandReads.IsHidden(CrossIslandReads.Kept));
        foreach (int tag in new[] { 0, a, CrossIslandReads.Kept }) Assert.True(CrossIslandReads.Sees(0, tag));
        Assert.False(CrossIslandReads.Sees(0, b));
        Assert.False(CrossIslandReads.Sees(0, c));
        Assert.True(CrossIslandReads.Sees(b, b));
        Assert.True(CrossIslandReads.Sees(b, 0));
        Assert.False(CrossIslandReads.Sees(b, c));
        Assert.False(CrossIslandReads.Sees(b, a));
        Assert.Equal(b, CrossIslandReads.On(b, () => CrossIslandReads.Sees(b) ? CrossIslandReads.Me : -1));
        Assert.True(CrossIslandReads.On(b, () => CrossIslandReads.On(0, () => !CrossIslandReads.Sees(b) && CrossIslandReads.Sees(a))));

        CrossIslandReads.View held = CrossIslandReads.Capture();
        Assert.False(held.SeesAll);
        CrossIslandReads.Show(b);
        Assert.True(CrossIslandReads.Sees(0, b));
        Assert.False(held.Sees(b));
        Assert.False(CrossIslandReads.Sees(a, b));   // a worker never sees another island, shown or not

        CrossIslandReads.Discard(c);
        Assert.False(CrossIslandReads.AnyHidden);
        Assert.True(CrossIslandReads.Capture().SeesAll);

        // A read off a worker that passes over a hidden island is meant: counted apart, never as a cross-island read.
        CrossIslandReads.Hide(b);
        CommitAs(b, new Vector2(0f, 0f));
        Assert.False(RoadSpatialGrid.TryGetRoadWithin(new Vector2(5f, 0f), 20f, out _));
        Assert.Equal(0, CrossIslandReads.Total);
        Assert.True(CrossIslandReads.HiddenSkips > 0);
        Assert.Contains("still hidden", CrossIslandReads.Describe());
        CrossIslandReads.Show(b);
        Assert.True(RoadSpatialGrid.TryGetRoadWithin(new Vector2(5f, 0f), 20f, out _));
    }

    /// <summary>
    /// A fold at one island's show never hides another hidden island's own kept-apart entries from it (CrossIslandReads.KeepsStaged,
    /// the one rule for every such store's flag): the other island's worker adding its first entry (its writes, or its image
    /// read back on its own thread) between the fold's emptiness read and its flag's store leaves the flag up, so its next
    /// read still sees its own entry. Each store that keeps entries apart: StagedMap, StairStructures' climbed cells,
    /// PlacedLocations' landings.
    /// </summary>
    [Theory]
    [InlineData("StagedMap")]
    [InlineData("StairStructures")]
    [InlineData("PlacedLocations")]
    public void AFoldNeverHidesTheFirstEntryAnotherHiddenIslandAddsAsItFolds(string store)
    {
        const int x = 1, y = 2;
        var map = new StagedMap<int, int>();
        Vector2 landedByX = new(0f, 0f), landedByY = new(200f, 200f);
        int cellOfY = Mathf.RoundToInt(200f / RoadPathfinder.CellSize);
        var (addX, fold, addY, ySees) = store switch
        {
            "StagedMap" => ((Action)(() => map.TryAdd(10, 1)), (Action)(() => map.Fold(x)), (Action)(() => map.TryAdd(20, 2)),
                (Func<bool>)(() => map.TryGetValue(20, out int v) && v == 2)),
            "StairStructures" => (() => StairStructures.MarkLaid(new[] { landedByX }), () => StairStructures.FoldStaged(x),
                () => StairStructures.MarkLaid(new[] { landedByY }), () => StairStructures.OnLaidStair(cellOfY, cellOfY)),
            _ => (() => PlacedLocations.MarkLanded(landedByX), () => PlacedLocations.FoldStaged(x),
                () => PlacedLocations.MarkLanded(landedByY), () => PlacedLocations.Landed(landedByY)),
        };
        PlacedLocations.ForgetLanded();
        try
        {
            CrossIslandReads.Hide(x);
            CrossIslandReads.Hide(y);
            CrossIslandReads.On(x, () => { addX(); return 0; });
            Assert.False(CrossIslandReads.On(y, ySees));
            // Island y's worker adds its first entry just after the fold read the store empty of every island but x.
            CrossIslandReads.BetweenStagedReadsForTests = () =>
            {
                CrossIslandReads.BetweenStagedReadsForTests = null;
                CrossIslandReads.On(y, () => { addY(); return 0; });
            };
            fold();
            Assert.Null(CrossIslandReads.BetweenStagedReadsForTests);
            CrossIslandReads.Show(x);
            Assert.True(CrossIslandReads.On(y, ySees), $"{store}: island {y} no longer sees its own entry after island {x}'s fold");
        }
        finally
        {
            CrossIslandReads.BetweenStagedReadsForTests = null;
            PlacedLocations.ForgetLanded();
        }
    }

    /// <summary>One hidden island's forgetting while another is being built (RoadNetworkGenerator.ForgetStagedIsland) never hides the
    /// first cells the other's worker marks meanwhile from it: those its staircases stand on and those under its decks, marked as the
    /// forgetting reads the store empty but for the island going.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AForgettingNeverHidesTheCellsAnotherHiddenIslandMarksMeanwhile(bool decks)
    {
        const int gone = 1, builds = 2;
        void Mark(int island, float x) => CrossIslandReads.On(island, () =>
        {
            if (decks) DvergrViaduct.MarkStanding(RoadCrossing.Between(new Vector2(x, 0f), new Vector2(x, 60f), 0f, new Vector2(x, 30f), 0f), (BridgeStructures.UnderDeck?)null);
            else
            {
                var run = new StairRun { From = new Vector2(x, 0f), To = new Vector2(x, 60f), Width = StairWidth.TwoStairsMetres };
                foreach (float lane in new[] { -1f, 1f }) run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.Stair, Prefab = "wood_stair", Position = new Vector3(x + lane, 30f, 30f) });
                StairStructures.Add(run);
                StairStructures.MarkStanding(run);
            }
            return 0;
        });
        bool Sees(int island, float x) => CrossIslandReads.On(island, () =>
        {
            int cx = Mathf.RoundToInt(x / RoadPathfinder.CellSize), cz = Mathf.RoundToInt(30f / RoadPathfinder.CellSize);
            return decks ? DvergrViaduct.Standing(cx, cz) : StairStructures.Standing(cx, cz);
        });
        DvergrViaduct.ResetStanding();
        try
        {
            CrossIslandReads.Hide(gone);
            CrossIslandReads.Hide(builds);
            Mark(gone, 0f);
            Assert.True(Sees(gone, 0f));
            int reads = 0;
            CrossIslandReads.BetweenStagedReadsForTests = () => { reads++; Mark(builds, 200f + 40f * reads); };
            RoadNetworkGenerator.ForgetStagedIsland(gone, _ => false);
            CrossIslandReads.BetweenStagedReadsForTests = null;
            CrossIslandReads.Discard(gone);
            Assert.True(reads > 1, $"{reads} read(s) between");
            for (int k = 1; k <= reads; k++) Assert.True(Sees(builds, 200f + 40f * k), $"the {k}. mark of {reads} is hidden from its own island");
            Assert.False(Sees(gone, 0f));
        }
        finally
        {
            CrossIslandReads.BetweenStagedReadsForTests = null;
            DvergrViaduct.ResetStanding();
        }
    }
}
