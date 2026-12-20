using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The end rule leaves out the landing checks of a way its price already rules out (StructureEnds.Lands' outpriced: once its
/// landing's earthwork is known, a way that cannot take the place of the one of its kind landed so far is chosen by nothing,
/// whether its cap, trench and ridge checks pass or not). The same ends are met the same way, every gate's verdict to the bit,
/// at the search's gates (StructureEnds.Gates) and at the build (StructureEnds.MeetEnds), as with every way landed asked every
/// check (StructureEnds.LandsEveryWay, the rule before it). Likewise a landing's cap check measuring the point furthest off its
/// ground first (EarthworkAcross' askFirst) against its points in order (StructureEnds.WholeCapInOrder).
/// </summary>
public sealed class EndPriceFirstTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public void Dispose()
    {
        StructureEnds.LandsEveryWay = StructureEnds.WholeCapInOrder = false;
        StructureEnds.ForgetGates();
        _scope.Dispose();
    }

    /// <summary>West banks over <see cref="StructureEndTests.WestBank"/>: level with a step, low, at the deck, a cliff, a deep
    /// valley, a wet strip before dry ground, a bank sunk under the road, and slopes either way.</summary>
    private static readonly Func<float, float>[] Banks =
    {
        _ => 34f, _ => 37f, _ => 38f, _ => 20f, _ => 8f, x => x > -40f ? RoadWater.ShallowLine - 1.5f : 36f, x => x > -36f ? 25f : 37.5f,
        x => 38f + (x + 30f) * 0.2f, x => 38f - (x + 30f) * 0.3f, x => x > -45f ? 41f : 36f,
    };

    private static RoadCrossing WestCrossing()
    {
        var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 26f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
        c.Kit = BridgeStructures.Kit.WoodRail;
        return c;
    }

    /// <summary>Every gate of a crossing, near and far, with its whole verdict: each way kept (its end, the road brought to it,
    /// the roads its landing raises, its price, gate, zone and heading) and its order.</summary>
    private static string Verdict(RoadCrossing crossing, WorldGenerator world, float cap)
    {
        StructureEnds.ForgetGates();
        var gates = StructureEnds.Gates(crossing, world, cap, RoadRules.Plain);
        var text = new StringBuilder();
        text.Append(gates.IsRoad).Append(' ');
        foreach (var (which, ends) in new[] { ("near", gates.Near), ("far", gates.Near.Length > 0 ? gates.Far : Array.Empty<StructureEnds.EndGate>()) })
            foreach (var gate in ends)
            {
                text.Append(which).Append(' ').Append(gate.Heading).Append(' ');
                Describe(gate.Road, text, 0);
                Describe(gate.Ways, text, 0);
                text.Append('\n');
            }
        return text.ToString();
    }

    /// <summary>A value's every field, floats to the bit (reflection: the end, its flight, the ways and lists in full), each type's
    /// fields in declaration order (<see cref="DeclaredFields"/>).</summary>
    private static void Describe(object? value, StringBuilder text, int depth)
    {
        switch (value)
        {
            case null: text.Append("null "); return;
            case float f: text.Append(BitConverter.ToInt32(BitConverter.GetBytes(f), 0).ToString("x8", CultureInfo.InvariantCulture)).Append(' '); return;
            case double d: text.Append(BitConverter.DoubleToInt64Bits(d).ToString("x16", CultureInfo.InvariantCulture)).Append(' '); return;
            case string s: text.Append(s).Append(' '); return;
            case Delegate: text.Append("fn "); return;
        }
        Type type = value.GetType();
        if (type.IsPrimitive || type.IsEnum) { text.Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append(' '); return; }
        if (depth > 6) { text.Append("... "); return; }
        if (value is IEnumerable items)
        {
            text.Append('[');
            foreach (object? item in items) Describe(item, text, depth + 1);
            text.Append("] ");
            return;
        }
        text.Append('{');
        for (Type? t = type; t != null && t != typeof(object) && t != typeof(ValueType); t = t.BaseType)
            foreach (FieldInfo field in DeclaredFields(t))
                Describe(field.GetValue(value), text, depth + 1);
        text.Append("} ");
    }

    /// <summary>A type's own instance fields in declaration order (by metadata token). Type.GetFields lists them in no fixed order:
    /// on .NET Framework, once a type's reflection cache has been collected and rebuilt, the fields looked up one by one since
    /// come first, so the same object would read differently from one call to the next.</summary>
    private static FieldInfo[] DeclaredFields(Type type)
    {
        FieldInfo[] fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
        Array.Sort(fields, (a, b) => a.MetadataToken.CompareTo(b.MetadataToken));
        return fields;
    }

    private static string BothWays(Func<string> verdict)
    {
        StructureEnds.LandsEveryWay = StructureEnds.WholeCapInOrder = true;
        string every = verdict();
        StructureEnds.LandsEveryWay = StructureEnds.WholeCapInOrder = false;
        string priced = verdict();
        Assert.Equal(every, priced);
        return priced;
    }

    [Fact]
    public void TheSameGatesAreMetOnEveryBank()
    {
        long outpriced = StructureEnds.WaysOutpriced;
        int met = 0;
        long firstDecided = RoadNetworkGenerator.FirstDecided;
        foreach (var west in Banks)
        {
            var world = new StructureEndTests.WestBank { West = west };
            _scope.WithWorld(world);
            foreach (float cap in new[] { RoadConstants.TerrainDeltaMax, 4f })
                if (BothWays(() => Verdict(WestCrossing(), world, cap)).Contains("near")) met++;
        }
        Assert.True(met > 0, "no bank was met at a gate");
        Assert.True(RoadNetworkGenerator.FirstDecided > firstDecided, "no landing was refused at its deepest point first: the comparison does not reach the case");
        Assert.True(StructureEnds.WaysOutpriced > outpriced, "no way was priced out: the comparison does not reach the case");
    }

    [Fact]
    public void TheSameGatesAreMetAcrossARiver()
    {
        var world = new SyntheticWorld { HasRiver = true, HasMountain = false };
        _scope.WithWorld(world);
        long outpriced = StructureEnds.WaysOutpriced;
        int crossings = 0;
        foreach (float z in new[] { -60f, -10f, 35f })
            foreach (float dz in new[] { -45f, 0f, 30f })
                foreach (var crossing in RoadCrossingDetector.Detect(new List<Vector2> { new(-60f, z), new(260f, z + dz) }, world, RoadRules.Plain, bridges: true))
                {
                    crossings++;
                    BothWays(() => Verdict(crossing, world, RoadConstants.TerrainDeltaMax));
                }
        Assert.True(crossings > 0, "no crossing detected");
        Assert.True(StructureEnds.WaysOutpriced > outpriced, "no way was priced out: the comparison does not reach the case");
    }

    [Fact]
    public void TheSameEndsAreMetAtTheBuild()
    {
        foreach (var west in Banks)
        {
            string Build()
            {
                var world = new StructureEndTests.WestBank { West = west };
                _scope.WithWorld(world);
                StructureEnds.ForgetGates();
                var c = WestCrossing();
                c.FromIndex = 2;
                c.ToIndex = 3;
                var path = new List<Vector2> { new(-90f, 0f), new(-60f, 0f), new(-30f, 0f), new(30f, 0f), new(60f, 0f), new(90f, 0f) };
                RoadCrossing? unmet = StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null);
                var text = new StringBuilder();
                text.Append(unmet == null).Append(' ');
                Describe(path, text, 0);
                Describe(c.FromEnd, text, 0);
                Describe(c.ToEnd, text, 0);
                text.Append(c.FromEarthwork).Append(' ').Append(c.ToEarthwork);
                return text.ToString();
            }
            BothWays(Build);
        }
    }
}
