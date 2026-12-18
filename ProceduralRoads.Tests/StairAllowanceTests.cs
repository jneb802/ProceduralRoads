using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// What a generated road's staircase layout is allowed to spend (the slowest island took 301 s in
/// game, 191 s of it laying staircases, most of that on layouts that failed): no layout over a stretch
/// longer than any staircase laid, and a held layout tried first on a share of the allowance.
/// </summary>
public class StairAllowanceTests : IDisposable
{
    private readonly float _span = RoadStairRuns.MaxStairSpan;
    private readonly int _share = RoadStairRuns.HeldShare;

    public StairAllowanceTests() => RoadStairRuns.ResetCache();

    public void Dispose()
    {
        RoadRules.AmbientForTests = RoadRules.Ambient with { MaxStairSpan = _span };
        RoadRules.AmbientForTests = RoadRules.Ambient with { HeldShare = _share };
        RoadStairRuns.ResetCache();
    }

    /// <summary>RoadStairRuns.Plan by reflection, its leading arguments given and every later optional one left at its default
    /// (Type.Missing), so a new optional parameter does not break the call.</summary>
    private static StairPlan Plan(Vector2 a, Vector2 b, Func<float, float, float> ground, float? arriving, bool retried = false, RoadRules? rules = null)
    {
        MethodInfo plan = typeof(RoadStairRuns).GetMethod("Plan", BindingFlags.NonPublic | BindingFlags.Static)!;
        object?[] given = { a, b, StairKit.Stone, RoadStairRuns.LayoutGround.Own(ground), arriving, null, null, rules ?? TestRecord.Current, StairCover.RoadStaircase, RoadStairRuns.TopLandings, null, null, retried, true };
        var args = new object?[plan.GetParameters().Length];
        for (int i = 0; i < args.Length; i++) args[i] = i < given.Length ? given[i] : Type.Missing;
        return (StairPlan)plan.Invoke(null, args)!;
    }

    /// <summary>A stretch longer than any staircase laid is refused at once, not searched (the 19 tried over
    /// 150 m offline all failed, to 878 m, spending 50 s).</summary>
    [Fact]
    public void AStretchLongerThanAnyStaircaseIsNotLaidOut()
    {
        Func<float, float, float> ramp = (x, _) => x * 0.6f;

        StairPlan plan = Plan(new Vector2(0f, 0f), new Vector2(300f, 0f), ramp, null);

        Assert.False(plan.Reached);
        Assert.Contains("longer than a staircase is laid", plan.Reason);
    }

    /// <summary>A layout another follows if it fails gets half the allowance; the last, all of it.</summary>
    [Fact]
    public void AStaircaseLayoutWithAnotherToFollowIsTriedOnAShareOfTheAllowance()
    {
        Func<float, float, float> ramp = (x, _) => x * 0.6f;

        StairPlan held = Plan(new Vector2(0f, 0f), new Vector2(20f, 0f), ramp, 90f, retried: true);
        Assert.True(RoadStairRuns.HeldShare > 1);
        Assert.Equal(RoadStairRuns.GenerationTotalExpansions / RoadStairRuns.HeldShare, held.Allowance);
        StairPlan last = Plan(new Vector2(0f, 0f), new Vector2(20f, 1f), ramp, null);
        Assert.Equal(RoadStairRuns.GenerationTotalExpansions, last.Allowance);
    }

