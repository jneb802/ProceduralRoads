using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>The records written ahead of a save (RoadNetworkPersistence.SaveAhead): a save that comes meanwhile writes them itself and
/// waits for nobody, and what it wrote is what is kept.</summary>
public sealed class SavedPartsTests : IDisposable
{
    private readonly ValheimWorldScope _world = new();
    public SavedPartsTests() { RoadSpatialGrid.Clear(); PlacedLocations.Reset(); }
    public void Dispose()
    {
        SavedParts.WritingForTests = null;
        RoadNetworkPersistence.JoinSaveAheadForTests();
        RoadSpatialGrid.Clear(); PlacedLocations.Reset(); _world.Dispose();
    }

    /// <summary>A save writes afresh only the laid roads and staircases that are new or were settled since the last, in the bytes of writing
    /// them all.</summary>
    [Fact]
    public void ASaveWritesOnlyTheLaidRoadsAndStaircasesThatChanged()
    {
        StairStructures.Reset();
        int Written(Func<byte[]> save)
        {
            SavedParts.PartsWrittenForTests = 0;
            byte[] saved = save();
            int parts = SavedParts.PartsWrittenForTests;
            Assert.Same(saved, save());
            RoadSpatialGrid.ForgetSaved();
            List<StairRun> standing = StairStructures.Parse(StairStructures.Serialize());
            Assert.Equal(StairStructures.Runs.Count, standing.Count);
            byte[] kept = saved.ToArray();
            if (save == RoadSpatialGrid.SerializeLaid) Assert.Equal(kept, save());
            else
            {
                // Runs read back are other runs: nothing kept is of them.
                List<StairRun> runs = StairStructures.Runs.ToList();
                StairStructures.Replace(standing);
                Assert.Equal(kept, save());
                StairStructures.Replace(runs);
                save();
            }
            return parts;
        }
        void Laid(float z) => RoadSpatialGrid.RecordLaid(new[] { RoadSpatialGrid.PlanRoadPath(new List<Vector2> { new(0f, z), new(60f, z) }, 4f, new SyntheticWorld(), RoadRules.Plain)! }, "road " + z);
        for (int i = 0; i < 5; i++) Laid(100f * i);
        Assert.Equal(5, Written(RoadSpatialGrid.SerializeLaid));
        Laid(900f);
        Laid(1000f);
        // Let go of above to write them all again: kept again by that.
        Assert.Equal(2, Written(RoadSpatialGrid.SerializeLaid));

        StairRun Run(float x)
        {
            StairPlan plan = StairLayout.Build(new Vector2(x, 0f), new Vector2(x, 40f), (_, z) => 0.5f * z);
            Assert.True(plan.Reached, plan.Reason);
            return StairRun.FromPlan(new Vector2(x, 0f), new Vector2(x, 40f), StairWidth.TwoStairsMetres, plan);
        }
        for (int i = 0; i < 4; i++) StairStructures.Add(Run(50f * i));
        Assert.Equal(4, Written(StairStructures.Serialize));
        StairStructures.Add(Run(500f));
        Assert.Equal(1, Written(StairStructures.Serialize));
        StairStructures.Settle(StairStructures.Runs[2], (_, z) => 0.5f * z);
        Assert.Equal(1, Written(StairStructures.Serialize));
        Assert.Equal(0, Written(StairStructures.Serialize));
        // The road that meets the foot of one a landing cut back is recorded on it once it is stored.
        StairRun met = StairStructures.Runs[1];
        var own = RoadSpatialGrid.PlanRoadPath(new List<Vector2> { new(met.From.x, -60f), met.From }, 4f, new SyntheticWorld(), RoadRules.Plain)!;
        RoadStairRuns.MeetLanding(new RoadStairRuns.FlightLanding { Trimmed = met, Foot = met.From, FootAtFrom = true }, new[] { own });
        Assert.NotNull(met.FromRoad);
        Assert.Equal(1, Written(StairStructures.Serialize));
        StairStructures.Reset();
    }

