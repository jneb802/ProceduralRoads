using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>A viaduct's ends found unmet are recalled onto the road as it came (StructureEnds.ApplyMovedViaductFailure), wherever a
/// pass tried since left its crossing.</summary>
public sealed class RecalledViaductFailureTests
{
    [Fact]
    public void ARecalledFailureStartsWhereTheRoadCameWithItsCrossing()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public;
        Type fields = typeof(StructureEnds).GetNestedType("CrossingFields", hidden)!;
        Type failed = typeof(StructureEnds).GetNestedType("MovedViaductFailure", hidden)!;
        object Of(RoadCrossing c, int offset)
        {
            MethodInfo of = fields.GetMethod("Of", hidden, null, new[] { typeof(RoadCrossing), typeof(int) }, null)!;
            return of.Invoke(null, new object[] { c, offset })!;
        }
        var road = new List<Vector2>();
        for (int i = 0; i < 6; i++) road.Add(new Vector2(i * 8f, 0f));
        RoadCrossing viaduct = RoadCrossing.Between(road[3], road[4], 0f, road[3], 0f, CrossingKind.Bridge);
        (viaduct.FromIndex, viaduct.ToIndex) = (3, 4);
        var given = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(fields))!;
        given.Add(Of(viaduct, 0));
        // Remembered from the point before the crossing on.
        object failure = Activator.CreateInstance(failed, nonPublic: true)!;
        void Set(string name, object value)
        {
            if (failed.GetField(name, hidden) is FieldInfo f) f.SetValue(failure, value);
            else failed.GetProperty(name, hidden)!.SetValue(failure, value);
        }
        Array suffix = Array.CreateInstance(fields, 1);
        suffix.SetValue(Of(viaduct, -2), 0);
        Set("OutPathSuffix", road.GetRange(2, 4).ToArray());
        Set("OutCrossingsSuffix", suffix);

        // A pass since put it past the end of the road as it came.
        (viaduct.FromIndex, viaduct.ToIndex) = (12, 13);
        var path = new List<Vector2>();
        var crossings = new List<RoadCrossing> { viaduct };
        typeof(StructureEnds).GetMethod("ApplyMovedViaductFailure", hidden)!.Invoke(null, new object[] { road, crossings, given, crossings, 0, failure, path });
        Assert.Equal(road, path);
        Assert.Equal((3, 4), (viaduct.FromIndex, viaduct.ToIndex));
    }
}
