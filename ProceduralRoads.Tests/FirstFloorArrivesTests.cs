using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// An approach ends on the first floor that arrives, with no extra rows into the landing. The test world's MountainCave02 at
/// (-9280,-1216): its approach (from (-9240.53,-1228.07)) climbs its last stair row to 160.04 and lays a 4x4 pad straight on;
/// its layout's search would then turn on the pad's right side and lay two floor rows more toward the cave, as it ends a top
/// only where its front edge is within its reach of the aim (StairLayout.Arrived). Nothing past the first floor that arrives (RoadStairRuns.FirstFloorThatArrives, in the stop owner
/// RoadStairRuns.StopAtTheLip): the first floor row whose top the end owner finishes with a way off and which the approach's
/// refusals of a finished top accept ends it. The pad alone is kept, nothing blended or cut (pad walk 160.04, its open right side stepping 0.15 m down onto flat ground, the ground on to the cave's landing
/// ~7 m off, its steepest metre ~0.28): the ground from the way off to the Location is no walk of the stair's own.
/// </summary>
public sealed class FirstFloorArrivesTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly Xunit.Abstractions.ITestOutputHelper _out;
    public FirstFloorArrivesTests(Xunit.Abstractions.ITestOutputHelper output) => _out = output;
    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        RoadLocationProtection.Reset();
        _scope.Dispose();
    }

    private const float Width = 4f;

    /// <summary>The approach's top as its search lays it (pieces 43-60): stair rows 43-48, the floor row 49/50, the last stair row 51/52, the pad
    /// 53-56, then the rows turned off it, 57/58 (22.5) and 59/60 (0).</summary>
    private static readonly (string kind, float x, float y, float z, float yaw)[] ApproachTop =
    {
        ("StairStep", -9267.947f, 156.037f, -1235.433f, 112.50f),
        ("StairStep", -9267.182f, 156.037f, -1233.585f, 112.50f),
        ("StairStep", -9269.795f, 157.037f, -1234.668f, 112.50f),
        ("StairStep", -9269.029f, 157.037f, -1232.820f, 112.50f),
        ("StairStep", -9271.643f, 158.037f, -1233.902f, 112.50f),
        ("StairStep", -9270.877f, 158.037f, -1232.055f, 112.50f),
        ("StairFloor", -9273.490f, 158.537f, -1233.137f, 292.50f),
        ("StairFloor", -9272.725f, 158.537f, -1231.289f, 292.50f),
        ("StairStep", -9275.338f, 159.037f, -1232.372f, 112.50f),
        ("StairStep", -9274.572f, 159.037f, -1230.524f, 112.50f),
        ("StairFloor", -9277.186f, 159.537f, -1231.606f, 292.50f),
        ("StairFloor", -9276.420f, 159.537f, -1229.759f, 292.50f),
        ("StairFloor", -9279.033f, 159.537f, -1230.841f, 292.50f),
        ("StairFloor", -9278.268f, 159.537f, -1228.993f, 292.50f),
        ("StairFloor", -9277.502f, 159.537f, -1227.145f, 22.50f),
        ("StairFloor", -9275.654f, 159.537f, -1227.911f, 22.50f),
        ("StairFloor", -9277.348f, 159.537f, -1226.370f, 0.00f),
        ("StairFloor", -9275.348f, 159.537f, -1226.370f, 0.00f),
    };

    private static StairPlan Plan()
    {
        var plan = new StairPlan { Kit = StairKit.Stone.Name, Reached = true, EndHeading = 0f, End = new Vector3(-9276.35f, 160.04f, -1225.37f) };
        foreach (var (kind, x, y, z, yaw) in ApproachTop)
        {
            plan.Pieces.Add(new StairPiece
            {
                Kind = kind == "StairStep" ? StairPieceKind.Stair : StairPieceKind.Landing,
                Prefab = kind == "StairStep" ? "stone_stair" : "stone_floor_2x2",
                Position = new Vector3(x, y, z),
                YawDegrees = yaw,
            });
            if (kind == "StairStep") plan.Stairs++; else plan.Landings++;
        }
        return plan;
    }

    /// <summary>The aim, as logged for the cave's entrance landing: (-9281.0, 159.0, -1222.0); the landing's level 159.04.</summary>
    private static readonly Vector2 Aim = new(-9281f, -1222f);
    private const float LandingLevel = 159.04f;

    /// <summary>The last stair row's exit (lip trace #51) and its heading: where the fit below is measured from.</summary>
    private static readonly Vector2 Exit = new(-9275.9f, -1231.1f);
    private static readonly Vector2 Along = StairLayout.Forward(292.5f), Right = StairLayout.Forward(22.5f);

    /// <summary>
    /// The site's ground as fitted to its logged readings (lip trace u8.log 667129, arrivals.csv): a shelf at 160.2 north of the
    /// flight (the pad's right corners 160.18-160.28, rows 57-60 160.03-160.23, the end's ground 160.20) falling toward the
    /// landing at 0.2 a metre within 5.9 m of the aim (the landing 159.04), and across the flight to its left (0.21 a metre beside
    /// the last stair, 0.43 past the pad: its far left corner 158.45). <paramref name="bank"/> raises a bank that high across the
    /// walk 2-3.5 m from the aim.
    /// </summary>
    private static Func<float, float, float> Ground(float bank = 0f) => (x, z) =>
    {
        var p = new Vector2(x, z);
        float d = Vector2.Distance(p, Aim);
        float north = LandingLevel + 0.2f * Mathf.Min(d, 5.9f) + (d >= 2f && d <= 3.5f ? bank : 0f);
        float u = Vector2.Dot(p - Exit, Along), v = Vector2.Dot(p - Exit, Right);
        float slope = u <= 2f ? 0.21f : u >= 4f ? 0.43f : 0.21f + 0.11f * (u - 2f);
        float side = 160.2f + slope * Mathf.Min(0f, v - 2f) - 0.5f * Mathf.Max(0f, -2f - u);
        return Mathf.Min(north, side);
    };

    /// <summary>The landing as a level region round the aim, its lip along its south edge: every row of the top off it, as logged
    /// ("0.00 m in, corners off the landing").</summary>
    private static PlacedLocationShape.LandingRegion Landing(Func<float, float, float> ground)
    {
        var cells = new HashSet<(int, int)>();
        var lip = new List<(Vector2, Vector2)>();
        for (int x = -9284; x <= -9279; x++)
            for (int z = -1224; z <= -1219; z++)
            {
                cells.Add((x, z));
                if (z == -1224) lip.Add((new Vector2(x, z), new Vector2(0f, -1f)));
            }
        return new PlacedLocationShape.LandingRegion(new List<(Vector2, float)> { (Aim, LandingLevel) }, cells, lip, ground);
    }

    /// <summary>The approach's refusals of a finished top as the landing-reached owner reads them (PlacedLocationShape.TopArrives:
    /// within the network's reach of the aim, level with the aim's ground within its rise).</summary>
    private static Func<StairPlan, bool> Arrives(Func<float, float, float> ground) => p =>
        Vector2.Distance(RoadStairRuns.TopOf(p), Aim) <= RoadNetworkGenerator.LandingReach
        && FloatBits.Abs(RoadStairRuns.TopHeightOf(p) - ground(Aim.x, Aim.y)) <= RoadNetworkGenerator.ReachRise;

    private static int Floors(StairPlan plan) => plan.Pieces.Count(p => p.Kind == StairPieceKind.Landing);

    /// <summary>The fit stands for the site: every logged reading within 0.15 m.</summary>
    [Theory]
    [InlineData(-9278.52f, -1232.18f, 159.36f)] // #51/#53 far left (+0.68)
    [InlineData(-9276.98f, -1228.48f, 160.22f)] // #51/#53 far right (-0.18)
    [InlineData(-9280.37f, -1231.35f, 158.45f)] // #55 far left (+1.59)
    [InlineData(-9278.83f, -1227.65f, 160.18f)] // #55 far right (-0.14)
    [InlineData(-9278.05f, -1225.83f, 160.15f)] // #57 (-0.11)
    [InlineData(-9274.35f, -1227.37f, 160.23f)] // #57 (-0.19)
    [InlineData(-9278.35f, -1225.37f, 160.03f)] // #59 (+0.01)
    [InlineData(-9274.35f, -1225.37f, 160.21f)] // #59 (-0.17)
    [InlineData(-9277.30f, -1226.40f, 160.20f)] // arrivals.csv: the end's ground
    public void TheFittedGroundMatchesTheSitesLoggedReadings(float x, float z, float logged) =>
        Assert.InRange(Ground()(x, z), logged - 0.15f, logged + 0.15f);

    private static (bool stopped, string why, List<string> trace) Stop(StairPlan plan, Func<float, float, float> ground, Func<StairPlan, bool> arrives)
    {
        var trace = new List<string>();
        RoadStairRuns.LipTrace = trace;
        bool stopped;
        try
        {
            stopped = RoadStairRuns.StopAtTheLip(plan, Landing(ground), Width, StairKit.Stone, null,
                new RoadStairRuns.TopArrival(ground, RoadRules.Default, arrives));
        }
        finally { RoadStairRuns.LipTrace = null; }
        return (stopped, string.Join("\n", trace), trace);
    }

    /// <summary>The site as it is built by hand: the pad kept, the rows turned off it gone, nothing cut. With a bank on the
    /// walk from the pad to the aim (0.3 m in a metre, over FlatsFrom's 0.25; the site's own steepest metre is ~0.28) it ends there
    /// all the same: that ground is not the stair's to walk.</summary>
    [Theory]
    [InlineData(0f)]
    [InlineData(0.3f)]
    public void TheCavesTopEndsOnItsPadNothingCutNothingPastIt(float bank)
    {
        Func<float, float, float> ground = Ground(bank);
        StairPlan plan = Plan();
        var (stopped, why, trace) = Stop(plan, ground, Arrives(ground));
        _out.WriteLine(why);
        Assert.True(stopped, why);
        // The pad kept (4 floors past the last stair), the two rows turned off it gone; the top at the pad's far edge.
        Assert.Equal(2 + 4, Floors(plan));
        Assert.Equal(8, plan.Pieces.Count(p => p.Kind == StairPieceKind.Stair));
        Assert.True(Vector2.Distance(new Vector2(plan.End.x, plan.End.z), new Vector2(-9279.6f, -1229.5f)) < 0.1f, why);
        Assert.InRange(plan.End.y, 160.03f, 160.05f);
        // Nothing past the pad: its last piece the plan's last walked one.
        StairPiece last = plan.Pieces.Last(p => p.Kind != StairPieceKind.Support);
        Assert.True(Vector2.Distance(new Vector2(last.Position.x, last.Position.z), new Vector2(-9278.268f, -1228.993f)) < 0.01f, why);
        // Nothing cut.
        Assert.Empty(plan.Cuts);
        Assert.Null(plan.LipCuts);
        Assert.Equal(0f, plan.MaxCut);
        // The pad's first row alone steps off nowhere; the pad does.
        Assert.Contains(trace, l => l.StartsWith("floors past, #") && l.Contains("not finished") && l.EndsWith("kept"));
        Assert.Contains(trace, l => l.Contains("arrives -> ") && l.Contains("piece(s) past it taken away"));
        // As the end owner reads it: finished, a way off it.
        Assert.True(RoadStairRuns.TopFinished(plan, ground, RoadRules.Default), why);
    }

    [Fact]
    public void ATopTheApproachRefusesKeepsTheFloorsAsLaid()
    {
        Func<float, float, float> ground = Ground();
        StairPlan plan = Plan();
        var (stopped, why, trace) = Stop(plan, ground, _ => false);
        _out.WriteLine(why);
        Assert.False(stopped, why);
        Assert.Equal(2 + 8, Floors(plan));
        Assert.Contains(trace, l => l.Contains("refused as a finished top -> kept"));
    }
}
