using System;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A road's staircase has its buried rows shaped in as a cut deck flight's
/// are (StairLayout.CutFlight, Route.Shapes, StairLayout.Shape.cs), tight to the stair: the terrace is the row's own cut to its
/// walk (StairLayout.AddCuts, StairLayout.CutBelowSurface under it), beside it only a battered face back to the slope; every
/// cut within the terrain's cap (RoadConstants.TerrainDeltaMax); an approach is never shaped.
/// </summary>
public class StairFlexTests : IDisposable
{
    /// <summary>A climb up +z at a stair's own slope with a cross slope of <paramref name="cross"/> a metre in x everywhere:
    /// every stair row across it stands buried at its uphill edge, and no heading escapes it.</summary>
    private static Func<float, float, float> Bank(float cross) => (x, z) => 0.5f * z + cross * x;

    public void Dispose()
    {
        StairLayout.CutFlight = false;
    }

    private static string Pieces(StairPlan plan) => string.Join(";", plan.Pieces.Select(p => FormattableString.Invariant(
        $"{p.Prefab} {p.Position.x:R} {p.Position.y:R} {p.Position.z:R} {p.YawDegrees:R}"))) + "|" + string.Join(";", plan.Cuts.Select(c => FormattableString.Invariant($"{c.x:R} {c.y:R} {c.z:R}")));