    /// <summary>Ahead of a save only the new laid roads' and staircases' bytes are made and kept, however long the record is; the save joins
    /// them, writing none, to the bytes of writing them all.</summary>
    [Fact]
    public void WhatIsWrittenAheadIsTheNewPartsAlone()
    {
        StairStructures.Reset();
        void Laid(float z) => RoadSpatialGrid.RecordLaid(new[] { RoadSpatialGrid.PlanRoadPath(new List<Vector2> { new(0f, z), new(60f, z) }, 4f, new SyntheticWorld(), RoadRules.Plain)! }, "road");
        StairPlan plan = StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 40f), (_, z) => 0.5f * z);
        StairRun Run() => StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 40f), StairWidth.TwoStairsMetres, plan);
        long Kept(Action work) { SavedParts.BytesKeptForTests = 0; work(); return SavedParts.BytesKeptForTests; }
        void Ahead(Action add, Action keep, Func<byte[]> save)
        {
            for (int i = 0; i < 20; i++) add();
            byte[] before = save();
            for (int published = 0; published < 3; published++)
            {
                add();
                // One part of the twenty and more as long.
                Assert.InRange(Kept(keep), 1, before.Length / 20 + 1);
                Assert.Equal(0, Kept(keep));
            }
            SavedParts.PartsWrittenForTests = 0;
            byte[] saved = save();
            Assert.Equal(0, SavedParts.PartsWrittenForTests);
            Assert.Equal(before.Length + 3 * ((before.Length - 8) / 20), saved.Length);
            Assert.Same(saved, save());
            byte[] copy = saved.ToArray();
            RoadSpatialGrid.ForgetSaved();
            foreach (StairRun run in StairStructures.Runs) StairStructures.ChangedAsStored(run);
            Assert.Equal(copy, save());
        }
        Ahead(() => Laid(100f), RoadSpatialGrid.KeepLaid, RoadSpatialGrid.SerializeLaid);
        Ahead(() => StairStructures.Add(Run()), StairStructures.KeepSaved, StairStructures.Serialize);
        StairStructures.Reset();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASaveDoesNotWaitForTheThreadWritingAhead(bool points)
    {
        var world = new SyntheticWorld();
        Assert.True(RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(0f, 0f), new(60f, 0f) }, 4f, world, RoadRules.Plain));
        PlacedLocations.Remember(new PlacedLocationRecord { Prefab = "Eikthyrnir", Centre = new Vector2(100f, 0f), Root = 30f, X0 = 40, Z0 = -60, W = 121, H = 121 });
        byte[] Record() => points ? RoadSpatialGrid.SerializeAllRoadPoints()! : PlacedLocations.Serialize();
        using var go = new ManualResetEventSlim();
        using var writing = new ManualResetEventSlim();
        SavedParts.WritingForTests = () =>
        {
            if (Thread.CurrentThread.Name != "ProceduralRoads save ahead") return;
            writing.Set();
            Hang.For(go, "the thread writing ahead was not let go on");
        };
        RoadNetworkPersistence.SaveAhead(points);
        Hang.For(writing, "nothing was written ahead");
        byte[]? saved = null;
        var save = new Beside(() => saved = Record());
        save.WaitsOrEnds("the save neither ended nor waited");
        bool waited = !save.Work.IsCompleted;
        go.Set();
        await Hang.Ends(save.Work, "the save did not end");
        RoadNetworkPersistence.JoinSaveAheadForTests();
        Assert.False(waited, "the save waited for the thread writing ahead");
        // What the save wrote is kept: asked again with nothing changed, the same array, and the bytes of one written afresh.
        Assert.Same(saved, Record());
        RoadSpatialGrid.ForgetSaved();
        PlacedLocations.ForgetSaved();
        Assert.Equal(saved, Record());
    }
}
