using System;
using System.Collections.Generic;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A road held at a structure's end, past its levelled stretch
/// (RoadSpatialGrid.StructureEndsHeld), climbs out of a cut (or down off a raised end) at the grade cap, as the end's landing was
/// judged (RoadStairRuns.Land, StructureEnds' gates), laid by the grade owner with its rests (RoadPitches.ClimbOutOfEnd); not over the endpoint
/// ramp's whole length (RoadEndpointRamp.RampLength, 40 m), where a 4 m cut would run on ~20 m (~22 %) and the final check read a
/// trench its end is never judged by. Every other end keeps the ramp.
/// </summary>
[Collection("RoadStatics")]
public sealed class EndClimbAtCapTests
{
    private sealed class Flat : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 50f;
    }

    /// <summary>The base climbs from the end's height at the cap and is the terrain from where the climb meets it, up or down.</summary>
    [Fact]
    public void AStructureEndsBaseClimbsAtTheCapAndIsTheGroundPastIt()
    {
        using var grade = GradeCap.At(0.35f);
        Assert.Equal(50f, RoadEndpointRamp.BaseHeightAtCap(50f, null, 0f, TestRecord.Current));
        Assert.Equal(46f, RoadEndpointRamp.BaseHeightAtCap(50f, 46f, 0f, TestRecord.Current), 4);
        Assert.Equal(46f + 0.35f * 4f, RoadEndpointRamp.BaseHeightAtCap(50f, 46f, 4f, TestRecord.Current), 4);
        Assert.Equal(50f, RoadEndpointRamp.BaseHeightAtCap(50f, 46f, 4f / 0.35f + 0.01f, TestRecord.Current));
        Assert.Equal(50f, RoadEndpointRamp.BaseHeightAtCap(50f, 46f, 30f, TestRecord.Current));
        // Down off a raised end, the same.
        Assert.Equal(54f - 0.35f * 4f, RoadEndpointRamp.BaseHeightAtCap(50f, 54f, 4f, TestRecord.Current), 4);
        Assert.Equal(50f, RoadEndpointRamp.BaseHeightAtCap(50f, 54f, 12f, TestRecord.Current));
    }

    /// <summary>The climb out of a held end is laid as the grade owner lays every climb (RoadPitches.ClimbOutOfEnd): at the cap
    /// up to the first rest, a rest at the ease grade, the cap again; in the last resort one pitch between its first two rests;
    /// with no rests laid (RoadRules.Pitches off), the cap all the way. So a deep cut's road keeps its rests (the approved
    /// last-resort pitch stays reachable: StructureEndLastResortTests, ViaductEndLastResortTests).</summary>
    [Fact]
    public void AClimbOutOfAStructureEndKeepsItsRestsAndTheLastResortsPitch()
    {
        using var grade = GradeCap.At(0.35f);
        float every = RoadPitches.EaseEveryMin, ease = RoadPitches.EaseMax, rest = RoadPitches.EaseGrade;
        RoadRules rules = RoadRules.Default;
        Assert.True(rules.Pitches);
        Assert.Equal(0.35f * every, RoadPitches.ClimbOutOfEnd(rules, every, 0.35f), 4);
        Assert.Equal(0.35f * every + rest * ease, RoadPitches.ClimbOutOfEnd(rules, every + ease, 0.35f), 4);
        Assert.Equal(0.35f * (every + 3f) + rest * ease, RoadPitches.ClimbOutOfEnd(rules, every + ease + 3f, 0.35f), 4);
        Assert.Equal(0.35f * 30f, RoadPitches.ClimbOutOfEnd(rules with { Pitches = false }, 30f, 0.35f), 4);
        float pitch = Mathf.Min(RoadPitches.PitchLength, every);
        float lastResort = RoadPitches.AsLastResort("the end", () => RoadPitches.ClimbOutOfEnd(rules, every + ease + pitch, 0.35f));
        Assert.Equal(0.35f * (every + pitch) + rest * ease + (RoadPitches.PitchGrade - 0.35f) * pitch, lastResort, 4);
        // A 6 m cut: past the first rest the base climbs at the rest's grade, not the cap.
        float atRest = RoadEndpointRamp.BaseHeightAtCap(50f, 44f, every + ease, rules);
        Assert.Equal(44f + 0.35f * every + rest * ease, atRest, 4);
        Assert.True(atRest < 44f + 0.35f * (every + ease) - 0.5f);
    }

    private static float HeightAt(RoadSpatialGrid.PlannedPath plan, float along)
    {
        float d = 0f;
        for (int i = 1; i < plan.Points.Count; i++)
        {
            d += Vector2.Distance(plan.Points[i - 1], plan.Points[i]);
            if (d >= along) return plan.Heights[i];
        }
        return plan.Heights[plan.Heights.Count - 1];
    }

    /// <summary>A road starting 4 m down in a cut at a structure's end is back on the flat ground by the cap's ease (11.4 m at
    /// 0.35), and climbs no steeper than the cap; the same road held at any other end (a location's ground) still eases over the
    /// ramp, well under the ground there.</summary>
    [Fact]
    public void ARoadOutOfAStructureEndsCutClimbsAtTheCapAndNoLonger()
    {
        RoadSpatialGrid.Clear(); RoadLocationProtection.Reset();
        using var grade = GradeCap.At(0.35f);
        var world = new Flat();
        var path = new List<Vector2>();
        for (int x = 0; x <= 120; x += 8) path.Add(new Vector2(x, 0));
        RoadSpatialGrid.PlannedPath? atCap, ramped;
        try
        {
            RoadSpatialGrid.StructureEndsHeld = (true, false);
            atCap = RoadSpatialGrid.PlanRoadPath(path, 4, world, RoadRules.Plain, startGround: 46f);
        }
        finally { RoadSpatialGrid.StructureEndsHeld = default; }
        ramped = RoadSpatialGrid.PlanRoadPath(path, 4, world, RoadRules.Plain, startGround: 46f);
        Assert.NotNull(atCap); Assert.NotNull(ramped);
        Assert.Equal(46f, atCap!.Heights[0], 1);
        // Out of a 4 m cut: 6 m at 5 % (+0.30 m) then 10.6 m at 35 % (+3.70 m) reaches 50 m by 16.6 m (19 m well past it),
        // while the plain endpoint ramp still eases well below 50 m there.
        Assert.InRange(HeightAt(atCap, 19f), 49.5f, 50.01f);
        Assert.True(HeightAt(ramped!, 19f) < 49.2f, $"the ramp still eases: {HeightAt(ramped!, 19f)}");
        for (int i = 1; i < atCap.Points.Count; i++)
        {
            float run = Vector2.Distance(atCap.Points[i - 1], atCap.Points[i]);
            Assert.True(Mathf.Abs(atCap.Heights[i] - atCap.Heights[i - 1]) <= 0.35f * (run + RoadGrade.BuiltRunAllowance) + RoadGrade.BuiltRiseAllowance,
                $"step {i}: {atCap.Heights[i - 1]} -> {atCap.Heights[i]} over {run}");
        }
    }
}
