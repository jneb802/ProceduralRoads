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
}
