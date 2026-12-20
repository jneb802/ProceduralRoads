using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A lip within half a rise is blended, not climbed (the ground need only go up or down 0.5 m, blended
/// over an area rather than made completely level): an approach whose row stands within half a rise of its
/// landing's level (StairLayout.StairFitsFrom) short of the landing, a crest between, ends at that row; the lip work
/// (RoadStairRuns.StopAtTheLip, RoadStairRuns.LipCuts, the stair excavation owner StairLayout.FloorCuts) cuts the floor off it
/// and blends the ground on past it to the landing's level, a floor's size at a time, no farther than the room beyond an end
/// (StairEnds.BeyondDepth), instead of climbing a row over the crest and laying stairs back down across the landing. Cut only:
/// a dip under the walk is not filled. In game a cave's approach (its top at 1025.2,122.7,3896.9): its row's exit 0.47 m over the
/// landing's level 3 m short of it, a crest up to 0.6 m over that exit between, climbed a row and laid two stairs back down.
/// </summary>
public sealed class LipBlendTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        RoadLocationProtection.Reset();
        _scope.Dispose();
    }

    private const float Width = 4f;
    /// <summary>The landing's level as the cave's in game stood to its row: 2.5 cm over the row's exit.</summary>
    private const float Level = 4.025f;

    /// <summary>Half a metre a metre up north under the flight to 4 m at z = 8; then <paramref name="between"/> over <paramref name="level"/>
    /// (the landing's) from z = 8 to <paramref name="landingFrom"/> (a crest, or a dip under it); the landing level from there on.</summary>
    private static Func<float, float, float> Ground(float between, float landingFrom, float level = Level) =>
        (x, z) => z < 8f ? z * 0.5f : z < landingFrom ? level + between : level;

    /// <summary>A 4 m stone flight heading north, lanes at x = -1 and +1, five rows: row r's back edge at z = 2r, its base at r m
    /// (its walk r + 1). Row 3 exits at z = 8 at 4 m, 2.5 cm under the landing's level; row 4 climbs on over the crest.</summary>
    private static StairPlan Flight()
    {
        var plan = new StairPlan { Kit = "stone", Reached = true, StartHeading = 0f, EndHeading = 0f, End = new Vector3(0f, 5f, 10f) };
        for (int r = 0; r < 5; r++)
            foreach (float x in new[] { -1f, 1f })
                plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(x, r, 2f * r + 1f), YawDegrees = 180f });
        plan.Stairs = 10;
        return plan;
    }

    /// <summary>The landing's level ground: x -8 to 8, z <paramref name="from"/> to 20, its lip along z = from facing south.</summary>
    private static PlacedLocationShape.LandingRegion Landing(Func<float, float, float> ground, int from, float level = Level)
    {
        var cells = new HashSet<(int, int)>();
        var lip = new List<(Vector2, Vector2)>();
        for (int x = -8; x <= 8; x++)
            for (int z = from; z <= 20; z++)
            {
                cells.Add((x, z));
                if (z == from) lip.Add((new Vector2(x, z), new Vector2(0f, -1f)));
            }
        return new PlacedLocationShape.LandingRegion(new List<(Vector2, float)> { (new Vector2(0f, 16f), level) }, cells, lip, ground);
    }

    private static int StairsLeft(StairPlan plan) => plan.Pieces.Count(p => p.Kind == StairPieceKind.Stair && !p.Sunk);

    [Theory]
    [InlineData(12, 0.6f, Level)]
    [InlineData(12, 0.45f, Level)]
    [InlineData(12, 0.6f + 0.475f, 4f - 0.475f)] // as in game: the exit 0.475 m over the landing, the crest 0.6 m over the exit
    public void ARowWithinHalfARiseOfTheLandingEndsThereTheCrestToTheLandingBlendedByItsCuts(int landingFrom, float crest, float level)
    {
        Func<float, float, float> ground = Ground(crest, landingFrom, level);
        PlacedLocationShape.LandingRegion landing = Landing(ground, landingFrom, level);
        // Without lip work, no row stops: row 3's floor stands off the landing (the crest), row 4 a rise over it.
        StairPlan plain = Flight();
        Assert.False(RoadStairRuns.StopAtTheLip(plain, landing, Width, StairKit.Stone));
        Assert.Equal(10, StairsLeft(plain));
        StairPlan plan = Flight();
        RoadStairRuns.LipCuts(new Vector2(0f, 8f), new Vector2(0f, 1f), 4f, Width, landing, out _, out string? why);
        var lipCuts = new List<Vector3>();
        Assert.True(RoadStairRuns.StopAtTheLip(plan, landing, Width, StairKit.Stone, lipCuts), why);
        Assert.Equal(8, StairsLeft(plan));
        Assert.Equal(new Vector3(0f, 4f, 8f), plan.End);
        // The cuts: from the row's exit to the landing's lip, the floor at its walk, each blend piece on toward the landing's
        // level; none past the room beyond an end (BeyondDepth past the row's exit, the floor counting).
        Assert.NotEmpty(lipCuts);
        foreach (Vector3 c in lipCuts)
        {
            Assert.InRange(c.x, -2f, 2f);
            Assert.InRange(c.z, 8f, landingFrom);
            Assert.InRange(c.y, Mathf.Min(4f, level) - StairLayout.CutBelowSurface - 1e-3f, Mathf.Max(4f, level) - StairLayout.CutBelowSurface + 1e-3f);
        }
        Assert.True(landingFrom - 8f <= StairEnds.BeyondDepth);
        Assert.True(plan.MaxCut <= RoadRules.OfNetwork.ShapedLimit);
        // On the ground its cuts leave, the floor off the row lands (the end rule) and the walk on past it to the landing stays
        // within a step of the ground.
        Func<float, float, float> cut = RoadStairRuns.AfterCuts(lipCuts, ground);
        Vector2 north = new Vector2(0f, 1f);
        Assert.False(StairEnds.Lands(new Vector2(0f, 8f), north, 4f, Width, ground));
        Assert.True(StairEnds.Lands(new Vector2(0f, 8f), north, 4f, Width, cut));
        for (float z = 10.5f; z < landingFrom; z += 0.5f)
            Assert.True(cut(0f, z) <= Mathf.Max(4f, level) + StairLayout.StepUp, FormattableString.Invariant($"z {z}: {cut(0f, z):F2}"));
    }

    /// <summary>
    /// An approach's top at its Location ends low: a row whose exit stands under the landing's level by more than half a rise but
    /// less than a whole one (here 0.55 m, the ground past it at the landing's level) ends there on its floor, the ground past it cut
    /// down to the floor, rather than climbing a row past the ground and laying a stair back down (the crest) or a floor over it.
    /// The floor stays on the flight's own heading.
    /// </summary>
    [Fact]
    public void ARowUnderTheLandingByLessThanARiseEndsThereOnItsFloorWithTheGroundCutDownToIt()
    {
        const float level = 4.55f;
        Func<float, float, float> ground = Ground(0f, 8, level);
        PlacedLocationShape.LandingRegion landing = Landing(ground, 8, level);
        Assert.True(RoadStairRuns.EndsLowAt(4f, level));
        StairPlan plan = Flight();
        var lipCuts = new List<Vector3>();
        Assert.True(RoadStairRuns.StopAtTheLip(plan, landing, Width, StairKit.Stone, lipCuts));
        Assert.Equal(new Vector3(0f, 4f, 8f), plan.End);
        Assert.Equal(0f, plan.EndHeading);
        Assert.Equal(8, StairsLeft(plan));
        Assert.NotEmpty(lipCuts);
        // Cut only, down to the floor's walk and ramped back up to the landing's level within the room beyond an end.
        Func<float, float, float> cut = RoadStairRuns.AfterCuts(lipCuts, ground);
        Assert.True(StairEnds.Lands(new Vector2(0f, 8f), new Vector2(0f, 1f), 4f, Width, cut));
        Assert.True(cut(0f, 9f) < level - StairLayout.StepUp, FormattableString.Invariant($"{cut(0f, 9f):F2}"));
        for (float z = 8f; z < 8f + StairEnds.BeyondDepth; z += 0.5f)
            Assert.True(cut(0f, z) <= ground(0f, z) + 1e-3f);
        Assert.All(lipCuts, c => Assert.InRange(c.z, 8f, 8f + StairEnds.BeyondDepth));
    }

    /// <summary>
    /// A top ending low short of the landing's level cells (here 6 m past its row's exit, the ground between at the landing's
    /// level) still ends on its floor with the ground cut down to it: whether it then arrives is the landing-reached owner's
    /// (PlacedLocationShape.TopArrives), not the lip work's.
    /// </summary>
    [Fact]
    public void ATopEndingLowShortOfTheLandingsCellsStillEndsOnItsFloor()
    {
        const float level = 4.55f;
        Func<float, float, float> ground = Ground(0f, 8, level);
        PlacedLocationShape.LandingRegion landing = Landing(ground, 14, level);
        Assert.False(landing.Contains(new Vector2(0f, 8f + StairEnds.BeyondDepth)));
        var lipCuts = RoadStairRuns.LipCuts(new Vector2(0f, 8f), new Vector2(0f, 1f), 4f, Width, landing, out _, out string? why);
        Assert.True(lipCuts is { Count: > 0 }, why);
        Assert.True(StairEnds.Lands(new Vector2(0f, 8f), new Vector2(0f, 1f), 4f, Width, RoadStairRuns.AfterCuts(lipCuts!, ground)));
        Assert.All(lipCuts!, c => Assert.InRange(c.z, 8f, 8f + StairEnds.BeyondDepth));
    }

    /// <summary>
    /// An end floor walked off onto a bank rising past the step (here 0.57 m in the metre past it, then level 0.85 m over the floor)
    /// ends there with its walk-off strip cut (RoadStairRuns.WalkOffStrip): the floor's width past it cut under a ramp at the road's
    /// grade cap out to where it meets the bank, no cut past the floor deeper than RoadStairRuns.KeptGroundWalkOffCut, and the
    /// strip walked as a road is. A bank needing a deeper cut is left: no lip work.
    /// </summary>
    [Theory]
    [InlineData(0.57f, 0.85f, true)]
    [InlineData(1.2f, 1.6f, false)]
    public void AnEndFloorWalkedOffOntoARisingBankCutsItsWalkOffStrip(float firstMetre, float bank, bool cut)
    {
        const float level = 4.1f;
        Func<float, float, float> ground = (x, z) => z < 8f ? z * 0.5f : z <= 10f ? level : Mathf.Min(4f + bank, level + firstMetre * (z - 10f));
        PlacedLocationShape.LandingRegion landing = Landing(ground, 8, level);
        Vector2 from = new Vector2(0f, 8f), north = new Vector2(0f, 1f);
        var lipCuts = RoadStairRuns.LipCuts(from, north, 4f, Width, landing, out float deepest, out string? why, out _);
        if (!cut)
        {
            Assert.Null(lipCuts);
            return;
        }
        Assert.True(lipCuts is { Count: > 0 }, why);
        Assert.Contains(lipCuts!, c => c.z > 10.5f);
        Func<float, float, float> after = RoadStairRuns.AfterCuts(lipCuts!, ground);
        Assert.True(StairEnds.Lands(from, north, 4f, Width, after));
        // Walked as a road is past the floor: no metre steeper than the grade cap, none cut more than the kept-ground depth.
        for (float z = 10f; z < 16f; z += 1f)
            Assert.True(FloatBits.Abs(after(0f, z + 1f) - after(0f, z)) <= RoadRules.OfNetwork.GradeCap + 1e-3f,
                FormattableString.Invariant($"z {z}: {after(0f, z):F2} -> {after(0f, z + 1f):F2}"));
        for (float z = 10.5f; z < 16f; z += 0.5f)
            Assert.True(ground(0f, z) - after(0f, z) <= RoadStairRuns.KeptGroundWalkOffCut + StairLayout.CutBelowSurface + 1e-3f,
                FormattableString.Invariant($"z {z}: cut {ground(0f, z) - after(0f, z):F2}"));
    }

    /// <summary>
    /// An end floor whose walk-off corner stands over ground falling away by a little (here the ground past x = 1 falling half a
    /// metre a metre, its right far corner 0.4 m under the floor, past the step) lands with a small fill under that corner
    /// (RoadStairRuns.WalkOffFills: a mound, the mesh cell round the corner raised flat to the floor's cut floor), the end rule's
    /// step unchanged; the fill stands only round that corner. Falling more than half a rise there, no fill: no lip work.
    /// </summary>
    [Theory]
    [InlineData(0.5f, true)]
    [InlineData(0.7f, false)]
    public void AnEndFloorsWalkOffCornerOverGroundFallingAwayLandsOnASmallFill(float fall, bool fills)
    {
        const float level = 4.1f;
        Func<float, float, float> ground = (x, z) => z < 8f ? z * 0.5f : x <= 1f ? level : level - fall * (x - 1f);
        PlacedLocationShape.LandingRegion landing = Landing(ground, 8, level);
        Vector2 from = new Vector2(0f, 8f), north = new Vector2(0f, 1f);
        var lipCuts = RoadStairRuns.LipCuts(from, north, 4f, Width, landing, out _, out string? why, out List<Vector3> lipFills);
        if (!fills)
        {
            Assert.Null(lipCuts);
            return;
        }
        Assert.True(lipCuts is { Count: > 0 }, why);
        Assert.False(StairEnds.Lands(from, north, 4f, Width, RoadStairRuns.AfterCuts(lipCuts!, ground)));
        Assert.True(StairEnds.Lands(from, north, 4f, Width, RoadStairRuns.AfterWork(lipCuts!, lipFills, ground)));
        Vector3 fill = Assert.Single(lipFills);
        Assert.Equal(StairEnds.Corners(from, north, Width).right, new Vector2(fill.x, fill.z));
        Assert.Equal(4f - StairLayout.CutBelowSurface, fill.y, 3);
        // Round that corner only: the ground a mound's reach and more off it is the cut ground.
        Func<float, float, float> worked = RoadStairRuns.AfterWork(lipCuts!, lipFills, ground), cut = RoadStairRuns.AfterCuts(lipCuts!, ground);
        foreach (Vector2 off in new[] { new Vector2(-2f, 10f), new Vector2(0f, 10f), new Vector2(2f, 13f) })
            Assert.Equal(cut(off.x, off.y), worked(off.x, off.y), 3);
        // Placed at the lip, the fill is handed back with the cuts.
        StairPlan plan = Flight();
        var handedCuts = new List<Vector3>();
        var handedFills = new List<Vector3>();
        Assert.True(RoadStairRuns.StopAtTheLip(plan, landing, Width, StairKit.Stone, handedCuts, null, handedFills));
        Assert.Single(handedFills);
    }

    /// <summary>The window an approach's top ends low in (RoadStairRuns.EndsLowAt): at the landing's level, under it by less than a
    /// rise, or over it by no more than half a rise; never a whole rise under (one more stair lands on it) nor more than half a rise
    /// over it.</summary>
    [Theory]
    [InlineData(4f, 4f, true)]
    [InlineData(4f, 4.55f, true)]
    [InlineData(4f, 4.95f, true)]
    [InlineData(4f, 5f, false)]
    [InlineData(4f, 3.5f, true)]
    [InlineData(4f, 3.45f, false)]
    public void ATopEndsLowAtALevelAtItOrUnderItByLessThanARise(float surface, float level, bool low) =>
        Assert.Equal(low, RoadStairRuns.EndsLowAt(surface, level));

    /// <summary>A row a whole rise under the landing is not cut down to: the row on past it lands on the landing as laid.</summary>
    [Fact]
    public void ARowAWholeRiseUnderTheLandingIsNotCutDownTo()
    {
        const float level = 5f;
        Func<float, float, float> ground = Ground(0f, 8, level);
        StairPlan plan = Flight();
        var lipCuts = new List<Vector3>();
        RoadStairRuns.StopAtTheLip(plan, Landing(ground, 8, level), Width, StairKit.Stone, lipCuts);
        Assert.Empty(lipCuts);
        Assert.Equal(10, StairsLeft(plan));
    }

    /// <summary>
    /// A top ends high at its Location (RoadStairRuns.EndsHigh) where its highest walk stands more than a step over the Location's
    /// arrival height: a crest (a row climbed past the ground and a stair laid back down off it) whose climbed stair stands over the
    /// arrival, or a floor laid over it. A floor at the arrival's ground, or under it, does not; nor any top where the arrival
    /// height is not known. Read on the walk's highest surface: a stair's high edge, a floor's top.
    /// </summary>
    [Fact]
    public void ACrestOrAFloorOverTheArrivalEndsHighAFloorAtOrUnderItDoesNot()
    {
        StairPlan flight = Flight();
        Assert.Equal(5f, RoadStairRuns.HighestWalk(flight));
        Assert.True(RoadStairRuns.EndsHigh(flight, 4.55f));
        Assert.False(RoadStairRuns.EndsHigh(flight, 5f));
        Assert.False(RoadStairRuns.EndsHigh(flight, 4.9f));
        Assert.False(RoadStairRuns.EndsHigh(flight, null));
        // A crest: row 4 climbed to 5 m and a stair laid back down off it, the top back at 4 m; its climbed stair is its highest walk.
        StairPlan crest = Flight();
        crest.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(-1f, 4f, 11f), YawDegrees = 0f });
        crest.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(1f, 4f, 11f), YawDegrees = 0f });
        crest.End = new Vector3(0f, 4f, 10f);
        Assert.True(RoadStairRuns.EndsHigh(crest, 4.55f));
        // A floor at the arrival's ground off row 3 (its top 4 m): not high.
        StairPlan low = Flight();
        low.Pieces.RemoveRange(8, 2);
        low.Pieces.Add(new StairPiece { Kind = StairPieceKind.Landing, Prefab = "stone_floor_2x2", Position = new Vector3(-1f, 4f - StairKit.Stone.FloorTop, 9f), YawDegrees = 180f });
        Assert.Equal(4f, RoadStairRuns.HighestWalk(low));
        Assert.False(RoadStairRuns.EndsHigh(low, 4.55f));
        Assert.False(RoadStairRuns.EndsHigh(low, 3.85f));
    }

    [Fact]
    public void ADipBetweenTheRowAndTheLandingIsNotFilled()
    {
        // The ground between 0.6 m under the walk: cuts cannot raise it; no row stops, the top left as laid.
        Func<float, float, float> ground = Ground(-0.6f, 12);
        StairPlan plan = Flight();
        var lipCuts = new List<Vector3>();
        Assert.False(RoadStairRuns.StopAtTheLip(plan, Landing(ground, 12), Width, StairKit.Stone, lipCuts));
        Assert.Empty(lipCuts);
        Assert.Equal(10, StairsLeft(plan));
    }

    [Fact]
    public void ALandingFartherThanTheRoomBeyondAnEndIsNotBlendedTo()
    {
        // The crest 8 m deep: within the room beyond an end (4 m past the row's exit) the landing is not met; nothing cut.
        Func<float, float, float> ground = Ground(0.6f, 16);
        StairPlan plan = Flight();
        var lipCuts = new List<Vector3>();
        Assert.False(RoadStairRuns.StopAtTheLip(plan, Landing(ground, 16), Width, StairKit.Stone, lipCuts));
        Assert.Empty(lipCuts);
    }

    [Fact]
    public void ARowUnderTheLandingIsRampedUpOntoItNotLeftInATrench()
    {
        // The landing 0.45 m over the row's exit from the exit on: its floor cut in alone would leave a 0.6 m step back up onto
        // the uncut landing at its far edge; the blend ramps the cut up to the landing's ground instead, walked within the cap.
        const float high = 4.45f;
        Func<float, float, float> ground = Ground(0f, 8, high);
        StairPlan plan = Flight();
        var lipCuts = new List<Vector3>();
        Assert.True(RoadStairRuns.StopAtTheLip(plan, Landing(ground, 8, high), Width, StairKit.Stone, lipCuts));
        Assert.Equal(new Vector3(0f, 4f, 8f), plan.End);
        Assert.Contains(lipCuts, c => c.z > 10f);
        Func<float, float, float> cut = RoadStairRuns.AfterCuts(lipCuts, ground);
        foreach (float x in new[] { -1.75f, 0f, 1.75f })
            for (float z = 10f; z < 14f; z += 1f)
                Assert.True(Mathf.Abs(cut(x, z + 1f) - cut(x, z)) <= RoadRules.OfNetwork.GradeCap + 1e-3f,
                    FormattableString.Invariant($"({x}, {z}): {cut(x, z):F2} -> {cut(x, z + 1f):F2}"));
    }

    /// <summary>
    /// In game (a cave's approach, its top row's exit at 1023.8,122.715,3894.0 walking north-east, the landing's level 122.24): as
    /// the lip trace and the laid rows read the ground past that exit, along the walk d metres out and s metres to its right: the
    /// floor's far corners (d 2, s -2/+2) 0.01 under and 0.61 over the exit; under the next row (d 1, s -1/+1) 122.65/122.95;
    /// under the row after (d 3) 122.59/123.00; the arrival on the landing 3 m out, 1 m left, at 122.12. Past 3 m the ground is
    /// taken falling to the landing's level by 5 m (not read). Without the lip work the top would climb the crest a row and lay two stairs
    /// back down across the landing; with it, it stops at that exit, the crest blended into the floor's cuts.
    /// </summary>
    [Fact]
    public void TheCavesApproachAsMetInGameEndsAtItsRowWithinHalfARiseOfTheLanding()
    {
        const float exit = 4f, landingLevel = exit - 0.475f;
        // The flight heads north (+z), its row 3 exiting at z = 8, 4 m; right is +x.
        Func<float, float, float> ground = (x, z) => z < 8f ? z * 0.5f - 0.1f : CavePast(z - 8f, x, exit);
        PlacedLocationShape.LandingRegion landing = Landing(ground, 12, landingLevel);
        StairPlan plain = Flight();
        Assert.False(RoadStairRuns.StopAtTheLip(plain, landing, Width, StairKit.Stone));
        StairPlan plan = Flight();
        var lipCuts = new List<Vector3>();
        Assert.True(RoadStairRuns.StopAtTheLip(plan, landing, Width, StairKit.Stone, lipCuts));
        Assert.Equal(8, StairsLeft(plan));
        Assert.Equal(new Vector3(0f, exit, 8f), plan.End);
        Assert.NotEmpty(lipCuts);
        Assert.All(lipCuts, c => Assert.InRange(c.z, 8f, 8f + StairEnds.BeyondDepth));
        Assert.True(StairEnds.Lands(new Vector2(0f, 8f), new Vector2(0f, 1f), exit, Width, RoadStairRuns.AfterCuts(lipCuts, ground)));
    }

    /// <summary>The ground past the cave's top row's exit as read in game (<see cref="TheCavesApproachAsMetInGameEndsAtItsRowWithinHalfARiseOfTheLanding"/>):
    /// <paramref name="d"/> metres along the walk and <paramref name="s"/> to its right, the exit at <paramref name="exit"/>.</summary>
    private static float CavePast(float d, float s, float exit)
    {
        // Relative to the exit: (d, middle, right-hand slope per metre), between the read rows linearly.
        var read = new (float d, float mid, float slope)[] { (0f, 0f, 0.1f), (1f, 0.083f, 0.153f), (2f, 0.30f, 0.155f), (3f, 0.08f, 0.21f), (4f, -0.2f, 0f), (5f, -0.475f, 0f) };
        if (d >= 5f) return exit - 0.475f + Boulder(d, s);
        int k = 0;
        while (k < read.Length - 2 && d > read[k + 1].d) k++;
        float t = Mathf.Clamp01((d - read[k].d) / (read[k + 1].d - read[k].d));
        return exit + Mathf.Lerp(read[k].mid, read[k + 1].mid, t) + s * Mathf.Lerp(read[k].slope, read[k + 1].slope, t) + Boulder(d, s);
    }

    /// <summary>The cave's mountain boulder where it reaches the ground right of the walk's right lane (<see cref="CaveBoulder"/>:
    /// its real top 123.3-123.6 at x 1028, z 3896-3897, about 4 m along and 1.6 m right): more than a metre right of the walk's
    /// middle (past the lanes the rows read the ground under), rising from 2 m along to 4 m. As the lip trace read it in game with
    /// the floor alone cut: "ground +0.52 m in a metre at (1027.2, 3894.9)", 3 m along and 1.8 m right.</summary>
    private static float Boulder(float d, float s) =>
        Mathf.Clamp(s - 1f, 0f, 1.5f) * (d <= 2f ? 0f : d <= 3f ? (d - 2f) * 0.2f : 0.2f + Mathf.Min(d - 3f, 1f) * 1.3f);

    /// <summary>The cave's mountain boulder round its mouth (rock1_mountain, its box as the game placed it at 1035.6,3903.9) with its
    /// real top over x 1024-1031, z 3891-3901 as read in game (NaN: none of it there): buried 1.5-5 m under the crest past the
    /// row's exit, standing at the ground only 3-4 m to the walk's right.</summary>
    private static LocationRock CaveBoulder()
    {
        const float N = float.NaN;
        float[] top =
        {
            N, N, N, N, N, N, N, N,
            N, N, N, N, N, N, 121.15f, 118.85f,
            N, N, N, N, 118.94f, 121.40f, 122.20f, 122.49f,
            N, N, N, 120.34f, 121.65f, 122.56f, 122.97f, 123.16f,
            N, N, N, 120.45f, 122.64f, 122.78f, 123.07f, 123.35f,
            N, N, N, 120.88f, 123.32f, 123.46f, 123.44f, 123.45f,
            N, N, 117.81f, 121.84f, 123.62f, 124.75f, 125.87f, 126.47f,
            N, N, 118.51f, 121.47f, 122.97f, 128.55f, 128.78f, 128.86f,
            N, N, 119.36f, 121.10f, 122.23f, 129.36f, 130.02f, 130.41f,
            N, N, 119.25f, 120.95f, 127.81f, 129.76f, 131.03f, 131.34f,
            N, N, N, 121.09f, 128.20f, 130.12f, 131.76f, 131.65f,
        };
        return new LocationRock(new Vector2(1035.645f, 3903.901f), 16.770f, 12.213f, 311.212f, 101.323f, 140.356f, "rock1_mountain",
            top, 1024, 3891, 8);
    }

    /// <summary>
    /// A Location's rock holds the ground only down to its own real top; a cut may take the
    /// dirt down to the rock's top, never into it. The cave's approach above (its top row's exit at 1023.8,122.715,3894.0,
    /// walking north-east; the landing 122.24) would otherwise be refused its lip cuts for "a cut on the location's kept ground at
    /// (1024.5, 3895.8)": the vertex (1025, 3896) a metre from a cell of the cave's mountain boulder whose top stands at 117.8, about
    /// 4.8 m under the crest. The crest over the buried boulder is cut and the top ends at that row on its floor; where the
    /// boulder stands at the ground (x 1028) no cut goes under its top.
    /// </summary>
    [Fact]
    public void TheCavesLipIsCutOverItsBuriedBoulderDownToTheBouldersTopNeverIntoIt()
    {
        var (landing, ground) = CaveSite();

        // The vertex the trace named: held only down to the boulder's top there, 117.8, under the crest; a cut to the landing's level is
        // not into it. Where the boulder stands at the ground, a cut is held at its top there; beside it (no cell of it under the
        // vertex), at the highest of its cells within a metre.
        Assert.Equal(117.81f, RoadLocationProtection.CutFloor(new Vector2(1025f, 3896f)), 2);
        Assert.False(RoadLocationProtection.KeepsGround(new Vector2(1025f, 3896f), CaveExit - 0.475f));
        Assert.True(RoadLocationProtection.KeepsGround(new Vector2(1025f, 3896f)));
        Assert.Equal(123.32f, RoadLocationProtection.CutFloor(new Vector2(1028f, 3896f)), 2);
        Assert.Equal(121.84f, RoadLocationProtection.CutFloor(new Vector2(1026f, 3896f)), 2);

        List<Vector3>? cuts = RoadStairRuns.LipCuts(CaveFrom, CaveDir, CaveExit, Width, landing, out _, out string? why);
        Assert.True(cuts != null, why);
        Func<float, float, float> after = RoadStairRuns.AfterCuts(cuts!, ground);
        Assert.True(StairEnds.Lands(CaveFrom, CaveDir, CaveExit, Width, after));
        // The crest over the buried boulder is cut; no vertex is cut under a top of the boulder within reach of it.
        Assert.True(after(1025f, 3896f) < ground(1025f, 3896f) - 0.05f, FormattableString.Invariant($"{after(1025f, 3896f):F2} of {ground(1025f, 3896f):F2}"));
        for (int x = 1022; x <= 1031; x++)
            for (int z = 3891; z <= 3901; z++)
            {
                float floor = RoadLocationProtection.CutFloor(new Vector2(x, z));
                if (after(x, z) < ground(x, z) - 1e-3f)
                    Assert.True(after(x, z) >= floor - 1e-3f, FormattableString.Invariant($"({x}, {z}) cut to {after(x, z):F2} under the boulder's top {floor:F2}"));
            }
    }

    /// <summary>
    /// The cave's approach of <see cref="TheCavesLipIsCutOverItsBuriedBoulderDownToTheBouldersTopNeverIntoIt"/> as generation then met
    /// it: the lip trace refused the floor alone ("ground +0.52 m in a metre at (1027.2, 3894.9)") and the floor with a blend piece
    /// ("+0.36 m in a metre at (1027.9, 3895.6)"), both on the walk's right edge line 1.75 m from its middle, where the cave's boulder
    /// reaches the ground; the walk's middle and left edge walked within the cap. So the top climbed the crest a row and laid two stairs
    /// back down across the landing. The way off past a lip floor is judged along the walker's way off, its middle, as the end owner
    /// judges the room beyond an end (StairEnds.RoomBeyond: the real way off); the rock beside it is the
    /// landing's. The top ends at the row on its floor alone (the smallest blend), the boulder not cut.
    /// </summary>
    [Fact]
    public void TheCavesTopEndsOnItsLipFloorWithTheBoulderRisingBesideItsWayOff()
    {
        var (landing, ground) = CaveSite();
        List<Vector3>? cuts = RoadStairRuns.LipCuts(CaveFrom, CaveDir, CaveExit, Width, landing, out _, out string? why);
        Assert.True(cuts != null, why);
        Func<float, float, float> after = RoadStairRuns.AfterCuts(cuts!, ground);
        // The floor alone: nothing cut past its far edge (cut points stand within the floor).
        Assert.All(cuts!, c => Assert.True(Vector2.Dot(new Vector2(c.x, c.z) - CaveFrom, CaveDir) <= StairLayout.PieceRun + 1e-3f,
            FormattableString.Invariant($"a cut at ({c.x:F1}, {c.z:F1})")));
        // Along the way off, the walk's middle, the ground walks within the road's cap a metre; on the right edge line it rises past
        // the cap where the boulder comes up (the edge the trace refused).
        Vector2 off = CaveFrom + CaveDir * StairLayout.PieceRun, right = new(CaveDir.y, -CaveDir.x);
        for (int m = 1; m <= 2; m++)
        {
            Vector2 a = off + CaveDir * (m - 1), b = off + CaveDir * m;
            Assert.True(Mathf.Abs(after(b.x, b.y) - after(a.x, a.y)) <= RoadRules.OfNetwork.GradeCap + 1e-3f, FormattableString.Invariant($"metre {m}"));
        }
        Vector2 edge = off + right * 1.75f, past = edge + CaveDir;
        float rise = after(past.x, past.y) - after(edge.x, edge.y);
        Assert.True(rise > RoadRules.OfNetwork.GradeCap, FormattableString.Invariant($"the boulder's edge rises {rise:F2} m"));
        // The top stops at that row: its floor laid there, nothing climbed over the crest.
        StairPlan plan = CaveFlight();
        var lipCuts = new List<Vector3>();
        Assert.True(RoadStairRuns.StopAtTheLip(plan, landing, Width, StairKit.Stone, lipCuts));
        Assert.Equal(CaveExit, plan.End.y, 3);
        Assert.Equal(CaveFrom.x, plan.End.x, 1);
        Assert.Equal(CaveFrom.y, plan.End.z, 1);
        Assert.Equal(8, StairsLeft(plan));
        Assert.NotEmpty(lipCuts);
    }

    /// <summary>
    /// A lip-worked top's finish judges on the ground after ALL of the plan's own cuts and fills (CutsOutsideFootprints + LipFills,
    /// floored under the plan's walks), not lip cuts alone: where the finish lays one more floor row past the lip cuts (FloorsOn)
    /// into ground lowered by an earlier cut in plan.Cuts, the finish refuses that top just as the stored-road audit does. Also
    /// pins AfterWork's parity with RoadTerrainModifier.RoadDelta (cuts lower mound fills, held under the plan's walks).
    /// </summary>
    [Fact]
    public void ALipWorkedTopFinishJudgesOnThePlansOwnCutsToo()
    {
        Func<float, float, float> natural = (x, z) => z < 8f ? z * 0.5f : z <= 10.5f ? 4.35f : 4.05f;
        PlacedLocationShape.LandingRegion landing = Landing(natural, 8, 4.05f);
        StairPlan plan = Flight();
        var lipCuts = new List<Vector3>();
        Assert.True(RoadStairRuns.StopAtTheLip(plan, landing, Width, StairKit.Stone, lipCuts));
        Assert.NotEmpty(lipCuts);
        // An existing cut of the plan past the lip cuts lowers the far edge of a second floor row (z = 12) past a step.
        plan.Cuts.Add(new Vector3(0f, 3.3f, 12f));
        plan.Cuts.Add(new Vector3(-1.5f, 3.3f, 12f));
        plan.Cuts.Add(new Vector3(1.5f, 3.3f, 12f));
        plan.Cuts.AddRange(lipCuts);
        plan.LipCuts = new List<Vector3>(lipCuts);

        // Refuse the single floor row (as when it falls short of LandingReach) so the finish tries FloorsOn (2 floor rows, exit z = 12).
        bool NeedsTwoRows(StairPlan p) => p.Landings >= 4;

        // Without the plan's own cuts, lipCuts alone hides the drop at z = 12 and accepts FloorsOn.
        StairPlan lipOnly = plan.Copy(deepPieces: true);
        Func<float, float, float> lipGround = RoadStairRuns.AfterWork(lipCuts, null, natural);
        var (lipFinish, _) = RoadStairRuns.FinishApproachTop(lipOnly, lipGround, NeedsTwoRows, refuseBare: true, TestRecord.Current);
        Assert.Equal(StairLayout.TopFinish.TopFloor, lipFinish);

        // With all of plan.Cuts + walks (as Approach judges it), the finish sees the cut at z = 12 and refuses FloorsOn.
        StairPlan withAllCuts = plan.Copy(deepPieces: true);
        Func<float, float, float> fullGround = RoadStairRuns.AfterWork(RoadStairRuns.CutsOutsideFootprints(withAllCuts), withAllCuts.LipFills, natural, RoadEndRing.WalksOf(withAllCuts));
        var (fullFinish, fullBare) = RoadStairRuns.FinishApproachTop(withAllCuts, fullGround, NeedsTwoRows, refuseBare: true, TestRecord.Current, unworked: natural);
        Assert.Equal(StairLayout.TopFinish.None, fullFinish);
        Assert.True(fullBare);

        // AfterWork parity with RoadTerrainModifier.RoadDelta: a cut below a mound fill lowers it, and a plan's walk floors the cut.
        var fill = new List<Vector3> { new(2f, 3.8f, 10f) };
        var deepCut = new List<Vector3> { new(2f, 3.4f, 10f) };
        Func<float, float, float> cutOverFill = RoadStairRuns.AfterWork(deepCut, fill, (_, _) => 3.5f);
        Assert.Equal(3.4f, cutOverFill(2f, 10f), 3);

        // Floor row at z = 8..10, y = 4.0 holds a cut under it at 4.0 - CutBelowSurface (3.8).
        StairPlan floored = Flight();
        floored.Pieces.RemoveRange(8, 2);
        floored.Pieces.Add(new StairPiece { Kind = StairPieceKind.Landing, Prefab = "stone_floor_2x2", Position = new Vector3(-1f, 4f - StairKit.Stone.FloorTop, 9f), YawDegrees = 0f });
        floored.Pieces.Add(new StairPiece { Kind = StairPieceKind.Landing, Prefab = "stone_floor_2x2", Position = new Vector3(1f, 4f - StairKit.Stone.FloorTop, 9f), YawDegrees = 0f });
        var underFloorCut = new List<Vector3> { new(0f, 3.2f, 9f) };
        Func<float, float, float> held = RoadStairRuns.AfterWork(underFloorCut, null, (_, _) => 4.2f, RoadEndRing.WalksOf(floored));
        Assert.Equal(4f - StairLayout.CutBelowSurface, held(0f, 9f), 3);
    }

    /// <summary>
    /// A stair top sitting on the landing's levelled ground at 11.5 m from its aim (between LandingReach 10 m and
    /// StairTopLandingReach 12 m) lands flat on its lip-cut floor instead of falling through to a crest, while a top past
    /// StairTopLandingReach (12.5 m) is still refused.
    /// </summary>
    [Theory]
    [InlineData(11.5f, true)]
    [InlineData(12.5f, false)]
    public void AStairTopOnLevelledGroundWithinStairTopLandingReachLandsFlatInsteadOfCresting(float aimOffsetFromFloorExit, bool landsFlat)
    {
        const float level = 4.45f;
        Func<float, float, float> natural = Ground(0f, 8, level);
        // Landing region reaches from z = 8 past the aim (up to z = 26) so the floor exit at z = 10 sits on the levelled ground.
        var cells = new HashSet<(int, int)>();
        var lip = new List<(Vector2, Vector2)>();
        for (int x = -8; x <= 8; x++)
            for (int z = 8; z <= 26; z++)
            {
                cells.Add((x, z));
                if (z == 8) lip.Add((new Vector2(x, z), new Vector2(0f, -1f)));
            }
        var shape = PlacedLocationShape.Of(new Vector2(0f, 22f), 180f, new LevelOp(0f, 0f, 0f, 6f, false), 0f, null, natural, root: level);
        var naturalLanding = new PlacedLocationShape.LandingRegion(new List<(Vector2, float)> { (new Vector2(0f, 22f), level) }, cells, lip, natural);

        StairPlan plan = Flight();
        var lipCuts = new List<Vector3>();
        Assert.True(RoadStairRuns.StopAtTheLip(plan, naturalLanding, Width, StairKit.Stone, lipCuts));
        Assert.NotEmpty(lipCuts);
        plan.Cuts.AddRange(lipCuts);
        plan.LipCuts = new List<Vector3>(lipCuts);

        Func<float, float, float> worked = RoadStairRuns.AfterWork(RoadStairRuns.CutsOutsideFootprints(plan), plan.LipFills, natural, RoadEndRing.WalksOf(plan));
        var workedLanding = naturalLanding.Over(worked);
        // Floor off row 3 (exit at z = 8) has its far exit edge at z = 10; place aim at 10 + aimOffsetFromFloorExit.
        Vector2 aim = new Vector2(0f, 10f + aimOffsetFromFloorExit);

        bool Fits(StairPlan p)
        {
            var walk = RoadStairRuns.RaisedLandingWalk(p, workedLanding);
            return walk.clear && shape.TopArrives(RoadStairRuns.TopOf(p), RoadStairRuns.TopHeightOf(p), p.End.y, aim, workedLanding, walk.arrival, heldFacingIn: true, out _);
        }

        var (finish, bare) = RoadStairRuns.FinishApproachTop(plan, worked, Fits, refuseBare: true, TestRecord.Current, unworked: natural);
        if (landsFlat)
        {
            Assert.Equal(StairLayout.TopFinish.TopFloor, finish);
            Assert.False(bare);
            Assert.Equal(8, StairsLeft(plan));
        }
        else
        {
            Assert.Equal(StairLayout.TopFinish.None, finish);
            Assert.True(bare);
        }
    }

    private const float CaveExit = 122.715f;
    private static readonly Vector2 CaveFrom = new(1023.81f, 3894.05f), CaveDir = new Vector2(1f, 1f).normalized;

    /// <summary>The cave's approach in game as <see cref="Flight"/>: four rows climbing north-east to the read row's exit at
    /// <see cref="CaveFrom"/>, <see cref="CaveExit"/>, a fifth row climbing on over the crest (yaw 225, as laid).</summary>
    private static StairPlan CaveFlight()
    {
        Vector2 right = new(CaveDir.y, -CaveDir.x);
        var plan = new StairPlan { Kit = "stone", Reached = true, StartHeading = 45f, EndHeading = 45f };
        for (int r = 0; r < 5; r++)
            foreach (float s in new[] { -1f, 1f })
            {
                Vector2 at = CaveFrom + CaveDir * (2f * r + 1f - 8f) + right * s;
                plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(at.x, CaveExit - 4f + r, at.y), YawDegrees = 225f });
            }
        Vector2 end = CaveFrom + CaveDir * 2f;
        plan.End = new Vector3(end.x, CaveExit + 1f, end.y);
        plan.Stairs = 10;
        return plan;
    }

    /// <summary>The cave's site as read in game: the ground past the row's exit (<see cref="CavePast"/>), the landing's level
    /// ground from half a metre behind the exit on (the exit 0.81 m in, as the lip trace read it), the cave placed first with its
    /// footprint and its mountain boulder (<see cref="CaveBoulder"/>) kept.</summary>
    private static (PlacedLocationShape.LandingRegion landing, Func<float, float, float> ground) CaveSite()
    {
        const float exit = CaveExit, landingLevel = exit - 0.475f;
        Vector2 from = CaveFrom, dir = CaveDir, right = new(dir.y, -dir.x), centre = new(1024f, 3904f);
        (float d, float s) Local(float x, float z) { Vector2 o = new Vector2(x, z) - from; return (Vector2.Dot(o, dir), Vector2.Dot(o, right)); }
        Func<float, float, float> ground = (x, z) => Local(x, z) is var (d, s) && d < 0f ? exit + d * 0.5f - 0.1f : CavePast(Local(x, z).d, Local(x, z).s, exit);
        // The landing's level ground from half a metre behind the exit on (the exit 0.81 m in, as the lip trace read it), its lip facing back.
        var cells = new HashSet<(int, int)>();
        var lip = new List<(Vector2, Vector2)>();
        for (int x = 1010; x <= 1040; x++)
            for (int z = 3880; z <= 3915; z++)
                if (Local(x, z) is var (d, s) && d >= -0.5f && d <= 16f && Mathf.Abs(s) <= 8f) cells.Add((x, z));
        foreach (var (x, z) in cells)
            if (!cells.Contains((x - 1, z)) || !cells.Contains((x, z - 1))) lip.Add((new Vector2(x, z), -dir));
        var landing = new PlacedLocationShape.LandingRegion(new List<(Vector2, float)> { (from + dir * 8f, landingLevel) }, cells, lip, ground);
        // The cave placed first, its footprint round it, the boulder one it keeps.
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(centre, 20f) });
        LocationRock boulder = CaveBoulder();
        PlacedLocationShape shape = PlacedLocationShape.Of(centre, 225f, PlacedLocationShape.DoorFlat, 15f, new[] { boulder }, ground, false, 123.717f,
            "MountainCave02", bodyKnown: true);
        Assert.True(shape.Body.Contains(boulder) || shape.Rocks.Contains(boulder));
        PlacedLocations.Ready(new PlacedLocation { Record = new PlacedLocationRecord { Centre = centre, Prefab = "MountainCave02" }, Ground = ground, Shape = shape });
        return (landing, ground);
    }
}
