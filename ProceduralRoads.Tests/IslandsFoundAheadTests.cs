using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>The islands are found once a world, beside the game (ManualRoads.FindIslandsAhead): a command reads what was found, waits
/// for it where it is still out, and finds them itself only where that failed.</summary>
[Collection("RoadStatics")]
public sealed class IslandsFoundAheadTests : IDisposable
{
    /// <summary>Two islands in the sea; how often its ground was read, and what a reading waits for or throws.</summary>
    private sealed class TwoIslands : WorldGenerator
    {
        internal int Reads;
        internal ManualResetEventSlim? Gate;
        internal volatile bool Fails;
        public override float GetHeight(float x, float z) => Mathf.Abs(Mathf.Abs(x) - 600f) < 300f && Mathf.Abs(z) < 300f ? 40f : -50f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false)
        {
            Interlocked.Increment(ref Reads);
            Gate?.Wait();
            if (Fails) throw new InvalidOperationException("stubbed scan fault");
            return GetHeight(x, z) > 0f ? Heightmap.Biome.Meadows : Heightmap.Biome.Ocean;
        }
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 78;
    }

    private readonly ValheimWorldScope _scope = new();
    private readonly TwoIslands _world = new();

    public IslandsFoundAheadTests()
    {
        _scope.WithWorld(_world).WithZoneSystem();
        ManualRoads.Reset();
    }

    public void Dispose()
    {
        _world.Fails = false;
        _world.Gate?.Set();
        ManualRoads.Reset();
        _scope.Dispose();
    }

    private static string Said(System.Collections.Generic.IEnumerable<Island> islands) =>
        string.Join("; ", islands.Select(i => FormattableString.Invariant($"{i.Id} {i.Center.x:R},{i.Center.y:R} {i.CellCount}")));

    [Fact]
    public void ACommandReadsTheIslandsFoundBesideTheGameWithoutAScanOfItsOwn()
    {
        string own = Said(IslandDetector.DetectRoadIslands(RoadRules.Plain));
        int scan = Interlocked.Exchange(ref _world.Reads, 0);
        _world.Gate = new ManualResetEventSlim();
        ManualRoads.FindIslandsAhead(RoadRules.Plain); // returns with the scan still out
        ManualRoads.FindIslandsAhead(RoadRules.Plain);
        _world.Gate.Set();
        Assert.Equal(own, Said(ManualRoads.Islands(RoadRules.Plain)));
        ManualRoads.FindIslandsAhead(RoadRules.Plain);
        Assert.Equal(own, Said(ManualRoads.Islands(RoadRules.Plain)));
        Assert.True(scan > 0);
        Assert.Equal(scan, _world.Reads);
    }

    private List<Island> ForTheRoads(bool atOnce = true)
    {
        List<Island>? found = null;
        using var preparation = new RoadPreparation(p => ManualRoads.IslandsForRoads(_world, RoadRules.Plain, p, value => found = value));
        if (atOnce) preparation.Drain();
        else Hang.Until(() => preparation.Advance(), "the islands were not found");
        return found!;
    }

    private static bool KnowsItsCells(Island island) =>
        typeof(Island).GetField("_land", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(island) != null;

    /// <summary>Islands found for the roads are the commands' too, and those found beside the game the roads': nobody scans the world
    /// again, not once the network is forgotten either, only in another world. What the roads work out of an island goes with them.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheWorldIsScannedOnceForTheRoadsAndTheCommands(bool roadsFirst)
    {
        List<Island>? roads = roadsFirst ? ForTheRoads() : null;
        ManualRoads.FindIslandsAhead(RoadRules.Plain);
        if (!roadsFirst) Hang.Until(() => ManualRoads.FoundIslandsForTests, "the scan beside the game did not end");
        int scan = _world.Reads;
        Assert.True(scan > 0);
        roads ??= ForTheRoads();
        foreach (Island island in roads)
            using (var preparation = new RoadPreparation(p => island.PrepareMembership(p)))
            {
                preparation.Drain();
                Assert.Equal(island.Cells.Count, preparation.Completed);
            }
        Assert.All(roads, i => Assert.True(KnowsItsCells(i)));
        Assert.Equal(Said(roads), Said(ManualRoads.Islands(RoadRules.Plain)));
        Assert.All(ManualRoads.Islands(RoadRules.Plain), i => Assert.False(KnowsItsCells(i)));
        ManualRoads.Reset();
        ManualRoads.FindIslandsAhead(RoadRules.Plain);
        Assert.Equal(Said(roads), Said(ManualRoads.Islands(RoadRules.Plain)));
        Assert.Equal(scan, _world.Reads);

        // Another scan's islands are not these, nor another world's.
        ManualRoads.Islands(RoadRules.Plain with { IslandScanToLand = !RoadRules.Plain.IslandScanToLand });
        Assert.True(_world.Reads > scan);
        var other = new TwoIslands();
        _scope.WithWorld(other);
        Assert.Equal(2, ManualRoads.Islands(RoadRules.Plain).Count);
        Assert.True(other.Reads > 0);
    }

    /// <summary>The wait for a scan beside the game is said as that scan, not as the step before it.</summary>
    [Fact]
    public void TheWaitForTheScanBesideTheGameIsAStageOfItsOwn()
    {
        _world.Gate = new ManualResetEventSlim();
        ManualRoads.FindIslandsAhead(RoadRules.Plain);
        IEnumerable<bool> Steps(RoadPreparation p)
        {
            p.BeginStage("The step before", 7, "things");
            yield return true;
            foreach (bool step in ManualRoads.IslandsForRoads(_world, RoadRules.Plain, p, _ => { })) yield return step;
        }
        using var preparation = new RoadPreparation(Steps);
        for (int frame = 0; frame < 4; frame++) Assert.False(preparation.Advance());
        Assert.Equal("Mapping island terrain", preparation.Stage);
        _world.Gate.Set();
        Hang.Until(() => preparation.Advance(), "the islands were not found");
    }

    /// <summary>An island knows its own cells, those off its ends and in its holes not its own.</summary>
    [Fact]
    public void AnIslandContainsItsCellsAndNoOthers()
    {
        var cells = new List<Vector2Int>();
        for (int x = -70; x <= 70; x++)
            for (int z = 3; z <= 40; z++)
                if ((x * x + z) % 5 != 0) cells.Add(new Vector2Int(x, z));
        var island = new Island { CellSize = 8f, WorldOffset = 100f, Cells = cells };
        island.Min = island.CellToWorld(new Vector2Int(-70, 3));
        island.Max = island.CellToWorld(new Vector2Int(70, 40));
        var own = new HashSet<Vector2Int>(cells);
        for (int x = -73; x <= 73; x++)
            for (int z = 0; z <= 43; z++)
            {
                Vector2 at = island.CellToWorld(new Vector2Int(x, z));
                Assert.Equal(own.Contains(new Vector2Int(x, z)), island.ContainsPoint(at.x, at.y));
            }
    }

    /// <summary>A scan beside the game still out as the roads need the islands is waited for, at once or a frame at a time, not made again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async System.Threading.Tasks.Task TheRoadsWaitForTheScanBesideTheGame(bool atOnce)
    {
        IslandDetector.DetectRoadIslands(RoadRules.Plain);
        int scan = Interlocked.Exchange(ref _world.Reads, 0);
        _world.Gate = new ManualResetEventSlim();
        ManualRoads.FindIslandsAhead(RoadRules.Plain);
        List<Island>? roads = null;
        var beside = new Beside(() => roads = ForTheRoads(atOnce));
        beside.WaitsOrEnds("the roads neither waited nor went on");
        Assert.False(beside.Work.IsCompleted);
        _world.Gate.Set();
        await Hang.Ends(beside.Work, "the roads got no islands");
        Assert.Equal(2, roads!.Count);
        Assert.Equal(scan, _world.Reads);
    }

    /// <summary>A survey is told there is no answer yet while the scan is out, reading nothing of the world itself, and the island once it is in.</summary>
    [Fact]
    public void ASurveyWaitsForTheIslandsWithoutAScanOfItsOwn()
    {
        Vector2 at = IslandDetector.DetectRoadIslands(RoadRules.Plain)[0].Center;
        int scan = Interlocked.Exchange(ref _world.Reads, 0);
        _world.Gate = new ManualResetEventSlim();
        Assert.False(PlayerRoadPolicy.TryFindIslandNear(RoadRules.Plain, at, out Island? island));
        Assert.Null(island);
        Assert.False(PlayerRoadPolicy.TryFindIslandNear(RoadRules.Plain, at, out _));
        _world.Gate.Set();
        Hang.Until(() => ManualRoads.FoundIslandsForTests, "the scan beside the game did not end");
        Assert.True(PlayerRoadPolicy.TryFindIslandNear(RoadRules.Plain, at, out island));
        Assert.NotNull(island);
        Assert.Equal(scan, _world.Reads);
    }

    [Fact]
    public void AScanThatFailedBesideTheGameIsMadeByTheCommand()
    {
        _world.Fails = true;
        _world.Gate = new ManualResetEventSlim();
        ManualRoads.FindIslandsAhead(RoadRules.Plain);
        _world.Gate.Set();
        Hang.Until(() => ManualRoads.FoundIslandsForTests, "the scan beside the game did not end");
        _world.Fails = false;
        Assert.Equal(2, ManualRoads.Islands(RoadRules.Plain).Count);
    }
}
