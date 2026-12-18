using System;
using System.Collections.Generic;
using UnityEngine;
using Valheim.Testing;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// The finish table's met row for a road staircase's top (StairLayout.Try.Met, RoadStairRuns.WhyTopNotMet): a top is met as it
/// is where its road's own owners pass the road leaving it from the top's height on the ground that road plans (its level
/// landing at the top within the grade cap, RoadPitches.AcceptLanding; its earthwork within the cap; RoadStairRuns.RoadOnto),
/// not where the ground a floor ahead stands within a band of it. Numbers from the road staircase tops where the band and the
/// road disagreed on a generated world.
/// </summary>
public class TopMetRowTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public TopMetRowTests() => RoadNetworkGenerator.Reset();

    public void Dispose()
    {
        RoadLocationProtection.Reset();
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    private sealed class World : WorldGenerator
    {
        public Func<float, float, float> Height = (x, z) => 100f;
        public override float GetHeight(float x, float z) => Height(x, z);
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
    }

    private const string Floor = "stone_floor_2x2", Stair = "stone_stair";

    /// <summary>A stone staircase north up x = 0 from its foot floors at (0, 0), height <paramref name="foot"/>, four stairs to
    /// its top's exit edge at (0, 15.5), <paramref name="foot"/> + 4, no floor past it; the road arrives up x = 0 and carries on
    /// north through <paramref name="onward"/> (path[6] on).</summary>
    private static (StairPlan plan, List<Vector2> path) Top(float foot, params float[] onward)
    {
        var plan = new StairPlan { Kit = "stone", Reached = true, StartHeading = 0f, End = new Vector3(0f, foot + 4f, 15.5f), EndHeading = 0f };
        void Add(StairPieceKind kind, string prefab, float y, float z, float yaw)
        {
            plan.Pieces.Add(new StairPiece { Kind = kind, Prefab = prefab, Position = new Vector3(0f, y, z), YawDegrees = yaw });
            for (int s = kind == StairPieceKind.Stair ? StairLayout.ClearanceStretches : 1; s > 0; s--)
                plan.Clearances.Add(new StairClearance(new Vector3(0f, y, z), new Vector3(1f, 1f, 1f), yaw, y));
            if (kind == StairPieceKind.Stair) plan.Stairs++; else plan.Landings++;
        }
        for (int i = 0; i < 3; i++) Add(StairPieceKind.Landing, Floor, foot - 0.5f, 2.5f + 2f * i, 0f);
        for (int i = 0; i < 4; i++) Add(StairPieceKind.Stair, Stair, foot + i, 8.5f + 2f * i, 180f);
        plan.StartsOnFloor = true;
        plan.Ring = new RoadEndRing(new Vector2(0f, 0f), 0f, foot);
        plan.RingStart = new Vector2(0f, 1.5f);
        var path = new List<Vector2> { new(0f, -24f), new(0f, -16f), new(0f, -8f), new(0f, 0f), new(0f, 8f), new(0f, 16f) };
        foreach (float z in onward) path.Add(new Vector2(0f, z));
        return (plan, path);
    }

    /// <summary>The ground under the staircase (its foot floors' level, the flight's face) and <paramref name="ahead"/> past
    /// its top (z over 15.5).</summary>
    private static Func<float, float, float> Ground(float foot, Func<float, float> ahead) => (x, z) =>
        z > 15.5f ? ahead(z) : z < 7.5f ? foot - 0.1f : foot - 0.1f + (z - 7.5f) * 0.5f;

    /// <summary>The met row's verdict (null: met) for the top of <paramref name="plan"/> on <paramref name="ground"/>, the
    /// world's ground too (the road is planned on it), with the mod's earthwork cap (the suite runs on plain roads, with none).
    /// </summary>
    private string? Met(StairPlan plan, List<Vector2> path, Func<float, float, float> ground)
    {
        var world = new World { Height = ground };
        _scope.WithWorld(world);
        using var cap1 = StaticOverride.Set(() => RoadRules.AmbientForTests, RoadRules.Ambient with { EarthworkCap = RoadNetworkGenerator.DefaultEarthworkCap });
        return RoadStairRuns.WhyTopNotMet(plan, path, 3, 5, new List<RoadStairSpan>(), new List<RoadCrossing>(), null, world, ground, default, TestRecord.Current);
    }

    /// <summary>At (-1937.2, 235.50, 6691.5) the band read the top met (the gentler corner a floor ahead under it), but the
    /// road's first stretch from it rose 12.6 m within 17.9 m: no level landing at the top within the
    /// grade cap, the road refused there every try. Its own owners say so first: not met, so the finish's case rows are tried.</summary>
    [Fact]
    public void ATopWhoseRoadHasNoLevelLandingWithinTheCapIsNotMet()
    {
        const float foot = 231.5f;
        float top = foot + 4f;
        // Level with the top for a floor, then up 12.6 m to where the road goes on 17.9 m from the top.
        var (plan, path) = Top(foot, 15.5f + 17.9f);
        Func<float, float, float> ground = Ground(foot, z => z < 17.5f ? top - 0.1f : Mathf.Min(top - 0.1f + (z - 17.5f) * 12.7f / 15.9f, top + 12.6f));
        Assert.True(StairEnds.OverAhead(new Vector2(0f, 15.5f), StairLayout.Forward(0f), top, RoadStairRuns.Width, ground) <= StairLayout.StepUp,
            "a step read it met");
        string? why = Met(plan, path, ground);
        Assert.NotNull(why);
        Assert.StartsWith("the road: grade:", why);
    }

    /// <summary>At (-9647.5, 78.91, -1230.1) and (9078.0, 42.05, -415.9) the ground ahead stood 1.1 to 3.9 m over the top, so
    /// the band read them not met; the road was built from the top's height, cutting 3.54 m and 3.22 m to it (within the
    /// earthwork cap), and the end judge read both joined onto their road. Its own owners say so: met as they are.</summary>
    [Theory]
    [InlineData(74.91f, 3.54f)]
    [InlineData(38.05f, 3.22f)]
    public void ATopTheRoadCutsDownToIsMet(float foot, float over)
    {
        float top = foot + 4f;
        var (plan, path) = Top(foot, 24f, 32f, 40f, 48f, 56f);
        Func<float, float, float> ground = Ground(foot, z => z < 16f ? top - 0.1f : top + over);
        Assert.True(StairEnds.OverAhead(new Vector2(0f, 15.5f), StairLayout.Forward(0f), top, RoadStairRuns.Width, ground) > StairLayout.StepUp,
            "a step read it not met");
        Assert.Null(Met(plan, path, ground));
    }

    /// <summary>A top level with the ground its road runs on is met (the road starts on its level landing there).</summary>
    [Fact]
    public void ATopLevelWithItsRoadIsMet()
    {
        const float foot = 40f;
        var (plan, path) = Top(foot, 24f, 32f, 40f, 48f, 56f);
        Assert.Null(Met(plan, path, Ground(foot, z => foot + 3.9f)));
    }
}