    private static StairPlan Lay(Func<float, float, float> ground, bool shaped, float maxBuried = StairCover.RoadStaircase)
    {
        StairLayout.CutFlight = shaped;
        try
        {
            return StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 24f), ground, 2f * StairLayout.PieceRun, StairKit.Stone,
                totalExpansions: 20000, stallExpansions: 3000, sunkFoot: true, maxBuried: maxBuried);
        }
        finally { StairLayout.CutFlight = false; }
    }

    /// <summary>On a bank whose cross slope buries every row past the road's cover, the plain search finds no way up; flexed, it
    /// climbs with its buried rows shaped, the deepest cut within the cap.</summary>
    [Fact]
    public void AFlexedStaircaseClimbsABankThePlainOneCannot()
    {
        var ground = Bank(1.1f);
        StairPlan plain = Lay(ground, shaped: false);
        Assert.Equal(0, plain.ShapedRows);
        StairPlan flexed = Lay(ground, shaped: true);
        Assert.True(flexed.Reached, flexed.Reason);
        Assert.True(flexed.ShapedRows > 0, $"no row shaped: plain {plain.Reached} {plain.Reason} {plain.Stairs} st {plain.Landings} l {plain.Turns} t maxburied {plain.MaxBuried:F2}; flexed {flexed.Stairs} st {flexed.Turns} t {flexed.Expansions} exp maxburied {flexed.MaxBuried:F2} cut {flexed.MaxCut:F2}");
        Assert.True(flexed.MaxCut <= RoadConstants.TerrainDeltaMax + 1e-3f, $"cut {flexed.MaxCut}");
        Assert.False(plain.Reached && plain.Expansions <= flexed.Expansions && plain.ShapedRows == flexed.ShapedRows, "flex changed nothing");
    }

    /// <summary>Tight to the stair: no cut goes deeper than the walk of the piece it serves less StairLayout.CutBelowSurface (the
    /// row's own cut, StairCover.TreadEdge's rule), and every cut past a piece's footprint is a battered face rising out from it
    /// (StairLayout.BatterTarget: at least BatterRise less BatterVary a metre, less the roughness), never a level pad.</summary>
    [Fact]
    public void AFlexedStaircaseIsCutTightToItsWalkWithAFaceBackToTheSlope()
    {
        var ground = Bank(1.1f);
        StairPlan flexed = Lay(ground, shaped: true);
        Assert.True(flexed.Reached, flexed.Reason);
        var walks = flexed.Pieces.Where(p => p.Kind != StairPieceKind.Support).SelectMany(StairLayout.WalkingSurface).ToList();
        Assert.NotEmpty(flexed.Cuts);
        foreach (Vector3 c in flexed.Cuts)
        {
            // The nearest walked point and how far out past the walk the cut stands.
            Vector3 near = walks.OrderBy(w => (new Vector2(w.x, w.z) - new Vector2(c.x, c.z)).sqrMagnitude).First();
            float d = Vector2.Distance(new Vector2(near.x, near.z), new Vector2(c.x, c.z));
            float lowestNear = walks.Where(w => Vector2.Distance(new Vector2(w.x, w.z), new Vector2(c.x, c.z)) <= d + StairLayout.PieceRun).Min(w => w.y);
            Assert.True(c.y >= lowestNear - StairLayout.CutBelowSurface - 1e-3f, $"cut at ({c.x:F1}, {c.z:F1}) to {c.y:F2}, under the walk {lowestNear:F2}");
            Assert.True(d <= StairLayout.BatterReach + StairLayout.CutSpacing, $"cut {d:F1} m out from the walk");
            if (d > StairLayout.CutSpacing + 0.01f)
                Assert.True(c.y >= lowestNear - StairLayout.CutBelowSurface + (RoadRules.BatterRise - StairLayout.BatterVary) * (d - StairLayout.CutSpacing) - StairLayout.BatterRough - StairLayout.PieceRise - 1e-3f,
                    $"cut {d:F1} m out at {c.y:F2}: a pad, not a face (walk {lowestNear:F2})");
        }
    }

    /// <summary>One shaped row's face (StairLayout.AddShape): every cut lies outside the row, on BatterTarget's line, under the
    /// ground it cuts; and each line of the face ends where it meets the slope, within BatterReach.</summary>
    [Fact]
    public void AShapedRowsFaceRunsBackToTheSlope()
    {
        var ground = Bank(1.1f);
        var plan = new StairPlan();
        Vector2 start = new(0f, 10f);
        float height = ground(0f, 10f) - 0.2f, heading = 0f;
        StairLayout.AddShape(plan, start, heading, height, 0f, StairLayout.PieceRun, ground);
        Assert.Equal(1, plan.ShapedRows);
        Assert.NotEmpty(plan.Cuts);
        float floor = height - StairLayout.CutBelowSurface;
        foreach (Vector3 c in plan.Cuts)
        {
            float outside = Mathf.Abs(c.x) - StairLayout.PieceRun / 2f;
            Assert.True(outside > 0f, $"face cut inside the row at x {c.x:F2}");
            Assert.Equal(StairLayout.BatterTarget(new Vector2(c.x, c.z), floor, outside), c.y, 3);
            Assert.True(ground(c.x, c.z) > c.y, "a face cut over open air");
        }
        // Only the uphill side (+x) is cut; downhill the ground is already under the face.
        Assert.All(plan.Cuts, c => Assert.True(c.x > 0f));
        Assert.True(plan.Cuts.Max(c => c.x) <= StairLayout.PieceRun / 2f + StairLayout.BatterReach + 1e-3f);
        Assert.True(plan.MaxCut <= RoadConstants.TerrainDeltaMax + 1e-3f);
    }

    /// <summary>Never past the cap: a row buried deeper than RoadConstants.TerrainDeltaMax, or whose face would cut past it, is not
    /// shaped (ShapedFace -1); a slope steeper than the steepest face never meets it within the reach and is refused too.</summary>
    [Fact]
    public void ARowIsNeverShapedPastTheCap()
    {
        var bank = Bank(1.1f);
        Vector2 dir = new(0f, 1f), right = new(1f, 0f), start = new(0f, 10f);
        float height = bank(0f, 10f);
        Assert.True(StairLayout.ShapedFace(start, dir, right, StairLayout.PieceRun, height, 0f, bank, 1.2f) >= 0f);
        Assert.Equal(-1f, StairLayout.ShapedFace(start, dir, right, StairLayout.PieceRun, height, 0f, bank, RoadConstants.TerrainDeltaMax));
        // A wall: the face would have to cut past the cap before it meets the ground.
        Func<float, float, float> wall = (x, z) => x > 1.5f ? height + 12f : bank(x, z);
        Assert.Equal(-1f, StairLayout.ShapedFace(start, dir, right, StairLayout.PieceRun, height, 0f, wall, 1.2f));
        // Steeper than any face rises (BatterRise + BatterVary a metre): never met within the reach.
        var cliff = Bank(RoadRules.BatterRise + StairLayout.BatterVary + 0.5f);
        Assert.Equal(-1f, StairLayout.ShapedFace(start, dir, right, StairLayout.PieceRun, cliff(0f, 10f), 0f, cliff, 1.2f));
    }

    /// <summary>An approach is kept off earthwork (StairCover.ApproachSearch): flex never shapes one, CutFlight set or not.</summary>
    [Fact]
    public void AnApproachIsNeverShaped()
    {
        StairPlan approach = Lay(Bank(1.1f), shaped: true, maxBuried: StairCover.ApproachSearch);
        Assert.Equal(0, approach.ShapedRows);
        Assert.Equal(0, approach.ShapedWedges);
    }

    /// <summary>The flex is kept for a stretch whose plain layouts all failed (RoadStairRuns.Lay):
    /// a road's staircase asked for anywhere else, its carried-on rows too, is searched plain.</summary>
    [Fact]
    public void AStaircaseIsSearchedPlainUntilItsStretchFails()
    {
        var row = new StairContinuation(new Vector2(0f, 0f), 0f, 10f, StairPieceKind.Landing, 1);
        var world = new WorldGenerator();
        Assert.False(RoadStairRuns.Shapes);
        Assert.False(RoadStairRuns.RowLay.Up(row, new Vector2(0f, 20f), StairKit.Stone, world, null, null, TestRecord.Current).Cut);
        Assert.False(RoadStairRuns.RowLay.DownFrom(row, new Vector2(0f, 20f), StairKit.Stone, world, null, TestRecord.Current).Cut);
    }
}
