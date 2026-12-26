using System;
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
