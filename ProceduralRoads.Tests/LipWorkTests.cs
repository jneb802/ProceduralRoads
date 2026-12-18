using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Lip work (minor earthworks so a staircase ends close to its landing's lip, not far into the landing): a 4 m
/// approach stops at the first row within its landing's lip whose floor lands on the landing as that floor's own cuts leave it
/// (RoadStairRuns.StopAtTheLip, RoadStairRuns.LipCuts, StairLayout.FloorCuts), not only on its natural ground, so its top ends
/// at the lip instead of climbing on into the landing; never where a cut would touch the ground the terrain writer leaves to the
/// Location (RoadLocationProtection.KeepsGround: the ground under its pieces). The landing here rises 0.32 m
/// over the floor's depth past the lip: the row at the lip does not land on it,
/// the floor's far corners 0.32 m under the ground, more than a step (StairLayout.StepUp).
/// </summary>
public sealed class LipWorkTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    public void Dispose()
    {
        
        RoadLocationProtection.Reset();
        _scope.Dispose();
    }

    private const float Width = 4f;

    /// <summary>A slope up north under the flight (half a metre a metre); from z = 7.5 on the landing, 4 m at its lip (z = 8)
    /// and rising 0.16 m a metre on into it to 4.48 m (within the landing's level, StairLayout.StairFitsFrom): a floor off the
    /// row at the lip has its far corners 0.32 m under the ground, more than a step (StairLayout.StepUp).</summary>
    private static float Ground(float x, float z) => z >= 7.5f ? 4f + Mathf.Clamp(0.16f * (z - 8f), 0f, 0.48f) : z * 0.5f;

    /// <summary>A 4 m stone flight heading north, its lanes at x = -1 and +1, five rows: row r's back edge at z = 2r, its base
    /// at r m. Row 3 exits at z = 8, 4 m up, on the landing's lip; row 4 climbs on 2 m into the landing.</summary>
    private static StairPlan Flight()
    {
        var plan = new StairPlan { Kit = "stone", Reached = true, StartHeading = 0f, EndHeading = 0f, End = new Vector3(0f, 5f, 10f) };
        for (int r = 0; r < 5; r++)
            foreach (float x in new[] { -1f, 1f })
                plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(x, r, 2f * r + 1f), YawDegrees = 180f });
        plan.Stairs = 10;
        return plan;
    }

    /// <summary>The landing: x -6 to 6, z 8 to 14, its lip along z = 8 facing south (down the flight).</summary>
    private static PlacedLocationShape.LandingRegion Landing()
    {
        var cells = new HashSet<(int, int)>();
        var lip = new List<(Vector2, Vector2)>();
        for (int x = -6; x <= 6; x++)
            for (int z = 8; z <= 14; z++)
            {
                cells.Add((x, z));
                if (z == 8) lip.Add((new Vector2(x, z), new Vector2(0f, -1f)));
            }
        return new PlacedLocationShape.LandingRegion(new List<(Vector2, float)> { (new Vector2(0f, 11f), 4f) }, cells, lip, Ground);
    }

    private static List<StairPiece> Stairs(StairPlan plan) => plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair && !p.Sunk).ToList();

    [Fact]
    public void Without_lip_cuts_the_row_at_the_lip_does_not_land_and_the_top_climbs_on_into_the_landing()
    {
        StairPlan plan = Flight();
        // As before (no lip cuts asked): nothing lands within the lip (row 4's floor stands 0.52 m over the ground, a ledge),
        // nothing is cut, the top stays 2 m into the landing.
        Assert.False(RoadStairRuns.StopAtTheLip(plan, Landing(), Width, StairKit.Stone));
        Assert.Equal(10, Stairs(plan).Count);
        Assert.Equal(2f, RoadStairRuns.LipGap(plan, Landing(), Width).rowExit, 2);
    }

    [Fact]
    public void With_lip_cuts_a_4m_approach_ends_on_the_whole_row_at_the_lip_and_its_floor_lands_on_the_cut_ground()
    {
        StairPlan plan = Flight();
        var lipCuts = new List<Vector3>();
        Assert.True(RoadStairRuns.StopAtTheLip(plan, Landing(), Width, StairKit.Stone, lipCuts));
        // Cut back to row 3, both lanes: its exit on the lip itself, nothing climbed on into the landing.
        List<StairPiece> stairs = Stairs(plan);
        Assert.Equal(8, stairs.Count);
        Assert.Equal(new[] { -1f, 1f }, stairs.Where(p => FloatBits.Abs(p.Position.y - 3f) < 0.01f).Select(p => p.Position.x).OrderBy(x => x).ToArray());
        Assert.Equal(new Vector3(0f, 4f, 8f), plan.End);
        Assert.Equal(0f, RoadStairRuns.LipGap(plan, Landing(), Width).rowExit, 2);
        // The cuts: the floor off the row (x -2..2, z 8..10), every row of it CutBelowSurface under its walk (the stair
        // excavation owner), and, the landing rising on past it (a step back up onto it off the floor's cut alone), a blend
        // piece ramping on up to the landing's ground 4 m past the exit (the room beyond an end); never past the terrain's cap.
        Assert.NotEmpty(lipCuts);
        foreach (Vector3 c in lipCuts)
        {
            Assert.InRange(c.x, -2f, 2f);
            Assert.InRange(c.z, 8f, 8f + StairEnds.BeyondDepth);
            if (c.z < 10f) Assert.Equal(4f - StairLayout.CutBelowSurface, c.y, 3);
            else Assert.InRange(c.y, 4f - StairLayout.CutBelowSurface, Ground(c.x, 12f) - StairLayout.CutBelowSurface + 1e-3f);
        }
        Assert.True(plan.MaxCut <= RoadConstants.TerrainDeltaMax);
        // On the natural ground the floor does not land (its far corners 0.32 m under it); on the ground its cuts leave it
        // does, by the end rule (StairEnds.Lands: both corners of a free edge within a step), and the end rule's floor is laid.
        Func<float, float, float> cut = RoadStairRuns.AfterCuts(lipCuts, Ground);
        Vector2 edge = new Vector2(0f, 8f), north = new Vector2(0f, 1f);
        Assert.False(StairEnds.Lands(edge, north, 4f, Width, Ground));
        Assert.True(StairEnds.Lands(edge, north, 4f, Width, cut));
        Assert.True(StairLayout.AddTopFloor(plan, cut, Width).pieces > 0);
        // Its walk is level with the top by the walk rule (0.2 m, StairLayout.StepUp) and the cut ground under it stands within
        // a step of it.
        foreach (StairPiece floor in plan.Pieces.Where(p => p.Kind == StairPieceKind.Landing))
        {
            var (_, _, _, _, height) = StairLayout.Footprint(floor);
            Assert.True(StairLayout.Walkable(height, plan.End.y));
        }
    }

    [Fact]
    public void A_row_landing_on_its_natural_ground_is_stopped_at_as_before_with_no_cuts()
    {
        // The landing level (no rise across it): row 3's floor lands without earthwork; the lip cuts change nothing.
        var level = new PlacedLocationShape.LandingRegion(Landing().Landings, Landing().Cells, Landing().Lip, (x, z) => z >= 7.5f ? 4f : z * 0.5f);
        StairPlan plain = Flight(), worked = Flight();
        var lipCuts = new List<Vector3>();
        Assert.True(RoadStairRuns.StopAtTheLip(plain, level, Width, StairKit.Stone));
        Assert.True(RoadStairRuns.StopAtTheLip(worked, level, Width, StairKit.Stone, lipCuts));
        Assert.Empty(lipCuts);
        Assert.Equal(plain.End, worked.End);
        Assert.Equal(plain.Pieces.Count, worked.Pieces.Count);
        Assert.Empty(worked.Cuts);
    }

    [Fact]
    public void No_lip_cut_touches_the_ground_the_terrain_writer_leaves_to_the_Location()
    {
        // The whole landing in a Location's footprint, its Location not placed: the writer keeps every point of it (KeepsGround, the one
        // line every earthwork near a Location reads: of a placed Location, the ground under its pieces), so no lip cut is made and
        // the top is left as it is.
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 11f), 12f) });
        Assert.True(RoadLocationProtection.KeepsGround(new Vector2(0f, 9f)));
        StairPlan plan = Flight();
        var lipCuts = new List<Vector3>();
        Assert.False(RoadStairRuns.StopAtTheLip(plan, Landing(), Width, StairKit.Stone, lipCuts));
        Assert.Empty(lipCuts);
        Assert.Equal(10, Stairs(plan).Count);
        Assert.Null(RoadStairRuns.LipCuts(new Vector2(0f, 8f), new Vector2(0f, 1f), 4f, Width, Landing(), out _));
    }
}