    /// <summary>A staircase's allowance is read from the record its search runs with
    /// (RoadRules.StairTotalExpansions, StairLegExpansions, StairStall), never a static: the generation's numbers by default, and a
    /// record with another allowance lays on that one, its share too. A layout that ends on its allowance says so on itself
    /// (StairPlan.OutOfBudget, what a manual road's refusal reads through the result it holds), cached or laid now.</summary>
    [Fact]
    public void StairAllowancesAreReadFromTheRecordTheSearchRunsWith()
    {
        Func<float, float, float> ramp = (x, _) => x * 0.6f;
        Assert.Equal(RoadStairRuns.GenerationExpansions, RoadRules.Default.StairLegExpansions);
        Assert.Equal(RoadStairRuns.GenerationTotalExpansions, RoadRules.Default.StairTotalExpansions);
        Assert.Equal(RoadStairRuns.GenerationStall, RoadRules.Default.StairStall);

        RoadRules more = TestRecord.Current with { StairTotalExpansions = 2 * RoadStairRuns.GenerationTotalExpansions };
        StairPlan whole = Plan(new Vector2(0f, 0f), new Vector2(20f, 1f), ramp, null, rules: more);
        Assert.Equal(2 * RoadStairRuns.GenerationTotalExpansions, whole.Allowance);
        StairPlan shared = Plan(new Vector2(0f, 0f), new Vector2(20f, 2f), ramp, 90f, retried: true, rules: more);
        Assert.Equal(2 * RoadStairRuns.GenerationTotalExpansions / RoadStairRuns.HeldShare, shared.Allowance);

        RoadRules starved = TestRecord.Current with { StairLegExpansions = 1, StairTotalExpansions = 1, StairStall = 1 };
        StairPlan spent = Plan(new Vector2(0f, 0f), new Vector2(20f, 3f), ramp, null, rules: starved);
        Assert.Equal(1, spent.Allowance);
        Assert.False(spent.Reached);
        Assert.True(spent.OutOfBudget, spent.Reason);
        // The same layout again, from the cache: the fact rides on the result handed back, never on a count beside it.
        StairPlan again = Plan(new Vector2(0f, 0f), new Vector2(20f, 3f), ramp, null, rules: starved);
        Assert.True(again is { Reached: false, OutOfBudget: true }, again.Reason);
    }

    /// <summary>Whether a staircase's search ran out of its allowance is carried on the result the
    /// stair owner returns (StairPlan.OutOfBudget, RoadStairRuns.Lay's failed layout, RoadNetworkGenerator.RoadPlan.StairsOutOfBudget),
    /// never on ambient or static state set around its calls: no static field of the stair owner counts or flags a budget.</summary>
    [Fact]
    public void NoStaticStateCarriesAStaircaseRunningOutOfItsAllowance()
    {
        var flags = new List<string>();
        foreach (var field in typeof(RoadStairRuns).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            if (field.Name.IndexOf("Budget", StringComparison.OrdinalIgnoreCase) >= 0 || field.Name.IndexOf("RanOut", StringComparison.OrdinalIgnoreCase) >= 0)
                flags.Add(field.Name);
        foreach (var property in typeof(RoadStairRuns).GetProperties(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            if (property.Name.IndexOf("Budget", StringComparison.OrdinalIgnoreCase) >= 0 || property.Name.IndexOf("RanOut", StringComparison.OrdinalIgnoreCase) >= 0)
                flags.Add(property.Name);
        Assert.Empty(flags);
    }

    /// <summary>What a lay of a road's staircases ended on (the layout, why it was refused, the stretch
    /// it could not lay, the stretch index it was laying) and the allowance a layout was searched on are carried on the results
    /// the stair owner returns (RoadStairRuns.LayRefusal from RoadStairRuns.Lay and RoadStairRuns.Refuse, held on
    /// RoadNetworkGenerator.RoadPlan.StairsRefused; StairPlan.Allowance), never on the thread: no static member of the stair
    /// owner, its nested types' included, has the names those facts were carried under, nor holds a refusal, a stretch's path
    /// indices or a lay's result.</summary>
    [Fact]
    public void NoStaticStateCarriesWhatAStaircaseLayEndedOn()
    {
        var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "t_lastRefusal", "LastRefusal", "LastAllowance", "t_lastAllowance", "LastFailedStretch", "t_lastFailedStretch", "t_stretch", "LastStretch", "t_ridgePair", "t_ridgePairWide", "RidgePair", "RidgePairWide" };
        var facts = new[] { typeof(RoadStairRuns.Refusal), typeof(RoadStairRuns.Refusal?), typeof((int, int)), typeof((int, int)?), typeof(RoadStairRuns.LayRefusal) };
        const BindingFlags any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var flags = new List<string>();
        var types = new List<Type> { typeof(RoadStairRuns) };
        for (int i = 0; i < types.Count; i++) types.AddRange(types[i].GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic));
        foreach (Type type in types)
        {
            foreach (FieldInfo field in type.GetFields(any))
                if (!field.IsLiteral && (gone.Contains(field.Name) || Array.IndexOf(facts, field.FieldType) >= 0))
                    flags.Add($"{type.Name}.{field.Name} ({field.FieldType.Name}{(field.IsDefined(typeof(ThreadStaticAttribute)) ? ", ThreadStatic" : "")})");
            foreach (PropertyInfo property in type.GetProperties(any))
                if (gone.Contains(property.Name) || Array.IndexOf(facts, property.PropertyType) >= 0)
                    flags.Add($"{type.Name}.{property.Name} ({property.PropertyType.Name})");
        }
        Assert.Empty(flags);
    }
}
