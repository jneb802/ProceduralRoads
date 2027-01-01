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

    /// <summary>An earlier format's record with no staircases reads as none; one that holds any is not read.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    public void AnEarlierFormatIsReadOnlyAsAnEmptyList(int version)
    {
        byte[] Record(int runs) => BitConverter.GetBytes(version).Concat(BitConverter.GetBytes(runs)).ToArray();
        Assert.Empty(StairStructures.Parse(Record(0)));
        Assert.Throws<InvalidDataException>(() => StairStructures.Parse(Record(1)));
    }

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
        return StairRun.FromPlan(new Vector2(0, 0), new Vector2(0, 40), StairWidth.TwoStairsMetres, plan);
    }

    /// <summary>Asking once for every point finds exactly the pieces asking point by point finds
    /// (the overlap check's one lock per layout).</summary>
    [Fact]
    public void PiecesNearAnyIsPiecesNearForEachPointTogether()
    {
        StairStructures.Add(Flight());
        StairPlan plan = StairLayout.Build(new Vector2(30, 0), new Vector2(30, 40), (x, z) => 0.5f * z);
        Assert.True(plan.Reached, plan.Reason);
        StairStructures.Add(StairRun.FromPlan(new Vector2(30, 0), new Vector2(30, 40), StairWidth.TwoStairsMetres, plan));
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
        StairRun trimmed = StairRun.FromPlan(new Vector2(0f, 20f), new Vector2(0f, 40f), StairWidth.TwoStairsMetres, trimmedPlan);

        Assert.True(StairStructures.Swap(first, trimmed, RoadRules.Default));

        int cx = Mathf.RoundToInt(0f / RoadPathfinder.CellSize);
        int cz = Mathf.RoundToInt(8f / RoadPathfinder.CellSize);
        Assert.True(StairStructures.Standing(cx, cz));
        List<StairRun>? over = StairStructures.FlightsOver(cx, cz);
        Assert.NotNull(over);
        Assert.Contains(second, over!);
        Assert.DoesNotContain(first, over!);
    }

    /// <summary>Whatever staircase is swapped, taken away or settled, the cut floor is the one made afresh of the runs that stand, at every
    /// vertex, on a hidden island as off one, and read before the swap (WalkFloor) as after it; and only the pieces near the change are gone
    /// over for it.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void TheCutFloorChangesOnlyUnderTheStaircaseThatChanged(int island)
    {
        // A flight cut back to its first pieces, beside, over and far from others.
        static StairRun At(float x, float z, int pieces = int.MaxValue)
        {
            StairPlan plan = StairLayout.Build(new Vector2(x, z), new Vector2(x, z + 40f), (px, pz) => Ground(px, pz - z));
            Assert.True(plan.Reached, plan.Reason);
            StairRun run = StairRun.FromPlan(new Vector2(x, z), new Vector2(x, z + 40f), StairWidth.TwoStairsMetres, plan);
            if (pieces < run.Pieces.Count) run.Pieces.RemoveRange(pieces, run.Pieces.Count - pieces);
            return run;
        }
        if (island != 0) CrossIslandReads.Hide(island);
        try
        {
            CrossIslandReads.On(island, () =>
            {
                Dictionary<(int, int), float> Read(StairStructures.WalkFloor? trial = null)
                {
                    var floors = new Dictionary<(int, int), float>();
                    for (int x = -8; x <= 400; x++)
                        for (int z = -8; z <= 60; z++)
                            if (StairStructures.CutFloor(new Vector2(x, z), trial) is float floor && !float.IsNegativeInfinity(floor)) floors[(x, z)] = floor;
                    return floors;
                }
                void AsMadeAfresh(string when)
                {
                    var afresh = new StairStructures.WalkFloor(StairStructures.Runs).Floors.ToDictionary(f => f.Key, f => f.Value.floor);
                    Assert.True(afresh.Count > 0 && afresh.OrderBy(f => f.Key).SequenceEqual(Read().OrderBy(f => f.Key)), when);
                }
                StairRun first = At(0f, 0f);
                var far = Enumerable.Range(2, 8).Select(i => At(40f * i, 0f)).ToList();
                foreach (StairRun run in new[] { first, At(1f, 3f), At(3f, -4f) }.Concat(far)) StairStructures.Add(run);
                AsMadeAfresh("added");
                int all = StairStructures.Runs.Sum(r => r.Pieces.Count);

                StairRun trimmed = At(0f, 0f, 12);
                StairStructures.WalkPiecesForTests = 0;
                var trial = Read(new StairStructures.WalkFloor(Array.Empty<StairRun>(), first, trimmed));
                long trialPieces = StairStructures.WalkPiecesForTests;
                StairStructures.WalkPiecesForTests = 0;
                Assert.True(StairStructures.Swap(first, trimmed, RoadRules.Default));
                Assert.Equal(trialPieces, StairStructures.WalkPiecesForTests);
                Assert.True(trialPieces < all * 6 / 10, $"{trialPieces} pieces gone over of {all} standing");
                AsMadeAfresh("swapped");
                Assert.True(trial.OrderBy(f => f.Key).SequenceEqual(Read().OrderBy(f => f.Key)));

                StairStructures.WalkPiecesForTests = 0;
                StairStructures.Forget(new[] { far[3] });
                Assert.InRange(StairStructures.WalkPiecesForTests, 1, far[3].Pieces.Count);
                AsMadeAfresh("one gone");
                StairStructures.SettleOnFinishedGround((x, z) => Ground(x, z) + 1.5f, island: island);
                AsMadeAfresh("settled");
                return 0;
            });
            if (island != 0)
            {
                StairStructures.ForgetOn(t => t == island, _ => false, null, neverShown: true);
                Assert.Equal(float.NegativeInfinity, CrossIslandReads.On(island, () => StairStructures.CutFloor(new Vector2(80f, 2f))));
            }
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); }
    }

    /// <summary>A staircase an island hidden while it builds adds is in no read of the runs off a worker (the runs, the save,
    /// the dressing pass) while its own worker reads it; settling that island alone on the finished ground settles its runs
    /// and leaves a published run, its pieces and its ground as they were.</summary>
    [Fact]
    public void AHiddenIslandsStaircaseIsUnseenOffAWorkerAndSettledAlone()
    {
        const int hidden = 4;
        try
        {
            StairRun a = Flight();
            StairStructures.Add(a);
            StairStructures.Settle(a, (x, z) => Ground(x, z));
            byte[] savedA = StairStructures.Serialize();
            Assert.NotEmpty(a.Ground);
            var groundA = a.Ground.ToList();
            var piecesA = a.Pieces.Select(p => (p.Kind, p.Prefab, p.Position)).ToList();

            CrossIslandReads.Hide(hidden);
            StairPlan plan = StairLayout.Build(new Vector2(30, 0), new Vector2(30, 40), (x, z) => 0.5f * z);
            Assert.True(plan.Reached, plan.Reason);
            StairRun b = StairRun.FromPlan(new Vector2(30, 0), new Vector2(30, 40), StairWidth.TwoStairsMetres, plan);
            CrossIslandReads.Current = hidden;
            try { StairStructures.Add(b); }
            finally { CrossIslandReads.Current = 0; }

            Assert.Same(a, Assert.Single(StairStructures.Runs));
            Assert.Equal(savedA, StairStructures.Serialize());
            Assert.Equal(1, StairStructures.DressAll(WorldGenerator.instance!).dressed);
            Assert.Equal(2, CrossIslandReads.On(hidden, () => StairStructures.Runs).Count);

            CrossIslandReads.On(hidden, () => StairStructures.SettleOnFinishedGround((x, z) => 0.5f * z, null, hidden));
            Assert.NotEmpty(b.Ground);
            Assert.Equal(groundA, a.Ground);
            Assert.Equal(piecesA, a.Pieces.Select(p => (p.Kind, p.Prefab, p.Position)).ToList());
            Assert.Equal(savedA, StairStructures.Serialize());

            CrossIslandReads.Show(hidden);
            Assert.Equal(2, StairStructures.Runs.Count);
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); }
    }

    /// <summary>A hidden island's staircase over a published one's vertex with a lower walk, its road climbing the same cell,
    /// takes nothing from the published indexes: off a worker the cut floor, the climbed cell and the held ground are the
    /// published ones; its own worker reads its lower floor and its cell. Shown, they join as its add would have written them;
    /// forgotten, the published results stand as they were, with no gap.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHiddenIslandsStaircaseTakesNothingFromThePublishedIndexes(bool show)
    {
        const int hidden = 6;
        try
        {
            StairRun a = Flight();
            StairStructures.Add(a);
            Vector3 step = a.Pieces.First(p => p.Kind == StructurePieceKind.StairStep).Position;
            var vertex = new Vector2(Mathf.Round(step.x), Mathf.Round(step.z));
            float floorA = StairStructures.CutFloor(vertex);
            Assert.True(floorA > float.NegativeInfinity);
            var climbed = new Vector2(step.x, step.z);
            int cx = Mathf.RoundToInt(climbed.x / RoadPathfinder.CellSize), cz = Mathf.RoundToInt(climbed.y / RoadPathfinder.CellSize);
            StairStructures.MarkLaid(new[] { climbed });

            CrossIslandReads.Hide(hidden);
            StairRun b = Flight();
            foreach (StructurePiece p in b.Pieces) p.Position += new Vector3(0f, -5f, 0f);
            CrossIslandReads.Current = hidden;
            try
            {
                StairStructures.Add(b);
                StairStructures.MarkLaid(new[] { climbed });
                StairStructures.Settle(b, (x, z) => Ground(x, z) - 5f);
            }
            finally { CrossIslandReads.Current = 0; }

            Assert.Equal(floorA, StairStructures.CutFloor(vertex));
            Assert.True(StairStructures.OnLaidStair(cx, cz));
            Assert.Null(StructureGround.Held(vertex));
            Assert.True(CrossIslandReads.On(hidden, () => StairStructures.CutFloor(vertex)) < floorA - 4f);
            Assert.True(CrossIslandReads.On(hidden, () => StairStructures.OnLaidStair(cx, cz)));

            if (show)
            {
                StairStructures.FoldStaged(hidden);
                CrossIslandReads.Show(hidden);
                Assert.True(StairStructures.CutFloor(vertex) < floorA - 4f);
                Assert.NotNull(StructureGround.Held(vertex));
            }
            else
            {
                StairStructures.ForgetOn(t => t == hidden, _ => false, null);
                CrossIslandReads.Discard(hidden);
                StairStructures.FoldStaged(hidden);
                Assert.Equal(floorA, StairStructures.CutFloor(vertex));
                Assert.True(StairStructures.OnLaidStair(cx, cz));
                Assert.Null(StructureGround.Held(vertex));
                Assert.Same(a, Assert.Single(StairStructures.Runs));
            }
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); StructureGround.Rebuild(); }
    }

    /// <summary>
    /// The publish's race (RoadNetworkGenerator.PublishStagedIsland: StairStructures.FoldStaged, then CrossIslandReads.Show):
    /// between island a's fold and its show, island b, still building, swaps one of its own staircases (a landing cut back,
    /// RoadStairRuns.LayLanding -> StairStructures.Swap), which makes the walk floor again. A's floors, already folded into the
    /// published floor, stay there: off a worker, once a is shown, the cut under its staircase is held at its walk. Before, the
    /// remake sorted a's runs by "is a hidden" (still true until its show) and put its floors back apart, where nothing folds them
    /// again: the cut floor under a's published staircase read negative infinity. B's own floors stay its own.
    /// </summary>
    [Fact]
    public void AnotherIslandsStaircaseSwappedAsAnIslandPublishesLeavesTheFoldedWalkFloorPublished()
    {
        const int a = 7, b = 8;
        try
        {
            CrossIslandReads.Hide(a);
            CrossIslandReads.Hide(b);
            StairRun runA = Flight();
            StairPlan planB = StairLayout.Build(new Vector2(30, 0), new Vector2(30, 40), (x, z) => 0.5f * z);
            Assert.True(planB.Reached, planB.Reason);
            StairRun runB = StairRun.FromPlan(new Vector2(30, 0), new Vector2(30, 40), StairWidth.TwoStairsMetres, planB);
            CrossIslandReads.On(a, () => { StairStructures.Add(runA); return 0; });
            CrossIslandReads.On(b, () => { StairStructures.Add(runB); return 0; });
            Vector3 stepA = runA.Pieces.First(p => p.Kind == StructurePieceKind.StairStep).Position;
            Vector3 stepB = runB.Pieces.First(p => p.Kind == StructurePieceKind.StairStep).Position;
            var vertexA = new Vector2(Mathf.Round(stepA.x), Mathf.Round(stepA.z));
            var vertexB = new Vector2(Mathf.Round(stepB.x), Mathf.Round(stepB.z));
            float floorA = CrossIslandReads.On(a, () => StairStructures.CutFloor(vertexA));
            float floorB = CrossIslandReads.On(b, () => StairStructures.CutFloor(vertexB));
            Assert.True(floorA > float.NegativeInfinity && floorB > float.NegativeInfinity);

            StairStructures.FoldStaged(a);
            // Island b's worker swaps its own staircase between a's fold and a's show.
            StairRun trimmedB = StairRun.FromPlan(new Vector2(30, 0), new Vector2(30, 40), StairWidth.TwoStairsMetres, planB);
            Assert.True(CrossIslandReads.On(b, () => StairStructures.Swap(runB, trimmedB)));
            CrossIslandReads.Show(a);

            Assert.Equal(floorA, StairStructures.CutFloor(vertexA));
            Assert.Equal(floorB, CrossIslandReads.On(b, () => StairStructures.CutFloor(vertexB)));
            Assert.Equal(float.NegativeInfinity, StairStructures.CutFloor(vertexB));
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); }
    }

    /// <summary>A hidden island's staircases read back from its checkpoint (StairStructures.ReadIsland) whose record is refused
    /// part way (a later run of another island) leave nothing behind: no run and no laid plan of a run read before the refusal
    /// (RoadStairRuns.ReadLaid used to lay each plan as it was read). And a drained island's runs, forgotten by its tag, are no
    /// longer laid this generation either.</summary>
    [Fact]
    public void AStaircaseImageRefusedPartWayLeavesNoLaidPlanAndADrainedIslandsPlansGoWithIt()
    {
        const int tag = 5;
        try
        {
            CrossIslandReads.Hide(tag);
            StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 40), Ground);
            Assert.True(plan.Reached, plan.Reason);
            byte[] Image(int secondIsland)
            {
                using var stream = new MemoryStream();
                using (var w = new BinaryWriter(stream))
                {
                    w.Write(2);
                    StairRun first = StairRun.FromPlan(new Vector2(0, 0), new Vector2(0, 40), StairWidth.TwoStairsMetres, plan);
                    first.Island = tag;
                    CheckpointCodec.WriteFields(w, first);
                    w.Write(true);
                    CheckpointCodec.WriteFields(w, plan);
                    CheckpointCodec.WriteFields(w, StairKit.Stone);
                    StairRun second = StairRun.FromPlan(new Vector2(30, 0), new Vector2(30, 40), StairWidth.TwoStairsMetres, plan);
                    second.Island = secondIsland;
                    CheckpointCodec.WriteFields(w, second);
                    w.Write(false);
                    w.Write(0);
                }
                return stream.ToArray();
            }
            int laid = RoadStairRuns.LaidCountForTests;

            var refused = new BinaryReader(new MemoryStream(Image(secondIsland: tag + 1)));
            Assert.Throws<InvalidDataException>(() => CrossIslandReads.On(tag, () => { StairStructures.ReadIsland(refused, tag, RoadRules.OfNetwork); return 0; }));
            Assert.Equal(laid, RoadStairRuns.LaidCountForTests);
            Assert.Empty(CrossIslandReads.On(tag, () => StairStructures.Runs));

            var read = new BinaryReader(new MemoryStream(Image(secondIsland: tag)));
            CrossIslandReads.On(tag, () => { StairStructures.ReadIsland(read, tag, RoadRules.OfNetwork); return 0; });
            Assert.Equal(2, CrossIslandReads.On(tag, () => StairStructures.Runs).Count);
            Assert.Equal(laid + 1, RoadStairRuns.LaidCountForTests);
            StairStructures.ForgetOn(t => t == tag, _ => false, null);
            Assert.Equal(laid, RoadStairRuns.LaidCountForTests);
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); }
    }
}
