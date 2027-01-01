using System;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>What an island's searches remember together, and its one end (IslandMemos).</summary>
public sealed class IslandMemosTests : IDisposable
{
    private const int Island = 41, Other = 42;
    public void Dispose() { IslandMemos.End(Island); IslandMemos.End(Other); }

    public IslandMemosTests() { IslandMemos.Begin(Island); IslandMemos.Begin(Other); }

    private static IslandMemos Of(int island) => CrossIslandReads.On(island, () => IslandMemos.Mine);

    [Fact]
    public void AnIslandsEndLetsGoOfAllItRememberedAndNothingOfAnothers()
    {
        IslandMemos mine = Of(Island), other = Of(Other);
        Assert.Same(mine, Of(Island));
        Assert.NotSame(mine, other);
        foreach (IslandMemos memos in new[] { mine, other })
        {
            memos.Viaducts.Add(new Vector2i(1, 1), RoadPathfinder.ViaductRow.None);
            memos.BridgeIsRoad.Add(1, true);
            memos.Gates.Set(new(new Vector2(1f, 0f), default, default, default, 0f, 0, default, 0f, 0, 0, 0f),
                new StructureEnds.CrossingGates(true, Array.Empty<StructureEnds.EndGate>(), Array.Empty<StructureEnds.EndGate>()));
            memos.Models.Add((1, 0, 0, 0, 0, 0, 0), null);
        }
        Assert.Equal(4, IslandMemos.Held(Island));
        IslandMemos.End(Island);
        Assert.Equal(0, IslandMemos.Held(Island));
        // Whoever still holds them holds nothing, and work left running for the island is answered but keeps nothing.
        Assert.False(mine.BridgeIsRoad.Holds(1));
        Assert.Equal(0, mine.Viaducts.Count + mine.Gates.Count + mine.Models.Count);
        StairKeepOut late = new(Array.Empty<StairKeepOut.Box>());
        foreach (IslandMemos memos in new[] { mine, Of(Island) })
        {
            Assert.Same(late, memos.Models.Add((1, 0, 0, 0, 0, 0, 0), late));
            memos.BridgeIsRoad.Set(1, true);
            Assert.Equal(0, memos.Models.Count + memos.BridgeIsRoad.Count);
        }
        Assert.Equal(0, IslandMemos.Held(Island));
        // The island built again remembers from nothing.
        IslandMemos.Begin(Island);
        Of(Island).BridgeIsRoad.Add(1, true);
        Assert.Equal(1, IslandMemos.Held(Island));
        Assert.Equal(4, IslandMemos.Held(Other));
        Assert.Same(other, Of(Other));
    }

    /// <summary>All an island remembers holds for one world, one set of rules and one of settings.</summary>
    [Theory]
    [InlineData("world")]
    [InlineData("rules")]
    [InlineData("settings")]
    public void NothingRememberedIsAnsweredForAnotherWorldRulesOrSettings(string changed)
    {
        WorldGenerator world = new World(), other = new World();
        RoadRules rules = RoadRules.Plain;
        CrossIslandReads.On(Island, () =>
        {
            IslandMemos memos = IslandMemos.For(world, rules);
            memos.Viaducts.Add(new Vector2i(1, 1), RoadPathfinder.ViaductRow.None);
            memos.Crossings.Add(1, default!);
            memos.Structures.Add((1, 0, 0, 0, 0, 0, 0, true), null);
            IslandMemos.For(world, rules with { });
            Assert.Equal(3, IslandMemos.Held(Island));
            if (changed == "settings")
            {
                var before = LocationRules.TestExceptions;
                try { LocationRules.TestExceptions = new System.Collections.Generic.Dictionary<string, LocationRules.Rules>(); IslandMemos.For(world, rules); }
                finally { LocationRules.TestExceptions = before; }
            }
            else IslandMemos.For(changed == "world" ? other : world, changed == "rules" ? rules with { StairTurns = !rules.StairTurns } : rules);
            Assert.Equal(0, IslandMemos.Held(Island));
            return 0;
        });
    }

    private sealed class World : WorldGenerator { }

