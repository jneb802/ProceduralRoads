using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The public read of the laid roads (RoadSpatialGrid.ReadLaidRoads), over a small laid network: each road's label and its
/// points in laid and travel order, each point's y the surface height the network stores for it now (not the ground under it,
/// a raise included), and the same read after the record is saved and loaded back.
/// </summary>
[Collection("RoadStatics")]
public sealed class LaidRoadsReadTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private const float Ground = 50f;

    private sealed class FlatWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => Ground;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override int GetSeed() => 79;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
    }

    public LaidRoadsReadTests()
    {
        _scope.WithWorld(new FlatWorld());
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        PlacedLocations.Reset();
    }

    public void Dispose()
    {
        RoadNetworkPersistence.Reset();
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        _scope.Dispose();
    }

    /// <summary>A piece of <paramref name="count"/> points 5 m apart from <paramref name="from"/> along <paramref name="dir"/>, the
    /// i-th stored at <paramref name="h0"/> + i (a slope: the stored surface, not the flat ground).</summary>
    private static RoadSpatialGrid.PlannedPath Piece(Vector2 from, Vector2 dir, int count, float h0)
    {
        var points = new List<Vector2>();
        var heights = new List<float>();
        for (int i = 0; i < count; i++) { points.Add(from + dir * (5f * i)); heights.Add(h0 + i); }
        return new RoadSpatialGrid.PlannedPath(points, heights, points.ConvertAll(_ => default(RoadPointDebugInfo)), RoadConstants.RoadWidth, 5f * (count - 1), false);
    }

    private static void Lay(string label, params RoadSpatialGrid.PlannedPath[] pieces)
    {
        RoadSpatialGrid.CommitRoad(pieces.ToList(), ownChecked: true);
        RoadSpatialGrid.RecordLaid(pieces, label);
    }

    private static readonly Vector2 East = new(1f, 0f), North = new(0f, 1f);

    [Fact]
    public void EachLaidRoadIsReadInOrderWithItsStoredHeights()
    {
        Lay("A", Piece(new Vector2(100f, 100f), East, 6, 60f), Piece(new Vector2(130f, 100f), East, 4, 70f));
        Lay("B", Piece(new Vector2(400f, 100f), North, 5, 80f));
        var roads = RoadSpatialGrid.ReadLaidRoads();
        Assert.Equal(new[] { 0, 1 }, roads.Select(r => r.Road));
        Assert.Equal(new[] { "A", "B" }, roads.Select(r => r.Label));
        var a = roads[0];
        Assert.Equal(new[] { 6, 4 }, a.Pieces.Select(p => p.Length));
        Assert.Equal(new[] { 100f, 105f, 110f, 115f, 120f, 125f, 130f, 135f, 140f, 145f }, a.Pieces.SelectMany(p => p).Select(p => p.x));
        Assert.All(a.Pieces.SelectMany(p => p), p => Assert.Equal(100f, p.z));
        // y is the stored surface, not the ground under it.
        Assert.Equal(new[] { 60f, 61f, 62f, 63f, 64f, 65f, 70f, 71f, 72f, 73f }, a.Pieces.SelectMany(p => p).Select(p => p.y));
        Assert.Equal(new[] { 80f, 81f, 82f, 83f, 84f }, roads[1].Pieces.Single().Select(p => p.y));
        // As it stands now: a raise moves it, and the read sees it.
        var at = RoadSpatialGrid.StoredAt(new[] { new Vector2(110f, 100f) })![0];
        RoadSpatialGrid.SetRoadHeights(new List<(RoadSpatialGrid.RoadPoint at, float to)> { (at, 66.5f) });
        Assert.Equal(66.5f, RoadSpatialGrid.ReadLaidRoads()[0].Pieces[0][2].y);
    }

    [Fact]
    public void TheReadIsTheSameAfterTheRecordIsSavedAndLoaded()
    {
        Lay("A", Piece(new Vector2(100f, 100f), East, 6, 60f));
        Lay("B", Piece(new Vector2(400f, 100f), North, 5, 80f));
        var before = RoadSpatialGrid.ReadLaidRoads();
        RoadSpatialGrid.LoadLaid(RoadSpatialGrid.SerializeLaid());
        var after = RoadSpatialGrid.ReadLaidRoads();
        Assert.Equal(before.Select(r => (r.Road, r.Label)), after.Select(r => (r.Road, r.Label)));
        Assert.Equal(before.Select(r => r.Pieces.SelectMany(p => p).ToArray()), after.Select(r => r.Pieces.SelectMany(p => p).ToArray()));
        // No laid record (a client's: it is sent the points, not the roads): nothing to read.
        RoadSpatialGrid.ClearLaid();
        Assert.Empty(RoadSpatialGrid.ReadLaidRoads());
    }

    /// <summary>A road an island hidden while it builds lays (CrossIslandReads.Hide), in a cell a published road shares,
    /// is in no read of the record off a worker: the read, its numbering, the saved record, the count and the
    /// roads near it are the published record's; its own worker finds it. Forgotten while hidden, the record is the published
    /// one again, its laying turn included.</summary>
    [Fact]
    public void AHiddenIslandsLaidRoadIsInNoReadOffAWorker()
    {
        const int hidden = 6;
        try
        {
            CrossIslandReads.Current = 2;   // a published island's road: the islands' turn, as a staged first load leaves it
            try { Lay("A", Piece(new Vector2(100f, 100f), East, 6, 60f)); }
            finally { CrossIslandReads.Current = 0; }
            var readA = RoadSpatialGrid.ReadLaidRoads().Select(r => (r.Road, r.Label, r.Length)).ToList();
            byte[] savedA = RoadSpatialGrid.SerializeLaid();
            int countA = RoadSpatialGrid.LaidCount;
            var markA = RoadSpatialGrid.LaidNow();
            var nearB = new[] { (new Vector2(112f, 104f), 3f) };

            CrossIslandReads.Hide(hidden);
            CrossIslandReads.Current = hidden;
            try { Lay("B", Piece(new Vector2(110f, 104f), East, 4, 61f)); }
            finally { CrossIslandReads.Current = 0; }

            Assert.Equal(readA, RoadSpatialGrid.ReadLaidRoads().Select(r => (r.Road, r.Label, r.Length)).ToList());
            Assert.Equal(savedA, RoadSpatialGrid.SerializeLaid());
            Assert.Equal(countA, RoadSpatialGrid.LaidCount);
            Assert.Equal("A", RoadSpatialGrid.LaidRoadAt(countA - 1).label);
            Assert.Empty(RoadSpatialGrid.LaidNear(nearB).Where(n => n.pieces.Any(p => p.Length == 4)));
            Assert.Contains(CrossIslandReads.On(hidden, () => RoadSpatialGrid.LaidNear(nearB)), n => n.pieces.Single().Length == 4);

            RoadSpatialGrid.ForgetOn(tag => tag == hidden, _ => false, null);
            CrossIslandReads.Discard(hidden);
            Assert.Equal(markA, RoadSpatialGrid.LaidNow());
            Assert.Equal(savedA, RoadSpatialGrid.SerializeLaid());
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); }
    }

    /// <summary>An island hidden while it builds forgotten beside another being built (RoadNetworkGenerator.ForgetStagedIsland): every road
    /// of the other keeps its number, which its worker holds from one read to the next, though roads laid before it went; the
    /// other's next road is laid after them, and the record saved once it is shown is the one made without the island gone.</summary>
    [Fact]
    public void AHiddenIslandForgottenMovesNoRoadOfAnotherBeingBuilt()
    {
        const int gone = 5, builds = 6;
        void Published() => Lay("A", Piece(new Vector2(100f, 100f), East, 6, 60f));
        void First() => Lay("B1", Piece(new Vector2(110f, 104f), East, 4, 61f));
        void Second() => Lay("B2", Piece(new Vector2(110f, 140f), North, 4, 61f));
        byte[] Saved(bool beside)
        {
            RoadSpatialGrid.Clear();
            Published();
            CrossIslandReads.Hide(builds);
            if (beside)
            {
                CrossIslandReads.Hide(gone);
                CrossIslandReads.On(gone, () => { Lay("X1", Piece(new Vector2(112f, 104f), East, 6, 70f)); return 0; });
            }
            CrossIslandReads.On(builds, () => { First(); return 0; });
            if (beside)
            {
                CrossIslandReads.On(gone, () => { Lay("X2", Piece(new Vector2(114f, 104f), East, 6, 70f)); return 0; });
                var ends = CrossIslandReads.On(builds, () => RoadSpatialGrid.LaidEndsNear(new Vector2(110f, 104f), 60f)).Where(e => e.Label == "B1").ToList();
                Assert.Equal(2, ends.Count);
                RoadNetworkGenerator.ForgetStagedIsland(gone, _ => false);
                CrossIslandReads.Discard(gone);
                foreach (var end in ends) Assert.Equal(end, CrossIslandReads.On(builds, () => RoadSpatialGrid.EndOf(end.Road, end.AtStart)));
                Assert.Equal(1, RoadSpatialGrid.LaidCount);
                // Built again under its number, it finds nothing of what went.
                CrossIslandReads.Hide(gone);
                Assert.All(CrossIslandReads.On(gone, () => RoadSpatialGrid.LaidEndsNear(new Vector2(112f, 104f), 60f)), e => Assert.Equal("A", e.Label));
                CrossIslandReads.Discard(gone);
            }
            CrossIslandReads.On(builds, () => { Second(); return 0; });
            CrossIslandReads.Show(builds);
            return RoadSpatialGrid.SerializeLaid();
        }
        try { Assert.Equal(Saved(beside: false), Saved(beside: true)); }
        finally { CrossIslandReads.EndStaging(); }
    }

    /// <summary>
    /// The laid order (RoadSpatialGrid.LaidBefore: laying turn, then island, then as laid) is the same after a staged queue
    /// resumes from a save as without the stop, each island laying in one turn. Islands 3 and 5 build side by side after a
    /// first-load island's road; island 5 publishes, the game saves while 3 still builds (3's checkpoint taken there), then 3
    /// lays one more road and publishes. Resumed instead from that save (its record loaded, kept apart from the islands built on
    /// it as KeepLoadedNetworkApart keeps it, its islands' turn carried on, island 3 read back from its checkpoint), 3's roads
    /// still come before 5's, every
    /// read numbers them the same (ReadLaidRoads' Road) and the next save is the same. Before, a load read every road back in
    /// one untagged turn and the
    /// restored island laid in the turn after it: 5's roads before 3's.
    /// </summary>
    [Fact]
    public void TheLaidOrderIsTheSameAfterAStagedQueueResumesFromASave()
    {
        const int first = 1, three = 3, five = 5;
        try
        {
            void LayOn(int island, string label, float x)
            {
                CrossIslandReads.Current = island;
                try { Lay(label, Piece(new Vector2(x, 100f), East, 4, 60f)); }
                finally { CrossIslandReads.Current = 0; }
            }
            LayOn(first, "first", 100f);
            CrossIslandReads.Hide(three);
            CrossIslandReads.Hide(five);
            LayOn(three, "3a", 300f);
            LayOn(five, "5a", 500f);
            RoadSpatialGrid.FoldStaged(five);
            CrossIslandReads.Show(five);
            byte[] saved = RoadSpatialGrid.SerializeLaid();
            byte[] imageOf3 = Image(three);
            LayOn(three, "3b", 700f);
            RoadSpatialGrid.FoldStaged(three);
            CrossIslandReads.Show(three);
            var uninterrupted = RoadSpatialGrid.ReadLaidRoads().Select(r => (r.Road, r.Label)).ToList();
            byte[] savedUninterrupted = RoadSpatialGrid.SerializeLaid();
            Assert.Equal(new[] { "first", "3a", "3b", "5a" }, uninterrupted.Select(r => r.Label));

            RoadSpatialGrid.Clear();
            CrossIslandReads.EndStaging();
            RoadSpatialGrid.LoadLaid(saved);
            RoadSpatialGrid.ForgetOn(_ => false, _ => false, CrossIslandReads.Kept);
            RoadSpatialGrid.ResumeLaying();
            CrossIslandReads.Hide(three);
            CrossIslandReads.Current = three;
            try { RoadSpatialGrid.ReadIsland(new System.IO.BinaryReader(new System.IO.MemoryStream(imageOf3)), three); }
            finally { CrossIslandReads.Current = 0; }
            LayOn(three, "3b", 700f);
            RoadSpatialGrid.FoldStaged(three);
            CrossIslandReads.Show(three);
            Assert.Equal(uninterrupted, RoadSpatialGrid.ReadLaidRoads().Select(r => (r.Road, r.Label)).ToList());
            Assert.Equal(savedUninterrupted, RoadSpatialGrid.SerializeLaid());
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); }
    }

    private static byte[] Image(int island)
    {
        using var stream = new System.IO.MemoryStream();
        using (var w = new System.IO.BinaryWriter(stream)) RoadSpatialGrid.WriteIsland(w, island);
        return stream.ToArray();
    }
}
