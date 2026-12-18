using System;
using System.Collections.Generic;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The bridge-end solver: the end rule lands a way over water only where its dry
/// landing failed for a reason water can change (RoadStairRuns.LastLandingByWater). The same ends are met the same way, at the
/// search's site check (StructureEnds.SiteMeets, StructureEnds.AtSite) and at the build (StructureEnds.MeetEnds), and an end
/// that needs its landing over water is still met over water. Compared with the over-water landing tried after every failed dry
/// landing (StructureEnds.LandsOverWaterAlways).
/// </summary>
public sealed class EndSolveTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public void Dispose()
    {
        StructureEnds.LandsOverWaterAlways = false;
        _scope.Dispose();
    }

    /// <summary>West banks: level with a step, low, at the deck, a cliff, a deep valley, and a wet strip before dry ground
    /// (a landing only over water).</summary>
    private static readonly Func<float, float>[] Banks =
    {
        _ => 34f, _ => 37f, _ => 38f, _ => 20f, _ => 8f, x => x > -40f ? RoadWater.ShallowLine - 1.5f : 36f, x => x > -36f ? 25f : 37.5f,
    };

    private static RoadCrossing Crossing()
    {
        var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 26f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
        c.Kit = BridgeStructures.Kit.WoodRail;
        return c;
    }

    [Fact]
    public void TheSameEndsAreMetAtTheSite()
    {
        foreach (var west in Banks)
        {
            var world = new StructureEndTests.WestBank { West = west };
            _scope.WithWorld(world);
            StructureEnds.LandsOverWaterAlways = true;
            StructureEnds.ForgetGates();
            bool off = StructureEnds.Gates(Crossing(), world, RoadConstants.TerrainDeltaMax, RoadRules.Plain).Meets;
            StructureEnds.ForgetGates();
            var offEnds = StructureEnds.AtSite(Crossing(), world, RoadConstants.TerrainDeltaMax, TestRecord.Current);
            StructureEnds.LandsOverWaterAlways = false;
            StructureEnds.ForgetGates();
            bool on = StructureEnds.Gates(Crossing(), world, RoadConstants.TerrainDeltaMax, RoadRules.Plain).Meets;
            StructureEnds.ForgetGates();
            var onEnds = StructureEnds.AtSite(Crossing(), world, RoadConstants.TerrainDeltaMax, TestRecord.Current);
            Assert.Equal(off, on);
            // By what each end lays (MetEnds.Way): a short end's flight is laid afresh each time it is met.
            static object Laid((bool met, StructureEnds.SiteEnd? near, StructureEnds.SiteEnd? far) s) => (s.met,
                s.near is { } n ? MetEnds.Way(n.End) : default, s.near?.Price, s.near?.Pad, s.near?.Earthwork,
                s.far is { } f ? MetEnds.Way(f.End) : default, s.far?.Price, s.far?.Pad, s.far?.Earthwork);
            Assert.Equal(Laid(offEnds), Laid(onEnds));
        }
    }

    [Fact]
    public void TheSameEndsAreMetAtTheBuild()
    {
        foreach (var west in Banks)
        {
            (List<Vector2> path, StructureEnds.End? near, StructureEnds.End? far, bool nearWet, bool met) Build(bool solve)
            {
                StructureEnds.LandsOverWaterAlways = !solve;
                var world = new StructureEndTests.WestBank { West = west };
                _scope.WithWorld(world);
                var c = Crossing();
                c.FromIndex = 2;
                c.ToIndex = 3;
                var path = new List<Vector2> { new(-90f, 0f), new(-60f, 0f), new(-30f, 0f), new(30f, 0f), new(60f, 0f), new(90f, 0f) };
                RoadCrossing? unmet = StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null);
                return (path, c.FromEnd, c.ToEnd, c.FromEarthwork, unmet == null);
            }
            var off = Build(false);
            var on = Build(true);
            Assert.Equal(off.met, on.met);
            Assert.Equal(off.path, on.path);
            Assert.Equal(off.nearWet, on.nearWet);
            Assert.Equal(off.near?.Steps, on.near?.Steps);
            Assert.Equal(off.far?.Steps, on.far?.Steps);
        }
    }

    /// <summary>An end whose apron stands over water before the dry bank is met by its landing over water: the dry landing
    /// failed for water, so the landing over water is tried.</summary>
    [Fact]
    public void AnEndOverWaterIsStillLandedOverWater()
    {
        // 1.0 m below ShallowLine (still underwater, requiring over-water landing; leaves room for the 5 % landing rise
        // toward the 36 m dry bank without exceeding the 8 m earthwork cap at the 3-step foot).
        var world = new StructureEndTests.WestBank { West = x => x > -40f ? RoadWater.ShallowLine - 1f : 36f };
        _scope.WithWorld(world);
        var ends = StructureEnds.AtSite(Crossing(), world, RoadConstants.TerrainDeltaMax, TestRecord.Current);
        Assert.True(ends.near is { Earthwork: true }, $"the near end was met {(ends.near is { } n ? $"with {n.End.Steps} steps, over water {n.Earthwork}" : "not at all")}");
    }
}
