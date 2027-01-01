using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A later road never changes the ground under a structure another road planned (RoadNetworkGenerator.UnderAPlannedStructure,
/// docs/OWNERS.md): a bridge or staircase is planned when its road is stored but laid only when its first zone is built, and a
/// road that cut or filled under it meanwhile left it to be built on changed ground. A marked manual road whose end's levelling
/// reaches the ground an earlier road's bridge end or staircase stands on is refused for it (RoadNetworkGenerator.BuiltRoadRefusal),
/// before and after a reload; generation between the same points refuses it the same way (GenerateRoadCore), and leaves that
/// ground as it was. A road ending just beyond that reach is built.
/// </summary>
[Collection("RoadStatics")]
public sealed class PlannedGroundKeepClearTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    /// <summary>Meadows at 33 m with a river 40 m wide and 11 m deep across x = 0: a road along y = 0 bridges it. Its west bank
    /// stands at <see cref="West"/> (33 m: level with the east bank, both of the bridge's ends flush).</summary>
    private sealed class River : WorldGenerator
    {
        public float West = 33f;
        public override float GetHeight(float wx, float wy) =>
            Mathf.Abs(wx) > 300f || Mathf.Abs(wy) > 300f ? 0f : Mathf.Abs(wx) < 20f ? 22f : wx < 0f ? West : 33f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            // The river's weight ends at its banks: a weight fading out over the banks would price the cells beside the
            // water, and the road would jump them on a knight's heading, its bridge turned to 22.5 degrees and its west end
            // away from where the later roads reach it.
            weight = Mathf.Abs(wx) < 20f ? 1f : 0f;
            width = weight > 0f ? 40f : 0f;
        }
        public override int GetSeed() => 78;
    }

    /// <summary>A face of 1.2 from x = 24 to 40 (19.2 m up, its rim on a search cell line) in the mountains: a road along y = 0 climbs it on a staircase.</summary>
    private sealed class Scarp : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) =>
            Mathf.Abs(wx) > 300f || Mathf.Abs(wy) > 300f ? 0f : 40f + Mathf.Clamp((wx - 24f) * 1.2f, 0f, 19.2f);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>One case: the world, the earlier road, a later road whose end's levelling reaches the ground under the
    /// earlier road's structure (a bridge's west end, the end 2 m north of the earlier road where it runs onto the bridge;
    /// the staircase's face beside its flight: the 4 m staircase closes every cell near enough for a road's end there to change
    /// the ground under it (the cells within RoadStairRuns.OnRoad of a walked piece, RoadPathfinder.ClosedToARoad; swept on a
    /// 2 m grid round the face, no open mark reaches it), so that road is refused with no route. The keep-clear's own
    /// verdict on a staircase is RoadStairTests.ALandingsTakenBackCutUnderAnotherStructureIsJudged), and a later road ending
    /// just beyond it. A searched path ends at its last mark
    /// (RoadPathfinder.ReconstructPath), so the bridge's mark is where the road's end is.</summary>
    private sealed record Case(Func<WorldGenerator> World, Vector2[] Earlier, Vector2[] Under, Vector2[] Beside);

    private static Case Of(string structure) => structure == "bridge"
        ? new Case(() => new River(), new[] { new Vector2(-100f, 0f), new Vector2(100f, 0f) },
            new[] { new Vector2(-26f, -80f), new Vector2(-24f, -6f) }, new[] { new Vector2(-40f, -80f), new Vector2(-40f, -10f) })
        : new Case(() => new Scarp(), new[] { new Vector2(-60f, 0f), new Vector2(120f, 0f) },
            new[] { new Vector2(40f, -80f), new Vector2(38f, -16f) }, new[] { new Vector2(40f, -80f), new Vector2(38f, -24f) });

    /// <summary>For a laid staircase on <see cref="Scarp"/>, pick an outermost closed cell on the scarp face (x in 32..40)
    /// beside its flight and an open mark 16 m beyond it on the same side so the keep-clear test tracks the shaped
    /// staircase's actual footprint regardless of how tightly or to which symmetric side it climbs.</summary>
    private static (Vector2[] under, Vector2[] beside) MarksFor(Case c, string structure)
    {
        if (structure != "staircase") return (c.Under, c.Beside);
        StairRun run = Assert.Single(StairStructures.Runs);
        var closed = new List<(int cx, int cz)>();
        int minCz = Mathf.FloorToInt(run.Pieces.Min(p => p.Position.z) / RoadPathfinder.CellSize) - 1;
        int maxCz = Mathf.CeilToInt(run.Pieces.Max(p => p.Position.z) / RoadPathfinder.CellSize) + 1;
        for (int cx = 4; cx <= 5; cx++)
            for (int cz = minCz; cz <= maxCz; cz++)
                if (RoadPathfinder.ClosedToARoad(new Vector2(cx * RoadPathfinder.CellSize, cz * RoadPathfinder.CellSize)))
                    closed.Add((cx, cz));
        Assert.NotEmpty(closed);
        var (ux, uz) = closed.OrderByDescending(cell => Math.Abs(cell.cz)).ThenByDescending(cell => cell.cx).ThenBy(cell => cell.cz).First();
        int sign = uz > 0 ? 1 : -1;
        float startX = ux * RoadPathfinder.CellSize;
        float markX = startX - 2f;
        float z = uz * RoadPathfinder.CellSize;
        return (new[] { new Vector2(startX, sign * 80f), new Vector2(markX, z) },
            new[] { new Vector2(startX, sign * 80f), new Vector2(markX, z + sign * 16f) });
    }

    public PlannedGroundKeepClearTests()
    {
        RoadNetworkGenerator.Reset();
        RoadNetworkGenerator.ConfigureFinders(f => { f.Stairs = true; f.Viaducts = true; f.TerrainVarianceThreshold = 1000f; f.Meander = 0f; });
    }

    public void Dispose()
    {
        SetPathfinder(null);
        RoadNetworkGenerator.ConfigureFinders(null);
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    private static void SetPathfinder(RoadPathfinder? pathfinder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, pathfinder);

    private static Island Everywhere()
    {
        var i = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-280, -280), Max = new Vector2(280, 280) };
        for (int x = -35; x <= 35; x++) for (int z = -35; z <= 35; z++) i.Cells.Add(new Vector2Int(x, z));
        return i;
    }

    private WorldGenerator Begin(Case c)
    {
        WorldGenerator world = c.World();
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        return world;
    }

    private static void Reload()
    {
        RoadNetworkGenerator.SaveGlobalRoadData();
        RoadNetworkGenerator.Reset();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData()); RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        RoadNetworkGenerator.MarkLocationsReady();
    }

    /// <summary>The earlier road's structure: its one bridge with a deck, else its one staircase, and the ground it stands on
    /// (StructureGround.Measure over the pieces it may be laid with), with the finished ground there now.</summary>
    private static Dictionary<(int, int), float> TheStructure(WorldGenerator world, string structure)
    {
        List<StructurePiece> pieces = structure == "bridge"
            ? BridgeStructures.EveryPieceItMayLay(Assert.Single(RoadNetworkGenerator.GetRoadCrossings(), BridgeStructures.HasDeck), world, TestRecord.Current).ToList()
            : Assert.Single(StairStructures.Runs).Pieces;
        var finished = StructureGround.Vertices(world, TestRecord.Current);
        var ground = StructureGround.Measure(pieces, finished).ToDictionary(pin => (pin.X, pin.Z), pin => finished(pin.X, pin.Z));
        Assert.NotEmpty(ground);
        return ground;
    }

    /// <summary>
    /// A marked manual road whose end would change the ground under an earlier road's staircase is refused, with
    /// nothing added, in the session that laid the structure and after a save and reload alike: the ground each structure
    /// stands on is read from the network as it stands (a reload's saved crossings and staircases included). A road ending
    /// just beyond it is planned. The bridge's ends on its level
    /// banks are flush (StructureEnds.Decide): the earlier road cuts nothing at them, the later road at the bank's height
    /// changes no ground under the bridge, and it is planned (neither end is a buried step whose foot is cut
    /// a metre into the bank for the later road's levelling to fill back; a stepped end's keep-clear is
    /// <see cref="ARoadFillingUnderABridgesSteppedEndIsRefusedForIt"/>).
    /// </summary>
    [Theory]
    [InlineData("bridge")]
    [InlineData("staircase")]
    public void AMarkedRoadIsKeptOffTheGroundUnderAnEarlierRoadsStructure(string structure)
    {
        Case c = Of(structure);
        Begin(c);
        ManualRoads.Commit(ManualRoads.Prepare(RoadRules.Plain, c.Earlier, false, new[] { Everywhere() }), TestRecord.Current);
        if (structure == "bridge") Assert.Contains(RoadNetworkGenerator.GetRoadCrossings(), BridgeStructures.HasDeck);
        else Assert.Single(StairStructures.Runs);
        var (under, besideMarks) = MarksFor(c, structure);
        // In the session that laid the structure, then after a save and reload: the later roads are planned, never committed.
        foreach (bool reload in new[] { false, true })
        {
            if (reload) Reload();
            // A 4 m staircase closes its mark's cell to every road (the staircase's case, below).
            Assert.Equal(structure == "staircase", RoadPathfinder.ClosedToARoad(under[under.Length - 1]));
            int appended = RoadSpatialGrid.AppendCount;

            if (structure == "bridge")
                Assert.NotEmpty(ManualRoads.Prepare(RoadRules.Plain, under, false, new[] { Everywhere() }).Paths);
            else
            {
                Assert.Throws<InvalidOperationException>(() => ManualRoads.Prepare(RoadRules.Plain, under, false, new[] { Everywhere() }));
                Assert.Equal(appended, RoadSpatialGrid.AppendCount);
            }

            var beside = ManualRoads.Prepare(RoadRules.Plain, besideMarks, false, new[] { Everywhere() });
            Assert.NotEmpty(beside.Paths);
        }
    }

    /// <summary>
    /// Parity (docs/OWNERS.md, the keep-clear of the ground under the network's structures): over a bridge and a staircase an
    /// earlier generated road planned and did not lay, a marked manual road (BuiltRoadRefusal) and generation between the same
    /// two points (GenerateRoadCore, its searches round it and its final check) give the same verdict, and the ground the
    /// structure stands on is the ground it was: at the staircase refused; at the bridge's flush end on its
    /// level bank (nothing there for the later road to change) built by both. The road ending just beyond it is built by both.
    /// </summary>
    [Theory]
    [InlineData("bridge")]
    [InlineData("staircase")]
    public void GenerationAndAMarkedRoadKeepTheSameGroundClear(string structure)
    {
        Case c = Of(structure);
        WorldGenerator world = Begin(c);
        SetPathfinder(RoadNetworkGenerator.NewFinder(world, 4f, RoadRules.Plain));
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector3(c.Earlier[0].x, 0f, c.Earlier[0].y), 0f,
            new Vector3(c.Earlier[1].x, 0f, c.Earlier[1].y), 0f, 4f, TestRecord.Current, "earlier"), RoadSpatialGrid.LastRefusal);
        var before = TheStructure(world, structure);
        var (under, besideMarks) = MarksFor(c, structure);
        bool flush = structure == "bridge";
        Assert.Equal(!flush, RoadPathfinder.ClosedToARoad(under[under.Length - 1]));

        if (flush) Assert.NotEmpty(ManualRoads.Prepare(RoadRules.Plain, under, false, new[] { Everywhere() }).Paths);
        else Assert.Throws<InvalidOperationException>(() => ManualRoads.Prepare(RoadRules.Plain, under, false, new[] { Everywhere() }));
        Assert.NotEmpty(ManualRoads.Prepare(RoadRules.Plain, besideMarks, false, new[] { Everywhere() }).Paths);

        SetPathfinder(RoadNetworkGenerator.NewFinder(world, 4f, RoadRules.Plain));
        bool built = RoadNetworkGenerator.GenerateRoad(new Vector3(under[0].x, 0f, under[0].y), 0f,
            new Vector3(under[1].x, 0f, under[1].y), 0f, 4f, TestRecord.Current, "later");
        if (flush) Assert.True(built, RoadSpatialGrid.LastRefusal);
        else Assert.False(built, "generation built the road the marked road was refused");
        var finished = StructureGround.Vertices(world, TestRecord.Current);
        foreach (var pin in before)
        {
            var (x, z) = pin.Key;
            float h = pin.Value;
            Assert.True(finished(x, z) == h, $"the ground under the {structure} at ({x}, {z}) moved from {h:F3} to {finished(x, z):F3}");
        }

        SetPathfinder(RoadNetworkGenerator.NewFinder(world, 4f, RoadRules.Plain));
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector3(besideMarks[0].x, 0f, besideMarks[0].y), 0f,
            new Vector3(besideMarks[1].x, 0f, besideMarks[1].y), 0f, 4f, TestRecord.Current, "beside"), RoadSpatialGrid.LastRefusal);
    }
    /// <summary>
    /// The keep-clear at a bridge's stepped end (RoadNetworkGenerator.UnderAPlannedStructure, through BuiltRoadRefusal): the
    /// river's west bank a metre under the deck, so the bridge's west end takes a step down to it (StructureEnds.Decide) and its
    /// stair stands on that bank. A road 4 m wide coming down from the north to the stair's side (its east edge over the stair, clear of the river), a metre over the bank (filled
    /// to the deck's height), changes the ground under the stair and is refused for the bridge; the same road at the bank's
    /// height changes nothing there and is not refused for it.
    /// </summary>
    [Fact]
    public void ARoadFillingUnderABridgesSteppedEndIsRefusedForIt()
    {
        Case c = Of("bridge");
        _scope.WithWorld(new River { West = 32f }).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        ManualRoads.Commit(ManualRoads.Prepare(RoadRules.Plain, c.Earlier, false, new[] { Everywhere() }), TestRecord.Current);
        RoadCrossing bridge = Assert.Single(RoadNetworkGenerator.GetRoadCrossings(), BridgeStructures.HasDeck);
        var (near, far) = StructureEnds.Natural(bridge, WorldGenerator.instance!, TestRecord.Current);
        StructureEnds.End west = near.Edge.x < 0f ? near : far;
        Assert.True(west.Steps >= 1, $"the west end is stepped down to its bank: {west.Steps}");
        // Its step laid as its flight (StructureEnds.ShortFlight): a staircase's, kept clear as any staircase's.
        StructurePiece stair = StairStructures.Runs.SelectMany(r => r.Pieces).First(
            p => p.Kind == StructurePieceKind.StairStep && p.Position.x < 0f && p.Position.z < 0f);

        List<RoadSpatialGrid.PlannedPath> Road(float height)
        {
            var points = new List<Vector2>();
            for (float z = -14f; z <= -4f; z += 1f) points.Add(new Vector2(stair.Position.x - 2f, z));
            return new List<RoadSpatialGrid.PlannedPath> { new(points, points.ConvertAll(_ => height), 4f, 10f, false) };
        }
        string? atBank = RoadNetworkGenerator.BuiltRoadRefusal(Road(32f), new List<RoadCrossing>(), out Vector2 beside, TestRecord.Current);
        Assert.True(atBank == null || !atBank.StartsWith(RoadNetworkGenerator.GroundUnderAStructure), $"{atBank} at {beside}");
        string? filled = RoadNetworkGenerator.BuiltRoadRefusal(Road(33f), new List<RoadCrossing>(), out Vector2 at, TestRecord.Current);
        Assert.True(filled != null && filled.StartsWith(RoadNetworkGenerator.GroundUnderAStructure) && filled.Contains("staircase"), filled ?? "not refused");
        Assert.True(Vector2.Distance(at, new Vector2(stair.Position.x, stair.Position.z)) <= 3f, $"refused at {at}, not under the stair at {stair.Position}");
    }

    /// <summary>Meadows level at 10 m.</summary>
    private sealed class Level : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => 10f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override int GetSeed() => 79;
    }

    /// <summary>
    /// A road that would write ground not known under a structure another road planned is refused, never passed as no change
    /// (RoadNetworkGenerator.UnderAPlannedStructure, in the one list): a staircase laid over a location whose ground is not read
    /// yet, and a road considered while it is not, carried on into that location over the staircase's unknown ground. It is
    /// refused for writing ground not known (RoadNetworkGenerator.UnknownGroundUnderAStructure), and said as an error naming
    /// the staircase, the location and the road: roads stop at the edge of locations not placed first, so it should never happen. A
    /// road that writes nothing there (one not into that location) is not refused. The unknown vertices are never left out to let
    /// the road pass.
    /// </summary>
    [Fact]
    public void ARoadWritingAPlannedStructuresUnknownGroundIsRefusedWithAnError()
    {
        _scope.WithWorld(new Level());
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        PlacedLocations.Reset();
        try
        {
            var location = new Vector2(0f, 0f);
            RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(location, 6f) });
            // On the preload list, its ground not published: the state the rule makes a bug.
            PlacedLocations.Preload(location);
            var run = new StairRun { From = new Vector2(-1f, -1f), To = new Vector2(-1f, 1f), Width = RoadStairRuns.Width, Kit = StairKit.Stone };
            run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = StairKit.Stone.Stair, Position = new Vector3(-1f, 10f, 0f), YawDegrees = 180f });
            StairStructures.Add(run);
            RoadNetworkGenerator.ManualAppend Into(bool intoLocation)
            {
                var points = new List<Vector2> { new(12f, 0f), new(8f, 0f), new(4f, 0f), new(0f, 0f) };
                var path = new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => 10f), 4f, 12f, false)
                    { Locations = new RoadLocationProtection.Targets(null, intoLocation ? location : null) };
                var written = new RoadNetworkGenerator.ManualAppend();
                written.IntoLocation.Add(path);
                return written;
            }
            var none = new List<RoadCrossing>();
            var noStairs = new List<RoadStairSpan>();

            RoadNetworkGenerator.ManualAppend into = Into(intoLocation: true);
            var lines = new List<string>();
            BepInEx.Logging.ManualLogSource.Captured = lines;
            string? refused;
            string reason;
            try { refused = RoadNetworkGenerator.UnderAPlannedStructure(into, none, noStairs, out _, out reason, null, "(12.0, 0.0) -> (0.0, 0.0)", TestRecord.Current); }
            finally { BepInEx.Logging.ManualLogSource.Captured = null; }
            Assert.Equal(RoadNetworkGenerator.UnknownGroundUnderAStructure, reason);
            Assert.True(refused != null && refused.Contains("staircase") && refused.Contains("location at (0.0, 0.0)"), refused ?? "not refused");
            // The test log double captures the message, not its level (LogError in the source).
            Assert.True(lines.Exists(l => l.Contains("ground not known") && l.Contains("staircase")
                && l.Contains("(0.0, 0.0)") && l.Contains("(12.0, 0.0) -> (0.0, 0.0)")), string.Join(" | ", lines));

            RoadNetworkGenerator.ManualAppend notInto = Into(intoLocation: false);
            Assert.Null(RoadNetworkGenerator.UnderAPlannedStructure(notInto, none, noStairs, out _, TestRecord.Current));
        }
        finally
        {
            RoadLocationProtection.Reset();
            PlacedLocations.Reset();
            StairStructures.Reset();
            RoadNetworkGenerator.Reset();
            RoadSpatialGrid.Clear();
        }
    }

    /// <summary>Points inside a bridge end's JoinOverlap sit under the deck over the riverbed; RoadSpatialGrid.PlanRoadPathCore
    /// feeds the committed meeting height rather than the riverbed into SmoothHeights, so a flush bridge on a completely flat
    /// 33 m meadow does not dip the bank approach downward toward the 22 m channel.</summary>
    [Fact]
    public void AFlushBridgeOverADeepChannelDoesNotDipItsFlatBankApproach()
    {
        Case c = Of("bridge");
        WorldGenerator world = Begin(c);
        SetPathfinder(RoadNetworkGenerator.NewFinder(world, 4f, RoadRules.Plain));
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector3(c.Earlier[0].x, 0f, c.Earlier[0].y), 0f,
            new Vector3(c.Earlier[1].x, 0f, c.Earlier[1].y), 0f, 4f, TestRecord.Current, "earlier"), RoadSpatialGrid.LastRefusal);
        var bankPoints = RoadSpatialGrid.SnapshotAllRoadPoints().Where(p => p.IsRoad && p.p.x <= -20f && p.p.x >= -35f).ToList();
        Assert.NotEmpty(bankPoints);
        foreach (var p in bankPoints)
            Assert.True(Mathf.Abs(p.h - 33f) <= 1e-3f, $"bank road at {p.p} dipped to {p.h:F4} m on flat 33 m meadow");
    }
}