    /// <summary>What an island's memos counted is in the report after the island ended, and what they held is in its total.</summary>
    [Fact]
    public void TheReportCountsAnEndedIslandsMemos()
    {
        GenerationCaches.Report();
        Build();
        // Nothing holds the ended ones: this thread's are another island's.
        Of(Other);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Assert.Contains(GenerationCaches.Report(), l => l.StartsWith("[cache] structures hit=1 miss=0 ") && l.Contains(" size=0 peak=3 "));
        Assert.DoesNotContain(GenerationCaches.Report(), l => l.StartsWith("[cache] structures hit=1 "));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Build()
    {
        IslandMemos memos = Of(Island);
        for (int n = 0; n < 3; n++) memos.Structures.Add((n, 0, 0, 0, 0, 0, 0, true), null);
        Assert.True(memos.Structures.TryGet((1, 0, 0, 0, 0, 0, 0, true), out _));
        IslandMemos.End(Island);
    }

    /// <summary>The first answer kept is the one every thread reads: a structure's bodies are known by the object.</summary>
    [Fact]
    public void AnAnswerKeptMeanwhileIsTheOneAnswered()
    {
        IslandMemos memos = Of(Island);
        StairKeepOut first = new(Array.Empty<StairKeepOut.Box>()), second = new(Array.Empty<StairKeepOut.Box>());
        Assert.Same(first, memos.Models.Add((1, 0, 0, 0, 0, 0, 0), first));
        Assert.Same(first, memos.Models.Add((1, 0, 0, 0, 0, 0, 0), second));
        Assert.True(memos.Models.TryGet((1, 0, 0, 0, 0, 0, 0), out StairKeepOut? kept));
        Assert.Same(first, kept);
    }

    /// <summary>A structure's bodies are read of what stands there and not of what else a search leads its line round: an attempt that learned
    /// where not to go finds what the one before it worked out, a search among other places does not.</summary>
    [Fact]
    public void OffTheIslandsWhatALineIsLedRoundLeavesTheBodiesStanding()
    {
        IslandMemos.End(0);
        WorldGenerator world = new World();
        RoadLocationProtection.Footprint[] At(params float[] xs) => Array.ConvertAll(xs, x => new RoadLocationProtection.Footprint(new Vector2(x, 0f), 5f));
        IslandMemos Asked(float[] line, float[] places, params Vector2s[] zones)
        {
            using IDisposable avoiding = NetworkCutoff.AvoidWhilePlanning(new System.Collections.Generic.HashSet<Vector2s>(zones), 0f);
            using IDisposable round = RoadLocationProtection.UseKeepOutOverlay(At(line), At(places));
            Assert.True(RoadLocationProtection.BlocksSegment(new Vector2(line[0], 0f), new Vector2(line[0], 0f), 1f, default));
            Assert.Equal(Array.IndexOf(places, line[0]) >= 0, RoadLocationProtection.BlocksPlace(new Vector2(line[0], 0f), 1f));
            return IslandMemos.For(world, RoadRules.Plain);
        }
        IslandMemos first = Asked(new[] { 100f, 300f }, new[] { 100f });
        Assert.Same(first, Asked(new[] { 200f, 100f }, new[] { 100f }));
        Assert.Same(first, Asked(new[] { 100f }, new[] { 100f }, new Vector2s(3, 4)));
        Assert.NotSame(first, Asked(new[] { 200f, 100f }, new[] { 200f, 100f }));
        IslandMemos.End(0);
    }

    /// <summary>Off the islands a player's searches run side by side, each with its own effort: what one remembers is neither the other's answer nor lost to it.
    /// All of it goes at once, and before that whatever is kept of crossings starts again at its size.</summary>
    [Fact]
    public void OffTheIslandsEachEffortRemembersItsOwn()
    {
        IslandMemos.End(0);
        WorldGenerator world = new World();
        RoadRules quick = RoadRules.Plain, thorough = quick with { StairTurns = !quick.StairTurns };
        IslandMemos.For(world, quick).BridgeIsRoad.Set(1L, true);
        IslandMemos.For(world, thorough).BridgeIsRoad.Set(1L, false);
        Assert.True(IslandMemos.For(world, quick with { }).BridgeIsRoad.TryGet(1L, out bool mine) && mine);
        Assert.True(IslandMemos.For(world, thorough).BridgeIsRoad.TryGet(1L, out bool other) && !other);
        Assert.Equal(2, IslandMemos.Held(0));

        // Whatever fills them, and whichever of them.
        IslandMemos full = IslandMemos.For(world, quick), bodies = IslandMemos.For(world, thorough);
        int most = 0, n = 0;
        while (IslandMemos.Held(0) >= most && n < 100_000)
        {
            most = IslandMemos.Held(0);
            (n % 2 == 0 ? full : bodies).Structures.Add((n++, 0, 0, 0, 0, 0, 0, true), null);
        }
        Assert.InRange(most, 100, 10_000);
        Assert.Equal(0, IslandMemos.Held(0));
        // Nor are there ever more than so many of them, and what is still read is not the one to go.
        IslandMemos read = IslandMemos.For(world, thorough);
        for (int s = 0; s < 3 * IslandMemos.SetsOffTheIslands; s++)
        {
            IslandMemos.For(world, quick with { StairStall = s + 1 }).BridgeIsRoad.Set(1L, true);
            Assert.Same(read, IslandMemos.For(world, thorough));
        }
        read.BridgeIsRoad.Set(1L, true);
        Assert.Equal(IslandMemos.SetsOffTheIslands, IslandMemos.Held(0));
        full = IslandMemos.For(world, quick);
        IslandMemos.End(0);
        Assert.Equal(0, IslandMemos.Held(0));
        full.BridgeIsRoad.Set(2L, true);
        Assert.Equal(0, IslandMemos.Held(0));
        Assert.NotSame(full, IslandMemos.For(world, quick));
        // Another world's go with the first asking of this one.
        IslandMemos.For(world, quick).BridgeIsRoad.Set(1L, true);
        IslandMemos.For(new World(), quick);
        Assert.Equal(0, IslandMemos.Held(0));
        IslandMemos.End(0);
    }
}
