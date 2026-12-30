using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A road running alongside another in the same corridor, 8-14 m off (beyond the 6 m snap), merges
/// onto it (measured: ~400 m of such pairs on a generated world with every other rule on).
/// </summary>
[Collection("RoadStatics")]
public class CorridorSnapTests
{
    private sealed class Terrace : WorldGenerator
    {
        public float StepZ = float.PositiveInfinity, High = 39f;
        public override float GetHeight(float x, float z) => z > StepZ ? High : 31f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
    }

    private static List<Vector2> Line(float z, float x0 = -100f, float x1 = 100f) =>
        Enumerable.Range(0, (int)((x1 - x0) / 8f) + 1).Select(i => new Vector2(x0 + i * 8f, z)).ToList();

    /// <summary>The suite's plain roads with the mod's snaps.</summary>
    private static readonly RoadRules Snaps = RoadRules.Plain with { RoadSnap = RoadRules.Default.RoadSnap, CorridorSnap = RoadRules.Default.CorridorSnap };

    private static void With(WorldGenerator world, System.Action body)
    {
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadSpatialGrid.Clear();
        try
        {
            Assert.True(RoadSpatialGrid.AddRoadPath(Line(0f, -200f, 200f), 4f, world, RoadRules.Plain));
            using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, Snaps);
            body();
        }
        finally { RoadSpatialGrid.Clear(); }
    }

    [Fact]
    public void ARoadTenMetresBesideAnotherMergesOntoIt()
    {
        With(new Terrace(), () =>
        {
            var snapped = RoadNetworkGenerator.SnapToNetwork(Line(10f), Snaps)!;
            int onRoad = snapped.Skip(1).Take(snapped.Count - 2).Count(p => Mathf.Abs(p.y) < 1f);
            Assert.True(onRoad >= snapped.Count - 4, $"{onRoad} of {snapped.Count - 2} interior waypoints on the road");
        });
    }

    [Fact]
    public void AStairStepBoughtBesideAnotherRoadMovesWithTheSnapOntoIt()
    {
        // A road searched 10 m beside another, a stair step bought between two of its waypoints: the snap moves the waypoints
        // onto the other road and the step with them (PlanSearchedPath), so the step stays on the road as snapped
        // (RoadStairRuns.Find reads it there), as a manual road beside a staircase road needs (ManualRoadPipelineTests).
        With(new Terrace(), () =>
        {
            var line = Line(10f);
            var moves = new List<(Vector2 from, Vector2 to)>();
            var snapped = RoadNetworkGenerator.SnapToNetwork(line, Snaps, moves: moves)!;
            var steps = new List<(Vector2 from, Vector2 to)> { (line[5], line[6]) };
            RoadNetworkGenerator.MoveWithTheSnap(steps, moves);
            Assert.NotEqual(line[5], steps[0].from);
            Assert.Contains(steps[0].from, snapped);
            Assert.Contains(steps[0].to, snapped);
            Assert.Single(RoadStairRuns.Find(snapped, steps));
            Assert.Empty(RoadStairRuns.Find(snapped, new[] { (line[5], line[6]) }));
        });
    }

    [Fact]
    public void ADryViaductBoughtBesideAnotherRoadMovesWithTheSnapOntoIt()
    {
        // As a stair step: a dry viaduct jump bought between two waypoints the snap moves onto the other road moves with them
        // (PlanSearchedPath, MoveBoughtWithTheSnap), so the jump is still a pair of the snapped path's points and
        // DvergrViaduct.AddJumps finds it there.
        With(new Terrace(), () =>
        {
            var line = Line(10f);
            var moves = new List<(Vector2 from, Vector2 to)>();
            var snapped = RoadNetworkGenerator.SnapToNetwork(line, Snaps, moves: moves)!;
            var finder = new RoadPathfinder(new Terrace(), Snaps);
            finder.LastViaductJumps.Add((line[5], line[7]));
            finder.LastStairSteps.Add((line[9], line[10]));
            RoadNetworkGenerator.MoveBoughtWithTheSnap(finder, moves);
            var (from, to) = finder.LastViaductJumps[0];
            Assert.NotEqual(line[5], from);
            Assert.Contains(from, snapped);
            Assert.Contains(to, snapped);
            Assert.Contains(finder.LastStairSteps[0].from, snapped);
        });
    }

    [Fact]
    public void ACrossingRoadIsNotDraggedAlongTheOther()
    {
        With(new Terrace(), () =>
        {
            var crossing = Enumerable.Range(0, 26).Select(i => new Vector2(3f, -100f + i * 8f)).ToList();
            var snapped = RoadNetworkGenerator.SnapToNetwork(crossing, Snaps)!;
            foreach (var p in snapped)
                if (Mathf.Abs(p.y) > 6.5f) Assert.Equal(3f, p.x, 3);
        });
    }

    [Fact]
    public void ARoadBesideAnotherButAtADifferentHeightStaysApart()
    {
        // A terrace 8 m up from 6 m out: a switchback leg or a road on the next bench is not the same corridor.
        With(new Terrace { StepZ = 6f }, () =>
        {
            var snapped = RoadNetworkGenerator.SnapToNetwork(Line(10f), Snaps)!;
            Assert.All(snapped, p => Assert.Equal(10f, p.y, 3));
        });
    }

    [Fact]
    public void ABriefBrushPastIsNotAMerge()
    {
        With(new Terrace(), () =>
        {
            // Diagonal: within 14 m of the road for one waypoint only.
            var diag = Enumerable.Range(0, 12).Select(i => new Vector2(-40f + i * 8f, -60f + i * 11f)).ToList();
            var snapped = RoadNetworkGenerator.SnapToNetwork(diag, Snaps)!;
            foreach (var p in snapped)
                if (Mathf.Abs(p.y) > 6.5f) Assert.Contains(diag, q => Vector2.Distance(q, p) < 0.01f);
        });
    }
    [Fact]
    public void AHeldWaypointBesideAnotherRoadStaysPut()
    {
        // A structure's end the road was brought to (its Meet, 4 m off another road) is not snapped onto that road,
        // neither by the road snap nor by the corridor snap round it, and is kept in the path.
        With(new Terrace(), () =>
        {
            var line = Line(10f);
            var meet = new Vector2(4f, 4f);
            line.Insert(line.FindIndex(p => p.x > 4f), meet);
            var snapped = RoadNetworkGenerator.SnapToNetwork(line, Snaps, held: p => (p - meet).sqrMagnitude < 0.25f)!;
            Assert.Contains(snapped, p => Vector2.Distance(p, meet) < 0.01f);
            Assert.True(snapped.Count(p => Mathf.Abs(p.y) < 1f) >= snapped.Count - 5, "the rest still merges");
        });
    }

    /// <summary>A staircase's flight is a line of the network a road may be snapped onto only where its search may take it
    /// (RoadPathfinder.ClosedByAStaircase): a road's own staircase, which a later road walks, but never a flight standing
    /// there that no road climbed (a location's approach), whose cells the search keeps every road out of. Snapped onto
    /// one, the road would run up the approach's flight and be refused under it, where its search came in beside it.</summary>
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void ARoadIsSnappedOntoAStaircaseOnlyWhereItsSearchMayWalkIt(bool standing, bool climbed, bool snapped)
    {
        With(new Terrace(), () =>
        {
            // A flight at ground level along z 40, well away from the road along z 0; the road's waypoints 2 m beside it
            // (within the road snap) and every 8 m along it.
            var run = new StairRun { From = new Vector2(-79f, 40f), To = new Vector2(79f, 40f), Width = 2f };
            for (float x = -79f; x <= 79f; x += 2f)
                run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = "stone_stair", Position = new Vector3(x, 31f - StairLayout.StepMiddle, 40f) });
            StairStructures.Reset();
            try
            {
                StairStructures.Add(run);
                if (standing) StairStructures.MarkStanding(run);
                if (climbed) StairStructures.MarkLaid(run.Pieces.Select(p => new Vector2(p.Position.x, p.Position.z)));
                var line = Line(42f, -60f, 60f);
                var result = RoadNetworkGenerator.SnapToNetwork(line, Snaps)!;
                int onFlight = result.Skip(1).Take(result.Count - 2).Count(p => Mathf.Abs(p.y - 40f) < 0.5f);
                if (snapped) Assert.True(onFlight >= result.Count - 4, $"{onFlight} of {result.Count - 2} interior waypoints on the flight");
                else Assert.All(result, p => Assert.Equal(42f, p.y, 3));
            }
            finally { StairStructures.Reset(); }
        });
    }

    /// <summary>A staircase closes the pathfinding cells within RoadStairRuns.OnRoad (a piece that close to a road's
    /// centreline lies on the road) of its walked pieces, not only the cells under them, its end cells apart
    /// (StairStructures.StandingCells). With only the cells under them closed, a road searched in the cell beside a flight would be laid
    /// along its side and refused there again and again.</summary>
    [Fact]
    public void AStandingFlightClosesTheCellsWithinOnRoadOfItsPieces()
    {
        StairStructures.Reset();
        try
        {
            var run = new StairRun { From = new Vector2(-79f, 0f), To = new Vector2(79f, 0f), Width = 2f };
            run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = "stone_stair", Position = new Vector3(3.5f, 0f, 0f) });
            StairStructures.Add(run);
            StairStructures.MarkStanding(run);
            Assert.True(StairStructures.Standing(0, 0), "under the piece");
            Assert.True(StairStructures.Standing(1, 0), "0.5 m from the cell");
            Assert.False(StairStructures.Standing(-1, 0), "7.5 m from the cell");
            Assert.False(StairStructures.Standing(1, 1), "4 m from the cell");

            // An end cell stays open however near a piece stands.
            StairStructures.Reset();
            var atAnEnd = new StairRun { From = new Vector2(8f, 0f), To = new Vector2(79f, 0f), Width = 2f };
            atAnEnd.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = "stone_stair", Position = new Vector3(3.5f, 0f, 0f) });
            StairStructures.Add(atAnEnd);
            StairStructures.MarkStanding(atAnEnd);
            Assert.True(StairStructures.Standing(0, 0));
            Assert.False(StairStructures.Standing(1, 0), "the end cell");
        }
        finally { StairStructures.Reset(); }
    }

    /// <summary>A staircase taken out of the network (StairStructures.Forget) leaves the others exactly as if they were laid without
    /// it: the cells they stand on and the floors that hold a cut under their walks, where the two overlap too.</summary>
    [Fact]
    public void AStaircaseTakenOutLeavesTheOthersAsIfItWasNeverLaid()
    {
        StairRun Run(float x, float z, float y)
        {
            var run = new StairRun { From = new Vector2(x - 79f, z), To = new Vector2(x + 79f, z), Width = 2f };
            for (int i = 0; i < 4; i++)
                run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = "stone_stair", Position = new Vector3(x + 2f * i, y + i, z), YawDegrees = 90f });
            return run;
        }
        List<(int, int, bool, float)> Read()
        {
            var read = new List<(int, int, bool, float)>();
            for (int x = -24; x <= 40; x++)
                for (int z = -24; z <= 24; z++)
                    read.Add((x, z, StairStructures.Standing(x, z), StairStructures.CutFloor(new Vector2(x, z))));
            return read;
        }
        try
        {
            StairStructures.Reset();
            foreach (StairRun run in new[] { Run(0f, 0f, 30f), Run(12f, 3f, 28f) }) { StairStructures.Add(run); StairStructures.MarkStanding(run); }
            var without = Read();
            StairRun gone = Run(3f, 1f, 26f);
            StairStructures.Add(gone);
            StairStructures.MarkStanding(gone);
            Assert.NotEqual(without, Read());
            StairStructures.Forget(new[] { gone });
            Assert.Equal(without, Read());
        }
        finally { StairStructures.Reset(); }
    }

    /// <summary>A cell staircases of two islands both close (StairStructures.MarkStanding) is closed for both, whichever was
    /// marked first: it holds no island. Kept as the last writer's island, it was open under the other island's own flight
    /// or not, by thread timing.</summary>
    [Fact]
    public void ACellTwoIslandsFlightsBothCloseIsClosedForBothInEitherOrder()
    {
        StairRun Run(int island, float x)
        {
            var run = new StairRun { From = new Vector2(-79f, 40f), To = new Vector2(-79f, -40f), Width = 2f, Island = island };
            run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = "stone_stair", Position = new Vector3(x, 0f, 0f) });
            return run;
        }
        foreach (bool oneFirst in new[] { true, false })
        {
            StairStructures.Reset();
            try
            {
                // Pieces 1 m either side of the edge between cells 0 and 1: each closes both cells.
                StairRun one = Run(1, 3f), two = Run(2, 5f);
                foreach (StairRun run in oneFirst ? new[] { one, two } : new[] { two, one }) { StairStructures.Add(run); StairStructures.MarkStanding(run); }
                foreach (int island in new[] { 1, 2 })
                    foreach (int cell in new[] { 0, 1 })
                        Assert.True(CrossIslandReads.On(island, () => StairStructures.Standing(cell, 0)), $"island {island}, cell {cell}, island 1 first {oneFirst}");
                Assert.False(CrossIslandReads.On(1, () => StairStructures.Standing(2, 0)), "beyond both");
            }
            finally { StairStructures.Reset(); }
        }
    }

    /// <summary>A knight's step passes through the two cells between its own (RoadPathfinder.KnightBetweenPair): a staircase
    /// standing on either refuses the step as one on the cell it lands on does (RoadPathfinder.StaircaseAt), unless the step
    /// walks a laid stair, from a laid stair cell to one. On a generated world (a flight's foot at -3128,-136),
    /// a knight's step from the cell (-390,-15) beside the flight into the foot's open end cell (-391,-17) jumps the cell
    /// (-391,-16) its pieces stand on; taken, the road would be laid under the flight and refused there again and again.
    /// As on the landing cell, the step over a flight's cell is walked only as a stair step at its own price, from a laid
    /// stair cell to a laid stair cell: both ends laid, not one; the cells it passes over are its flight's own.</summary>
    [Fact]
    public void AKnightsStepOverAFlightsCellIsNotTaken()
    {
        var world = new Slope();
        using var scope = new ValheimWorldScope().WithWorld(world);
        var from = new Vector2i(-390, -15);
        var to = new Vector2i(-391, -17);
        var over = new Vector2i(-391, -16);
        int heading = System.Array.FindIndex(RoadPathfinder.Directions, d => d.x == to.x - from.x && d.y == to.y - from.y);
        Vector2 Centre(Vector2i c) => new(c.x * RoadPathfinder.CellSize, c.y * RoadPathfinder.CellSize);
        // The flight from its top (-3144,-56) down to its foot (-3128,-136), a walked piece in the cell (-391,-16); the cells a
        // road climbed it on (StairStructures.MarkLaid) as asked.
        float Step(bool flight, bool overLaid, bool fromLaid, bool toLaid, WorldGenerator? ground = null)
        {
            StairStructures.Reset();
            if (flight)
            {
                var run = new StairRun { From = new Vector2(-3144f, -56f), To = new Vector2(-3128f, -136f), Width = 2f };
                run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = "stone_stair", Position = new Vector3(-3128f, (ground ?? world).GetHeight(-3128f, -127f), -127f) });
                StairStructures.Add(run);
                StairStructures.MarkStanding(run);
                Assert.True(StairStructures.Standing(over.x, over.y));
                Assert.False(StairStructures.Standing(to.x, to.y), "the foot's end cell is open");
                Assert.False(StairStructures.Standing(from.x, from.y));
            }
            var laid = new List<Vector2>();
            if (overLaid) laid.Add(Centre(over));
            if (fromLaid) laid.Add(Centre(from));
            if (toLaid) laid.Add(Centre(to));
            if (laid.Count > 0) StairStructures.MarkLaid(laid);
            var finder = new RoadPathfinder(ground ?? world, RoadRules.Plain) { Stairs = true, Meander = 0f, SlopeMultiplier = 0f };
            return finder.GetStepCost(from, to, heading, 0, out _, null, null);
        }
        try
        {
            Assert.False(float.IsPositiveInfinity(Step(false, false, false, false)), "no flight: the step is taken");
            Assert.True(float.IsPositiveInfinity(Step(true, false, false, false)), "the knight's step jumps the flight's cell");
            Assert.True(float.IsPositiveInfinity(Step(true, true, false, false)), "over a cell a road climbed, from cells no road climbed");
            Assert.True(float.IsPositiveInfinity(Step(true, true, true, false)), "from a laid stair cell to one not laid");
            Assert.True(float.IsPositiveInfinity(Step(true, true, false, true)), "to a laid stair cell from one not laid");
            // The cells under a walked flight's pieces that no road climbed: a knight's step walking it passes over them.
            Assert.False(float.IsPositiveInfinity(Step(true, false, true, true)), "walked as a stair step over a cell under the flight's pieces");
            Assert.False(float.IsPositiveInfinity(Step(true, true, true, true)), "walked as a stair step from a laid stair cell to one, over a cell a road climbed");
            // Only as a stair step: on level ground, where no stair is laid, a road does not run over the flight between them.
            Assert.True(float.IsPositiveInfinity(Step(true, true, true, true, new Terrace())), "run as road over the flight between laid stair cells on level ground");
        }
        finally { StairStructures.Reset(); }
    }

    /// <summary>Ground rising 0.4 a metre to the south: a knight's step south-south-west climbs about 0.36, a stair's grade.</summary>
    private sealed class Slope : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 31f - 0.4f * z;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
    }

    /// <summary>The line walk (RoadPathfinder.ClosedToARoadBetween) reads a line's end cells as ClosedToARoad rounds its ends
    /// (half to even): a point on a cell edge is in the same cell for both, so a leg from a point on an edge never skips the
    /// cell beyond it nor reads its own end cell as one between. Through a corner it passes on to the diagonal cell only.</summary>
    [Fact]
    public void TheLineWalkReadsTheCellsClosedToARoadRoundsItsEndsTo()
    {
        float s = RoadPathfinder.CellSize;
        void Close(params (int x, int z)[] cells)
        {
            StairStructures.Reset();
            // A piece at a cell's centre closes that cell alone (4 m to its edges, past RoadStairRuns.OnRoad).
            var run = new StairRun { From = new Vector2(-800f, -800f), To = new Vector2(-900f, -800f), Width = 2f };
            foreach (var (x, z) in cells)
                run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = "stone_stair", Position = new Vector3(x * s, 40f, z * s) });
            StairStructures.Add(run);
            StairStructures.MarkStanding(run);
        }
        try
        {
            // x 36 is 4.5 cells, on the edge of cells 4 and 5: rounded half to even, it is in cell 4.
            Close((5, 0));
            Assert.False(RoadPathfinder.ClosedToARoad(new Vector2(36f, 0f)));
            Assert.True(RoadPathfinder.ClosedToARoadBetween(new Vector2(36f, 0f), new Vector2(56f, 0f)), "cell 5, past the start's edge");
            Assert.True(RoadPathfinder.ClosedToARoadBetween(new Vector2(56f, 0f), new Vector2(36f, 0f)), "cell 5, before the end's edge");
            // Its own end cell is its owner's: a line ending on that edge does not read cell 4 between.
            Close((4, 0));
            Assert.True(RoadPathfinder.ClosedToARoad(new Vector2(36f, 0f)));
            Assert.False(RoadPathfinder.ClosedToARoadBetween(new Vector2(0f, 0f), new Vector2(36f, 0f)), "cell 4 is the end cell");
            Close((3, 0));
            Assert.True(RoadPathfinder.ClosedToARoadBetween(new Vector2(0f, 0f), new Vector2(36f, 0f)), "cell 3, between");
            // x 44 is 5.5 cells: rounded half to even, cell 6.
            Close((5, 0));
            Assert.True(RoadPathfinder.ClosedToARoadBetween(new Vector2(0f, 0f), new Vector2(44f, 0f)), "cell 5, before the end cell 6");
            Close((6, 0));
            Assert.False(RoadPathfinder.ClosedToARoadBetween(new Vector2(0f, 0f), new Vector2(44f, 0f)), "cell 6 is the end cell");
            // A diagonal through corners, centre to centre: the cells beside each corner are not read, the diagonal ones are.
            Close((1, 0), (0, 1), (2, 1), (1, 2));
            Assert.False(RoadPathfinder.ClosedToARoadBetween(new Vector2(0f, 0f), new Vector2(3f * s, 3f * s)), "only corners of the cells beside it");
            Close((1, 1));
            Assert.True(RoadPathfinder.ClosedToARoadBetween(new Vector2(0f, 0f), new Vector2(3f * s, 3f * s)), "the diagonal cell");
            Assert.True(RoadPathfinder.ClosedToARoadBetween(new Vector2(3f * s, 3f * s), new Vector2(0f, 0f)), "the diagonal cell, walked back");
        }
        finally { StairStructures.Reset(); }
    }

    /// <summary>The pull straightens a road's line only off the cells a structure closes to every road
    /// (RoadPathfinder.ClosedToARoadBetween), as the search and the network snap keep it off them: a line round a flight's
    /// cell is not pulled straight through it.</summary>
    [Fact]
    public void APulledLineNeverRunsThroughACellAFlightCloses()
    {
        RoadLocationProtection.Reset();
        StairStructures.Reset();
        try
        {
            // Round the cell (2,0) to the north, within the pull's tolerance of the straight line.
            var round = new List<Vector2> { new(0f, 0f), new(12f, 4.5f), new(20f, 4.5f), new(32f, 0f) };
            List<Vector2> Pulled() => RoadPathPull.Pull(new List<Vector2>(round), 4f, _ => 40f, _ => false, 0.45f, RoadRules.Plain.PullTolerance, maxPull: 256f);
            Assert.Equal(2, Pulled().Count);

            var run = new StairRun { From = new Vector2(-79f, 0f), To = new Vector2(79f, 0f), Width = 2f };
            run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = "stone_stair", Position = new Vector3(16f, 40f, 0f) });
            StairStructures.Add(run);
            StairStructures.MarkStanding(run);
            Assert.True(RoadPathfinder.ClosedToARoad(new Vector2(16f, 0f)));
            for (int i = 1; i < round.Count; i++) Assert.False(RoadPathfinder.ClosedToARoadBetween(round[i - 1], round[i]), $"leg {i} of the line round it");
            var pulled = Pulled();
            Assert.True(pulled.Count > 2, "pulled straight through the flight's cell");
            for (int i = 1; i < pulled.Count; i++) Assert.False(RoadPathfinder.ClosedToARoadBetween(pulled[i - 1], pulled[i]), $"leg {i} through a closed cell");
        }
        finally { StairStructures.Reset(); }
    }

    /// <summary>The sway never moves a road's point onto a cell a structure closes to every road, nor lays a leg through one
    /// (RoadPathfinder.ClosedToARoad, ClosedToARoadBetween), as the search and the network snap keep it off them: beside a
    /// flight the road keeps to its own cells, swaying on elsewhere.</summary>
    [Fact]
    public void TheSwayNeverMovesARoadIntoACellAFlightCloses()
    {
        StairStructures.Reset();
        try
        {
            var line = Line(0f, -150f, 150f);
            List<Vector2> Swayed()
            {
                List<Vector2> swayed = null!;
                swayed = RoadWiggle.Apply(new List<Vector2>(line), _ => 40f, _ => false, _ => Heightmap.Biome.Meadows, 4f, RoadRules.Default.Sway);
                return swayed;
            }
            var free = Swayed();
            float half = RoadPathfinder.CellSize / 2f;
            // The side it sways furthest to, out of the cells along its own line (z -4 to 4).
            float side = free.Max(q => q.y) >= -free.Min(q => q.y) ? 1f : -1f;
            Assert.Contains(free, q => q.y * side > half);

            // A flight along z 10 on that side: the cells beside the line closed, the line's own open.
            var run = new StairRun { From = new Vector2(-300f, 10f * side), To = new Vector2(300f, 10f * side), Width = 2f };
            for (float x = -170f; x <= 170f; x += 2f)
                run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = "stone_stair", Position = new Vector3(x, 40f, 10f * side) });
            StairStructures.Add(run);
            StairStructures.MarkStanding(run);
            Assert.True(RoadPathfinder.ClosedToARoad(new Vector2(0f, 8f * side)));
            Assert.False(RoadPathfinder.ClosedToARoad(new Vector2(0f, 0f)));
            var swayed = Swayed();
            Assert.All(swayed, q => Assert.False(RoadPathfinder.ClosedToARoad(q), $"{q} in a closed cell"));
            for (int i = 1; i < swayed.Count; i++) Assert.False(RoadPathfinder.ClosedToARoadBetween(swayed[i - 1], swayed[i]), $"leg {i} through a closed cell");
            Assert.Contains(swayed, q => Mathf.Abs(q.y) > 1f);
        }
        finally { StairStructures.Reset(); }
    }

    /// <summary>A viaduct's deck is a line of the network a road may be snapped onto only where its search may take it
    /// (RoadPathfinder.ClosedToARoad): the cells under a standing viaduct's deck (DvergrViaduct.Standing) are closed to every
    /// road, which uses a viaduct only by its own jump, bank to bank. A deck whose cells are not closed (a bridge's line, say)
    /// still takes the waypoints beside it.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ARoadIsSnappedOntoAViaductsDeckOnlyWhereItsSearchMayGo(bool standing, bool snapped)
    {
        With(new Terrace(), () =>
        {
            // A deck at the ground's height along z 40, well away from the road along z 0; the road's waypoints 2 m beside it
            // (within the road snap) and every 8 m along it.
            var deck = new RoadCrossing
            {
                FromBank = new Vector2(-79f, 40f), ToBank = new Vector2(79f, 40f), Center = new Vector2(0f, 40f),
                Direction = new Vector2(1f, 0f), Width = 158f, Kind = CrossingKind.Bridge, ValleyJump = true, WaterLevel = 31f,
            };
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            var gate = typeof(RoadNetworkGenerator).GetField("m_recordGate", flags)!.GetValue(null)!;
            var crossings = (List<RoadCrossing>)typeof(RoadNetworkGenerator).GetField("m_roadCrossings", flags)!.GetValue(null)!;
            lock (gate) crossings.Add(deck);
            DvergrViaduct.ResetStanding();
            try
            {
                if (standing) DvergrViaduct.MarkStanding(deck, TestRecord.Current);
                var result = RoadNetworkGenerator.SnapToNetwork(Line(42f, -60f, 60f), Snaps)!;
                int onDeck = result.Skip(1).Take(result.Count - 2).Count(p => Mathf.Abs(p.y - 40f) < 0.5f);
                if (snapped) Assert.True(onDeck >= result.Count - 4, $"{onDeck} of {result.Count - 2} interior waypoints on the deck");
                else Assert.All(result, p => Assert.Equal(42f, p.y, 3));
            }
            finally
            {
                lock (gate) crossings.Remove(deck);
                DvergrViaduct.ResetStanding();
            }
        });
    }

    [Fact]
    public void APlannedRoadKeepsAHeldMeetWithinTheSnapOfAnotherRoad()
    {
        With(new Terrace(), () =>
        {
            var meet = new Vector2(0f, 4f);
            var path = new List<Vector2> { new Vector2(0f, 60f), new Vector2(0f, 30f), new Vector2(0f, 12f), meet, new Vector2(40f, 4f), new Vector2(80f, 40f) };
            RoadSpatialGrid.HeldPoints = new List<Vector2> { meet };
            try
            {
                var plan = RoadSpatialGrid.PlanRoadPath(path, 4f, new Terrace(), Snaps);
                Assert.NotNull(plan);
                float nearest = plan!.Points.Min(p => Vector2.Distance(p, meet));
                Assert.True(nearest < 0.5f, $"the held Meet is {nearest:F2} m off the planned road");
            }
            finally { RoadSpatialGrid.HeldPoints = null; }
        });
    }

    [Fact]
    public void TwoCrossingsOfTheSameWaterSideBySideAreOneSite()
    {
        // Measured: two roads left one place through a pool, each with its own ford 6.5 m apart.
        using var scope = new ValheimWorldScope().WithWorld(new Terrace());
        var rules = RoadRules.Plain with { RoadSnap = RoadRules.Default.RoadSnap, CorridorSnap = RoadRules.Default.CorridorSnap };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        var a = RoadCrossing.Between(new Vector2(0f, 0f), new Vector2(0f, 20f), 29f, new Vector2(0f, 10f), 0f);
        var beside = RoadCrossing.Between(new Vector2(6.5f, 20f), new Vector2(6.5f, 0f), 29f, new Vector2(6.5f, 10f), 0f);
        Assert.True(RoadNetworkGenerator.SameCorridorCrossing(a, beside, rules, out float d), "6.5 m apart, opposite order");
        Assert.InRange(d, 12.9f, 13.1f);
        var across = RoadCrossing.Between(new Vector2(-10f, 10f), new Vector2(10f, 10f), 29f, new Vector2(0f, 10f), 0f);
        Assert.False(RoadNetworkGenerator.SameCorridorCrossing(a, across, rules, out _), "a crossing at right angles");
        var far = RoadCrossing.Between(new Vector2(20f, 0f), new Vector2(20f, 20f), 29f, new Vector2(20f, 10f), 0f);
        Assert.False(RoadNetworkGenerator.SameCorridorCrossing(a, far, rules, out _), "20 m off");
    }
    [Fact]
    public void AChainOfCrossingsBesideABridgeBecomesThatBridge()
    {
        // Measured: a raised pool, a wade and a 38 m bridge ran 6 m beside a 53 m bridge; piece
        // by piece no bank matched, end to end both did.
        var registry = RoadNetworkGenerator.CrossingRegistry;
        using var scope = new ValheimWorldScope().WithWorld(new Terrace());
        try
        {
            var rules = RoadRules.Plain with { RoadSnap = RoadRules.Default.RoadSnap, CorridorSnap = RoadRules.Default.CorridorSnap };
            using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
            var bridge = RoadCrossing.Between(new Vector2(0f, 0f), new Vector2(0f, 50f), 28f, new Vector2(0f, 25f), 20f, CrossingKind.Bridge);
            registry.Add(bridge);
            var chain = new List<RoadCrossing>
            {
                RoadCrossing.Between(new Vector2(-5f, -8f), new Vector2(-5f, 2f), 29.4f, new Vector2(-5f, -3f), 0f, CrossingKind.Ford, FordStyle.Raise),
                RoadCrossing.Between(new Vector2(-5f, 2f), new Vector2(-4.5f, 12f), 29.6f, new Vector2(-4.7f, 7f), 0f, CrossingKind.Ford, FordStyle.Wade),
                RoadCrossing.Between(new Vector2(-4.5f, 12f), new Vector2(-3f, 49f), 29f, new Vector2(-4f, 30f), 10f, CrossingKind.Bridge),
            };
            chain[0].FromIndex = 3; chain[0].ToIndex = 4; chain[1].FromIndex = 4; chain[1].ToIndex = 5; chain[2].FromIndex = 5; chain[2].ToIndex = 9;
            RoadNetworkGenerator.SnapToExistingCrossings(chain, rules);
            var c = Assert.Single(chain);
            Assert.Equal(CrossingKind.Bridge, c.Kind);
            Assert.True(c.Shared);
            Assert.Equal(new Vector2(0f, 0f), c.FromBank);
            Assert.Equal(new Vector2(0f, 50f), c.ToBank);
            Assert.Equal(3, c.FromIndex); Assert.Equal(9, c.ToIndex);
        }
        finally { registry.Clear(); }
    }
}
