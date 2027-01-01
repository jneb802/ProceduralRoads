using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Kind coverage of the walk-onto job (docs/OWNERS.md, Jobs: "Walk onto it from the road, on the finished ground"): every kind
/// of thing a player walks onto from a road reaches the job's one implementation, or is a known gap with the follow-up that closes
/// it. A token scan (<see cref="WalkOwnerTests"/>, <see cref="JobSignatureTests"/>) cannot see a kind that
/// never calls the check; this list can, because the kinds are read from the code: every bridge kit (BridgeStructures.Kit) up
/// and down, and every ford style that lays an end (FordStyle). A new kit or style fails here until it is covered or listed as
/// a gap. A covered kind names the test that walks one of it onto its road through the job's implementation.
/// </summary>
public class WalkOntoKindTests
{
    /// <summary>A kind the job reaches, and the test (Class.Method) that shows it on one instance.</summary>
    private sealed record Covered(string Kind, string Test);

    /// <summary>A kind the job does not reach yet: <paramref name="FollowUp"/> names the follow-up that closes it.</summary>
    private sealed record Gap(string Kind, string FollowUp, string Why);

    /// <summary>The bridge-end kinds the per-kit test covers, by name: a kit added later is not silently covered (it fails
    /// <see cref="EveryCallerKindReachesTheWalkOntoJobOrIsAKnownGap"/> until it is listed here or as a gap).</summary>
    private static readonly string[] StructureEndKinds =
    {
        "DvergrWood end up", "DvergrWood end down", "DvergrViaduct end up", "DvergrViaduct end down", "WoodRail end up", "WoodRail end down",
        "WoodBraced end up", "WoodBraced end down", "Stone end up", "Stone end down",
        "Custom end up", "Custom end down", "CustomViaduct end up", "CustomViaduct end down",
    };

    private static readonly Covered[] Reaches = new Covered[]
    {
        new("staircase top", "StairEndsTests.ATopWithNoWayOffOnTheFinishedGroundRefusesItsRoad"),
        new("staircase foot", "StairEndsTests.AFootUnderItsRoadIsAGapAndRefusesTheRoad"),
        new("deck flight", "DeckFlightTests.AFlightOffTheDeckMeetsItFlushAndTheEndReaderWalksOntoTheDeck"),
        new("Location way in up", "ApproachEndsGateTests.EveryCapturedApproachIsLaidWithItsTopFinishedAsItsRuleChoseAtTheModsDefaults"),
        new("Location way in down", "LocationFootFinishTests.ADescentsFootOnItsLocationIsFinishedByTheOneFootOwnerAsTheEndReaderReadsIt"),
        new("ford span end", "FinishedGroundRefusalTests.ARoadLevelWithAStructureEndsTopStepIsBuilt"),
    }.Concat(StructureEndKinds.Select(k => new Covered(k, "FinishedGroundRefusalTests.EveryKitsEndIsWalkedOntoFromItsRoadUpAndDown"))).ToArray();

    /// <summary>None: every structure end, each kit up and down and a ford's span, is judged by StructureEnds.WalksOntoItsRoad from
    /// RoadNetworkGenerator.FinishedRefusal.</summary>
    private static readonly Gap[] Gaps = Array.Empty<Gap>();

    /// <summary>Ford styles that lay no structure end a road walks onto (a wade or a raised ford is the road itself).</summary>
    private static readonly Dictionary<FordStyle, string?> FordKinds = new()
    {
        [FordStyle.None] = null,
        [FordStyle.Wade] = null,
        [FordStyle.Raise] = null,
        [FordStyle.Span] = "ford span end",
    };

    /// <summary>Every caller kind of the walk-onto job, read from the code.</summary>
    private static List<string> CallerKinds()
    {
        // A staircase onto a Location: its top climbing onto it (up), its foot coming down onto it (down).
        var kinds = new List<string> { "staircase top", "staircase foot", "deck flight", "Location way in up", "Location way in down" };
        foreach (BridgeStructures.Kit k in Enum.GetValues(typeof(BridgeStructures.Kit)))
            if (k != BridgeStructures.Kit.Undecided) kinds.AddRange(new[] { $"{k} end up", $"{k} end down" });
        foreach (FordStyle f in Enum.GetValues(typeof(FordStyle)))
        {
            Assert.True(FordKinds.ContainsKey(f), $"FordStyle.{f} is new: say whether it lays an end a road walks onto (WalkOntoKindTests.FordKinds)");
            if (FordKinds[f] is string kind) kinds.Add(kind);
        }
        return kinds;
    }

    [Fact]
    public void EveryCallerKindReachesTheWalkOntoJobOrIsAKnownGap()
    {
        var kinds = CallerKinds();
        var neither = kinds.Where(k => !Reaches.Any(c => c.Kind == k) && !Gaps.Any(g => g.Kind == k)).ToList();
        Assert.True(neither.Count == 0, "These kinds a player walks onto from a road reach no finished walk check (docs/OWNERS.md, Jobs): route\n"
            + "them through StairEnds' end reader, or list them as a gap with the follow-up that closes it:\n" + string.Join("\n", neither));
        var both = kinds.Where(k => Reaches.Any(c => c.Kind == k) && Gaps.Any(g => g.Kind == k)).ToList();
        Assert.True(both.Count == 0, "Covered and a gap at once (remove the gap):\n" + string.Join("\n", both));
        var unknown = Reaches.Select(c => c.Kind).Concat(Gaps.Select(g => g.Kind)).Where(k => !kinds.Contains(k)).ToList();
        Assert.True(unknown.Count == 0, "Listed kinds the code no longer has:\n" + string.Join("\n", unknown));
    }

    [Fact]
    public void EveryCoveredKindNamesATestThatExists()
    {
        foreach (Covered c in Reaches)
        {
            string[] parts = c.Test.Split('.');
            Type? type = typeof(WalkOntoKindTests).Assembly.GetTypes().SingleOrDefault(t => t.Name == parts[0]);
            MethodInfo? method = type?.GetMethod(parts[1], BindingFlags.Public | BindingFlags.Instance);
            Assert.True(method != null && method.GetCustomAttributes().Any(a => a is FactAttribute),
                $"{c.Kind}: the test {c.Test} that shows it walked onto is not a test in this assembly");
        }
    }

    [Fact]
    public void EveryGapNamesItsFollowUpAndWhy()
    {
        foreach (Gap g in Gaps)
        {
            Assert.False(string.IsNullOrWhiteSpace(g.FollowUp), $"{g.Kind}: a gap names the follow-up that closes it");
            Assert.True(g.Why.Length > 10, $"{g.Kind}: a gap says why");
        }
    }
}
