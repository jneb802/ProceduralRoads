using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// What holds a staircase up (StairSupport, one owner), against hand-built prototypes of 2x2 pieces laid as 4 m rows: a wall in
/// running bond under the downhill half up to 4.5 m, an arch off the slope above that, corbels out to about 6 m, refused
/// past it, and black marble's stepped cornices down to the ground. The search prices a piece by the same choice the kit
/// lays at first build.
/// </summary>
public class StairSupportTests
{
    private static readonly StairKit Stone = StairKit.Stone, Marble = StairKit.BlackMarble;

    /// <summary>A 4 m row of stairs (two 2 m lanes, x -2..2) climbing +z (heading 0) from (0, 0) with its underside at <paramref name="base_"/>.</summary>
    private static StairSupport.Walk Stair(float base_, float z = 0f) => new(new Vector2(0f, z), 0f, 2f, 4f, base_, true, 0f);

    /// <summary>A row of two stairs, a 4 m staircase's two 2 m lanes (x -1 and +1), climbing +z with their feet at <paramref name="y"/>, their middles at <paramref name="z"/>.</summary>
    private static List<StructurePiece> Row(StairKit kit, float y, float z = 1f) => new()
    {
        new() { Kind = StructurePieceKind.StairStep, Prefab = kit.Stair, Position = new Vector3(-1f, y, z), YawDegrees = 180f },
        new() { Kind = StructurePieceKind.StairStep, Prefab = kit.Stair, Position = new Vector3(1f, y, z), YawDegrees = 180f },
    };

    /// <summary>Ground rising to the west (-x, the left of a stair climbing +z): flat at <paramref name="low"/> east of
    /// <paramref name="wallAt"/>, a face rising <paramref name="grade"/> a metre westward from it.</summary>
    private static Func<float, float, float> Wall(float low, float wallAt, float grade) =>
        (x, z) => x > wallAt ? low : low + grade * (wallAt - x);

    /// <summary>Flat at 10 east of <paramref name="cliffAt"/>, a cliff to 100 west of it.</summary>
    private static Func<float, float, float> Cliff(float cliffAt) => (x, z) => x > cliffAt ? 10f : 100f;

    [Fact]
    public void APieceOnTheGroundNeedsNothing()
    {
        // Sunk to its top: nothing laid, nothing to price.
        StairSupport.Choice sunk = StairSupport.Choose(Stone, Stair(10f), (x, z) => 11f);
        Assert.Equal(StairSupport.Style.Ground, sunk.Style);
        Assert.Equal(0f, sunk.Price);
        // Its underside in the ground, its upper steps out of it: still nothing laid, but priced as every piece up to the wall
        // height is, by the mean air under its walking surface (as columns were): over its 9 samples only the 3 at 1.5 m
        // along stand out, by 0.25 m.
        StairSupport.Choice c = StairSupport.Choose(Stone, Stair(10f), (x, z) => 10.5f);
        Assert.Equal(StairSupport.Style.Ground, c.Style);
        Assert.Equal(StairSupport.WallPrice * 3f * 0.25f / 9f, c.Price, 4);
    }

    /// <summary>The search chooses for every piece it tries: one whose edges are both in the ground is priced by the air
    /// under its walking surface alone, without reading the slope out to the corbels' reach or the face's grade.</summary>
    [Fact]
    public void APieceWithBothEdgesInTheGroundReadsOnlyItsOwnGround()
    {
        int reads = 0;
        StairSupport.Choice c = StairSupport.Choose(Stone, Stair(10f), (x, z) => { reads++; return 10.5f; });
        Assert.Equal(StairSupport.Style.Ground, c.Style);
        Assert.Equal(StairSupport.WallPrice * 3f * 0.25f / 9f, c.Price, 4);
        // Its two edges and the three samples across its walking surface, at each of three rows.
        Assert.Equal(15, reads);
    }

    [Theory]
    [InlineData(4f, StairSupport.Style.Wall)]
    [InlineData(4.5f, StairSupport.Style.Wall)]
    [InlineData(5f, StairSupport.Style.Arch)]
    public void StoneIsWalledUpToFourAndAHalfMetresOverItsDownhillEdge(float height, StairSupport.Style style)
    {
        // The slope rises west: wall side left (-1), the downhill (east) edge `height` over the ground; the west edge is in
        // the slope, so an arch there is sunk.
        StairSupport.Choice c = StairSupport.Choose(Stone, Stair(10f), Wall(10f - height, 0f, 10f));
        Assert.Equal(style, c.Style);
        Assert.Equal(-1, c.Side);
        Assert.False(c.Refused);
    }

    [Fact]
    public void AStairTooHighForAWallIsHeldByAnArchOrCorbelsOutToTheirLastCourseThenRefused()
    {
        // 20 m of air under the east edge of a 4 m row; the cliff further and further west. The row is held by its east (downhill)
        // lane, the west lane standing in the slope: the arch's tall end is 1 m out from that lane's centre line (x = 1), each
        // corbel course's 2 m further, at x = 0, -2, -4 and -6 (StairSupport.StoneCourses, four courses).
        StairSupport.Choice arch = StairSupport.Choose(Stone, Stair(30f), Cliff(0.1f));
        Assert.Equal(StairSupport.Style.Arch, arch.Style);
        Assert.Equal(-1, arch.Side);
        Assert.Equal(1, arch.Courses);
        StairSupport.Choice corbel = StairSupport.Choose(Stone, Stair(30f), Cliff(-1.9f));
        Assert.Equal(2, corbel.Courses);
        Assert.True(corbel.Price > arch.Price);
        StairSupport.Choice far = StairSupport.Choose(Stone, Stair(30f), Cliff(-3.9f));
        Assert.Equal(3, far.Courses);
        Assert.False(far.Refused);
        StairSupport.Choice last = StairSupport.Choose(Stone, Stair(30f), Cliff(-5.9f));
        Assert.Equal(StairSupport.StoneCourses, last.Courses);
        Assert.False(last.Refused);
        StairSupport.Choice refused = StairSupport.Choose(Stone, Stair(30f), Cliff(-7.9f));
        Assert.True(refused.Refused);
    }

    [Fact]
    public void ABlockAndAnArchAreLaidUnderBothHalvesOfTheStairWithTheirTallEndsInTheSlope()
    {
        // A 4 m row, its west lane (x -2..0) in the slope, its east lane's west edge (x 0) on the cliff's foot: the east lane
        // is held, the west needs nothing.
        var stairs = new List<StructurePiece>
        {
            new() { Kind = StructurePieceKind.StairStep, Prefab = Stone.Stair, Position = new Vector3(-1f, 30f, 1f), YawDegrees = 180f },
            new() { Kind = StructurePieceKind.StairStep, Prefab = Stone.Stair, Position = new Vector3(1f, 30f, 1f), YawDegrees = 180f },
        };
        Func<float, float, float> ground = Cliff(0.1f);
        List<StructurePiece> laid = StairSupport.Lay(Stone, stairs, ground, (x, z) => ground(x, z), width: 4f);
        // The hand-built stone prototype: a 2x1 block 0.5 m under the lane and an arch under it; under both
        // halves (z 0..1 and 1..2 of a stair climbing +z from z 0), so the whole 2 x 2 lane is held. The stair's
        // underside is flat (its bottom snap points are at its foot's height at both ends), so both blocks meet it.
        var blocks = laid.Where(p => p.Prefab == "stone_wall_2x1").OrderBy(p => p.Position.z).ToList();
        var arches = laid.Where(p => p.Prefab == "stone_arch").OrderBy(p => p.Position.z).ToList();
        Assert.Equal(new[] { new Vector3(1f, 29.5f, 0.5f), new Vector3(1f, 29.5f, 1.5f) }, blocks.Select(p => p.Position));
        Assert.Equal(new[] { new Vector3(1f, 28.5f, 0.5f), new Vector3(1f, 28.5f, 1.5f) }, arches.Select(p => p.Position));
        Assert.Equal(4, laid.Count);
        // Their tall ends (local +x) toward the slope (-x).
        Assert.All(arches, arch => Assert.True(StairLayout.Right(arch.YawDegrees).x < -0.99f, $"arch yaw {arch.YawDegrees}"));
    }

    [Fact]
    public void AStairWhoseUpperHalfNothingWithinReachHoldsIsRefused()
    {
        // The slope a metre off beside the stair's lower half (z 0..1), past the corbels' reach (their last course 7 m out)
        // beside its upper half: the search prices both halves as the kit lays them, so it refuses the stair.
        Func<float, float, float> near = Cliff(0.1f), far = Cliff(-7.9f);
        Func<float, float, float> ground = (x, z) => z < 1f ? near(x, z) : far(x, z);
        Assert.False(StairSupport.Choose(Stone, Stair(30f), near).Refused);
        Assert.True(StairSupport.Choose(Stone, Stair(30f), ground).Refused);
        // The upper half's own reach sets the courses: corbels out beside it, the arch alone beside the lower half.
        Func<float, float, float> corbel = Cliff(-1.9f);
        StairSupport.Choice c = StairSupport.Choose(Stone, Stair(30f), (x, z) => z < 1f ? near(x, z) : corbel(x, z));
        Assert.Equal(2, c.Courses);
    }

    /// <summary>Rolling ground with 15 m ledges standing sheer out of it.</summary>
    private static float Ledged(float x, float z)
    {
        static float N(float a, float b) => 0.5f + 0.25f * (Mathf.Sin(a * 1.3f + Mathf.Cos(b * 0.7f)) + Mathf.Sin(b * 1.1f + Mathf.Cos(a * 0.9f)));
        return 40f * N(x * 0.03f + 14.2f, z * 0.03f + 2f) + 25f * N(x * 0.11f + 2f, z * 0.09f) + (N(x * 0.2f + 2f, z * 0.2f) > 0.6f ? 15f : 0f);
    }

    [Fact]
    public void TheSearchLaysNoPieceTheKitCannotHoldUp()
    {
        // Every walked piece of the layout, a turn's wedge fillers and a switchback's floors among them, is one the kit holds
        // up (Lay never meets a refused choice), not only the search's own candidate pieces: over these
        // ledges no wedge filler or floor stands out over a drop nothing within reach holds. Climbed from (-10, 7): from
        // (13, 7) to (43, 32) the layout walked 12 rows level along a terrace, longer than a rest (StairLayout.PastARest).
        // A 4 m staircase climbs these ledges turning with no switchback.
        Func<float, float, float> ground = Ledged;
        StairPlan plan = StairLayout.Build(new Vector2(-10f, 7f), new Vector2(13f, 25f), ground, kit: Stone);
        Assert.True(plan.Reached, plan.Reason);
        Assert.True(plan.Pieces.Any(p => p.Kind == StairPieceKind.Filler), $"no turn's fillers; {plan.Switchbacks} switchback(s)");
        StairRun run = StairRun.FromPlan(new Vector2(-10f, 7f), new Vector2(13f, 25f), StairWidth.TwoStairsMetres, plan, Stone);
        var hanging = run.Pieces.Where(p => StairSupport.WalkOf(p, Stone) is StairSupport.Walk w && StairSupport.Choose(Stone, w, ground).Refused).ToList();
        Assert.True(hanging.Count == 0, "nothing holds " + string.Join(", ", hanging.Select(p => $"{p.Prefab} at {p.Position}")));
    }

    [Theory]
    [InlineData("stone")]
    [InlineData("blackmarble")]
    public void APieceNothingWithinReachHoldsIsLeftUnheldNotHungWithSupports(string kitName)
    {
        // The search never lays such a piece; an older build's saved layout may hold one. Nothing is laid under it: not an
        // arch's first course hanging in the air, nor black marble's every cornice course down to the support ceiling.
        StairKit kit = StairKit.Named(kitName)!;
        Func<float, float, float> ground = (x, z) => 10f;
        var row = new List<StructurePiece>
        {
            new() { Kind = StructurePieceKind.StairStep, Prefab = kit.Stair, Position = new Vector3(-1f, 40f, 1f), YawDegrees = 180f },
            new() { Kind = StructurePieceKind.StairStep, Prefab = kit.Stair, Position = new Vector3(1f, 40f, 1f), YawDegrees = 180f },
        };
        Assert.True(StairSupport.Choose(kit, StairLanes.Joined(row.Select(p => StairSupport.WalkOf(p, kit)!.Value).ToList(), new List<int> { 0, 1 }), ground).Refused);
        int before = StairSupport.Unheld;
        List<StructurePiece> laid = StairSupport.Lay(kit, row, ground, (x, z) => 10f, width: 4f);
        Assert.Empty(laid);
        Assert.True(StairSupport.Unheld > before);
    }

    [Fact]
    public void TheSearchsChoiceOfWhatHoldsAPieceAllocatesNothing()
    {
        // The search chooses for every piece it tries and every filler of every turn (StairLayout.Route.WedgeHeld), on the
        // island workers: an enumerator or a closure a call was garbage on each. A stair 10 m
        // over the ground beside a cliff: stone arches it, black marble corbels it, each reading its rows.
        Func<float, float, float> cliff = Cliff(-1.2f);
        Assert.Equal(StairSupport.Style.Arch, StairSupport.Choose(Stone, Stair(20f), cliff).Style);
        Assert.Equal(StairSupport.Style.Cornice, StairSupport.Choose(Marble, Stair(20f), cliff).Style);
        // A turn's fillers are worked out once and handed back as they are, moved to each pivot by the reader.
        FillerPiece[] around = StairFiller.Around(0f, 2, StairWidth.TwoStairsMetres, false, Stone.Fillers);
        Assert.Same(around, StairFiller.Around(0f, 2, StairWidth.TwoStairsMetres, false, Stone.Fillers));
        Assert.Equal(StairFiller.Choose(new Vector2(3f, 4f), 0f, 2, StairWidth.TwoStairsMetres, false, Stone.Fillers), around.Select(f => StairFiller.At(f, new Vector2(3f, 4f))));
#if NET
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            StairSupport.Choose(Stone, Stair(20f), cliff);
            StairSupport.Choose(Marble, Stair(20f), cliff);
            StairSupport.Choose(Marble, new StairSupport.Walk(new Vector2(0f, 0f), 0f, 2f, 4f, 20f, false, Marble.FloorThickness), cliff);
            foreach (FillerPiece f in StairFiller.Around(0f, 2, StairWidth.TwoStairsMetres, false, Stone.Fillers)) StairFiller.At(f, new Vector2(i, 0f));
        }
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
#endif
    }

    /// <summary>A walk's surface is one formula (Walk.Surface by a kit, Walk.Walking by the piece's own thickness): a floor's
    /// stands a thickness over its underside, a stair's rises its metre over its run whatever the thickness, and a floor
    /// asked by another kit's thickness reads that kit's (a rail laid in a kit judges by it).</summary>
    [Fact]
    public void AWalksSurfaceIsOneFormulaByTheThicknessAsked()
    {
        var floor = new StairSupport.Walk(new Vector2(0f, 0f), 0f, 2f, 4f, 10f, false, Stone.FloorThickness);
        var stair = new StairSupport.Walk(new Vector2(0f, 0f), 0f, 2f, 4f, 10f, true, 0f);
        Assert.Equal(10f + Stone.FloorThickness, floor.Walking(1f));
        Assert.Equal(floor.Walking(1f), floor.Surface(1f, Stone));
        Assert.Equal(10f + Marble.FloorThickness, floor.Surface(1f, Marble));
        Assert.Equal(10.5f, stair.Walking(1f));
        Assert.Equal(stair.Walking(1f), stair.Surface(1f, Marble));
    }

    [Fact]
    public void AValleysSharedFloorIsLaidOnlyWhereSomethingHoldsItUp()
    {
        // The shared floor two staircases start from at a valley's bottom (RoadStairRuns): on the ground, laid; 30 m over a
        // drop with nothing within reach, not laid, as no finish lays a row the kit cannot hold up.
        Func<float, float, float> flat = (x, z) => 10f;
        var onGround = new StairPlan { Kit = Stone.Name };
        Assert.True(StairLayout.AddFloorRow(onGround, new Vector2(0f, 0f), 0f, 10.5f, flat, 4f));
        Assert.NotEmpty(onGround.Pieces);
        var overDrop = new StairPlan { Kit = Stone.Name };
        Assert.False(StairLayout.AddFloorRow(overDrop, new Vector2(0f, 0f), 0f, 40f, flat, 4f));
        Assert.Empty(overDrop.Pieces);
        Assert.Equal(0, overDrop.Landings);
    }

    [Fact]
    public void WhatTheKitCannotHoldUpIsSaidWhereItIsAndCountedUntilTheNextGeneration()
    {
        // A 4 m row 30 m over the ground, nothing within reach: each lane left unheld, said at the middle of its underside.
        var shortfall = new StairSupport.Shortfall();
        StairSupport.Lay(Stone, Row(Stone, 40f), (x, z) => 10f, (x, z) => 10f, shortfall, width: 4f);
        Assert.Equal(new[] { new Vector3(-1f, 40f, 1f), new Vector3(1f, 40f, 1f) }, shortfall.Unheld.OrderBy(p => p.x));
        // A row 4 m over the ground beside a face, walled, over a cut 34 m deep: its wall stops at the most courses, said at
        // each short cell's lowest course.
        StairSupport.Lay(Stone, Row(Stone, 14f), (x, z) => x < -2.2f ? 50f : 10f, (x, z) => -20f, shortfall, width: 4f);
        Assert.NotEmpty(shortfall.ShortWalls);
        Assert.All(shortfall.ShortWalls, p => Assert.Equal(14f - StairSupport.MostCourses, p.y, 3));
        Assert.True(StairSupport.Unheld > 0 && StairSupport.ShortWalls > 0);
        // Counted for the generation, as the search's refusals are: a new one starts from none.
        RoadStairRuns.ResetCache();
        Assert.Equal(0, StairSupport.Unheld);
        Assert.Equal(0, StairSupport.ShortWalls);
    }

    private sealed class LevelGround : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => 10f;
    }

    [Fact]
    public void AStaircasesKitSaysOnceWhatItCouldNotHoldUp()
    {
        // As a staircase is dressed each time the plans are made (StairStructures.Dresser): said the first time, with the
        // piece's place, the kit and the staircase's ends.
        var world = new LevelGround();
        using var scope = new Valheim.Testing.Doubles.ValheimWorldScope();
        scope.WithWorld(world);
        var run = new StairRun { From = new Vector2(0f, -4f), To = new Vector2(0f, 2f), Width = StairWidth.TwoStairsMetres, Kit = Stone };
        run.Pieces.AddRange(Row(Stone, 40f));
        var log = new List<string>();
        BepInEx.Logging.ManualLogSource.Captured = log;
        try
        {
            StairStructures.Dresser(run, world);
            StairStructures.Dresser(run, world);
        }
        finally { BepInEx.Logging.ManualLogSource.Captured = null; }
        string said = Assert.Single(log, w => w.StartsWith("[STAIRS] staircase"));
        Assert.Contains("stone (0.0, -4.0) -> (0.0, 2.0)", said);
        Assert.Contains("2 walking piece(s) with nothing within reach to hold them up, left unheld at (-1.0, 40.0, 1.0)", said);
    }

    [Fact]
    public void ShortfallLogLevelSplitsStructuralWarningsFromDebugDiagnostics()
    {
        var fellOnly = new StairSupport.Shortfall();
        fellOnly.Fell.Add(new Vector3(1f, 2f, 3f));
        Assert.False(StairStructures.IsStructuralWarning(fellOnly));

        var shortWallOnly = new StairSupport.Shortfall();
        shortWallOnly.ShortWalls.Add(new Vector3(1f, 2f, 3f));
        Assert.False(StairStructures.IsStructuralWarning(shortWallOnly));

        var weakOnly = new StairSupport.Shortfall();
        weakOnly.Weak.Add(new Vector3(1f, 2f, 3f));
        Assert.False(StairStructures.IsStructuralWarning(weakOnly));

        var unheld = new StairSupport.Shortfall();
        unheld.Unheld.Add(new Vector3(1f, 2f, 3f));
        Assert.True(StairStructures.IsStructuralWarning(unheld));

        var falling = new StairSupport.Shortfall();
        falling.Falling.Add(new Vector3(1f, 2f, 3f));
        Assert.True(StairStructures.IsStructuralWarning(falling));

        var inItsWalk = new StairSupport.Shortfall();
        inItsWalk.InItsWalk.Add(new Vector3(1f, 2f, 3f));
        Assert.True(StairStructures.IsStructuralWarning(inItsWalk));
    }

    [Fact]
    public void AStraightRunIsWalledUnderItsDownhillHalfInRunningBond()
    {
        // Four rows climbing +z, a metre a row, over flat ground at 0 with a face rising west: walls 1-4 m tall under each lane.
        List<StructurePiece> stairs = FourRows();
        Func<float, float, float> ground = (x, z) => x < -2.2f ? 50f : 0.3f;
        List<StructurePiece> laid = StairSupport.Lay(Stone, stairs, ground, (x, z) => ground(x, z), width: 4f);
        Assert.NotEmpty(laid);
        // Each lane walled under its downhill (east) half: x -1..0 and 1..2, centred -0.5 and 1.5.
        Assert.All(laid, p => Assert.True(Mathf.Abs(p.Position.x + 0.5f) < 1e-3f || Mathf.Abs(p.Position.x - 1.5f) < 1e-3f, $"{p.Prefab} at {p.Position}"));
        Assert.All(laid, p => Assert.StartsWith("stone_wall_", p.Prefab));
        foreach (float lane in new[] { -0.5f, 1.5f })
        {
            List<StructurePiece> wall = laid.Where(p => Mathf.Abs(p.Position.x - lane) < 1e-3f).ToList();
            // Every metre along is walled from its stair's underside down into the ground, and no course is wholly under it.
            for (int cell = 0; cell < 8; cell++)
            {
                float top = 1f + cell / 2;
                var column = wall.Where(p => Covers(p, cell + 0.5f)).ToList();
                Assert.Equal(top - 0.5f, column.Max(p => p.Position.y), 3);
                Assert.True(column.Min(p => p.Position.y) - 0.5f <= 0.3f - StairSupport.Bury + 1e-3f, $"lane {lane} cell {cell} ends at {column.Min(p => p.Position.y) - 0.5f}");
                Assert.True(column.Min(p => p.Position.y) + 0.5f > 0.3f);
            }
            // Courses alternate where their stretchers' joints fall (running bond): no joint lines up with the one below.
            foreach (var course in wall.GroupBy(p => Mathf.RoundToInt(p.Position.y * 2f)))
            {
                var below = wall.Where(p => Mathf.RoundToInt(p.Position.y * 2f) == course.Key - 2).ToList();
                foreach (float joint in Joints(course))
                    Assert.DoesNotContain(joint, Joints(below).Where(j => j > 0.01f && j < 7.99f));
            }
        }
    }

    /// <summary>Four rows of two stairs (a 4 m staircase's lanes, x -1 and +1) climbing +z a metre a row from z 0, their underside 1-4 m, at x -2..2.</summary>
    private static List<StructurePiece> FourRows()
    {
        var stairs = new List<StructurePiece>();
        for (int i = 0; i < 4; i++)
            stairs.AddRange(Row(Stone, 1f + i, 1f + 2f * i));
        return stairs;
    }

    [Fact]
    public void AWallIsLeftOutWhereTheFinishedGroundUnderItIsNotKnown()
    {
        // The finished ground is not known at the terrain's vertices along z 3 (inside a location's footprint whose levelling
        // is not known, as RoadTerrainModifier.FinishedGround answers there), so under z 2..4: those metres are left
        // unwalled, not walled 8 m down through whatever the location leaves; the rest walled as ever.
        Func<float, float, float> ground = (x, z) => x < -2.2f ? 50f : 0.3f;
        List<StructurePiece> laid = StairSupport.Lay(Stone, FourRows(), ground, (x, z) => z == 3 ? float.NaN : ground(x, z), width: 4f);
        for (int cell = 0; cell < 8; cell++)
        {
            var column = laid.Where(p => Covers(p, cell + 0.5f)).ToList();
            if (cell is 2 or 3) Assert.Empty(column);
            else
            {
                Assert.NotEmpty(column);
                Assert.True(column.Min(p => p.Position.y) - 0.5f <= 0.3f - StairSupport.Bury + 1e-3f, $"cell {cell} ends at {column.Min(p => p.Position.y) - 0.5f}");
            }
        }
    }

    [Fact]
    public void AWallReachesTheFinishedGroundBelowARoadsCut()
    {
        // 3.7 m of air over the natural ground under the row's downhill edge, each lane walled; a road's cut beside it lowers the
        // finished ground 5 m (earthwork cuts up to 8 m): the walls stand down to that, 9 courses under the underside.
        Func<float, float, float> natural = (x, z) => x < -2.2f ? 50f : 10f - 3.7f;
        Func<float, float, float> finished = (x, z) => natural(x, z) - (x > -2.2f ? 5f : 0f);
        List<StructurePiece> row = Row(Stone, 10f);
        Assert.Equal(StairSupport.Style.Wall, StairSupport.Choose(Stone, Stair(10f), natural).Style);
        List<StructurePiece> laid = StairSupport.Lay(Stone, row, natural, (x, z) => finished(x, z), width: 4f);
        foreach (float lane in new[] { -0.5f, 1.5f })
            for (int cell = 0; cell < 2; cell++)
            {
                var column = laid.Where(p => Mathf.Abs(p.Position.x - lane) < 1e-3f && Covers(p, cell + 0.5f)).ToList();
                Assert.Equal(9.5f, column.Max(p => p.Position.y), 3);
                float bottom = column.Min(p => p.Position.y) - 0.5f;
                Assert.True(bottom <= 1.3f - StairSupport.Bury + 1e-3f, $"lane {lane} cell {cell} ends at {bottom}, the finished ground at 1.3");
                Assert.True(bottom + 1f > 1.3f, $"lane {lane} cell {cell} has a course wholly under the ground");
            }
    }

    /// <summary>
    /// The style a row is held by is chosen on the ground its layout was searched on (the cliff at its downhill lane's edge: an
    /// arch), but what is laid reaches the finished ground: a road's cut takes the cliff 2 m back, and the arch is carried
    /// out on a corbel course to it, both halves, where on the planning ground it stopped with its tall end over the cut.
    /// </summary>
    [Fact]
    public void AnArchIsCarriedOutToTheFinishedGroundPastARoadsCut()
    {
        Func<float, float, float> natural = Cliff(0.1f), finished = Cliff(-1.9f);
        var run = new StairRun { Width = StairWidth.TwoStairsMetres };
        run.Pieces.AddRange(Row(Stone, 30f));
        Assert.Equal(1, StairSupport.Choose(Stone, Stair(30f), natural).Courses);
        List<StructurePiece> laid = Stone.Dress(run, natural, (x, z) => finished(x, z), false);
        var arches = laid.Where(p => p.Prefab == "stone_arch").ToList();
        Assert.Equal(4, arches.Count);
        Assert.Equal(2, arches.Count(p => Mathf.Abs(p.Position.y - 27.5f) < 1e-3f));
        foreach (ViaductSupport.Held h in StairSupport.Holding(laid, (x, z) => finished(x, z)))
            if (h.Piece.Kind == StructurePieceKind.StairSupport) Assert.True(h.Support >= h.Min, $"{h.Piece.Prefab} at {h.Piece.Position} falls");
    }

    private static bool Covers(StructurePiece p, float z)
    {
        float half = p.Prefab == "stone_wall_2x1" ? 1f : 0.5f;
        return z > p.Position.z - half && z < p.Position.z + half;
    }

    private static IEnumerable<float> Joints(IEnumerable<StructurePiece> course) =>
        course.Where(p => p.Prefab == "stone_wall_2x1").SelectMany(p => new[] { p.Position.z - 1f, p.Position.z + 1f })
            .Select(z => (float)Math.Round(z, 2));

    [Fact]
    public void BlackMarbleStepsItsCornicesIntoTheSlopeDownToTheGround()
    {
        // 6 m of air under the row's east edge; west of x = -2 a bank 2 m under the stair, rising west two metres a metre, which
        // the column backs onto from its top course (a column standing free of the slope is straight: StairStraightColumnTests).
        Func<float, float, float> ground = (x, z) => x > -2f ? 4f : 8f + 2f * (-2f - x);
        StairSupport.Choice c = StairSupport.Choose(Marble, Stair(10f), ground);
        Assert.Equal(StairSupport.Style.Cornice, c.Style);
        Assert.Equal(-1, c.Side);
        List<StructurePiece> row = Row(Marble, 10f);
        List<StructurePiece> laid = StairSupport.Lay(Marble, row, ground, (x, z) => ground(x, z), width: 4f);
        // The hand-built black marble prototype: under the downhill (east) lane a 2x1x1 under the stair's lower half 0.5 m down, and cornice columns under both halves,
        // each course 2 m lower and 1 m further west; the inside (west) lane is walled under its uphill half, down onto them.
        Assert.Contains(laid, p => p.Prefab == "blackmarble_2x1x1" && Vector3.Distance(p.Position, new Vector3(1f, 9.5f, 0.5f)) < 0.001f);
        Assert.Contains(laid, p => p.Prefab == "blackmarble_2x1x1" && Vector3.Distance(p.Position, new Vector3(-1.5f, 9.5f, 1f)) < 0.001f);
        var upper = laid.Where(p => p.Prefab == "blackmarble_out_1" && Math.Abs(p.Position.z - 1.5f) < 0.01f).OrderByDescending(p => p.Position.y).ToList();
        Assert.True(upper.Count >= 2);
        for (int i = 0; i < upper.Count; i++)
        {
            Assert.Equal(9f - 2f * i, upper[i].Position.y, 3);
            Assert.Equal(1f - i, upper[i].Position.x, 3);
        }
        // The lowest course's 1 m block (on its wall side) is in the ground.
        StructurePiece lowest = upper[upper.Count - 1];
        Assert.True(ground(lowest.Position.x - 0.5f, 1.5f) >= lowest.Position.y);
    }

    [Fact]
    public void TheSearchPricesAPieceByTheChoiceTheKitLays()
    {
        // Search and first build call the one Choose on the natural ground: a stair the search refused is never laid, and
        // one it priced as an arch is laid with arches. The row as laid (two 2 m lanes) is the row the search prices.
        var stairs = new List<StructurePiece>
        {
            new() { Kind = StructurePieceKind.StairStep, Prefab = Stone.Stair, Position = new Vector3(-1f, 30f, 1f), YawDegrees = 180f },
            new() { Kind = StructurePieceKind.StairStep, Prefab = Stone.Stair, Position = new Vector3(1f, 30f, 1f), YawDegrees = 180f },
        };
        var walks = stairs.Select(s => StairSupport.WalkOf(s, Stone)!.Value).ToList();
        StairSupport.Walk w = StairLanes.Joined(walks, new List<int> { 0, 1 });
        Assert.Equal(Stair(30f), w);
        Func<float, float, float> ground = Cliff(-1.9f);
        StairSupport.Choice c = StairSupport.Choose(Stone, Stair(30f), ground);
        Assert.Equal(StairSupport.Style.Arch, c.Style);
        Assert.Equal(c.Style, StairSupport.Choose(Stone, w, ground).Style);
        Assert.Equal(c.Price, StairSupport.Choose(Stone, w, ground).Price);
        List<StructurePiece> laid = StairSupport.Lay(Stone, stairs, ground, (x, z) => ground(x, z), width: 4f);
        Assert.Contains(laid, p => p.Prefab == "stone_arch");
        // A row the search refuses has nothing laid under its refused (east) lane.
        Func<float, float, float> tooFar = Cliff(-7.9f);
        Assert.True(StairSupport.Choose(Stone, w, tooFar).Refused);
        Assert.DoesNotContain(StairSupport.Lay(Stone, stairs, tooFar, (x, z) => tooFar(x, z), width: 4f), p => p.Position.x > 0f);
    }

    [Fact]
    public void OnARealFaceEveryPieceNotOnTheGroundIsHeldAndNoSupportIsWhollyBuried()
    {
        var (plan, ground) = StairLayoutTests.Face.Value;
        Assert.True(plan.Reached, plan.Reason);
        StairRun run = StairRun.FromPlan(new Vector2(-2061.41f, 1504.82f), new Vector2(-2125f, 1460f), StairWidth.TwoStairsMetres, plan, Stone);
        List<StructurePiece> dressed = Stone.Dress(run, ground, (x, z) => ground(x, z));
        List<StructurePiece> supports = dressed.Where(p => p.Kind == StructurePieceKind.StairSupport).ToList();
        Assert.NotEmpty(supports);
        Assert.DoesNotContain(supports, p => p.Prefab == "stone_pillar");
        foreach (StructurePiece p in supports)
            Assert.False(BuriedPieces.Buried(p.Prefab, p.Position, p.YawDegrees, (x, z) => ground(x, z)), $"{p.Prefab} at {p.Position} wholly under the ground");
        foreach (StructurePiece piece in dressed.Where(p => StairStructures.IsLayoutKind(p.Kind) && p.Kind != StructurePieceKind.StairSupport))
        {
            StairSupport.Walk w = StairSupport.WalkOf(piece, Stone)!.Value;
            StairSupport.Choice c = StairSupport.Choose(Stone, w, ground);
            Assert.False(c.Refused, $"{piece.Prefab} at {piece.Position}");
            if (c.Style == StairSupport.Style.Ground) continue;
            // A wall's courses stop short of the ground where its downhill half rests in the slope already.
            float under = new[] { 0.5f, 1.5f }.Min(a => { Vector2 p = w.At(a, -c.Side * 0.5f); return ground(p.x, p.y); });
            if (c.Style == StairSupport.Style.Wall && under >= w.Underside - StairSupport.Bury) continue;
            Vector2 centre = w.At(w.Depth / 2f, 0f);
            Assert.True(supports.Any(s => Vector2.Distance(new Vector2(s.Position.x, s.Position.z), centre) < 6.5f && s.Position.y < w.Underside),
                $"{piece.Prefab} at {piece.Position} ({c.Style}, side {c.Side}, {c.Courses} courses) has nothing under it");
        }
        foreach (StructurePiece arch in supports.Where(p => p.Prefab == "stone_arch"))
            Assert.True(supports.Any(b => b.Prefab == "stone_wall_2x1" && Vector3.Distance(b.Position, arch.Position + new Vector3(0f, 1f, 0f)) < 0.01f),
                $"arch at {arch.Position} yaw {arch.YawDegrees} has no block over it");
        StoneArchTurnTests.AssertNoSupportStandsInAWalkedPiece(Stone, dressed);
    }

    /// <summary>On a 4 m stone row curling around an open inside turn well (deep exterior drop on the outside,
    /// pit floor ~7 m down under the inside lane, curving cliff wall ~3 m across the pit), the inside lane is walled plumb
    /// flush with its inside edge down to the pit floor and NO corbel block protrudes past the inside edge into open air,
    /// while the outside lane keeps its dramatic stone_arch courses tucked under the row resting on the inside wall, and
    /// every walking piece holds at the game's support margin.</summary>
    [Fact]
    public void CurlingTurnExposedInsideStoneArchesUseOutsideArchesAndFlushInsideWall()
    {
        // Row climbs +z (yaw 180, heading 0): outside lane at x = -1 (spans -2..0), inside lane at x = +1 (spans 0..+2).
        // Outside (x < 0): sheer exterior cliff drop (y = 0). Inside pit (0 <= x < 4.5): pit floor at y = 23 (7 m under stair).
        // Across the pit (x >= 4.5): curving cliff wall rising to y = 50.
        Func<float, float, float> ground = (x, z) => x >= 4.5f ? 50f : x >= 0f ? 23f : 0f;
        var walking = new List<StructurePiece>
        {
            new() { Kind = StructurePieceKind.StairStep, Prefab = Stone.Stair, Position = new Vector3(-1f, 30f, 1f), YawDegrees = 180f },
            new() { Kind = StructurePieceKind.StairStep, Prefab = Stone.Stair, Position = new Vector3(1f, 30f, 1f), YawDegrees = 180f },
        };
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> laid = StairSupport.Lay(Stone, walking, ground, (x, z) => ground(x, z), shortfall, width: 4f);
        // Outside lane keeps its stone_arch courses tucked under the row (x <= +1.0, never protruding past inside edge x = +2).
        var arches = laid.Where(p => p.Prefab == "stone_arch").ToList();
        Assert.NotEmpty(arches);
        Assert.All(arches, a => Assert.True(a.Position.x <= 1.01f, $"arch protruded past inside edge at x = {a.Position.x}"));
        // No support piece protrudes past the inside edge (x = +2) into the open curl well.
        static float MaxX(StructurePiece p)
        {
            StairKeepOut.Box b = StairKeepOut.BodyOf(p);
            Vector2 v = new(-b.U.y, b.U.x);
            return b.Centre.x + Mathf.Abs(b.U.x) * b.HalfU + Mathf.Abs(v.x) * b.HalfV;
        }
        Assert.All(laid, p => Assert.True(MaxX(p) <= 2.01f,
            $"{p.Prefab} at {p.Position} yaw {p.YawDegrees} reaches x = {MaxX(p):F2} past inside edge x = 2 into open turn well"));
        // Inside lane has a plumb flush vertical wall at x = +1.5 (flush with inside edge x = +2) down to pit floor y = 23
        // (BuriedPieces.Omit drops any course wholly under the ground at y = 23, leaving the lowest block seated at y = 23).
        var insideWall = laid.Where(p => Mathf.Abs(p.Position.x - 1.5f) < 0.01f && p.Prefab.StartsWith("stone_wall_")).ToList();
        Assert.NotEmpty(insideWall);
        Assert.True(insideWall.Min(p => p.Position.y) - 0.5f <= 23f + 0.01f);
        // Structurally sound under Valheim's SupportGraph.Stone at HoldMargin.
        Assert.False(shortfall.Any, $"shortfall: unheld={shortfall.Unheld.Count} short={shortfall.ShortWalls.Count} fell={shortfall.Fell.Count} falling={shortfall.Falling.Count} weak={shortfall.Weak.Count}");
        List<ViaductSupport.Held> held = StairSupport.Holding(walking.Concat(laid).ToList(), (x, z) => ground(x, z));
        Assert.True(held.Where(h => h.Piece.Kind != StructurePieceKind.StairSupport).All(h => h.Share >= DvergrViaduct.HoldMargin),
            string.Join(", ", held.Select(h => $"{h.Piece.Prefab}@{h.Piece.Position}:{h.Share:F2}")));
    }

    /// <summary>On a steep exterior mountain cliff face (cliff wall right against the inside edge of a 4 m stone
    /// row, steep drop on the outside), no corbel top is exposed in open air so the exterior cliff staircase keeps its full
    /// stone_arch courses untouched.</summary>
    [Fact]
    public void SteepExteriorCliffWallKeepsItsStoneArches()
    {
        // Row climbs +z (heading 0): outside lane at x = -1, inside lane at x = +1.
        // Steep 2:1 mountain cliff rising into +x right from the inside edge (x >= +1.5 is already at y >= 30).
        Func<float, float, float> ground = (x, z) => x >= 1.5f ? 30f + 2f * (x - 1.5f) : 15f + 2f * (x + 6f);
        var walking = new List<StructurePiece>
        {
            new() { Kind = StructurePieceKind.StairStep, Prefab = Stone.Stair, Position = new Vector3(-1f, 30f, 1f), YawDegrees = 180f },
            new() { Kind = StructurePieceKind.StairStep, Prefab = Stone.Stair, Position = new Vector3(1f, 30f, 1f), YawDegrees = 180f },
        };
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> laid = StairSupport.Lay(Stone, walking, ground, (x, z) => ground(x, z), shortfall, width: 4f);
        var arches = laid.Where(p => p.Prefab == "stone_arch").ToList();
        Assert.NotEmpty(arches);
        Assert.Contains(arches, a => Mathf.Abs(a.Position.x + 1f) < 0.01f);
        Assert.False(shortfall.Any);
    }

    /// <summary>A turn wedge filler on the inside of a curling turn whose arch corbel would jut into open air
    /// switches to a plumb flush stone wall when within MostStoneStraightCourses, while holding at HoldMargin.</summary>
    [Fact]
    public void InsideTurnFillerWithExposedArchTopSwitchesToFlushWall()
    {
        Func<float, float, float> ground = (x, z) => x >= 2.5f ? 50f : 24f;
        var filler = new StructurePiece { Kind = StructurePieceKind.StairFiller, Prefab = "stone_floor_2x2", Position = new Vector3(0f, 30f + 1f - Stone.FloorTop, 1f), YawDegrees = 0f };
        var walking = new List<StructurePiece> { filler };
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> laid = StairSupport.Lay(Stone, walking, ground, (x, z) => ground(x, z), shortfall, width: 4f);
        Assert.DoesNotContain(laid, p => p.Prefab == "stone_arch");
        Assert.All(laid, p => Assert.True(p.Position.x <= 1.01f, $"{p.Prefab} at {p.Position} protrudes into pit"));
        Assert.False(shortfall.Any);
    }

    /// <summary>MostStoneStraightCourses holds both lanes of a hybrid 4 m stone row (inside plumb wall + outside
    /// two-course arch resting on it) at HoldMargin; deeper pits fall back to the search's arches.</summary>
    [Fact]
    public void MostStoneStraightCoursesHoldsHybridRowAtSupportMargin()
    {
        float pitAtCap = 30f - (StairSupport.MostStoneStraightCourses - 0.5f);
        Func<float, float, float> atCap = (x, z) => x >= 4.5f ? 50f : x >= 0f ? pitAtCap : 0f;
        var walking = new List<StructurePiece>
        {
            new() { Kind = StructurePieceKind.StairStep, Prefab = Stone.Stair, Position = new Vector3(-1f, 30f, 1f), YawDegrees = 180f },
            new() { Kind = StructurePieceKind.StairStep, Prefab = Stone.Stair, Position = new Vector3(1f, 30f, 1f), YawDegrees = 180f },
        };
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> laid = StairSupport.Lay(Stone, walking, atCap, (x, z) => atCap(x, z), shortfall, width: 4f);
        static float MaxX(StructurePiece p)
        {
            StairKeepOut.Box b = StairKeepOut.BodyOf(p);
            Vector2 v = new(-b.U.y, b.U.x);
            return b.Centre.x + Mathf.Abs(b.U.x) * b.HalfU + Mathf.Abs(v.x) * b.HalfV;
        }
        Assert.All(laid, p => Assert.True(MaxX(p) <= 2.01f, $"{p.Prefab} at {p.Position} yaw {p.YawDegrees} reaches x = {MaxX(p):F2}"));
        Assert.False(shortfall.Any, $"at cap ({StairSupport.MostStoneStraightCourses} courses): unheld={shortfall.Unheld.Count} short={shortfall.ShortWalls.Count} fell={shortfall.Fell.Count} falling={shortfall.Falling.Count} weak={shortfall.Weak.Count}");
        List<ViaductSupport.Held> held = StairSupport.Holding(walking.Concat(laid).ToList(), (x, z) => atCap(x, z));
        Assert.True(held.Where(h => h.Piece.Kind != StructurePieceKind.StairSupport).All(h => h.Share >= DvergrViaduct.HoldMargin),
            string.Join(", ", held.Select(h => $"{h.Piece.Prefab}@{h.Piece.Position}:{h.Share:F2}")));
    }

}

/// <summary>Stone held from the slope through a turn (the staircase below StoneTowerRuins05): every arch has its
/// block over it, the first stair past a turn's too, and both halves of every stair are held.</summary>
public class StoneArchTurnTests
{
    private static readonly StairKit Stone = StairKit.Stone;

    /// <summary>A sheer face <paramref name="off"/> metres out along <paramref name="toward"/> from <paramref name="origin"/>:
    /// <paramref name="low"/> in front of it, 100 m higher behind.</summary>
    private static Func<float, float, float> Face(Vector2 origin, Vector2 toward, float off, float low) =>
        (x, z) => Vector2.Dot(new Vector2(x, z) - origin, toward) > off ? low + 100f : low;

    /// <summary>Three stairs climbing south from (0, 0) at 30 m, then three turned <paramref name="turn"/>, a sheer face on the
    /// turn's inside (as at -4787.5,1727.7) 0.6 m off both flights' inner edges, 20 m and more over the ground in front.</summary>
    private static (StairRun run, List<StructurePiece> dressed, Func<float, float, float> ground) Flight(float turn, StairKit? kit = null)
    {
        kit ??= Stone;
        float t = StairLayout.Wrap(180f + turn), inside = Math.Sign(turn);
        Vector2 pivot = new Vector2(0f, -6f) + StairLayout.Right(180f) * inside * (StairWidth.TwoStairsMetres / 2f);
        Func<float, float, float> before = Face(pivot, StairLayout.Right(180f) * inside, 0.6f, 10f), after = Face(pivot, StairLayout.Right(t) * inside, 0.6f, 10f);
        Func<float, float, float> ground = (x, z) => Mathf.Min(before(x, z), after(x, z));
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 30f, new[] { 180f, 180f, 180f, t, t, t }, kit, ground);
        StairRun run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(plan.End.x, plan.End.z), StairWidth.TwoStairsMetres, plan, kit);
        return (run, kit.Dress(run, ground, (x, z) => ground(x, z), false), ground);
    }

    /// <summary>The rows of <paramref name="run"/>'s stairs, each as one walk across its lanes.</summary>
    private static List<StairSupport.Walk> Rows(StairRun run, StairKit kit)
    {
        List<StairSupport.Walk> steps = run.Pieces.Where(p => p.Kind == StructurePieceKind.StairStep).Select(p => StairSupport.WalkOf(p, kit)!.Value).ToList();
        return StairLanes.Rows(steps, run.Width).Select(row => StairLanes.Joined(steps, row)).ToList();
    }

    /// <summary>Black marble through a turn (the staircase from 1768,6960 to 1712,6920): the 2x1x1 block under
    /// the first stair past the turn shares the turn's 2 x 1 filler's corner just as stone's does, and was left out by the
    /// same test (<see cref="StairSupport.Lay"/>); every 4 m row has its block and the top course of both cornice columns under its outside lane.</summary>
    [Theory]
    [InlineData(22.5f)]
    [InlineData(45f)]
    [InlineData(-45f)]
    [InlineData(67.5f)]
    public void ThroughATurnEveryBlackMarbleStairHasItsBlockAndBothCornices(float turn)
    {
        StairKit kit = StairKit.BlackMarble;
        var (run, dressed, ground) = Flight(turn, kit);
        var supports = dressed.Where(p => p.Kind == StructurePieceKind.StairSupport).ToList();
        bool Has(string prefab, Vector2 at, float y) => supports.Any(b => b.Prefab == prefab && Vector3.Distance(b.Position, new Vector3(at.x, y, at.y)) < 0.01f);
        List<StairSupport.Walk> rows = Rows(run, kit);
        Assert.Equal(6, rows.Count);
        foreach (StairSupport.Walk w in rows)
        {
            StairSupport.Choice c = StairSupport.Choose(kit, w, ground);
            Assert.Equal(StairSupport.Style.Cornice, c.Style);
            Assert.False(c.Refused, $"row at {w.Back}");
            // The cornice columns stand under the row's outside (downhill) lane, the side off the wall.
            float outside = -c.Side * StairLayout.PieceRun / 2f;
            Assert.True(Has("blackmarble_2x1x1", w.At(0.5f, outside), w.Underside - 0.5f), $"row at {w.Back} heading {w.Heading}: no block under its lower half");
            Assert.True(Has("blackmarble_out_1", w.At(1.5f, outside), w.Underside - 1f), $"row at {w.Back} heading {w.Heading}: no cornice under its upper half");
            Assert.True(Has("blackmarble_out_1", w.At(0.5f, outside), w.Underside - 2f), $"row at {w.Back} heading {w.Heading}: no cornice under its block");
        }
        AssertNoSupportStandsInAWalkedPiece(kit, dressed);
    }

    [Theory]
    [InlineData(22.5f)]
    [InlineData(45f)]
    [InlineData(-45f)]
    [InlineData(67.5f)]
    public void ThroughATurnEveryArchHasItsBlockOverItAndBothHalvesOfEveryStairAreHeld(float turn)
    {
        var (run, dressed, ground) = Flight(turn);
        var supports = dressed.Where(p => p.Kind == StructurePieceKind.StairSupport).ToList();
        foreach (StructurePiece arch in supports.Where(p => p.Prefab == "stone_arch"))
            Assert.True(supports.Any(b => b.Prefab == "stone_wall_2x1" && Vector3.Distance(b.Position, arch.Position + new Vector3(0f, 1f, 0f)) < 0.01f),
                $"arch at {arch.Position} yaw {arch.YawDegrees} has no block over it");
        foreach (StructurePiece stair in run.Pieces.Where(p => p.Kind == StructurePieceKind.StairStep))
        {
            StairSupport.Walk w = StairSupport.WalkOf(stair, Stone)!.Value;
            StairSupport.Choice c = StairSupport.Choose(Stone, w, ground);
            Assert.Equal(StairSupport.Style.Arch, c.Style);
            Assert.False(c.Refused, $"stair at {stair.Position}");
            foreach (float along in new[] { 0.5f, 1.5f })
            {
                Vector2 at = w.At(along, 0f);
                Assert.True(supports.Any(b => b.Prefab == "stone_wall_2x1" && Vector3.Distance(b.Position, new Vector3(at.x, w.Underside - 0.5f, at.y)) < 0.01f),
                    $"stair at {stair.Position} yaw {stair.YawDegrees}: no block under its metre at {along}");
            }
        }
        AssertNoSupportStandsInAWalkedPiece(Stone, dressed);
    }

    /// <summary>
    /// No support stands in the room of a walked piece's own solid, sampled through the support's bounds: never in a stair's
    /// solid (its underside up to its walking surface) or a floor; in a turn's filler only where both lie under another
    /// walked piece, stone hidden in stone under it.
    /// </summary>
    internal static void AssertNoSupportStandsInAWalkedPiece(StairKit kit, IReadOnlyList<StructurePiece> dressed)
    {
        var walked = dressed.Where(p => StairSupport.WalkOf(p, kit) != null).Select(p => (p, w: StairSupport.WalkOf(p, kit)!.Value)).ToList();
        foreach (StructurePiece s in dressed.Where(p => p.Kind == StructurePieceKind.StairSupport))
        {
            Assert.True(BuriedPieces.BoundsOf(s.Prefab, out Vector3 min, out Vector3 max), s.Prefab);
            Vector2 at = new(s.Position.x, s.Position.z), right = StairLayout.Right(s.YawDegrees), forward = StairLayout.Forward(s.YawDegrees);
            for (int i = 0; i < 5; i++)
                for (int j = 0; j < 5; j++)
                    for (int k = 0; k < 5; k++)
                    {
                        Vector3 local = new(min.x + (max.x - min.x) * (0.1f + 0.2f * i), min.y + (max.y - min.y) * (0.1f + 0.2f * j), min.z + (max.z - min.z) * (0.1f + 0.2f * k));
                        Vector2 q = at + right * local.x + forward * local.z;
                        float y = s.Position.y + local.y;
                        foreach (var (p, w) in walked)
                        {
                            if (!InSolid(w, kit, q, y)) continue;
                            Assert.True(p.Kind == StructurePieceKind.StairFiller,
                                $"{s.Prefab} at {s.Position} yaw {s.YawDegrees} stands in {p.Prefab} at {p.Position} yaw {p.YawDegrees}");
                            Assert.True(walked.Any(o => !ReferenceEquals(o.p, p) && Under(o.w, q, y)),
                                $"{s.Prefab} at {s.Position} yaw {s.YawDegrees} stands in {p.Prefab} at {p.Position} where nothing is walked over them");
                        }
                    }
        }
    }

    private static bool InSolid(StairSupport.Walk w, StairKit kit, Vector2 q, float y)
    {
        const float tol = 0.02f;
        float along = Vector2.Dot(q - w.Back, w.Dir), across = Vector2.Dot(q - w.Back, w.Right);
        if (along <= tol || along >= w.Depth - tol || Mathf.Abs(across) >= w.Across / 2f - tol) return false;
        return y > w.Underside + tol && y < (w.Stair ? w.Surface(along, kit) : w.Underside + kit.FloorThickness) - tol;
    }

    private static bool Under(StairSupport.Walk w, Vector2 q, float y)
    {
        float along = Vector2.Dot(q - w.Back, w.Dir), across = Vector2.Dot(q - w.Back, w.Right);
        return along >= 0f && along <= w.Depth && Mathf.Abs(across) <= w.Across / 2f && y <= w.Underside + 0.02f;
    }
}

/// <summary>Rests on a staircase: a floor every 6 to 12 stairs, varied along the way.</summary>
public class StairRestTests
{
    /// <summary>Rests are soft, as designed: priced, aiming at one every RestEveryMin to RestEveryMax stairs, each stair
    /// past the due count paying until RestOverdueMost; so on a long climb a rest never comes later than RestEveryMax +
    /// RestOverdueMost stairs. Where the ground leaves room for a floor; on a slope at the stair's own grade (1:2) a floor
    /// buries itself or leaves the next leg off the ground, and the flight climbs on without one (a known limit: the
    /// earthwork to cut a rest into it is not priced).</summary>
    [Theory]
    [InlineData(0.4f)]
    [InlineData(0.3f)]
    public void ALongClimbsRestsArePricedAndNeverLaterThanRestEveryMaxPlusRestOverdueMost(float grade)
    {
        StairPlan plan = StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 60f / grade), (x, z) => grade * z);
        Assert.True(plan.Reached, plan.Reason);
        Assert.True(plan.Stairs >= 40, $"{plan.Stairs} stairs");
        Assert.InRange(plan.LongestFlight, 1, StairLayout.RestEveryMax + StairLayout.RestOverdueMost);
    }

    [Fact]
    public void TheStairsDueBeforeARestVaryAlongTheWayWithinSixToTwelve()
    {
        var due = Enumerable.Range(0, 200).Select(i => StairLayout.RestDueAt(new Vector2(i * 7.3f, i * 3.1f))).ToList();
        Assert.All(due, d => Assert.InRange(d, StairLayout.RestEveryMin, StairLayout.RestEveryMax));
        Assert.True(due.Distinct().Count() >= 4, string.Join(" ", due.Distinct()));
        Assert.Equal(StairLayout.RestDueAt(new Vector2(12f, 34f)), StairLayout.RestDueAt(new Vector2(12f, 34f)));
    }

}

/// <summary>Black marble cornices under a turn's 1 x 1 filler: the cornice's overhanging metre under the block,
/// its top level with the block's bottom, not sticking out half a metre either side.</summary>
public class CorniceUnderFillerTests
{
    [Fact]
    public void ACorniceUnderAOneByOneFillerHasItsOverhangUnderTheBlock()
    {
        StairKit kit = StairKit.BlackMarble;
        // A 1 x 1 filler heading north at (0, 0), its top at 20 m; the ground rises east (the wall side) and falls west.
        var filler = new StructurePiece { Kind = StructurePieceKind.StairFiller, Prefab = "blackmarble_1x1",
            Position = new Vector3(0f, 20f - kit.FloorTop, 0f), YawDegrees = 180f };
        Func<float, float, float> ground = (x, z) => 16f + 2f * x;
        StairSupport.Walk w = StairSupport.WalkOf(filler, kit)!.Value;
        Assert.Equal(1f, w.Across, 3);
        List<StructurePiece> laid = StairSupport.Lay(kit, new List<StructurePiece> { filler }, ground, (x, z) => ground(x, z), width: StairWidth.TwoStairsMetres);
        StructurePiece top = laid.Where(p => p.Prefab == "blackmarble_out_1").OrderByDescending(p => p.Position.y).First();
        // Its top (origin + 1 m) meets the block's bottom.
        Assert.Equal(w.Underside, top.Position.y + 1f, 3);
        // Its middle half a metre toward the wall (east), so its 2 m top spans the block's metre and a metre into the wall side.
        float across = Vector2.Dot(new Vector2(top.Position.x, top.Position.z) - w.At(w.Depth / 2f, 0f), w.Right);
        Assert.Equal(0.5f * Math.Sign(Vector2.Dot(new Vector2(1f, 0f), w.Right)), across, 3);
    }

    /// <summary>Stone, held high: the block and arch under a turn's 1 x 1 filler stand half a metre toward the wall, under the
    /// filler and a metre into the wall side, not half a metre out past it (-4786.5,1728.1).</summary>
    [Fact]
    public void AnArchUnderAOneByOneFillerStandsUnderTheBlock()
    {
        StairKit kit = StairKit.Stone;
        var filler = new StructurePiece { Kind = StructurePieceKind.StairFiller, Prefab = "stone_wall_1x1",
            Position = new Vector3(0f, 20f - kit.FloorTop, 0f), YawDegrees = 180f };
        // The wall side rises east at 2:1, well over the wall height under the west edge.
        Func<float, float, float> ground = (x, z) => 15.2f + 2f * x;
        StairSupport.Walk w = StairSupport.WalkOf(filler, kit)!.Value;
        Assert.Equal(1f, w.Across, 3);
        Assert.Equal(StairSupport.Style.Arch, StairSupport.Choose(kit, w, ground).Style);
        List<StructurePiece> laid = StairSupport.Lay(kit, new List<StructurePiece> { filler }, ground, (x, z) => ground(x, z), width: StairWidth.TwoStairsMetres);
        float wallSide = 0.5f * Math.Sign(Vector2.Dot(new Vector2(1f, 0f), w.Right));
        foreach (string prefab in new[] { "stone_wall_2x1", "stone_arch" })
        {
            StructurePiece top = laid.Where(p => p.Prefab == prefab).OrderByDescending(p => p.Position.y).First();
            float across = Vector2.Dot(new Vector2(top.Position.x, top.Position.z) - w.At(w.Depth / 2f, 0f), w.Right);
            Assert.Equal(wallSide, across, 3);
        }
    }
}

/// <summary>Black marble's square corner: the 2 x 2 floor at a turn's outer corner held by blackmarble_outcorner, not by
/// straight cornices (in game: the black marble cornice corner used instead).</summary>
public class BlackMarbleCornerTests
{
    private static readonly StairKit Kit = StairKit.BlackMarble;

    private static StructurePiece Walked(StructurePieceKind kind, string prefab, float x, float y, float z, float yaw) =>
        new() { Kind = kind, Prefab = prefab, Position = new Vector3(x, y, z), YawDegrees = yaw };

    private static bool Has(IEnumerable<StructurePiece> laid, string prefab, Vector3 at, float yaw) =>
        laid.Any(p => p.Prefab == prefab && Vector3.Distance(p.Position, at) < 0.05f
            && Mathf.Abs(StairLayout.Wrap(p.YawDegrees - yaw + 180f) - 180f) < 1f);

    /// <summary>The straight cornices whose middles stand under a walked piece's footprint.</summary>
    private static List<StructurePiece> StraightUnder(IEnumerable<StructurePiece> laid, StairSupport.Walk w) =>
        laid.Where(p => p.Prefab == "blackmarble_out_1" && p.Position.y < w.Underside).Where(p =>
        {
            Vector2 d = new Vector2(p.Position.x, p.Position.z) - w.Back;
            float along = Vector2.Dot(d, w.Dir), across = Vector2.Dot(d, w.Right);
            return along > 0.01f && along < w.Depth - 0.01f && Mathf.Abs(across) < w.Across / 2f - 0.01f;
        }).ToList();

    /// <summary>
    /// A 4 m staircase as the layout lays it: walked down from its top (heading <paramref name="topHeading"/>) by
    /// <paramref name="moves"/> as the search makes them (StairLayout.LayDownForTests: "s" a stair row, "s±N" one turned N heading
    /// steps, "f" a floor row, "q±1" a floor row off the square's side, "o±1,0" a stair row off it) and emitted turned round
    /// into the climb, placed so that the far floor on the <paramref name="downhill"/> side (+1 right, -1 left, of
    /// <paramref name="heading"/>, the way the staircase climbs onto it) of the first square it climbs onto stands at
    /// <paramref name="corner"/>; over <paramref name="ground"/>.
    /// </summary>
    internal static List<StructurePiece> Laid(StairKit kit, float topHeading, string[] moves, float heading, int downhill, Vector3 corner,
        Func<float, float, float> ground)
    {
        StairPlan Plan(Vector2 top, float height, Func<float, float, float> g) =>
            StairLayout.LayDownForTests(new StairContinuation(top, topHeading, height, StairPieceKind.Stair, 1), moves, StairWidth.TwoStairsMetres, kit, g);
        StairPlan probe = Plan(new Vector2(0f, 0f), 0f, (x, z) => -1000f);
        Vector2 toCorner = StairLayout.Forward(heading) + downhill * StairLayout.Right(heading);
        Vector3 at = probe.Pieces.Where(p => p.Kind == StairPieceKind.Landing).Take(4)
            .OrderBy(p => Vector2.Dot(new Vector2(p.Position.x, p.Position.z), toCorner)).Last().Position;
        Vector3 off = corner - at;
        StairPlan plan = Plan(new Vector2(off.x, off.z), off.y, ground);
        return StairRun.FromPlan(new Vector2(off.x, off.z), new Vector2(corner.x, corner.z), StairWidth.TwoStairsMetres, plan, kit).Pieces;
    }

    /// <summary>The floor of <paramref name="walking"/> centred at (<paramref name="x"/>, <paramref name="z"/>).</summary>
    internal static StructurePiece FloorAt(IEnumerable<StructurePiece> walking, float x, float z) =>
        walking.Single(p => p.Kind is StructurePieceKind.StairFloor or StructurePieceKind.StairFiller
            && Vector2.Distance(new Vector2(p.Position.x, p.Position.z), new Vector2(x, z)) < 0.01f);

    /// <summary>
    /// A staircase at -9323,-790 (in game: a stair west, one turned to 292.5, the switchback's landing two floors across, the
    /// corner floor at -9322.984,105.775,-789.888 where the stair arrives, the other at -9323.750,-791.735 on its wall side,
    /// and the flight back down south-east), laid as the layout lays its 180 at 4 m: the stair west and the stair row turned
    /// to 292.5 onto a square of four floors, a second square beside it on its wall side, the flight back off that one's side.
    /// The first square's far row is the landing's two floors in game. The slope rises to the south-south-west, the floors'
    /// left (wall) side: a 2:1 face, 101 m under the corner floor's middle. The corner floor, open on its downhill side and
    /// its far end, is held by a column of two blackmarble_outcorners, the top one centred under it with its top at the
    /// floor's underside, turned 292.5 so its overhangs face those open sides (where in game one was laid by hand, at
    /// -9322.984,104.275,-789.888), and no straight cornice; the floor beside it on its wall side keeps its straight cornices.
    /// </summary>
    [Fact]
    public void ASquareTurnsCornerFloorIsHeldByAnOutcornerAsLaidByHand()
    {
        Vector2 corner = new(-9322.984f, -789.888f), uphill = -StairLayout.Right(292.5f);
        Func<float, float, float> ground = (x, z) => 101f + 2f * Vector2.Dot(new Vector2(x, z) - corner, uphill);
        List<StructurePiece> walking = Laid(Kit, 292.5f, new[] { "s", "f", "f", "q+1", "f", "o+1,0", "s-1" }, 292.5f, 1,
            new Vector3(-9322.984f, 105.775f, -789.888f), ground);
        List<StructurePiece> laid = StairSupport.Lay(Kit, walking, ground, (x, z) => ground(x, z), width: StairWidth.TwoStairsMetres);
        StairSupport.Walk floor = StairSupport.WalkOf(FloorAt(walking, -9322.984f, -789.888f), Kit)!.Value;
        // Two courses, as in game.
        Assert.Equal(2, laid.Count(p => p.Prefab == "blackmarble_outcorner"));
        Assert.True(Has(laid, "blackmarble_outcorner", new Vector3(-9322.984f, 104.275f, -789.888f), 292.5f),
            "no blackmarble_outcorner at (-9322.984, 104.275, -789.888) yaw 292.5: " +
            string.Join(", ", laid.Where(p => p.Prefab == "blackmarble_outcorner").Select(p => $"{p.Position} {p.YawDegrees}")));
        // No straight cornice under the corner floor.
        Assert.Empty(StraightUnder(laid, floor));
        // The floor beside it on its wall side keeps the kit's straight cornices: two on its top course.
        StairSupport.Walk beside = StairSupport.WalkOf(FloorAt(walking, -9323.750f, -791.735f), Kit)!.Value;
        Assert.Equal(2, StraightUnder(laid, beside).Count(p => Mathf.Abs(p.Position.y + 1f - beside.Underside) < 0.01f));
        StoneArchTurnTests.AssertNoSupportStandsInAWalkedPiece(Kit, walking.Concat(laid).ToList());
    }

    /// <summary>
    /// The layout's own 90 degree turn at -9253,-804 (in game: a stair north-west onto a floor at -9251.654,-805.152, the
    /// turn's wedge a floor past it at -9253.068,77.775,-803.738, the flight off south-west from its left side), laid as the
    /// layout lays it at 4 m: the stair row north-west onto a square of four floors, the flight off its left side. The slope
    /// rising to the south-west (the flight climbs into it), the square's far floor on its downhill side (the wedge in game)
    /// is the outer corner: held by a column of two outcorners, the top one under it turned as the floors, at
    /// -9253.068,76.275,-803.738. The floor between the stair and it (the landing in game) is held straight: no outcorner
    /// and no cornice under it, its columns standing free of the slope walled straight down in stacked blocks from its
    /// underside (StairSupport.StandsFree).
    /// </summary>
    [Fact]
    public void TheWedgeFloorOfALayoutsSquareTurnIsHeldByAnOutcorner()
    {
        Vector2 corner = new(-9253.068f, -803.738f), uphill = -StairLayout.Right(315f);
        Func<float, float, float> ground = (x, z) => 73f + 2f * Vector2.Dot(new Vector2(x, z) - corner, uphill);
        List<StructurePiece> walking = Laid(Kit, 45f, new[] { "s", "s", "f", "f", "o+1,0" }, 315f, 1, new Vector3(-9253.068f, 77.775f, -803.738f), ground);
        List<StructurePiece> laid = StairSupport.Lay(Kit, walking, ground, (x, z) => ground(x, z), width: StairWidth.TwoStairsMetres);
        StairSupport.Walk wedge = StairSupport.WalkOf(FloorAt(walking, -9253.068f, -803.738f), Kit)!.Value;
        StairSupport.Walk landing = StairSupport.WalkOf(FloorAt(walking, -9251.654f, -805.152f), Kit)!.Value;
        Assert.Equal(2, laid.Count(p => p.Prefab == "blackmarble_outcorner"));
        Assert.True(Has(laid, "blackmarble_outcorner", new Vector3(-9253.068f, 76.275f, -803.738f), 315f),
            "no blackmarble_outcorner under the wedge floor: " +
            string.Join(", ", laid.Where(p => p.Prefab == "blackmarble_outcorner").Select(p => $"{p.Position} {p.YawDegrees}")));
        Assert.Empty(StraightUnder(laid, wedge));
        Assert.DoesNotContain(laid, p => p.Prefab == "blackmarble_outcorner" && Vector2.Distance(new Vector2(p.Position.x, p.Position.z), landing.At(1f, 0f)) < 0.01f
            && p.Position.y + 1f > landing.Underside - 0.01f);
        Assert.Empty(StraightUnder(laid, landing));
        Assert.Contains(laid, p => p.Prefab is "blackmarble_2x1x1" or "blackmarble_1x1" && Mathf.Abs(p.Position.y + 0.5f - landing.Underside) < 0.01f
            && Mathf.Abs(Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - landing.At(1f, 0f), landing.Dir)) < 1f
            && Mathf.Abs(Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - landing.At(1f, 0f), landing.Right)) < 1f);
        StoneArchTurnTests.AssertNoSupportStandsInAWalkedPiece(Kit, walking.Concat(laid).ToList());
    }
    /// <summary>
    /// Held high, the corner's column goes down course by course: each outcorner 2 m lower and a metre in on both its faces,
    /// into the slope and back from the open end, its top's outer edges flush under the block of the one above,
    /// down to its own block in the ground. A 4 m row of stairs from the south onto a square of floors, the slope rising
    /// west a metre a metre: the square's north-east floor, open to the east (downhill) and the north, is held by four
    /// courses stepping south-west, the floors and stairs beside it by straight walls.
    /// </summary>
    [Fact]
    public void ACornerHeldHighIsAColumnOfOutcornersSteppingIntoTheSlope()
    {
        var walking = new List<StructurePiece>
        {
            Walked(StructurePieceKind.StairStep, "blackmarble_stair", -1f, 19.5f, -2f, 180f),
            Walked(StructurePieceKind.StairStep, "blackmarble_stair", 1f, 19.5f, -2f, 180f),
            Walked(StructurePieceKind.StairFloor, "blackmarble_floor", -1f, 20f, 0f, 0f),
            Walked(StructurePieceKind.StairFloor, "blackmarble_floor", 1f, 20f, 0f, 0f),
            Walked(StructurePieceKind.StairFloor, "blackmarble_floor", -1f, 20f, 2f, 0f),
            Walked(StructurePieceKind.StairFloor, "blackmarble_floor", 1f, 20f, 2f, 0f),
        };
        Func<float, float, float> ground = (x, z) => 12f - x;
        List<StructurePiece> laid = StairSupport.Lay(Kit, walking, ground, (x, z) => ground(x, z), width: 4f);
        StairSupport.Walk floor = StairSupport.WalkOf(walking[5], Kit)!.Value;
        StairSupport.Choice c = StairSupport.Choose(Kit, floor, ground);
        Assert.Equal(-1, c.Side);
        Assert.Equal(4, c.Courses);
        // Its overhangs face east (the open downhill side) and north (the open far end): turned 0.
        for (int course = 0; course < c.Courses; course++)
            Assert.True(Has(laid, "blackmarble_outcorner", new Vector3(1f - course, floor.Underside - 1f - 2f * course, 2f - course), 0f),
                $"no outcorner in course {course}");
        Assert.Equal(c.Courses, laid.Count(p => p.Prefab == "blackmarble_outcorner"));
        Assert.Empty(StraightUnder(laid, floor));
        AssertEachOutcornerStandsFlushUnderTheBlockAbove(laid, 1);
        // The floors beside it, whose downhill side the corner floor closes, and the stairs stand free of the 1:1 slope (their
        // columns' top courses clear of it, StairSupport.StandsFree): walled straight down in stacked black marble blocks, no
        // cornice, no column piece (StairStraightColumnTests).
        Assert.DoesNotContain(laid, p => p.Prefab == "blackmarble_column_1");
        foreach (int i in new[] { 2, 3, 4 })
        {
            StairSupport.Walk beside = StairSupport.WalkOf(walking[i], Kit)!.Value;
            Assert.Empty(StraightUnder(laid, beside));
            Assert.Contains(laid, p => p.Prefab is "blackmarble_2x1x1" or "blackmarble_1x1" && Mathf.Abs(p.Position.y + 0.5f - beside.Underside) < 0.01f
                && Mathf.Abs(p.Position.x - beside.At(0f, 0f).x) < 1f && p.Position.z > beside.Back.y - 0.01f && p.Position.z < beside.Back.y + beside.Depth + 0.01f);
        }
        foreach (int i in new[] { 0, 1 })
        {
            StairSupport.Walk stair = StairSupport.WalkOf(walking[i], Kit)!.Value;
            Assert.Contains(laid, p => p.Prefab is "blackmarble_2x1x1" or "blackmarble_1x1" && Mathf.Abs(p.Position.y + 0.5f - stair.Underside) < 0.01f
                && Mathf.Abs(p.Position.x - stair.At(0f, 0f).x) < 1f && p.Position.z < -0.99f && p.Position.z > -3.01f);
        }
        StoneArchTurnTests.AssertNoSupportStandsInAWalkedPiece(Kit, walking.Concat(laid).ToList());
    }

    /// <summary>
    /// Each outcorner but the top one of its column stands a metre in on both its faces from the one above (its local -x
    /// and -z), turned the same, 2 m lower: its 2 x 2 top's outer edges flush under the block (the -x, -z quarter) of the
    /// one above, as a straight column's top is under its block on its one face. <paramref name="columns"/> columns.
    /// </summary>
    internal static void AssertEachOutcornerStandsFlushUnderTheBlockAbove(IReadOnlyList<StructurePiece> laid, int columns)
    {
        var corners = laid.Where(p => p.Prefab == "blackmarble_outcorner").ToList();
        int tops = 0;
        foreach (StructurePiece lower in corners)
        {
            StructurePiece? upper = corners.FirstOrDefault(u => Mathf.Abs(u.Position.y - 2f - lower.Position.y) < 0.01f
                && Vector2.Distance(new Vector2(u.Position.x, u.Position.z), new Vector2(lower.Position.x, lower.Position.z)) < 2f);
            if (upper == null) { tops++; continue; }
            Assert.True(Mathf.Abs(StairLayout.Wrap(lower.YawDegrees - upper.YawDegrees + 180f) - 180f) < 0.1f,
                $"outcorner at {lower.Position} turned {lower.YawDegrees}, the one above {upper.YawDegrees}");
            Vector2 flush = new Vector2(upper.Position.x, upper.Position.z) - StairLayout.Right(upper.YawDegrees) - StairLayout.Forward(upper.YawDegrees);
            Assert.True(Vector2.Distance(flush, new Vector2(lower.Position.x, lower.Position.z)) < 0.01f,
                $"outcorner at {lower.Position}: {Vector2.Distance(flush, new Vector2(lower.Position.x, lower.Position.z)):F3} m off flush under the block of the one at {upper.Position} (expected {flush})");
        }
        Assert.Equal(columns, tops);
    }

    /// <summary>No straight cornice lies wholly in an outcorner of its own course, laid twice with its faces flickering.</summary>
    internal static void AssertNoCorniceInAnOutcorner(IReadOnlyList<StructurePiece> laid)
    {
        foreach (StructurePiece o in laid.Where(p => p.Prefab == "blackmarble_outcorner"))
        {
            Vector2 oat = new(o.Position.x, o.Position.z), ox = StairLayout.Right(o.YawDegrees), oz = StairLayout.Forward(o.YawDegrees);
            foreach (StructurePiece k in laid.Where(p => p.Prefab == "blackmarble_out_1" && Mathf.Abs(p.Position.y - o.Position.y) < 0.01f))
            {
                Vector2 d = new Vector2(k.Position.x, k.Position.z) - oat;
                // Its block (its local -x half) the outcorner's, its middle within the outcorner's top.
                Assert.False(Mathf.Abs(Vector2.Dot(d, ox)) < 1f && Mathf.Abs(Vector2.Dot(d, oz)) < 1f
                    && Vector2.Distance(new Vector2(k.Position.x, k.Position.z) - 0.5f * StairLayout.Right(k.YawDegrees), oat - 0.5f * ox - 0.5f * oz) < 0.01f,
                    $"blackmarble_out_1 at {k.Position} yaw {k.YawDegrees} lies in the outcorner at {o.Position} yaw {o.YawDegrees}");
            }
        }
    }

    /// <summary>
    /// In game, a black marble staircase from 1576,-6160 to 1600,-6184: the lower outcorner half a block or so too far
    /// out, not lined up with the bottom of the one above it. Its two switchbacks, each in game a stair, a stair turned onto
    /// the landing's two floors (the corner floor at 1584.452,49.361,-6167.748, the other at 1586.300,-6166.982; the corner
    /// floor at 1580.921,42.361,-6183.752, the other at 1582.769,-6184.517) and the flight back, laid as the layout lays its
    /// 180 at 4 m: the stair row and the turned row onto a square of four floors whose far row is those two floors, a second
    /// square beside it on its wall side (where the other floor is), the flight back off that one's side. The corner floor is
    /// held on two courses: the lower outcorner a metre into the slope and a metre back from the open end from the upper
    /// (in game it stood a metre into the slope only, its top a metre out past the upper's block on the open end's face:
    /// 1585.376,45.861,-6167.365 under 1584.452,47.861,-6167.748; 1581.845,38.861,-6184.135 under 1580.921,40.861,-6183.752),
    /// its top flush under the upper's block on both faces; no straight cornice of that course lies in it, laid twice; the
    /// arriving stair row keeps its top course of cornices and its block. A 2:1 face rising to the wall side, two courses as
    /// in game.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ASwitchbacksLowerOutcornerStandsFlushUnderTheBlockAbove(int turn)
    {
        var (cornerFloor, other, heading, downhill, foot) = turn == 0
            ? (new Vector3(1584.452f, 49.361f, -6167.748f), new Vector2(1586.300f, -6166.982f), 337.5f, -1, "s+1")
            : (new Vector3(1580.921f, 42.361f, -6183.752f), new Vector2(1582.769f, -6184.517f), 202.5f, 1, "s-2");
        Vector2 corner = new(cornerFloor.x, cornerFloor.z);
        // The face rises square to the way onto the landing, toward its wall side.
        Vector2 uphill = -downhill * StairLayout.Right(heading);
        StairSupport.Walk recorded = StairSupport.WalkOf(Walked(StructurePieceKind.StairFloor, "blackmarble_floor", cornerFloor.x, cornerFloor.y, cornerFloor.z, heading), Kit)!.Value;
        Func<float, float, float> ground = (x, z) => recorded.Underside - 4.275f + 2f * Vector2.Dot(new Vector2(x, z) - corner, uphill);
        string q = downhill > 0 ? "q+1" : "q-1", o = downhill > 0 ? "o+1,0" : "o-1,0";
        List<StructurePiece> walking = Laid(Kit, heading, new[] { "s", "f", "f", q, "f", o, foot }, heading, downhill, cornerFloor, ground);
        List<StructurePiece> laid = StairSupport.Lay(Kit, walking, ground, (x, z) => ground(x, z), width: StairWidth.TwoStairsMetres);
        StairSupport.Walk floor = StairSupport.WalkOf(FloorAt(walking, corner.x, corner.y), Kit)!.Value;
        Assert.Equal(recorded.Underside, floor.Underside, 3);
        // The first square's far row is the landing's two floors in game.
        FloorAt(walking, other.x, other.y);
        var (upperAt, lowerAt, yaw) = turn == 0
            ? (new Vector3(1584.452f, 47.861f, -6167.748f), new Vector3(1585.759f, 45.861f, -6168.289f), 247.5f)
            : (new Vector3(1580.921f, 40.861f, -6183.752f), new Vector3(1582.228f, 38.861f, -6183.211f), 202.5f);
        Assert.True(Has(laid, "blackmarble_outcorner", upperAt, yaw), $"no outcorner at {upperAt} yaw {yaw}");
        Assert.True(Has(laid, "blackmarble_outcorner", lowerAt, yaw), $"no outcorner at {lowerAt} yaw {yaw}: " +
            string.Join(", ", laid.Where(p => p.Prefab == "blackmarble_outcorner").Select(p => $"{p.Position} {p.YawDegrees}")));
        Assert.Equal(2, laid.Count(p => p.Prefab == "blackmarble_outcorner"));
        AssertEachOutcornerStandsFlushUnderTheBlockAbove(laid, 1);
        AssertNoCorniceInAnOutcorner(laid);
        // The arriving row's stair on the downhill side keeps its top course of cornices and its block.
        StructurePiece top = walking.Where(p => p.Kind == StructurePieceKind.StairStep && p.Position.y < cornerFloor.y)
            .OrderByDescending(p => p.Position.y).ThenBy(p => downhill * Vector2.Dot(new Vector2(p.Position.x, p.Position.z), StairLayout.Right(heading))).Last();
        StairSupport.Walk arriving = StairSupport.WalkOf(top, Kit)!.Value;
        Assert.Contains(laid, p => p.Prefab == "blackmarble_out_1" && Vector2.Distance(new Vector2(p.Position.x, p.Position.z), arriving.At(1.5f, 0f)) < 0.01f
            && Mathf.Abs(p.Position.y - (arriving.Underside - 1f)) < 0.01f);
        Assert.Contains(laid, p => p.Prefab == "blackmarble_2x1x1" && Vector2.Distance(new Vector2(p.Position.x, p.Position.z), arriving.At(0.5f, 0f)) < 0.01f
            && Mathf.Abs(p.Position.y - (arriving.Underside - 0.5f)) < 0.01f);
        StoneArchTurnTests.AssertNoSupportStandsInAWalkedPiece(Kit, walking.Concat(laid).ToList());
    }

    /// <summary>
    /// By the game's support rule (<see cref="SupportGraph"/>, black marble losing 1/8 a metre of centre to centre), a
    /// corner's column, stepping in on both faces, holds as many courses hung from the ground as a straight one
    /// (<see cref="StairSupport.MostHungCourses"/>, StairCorniceDepthTests), though each course keeps only 0.68 of the one
    /// under it (centres 2.45 m apart), a straight column 0.71 (2.24 m). A sheer face 6.5 m into the wall side, nothing
    /// under the corner short of it: eight courses, the lowest two touching the face, six hung over them. The column alone,
    /// nothing beside it lending support, and the corner floor on it hold at <see cref="DvergrViaduct.HoldMargin"/> times
    /// marble's least (the floor at 1.20, the top outcorner at 1500 x 0.68^6, about 150); with the staircase round it, more.
    /// A face 7.5 m in (seven hung) the search refuses, and no column is laid.
    /// </summary>
    [Fact]
    public void ACornersColumnHungFromTheGroundHoldsByTheGamesSupportRule()
    {
        var walking = new List<StructurePiece>
        {
            Walked(StructurePieceKind.StairStep, "blackmarble_stair", -1f, 19.5f, -2f, 180f),
            Walked(StructurePieceKind.StairStep, "blackmarble_stair", 1f, 19.5f, -2f, 180f),
            Walked(StructurePieceKind.StairFloor, "blackmarble_floor", -1f, 20f, 0f, 0f),
            Walked(StructurePieceKind.StairFloor, "blackmarble_floor", 1f, 20f, 0f, 0f),
            Walked(StructurePieceKind.StairFloor, "blackmarble_floor", -1f, 20f, 2f, 0f),
            Walked(StructurePieceKind.StairFloor, "blackmarble_floor", 1f, 20f, 2f, 0f),
        };
        Func<float, float, float> ground = (x, z) => x < -5.5f ? 100f : -49f - x;
        List<StructurePiece> laid = StairSupport.Lay(Kit, walking, ground, (x, z) => ground(x, z), width: 4f);
        var corners = laid.Where(p => p.Prefab == "blackmarble_outcorner").OrderByDescending(p => p.Position.y).ToList();
        Assert.Equal(8, corners.Count);
        AssertEachOutcornerStandsFlushUnderTheBlockAbove(laid, 1);
        List<ViaductSupport.Held> alone = StairSupport.Holding(corners.Prepend(walking[5]).ToList(), (x, z) => ground(x, z));
        float[] support = corners.Select(c => alone.Single(h => h.Piece == c).Support).ToArray();
        Assert.Equal(new[] { false, false, false, false, false, false, true, true },
            support.Select(s => s >= SupportGraph.Marble.Max - 0.01f).ToArray());
        foreach (ViaductSupport.Held h in alone)
            Assert.True(h.Share >= DvergrViaduct.HoldMargin, $"{h.Piece.Prefab} at {h.Piece.Position}: support {h.Support:F1} under the margin");
        // Six hung courses keep 1500 x 0.68^6 at the top.
        Assert.InRange(support[0], 145f, 155f);
        foreach (ViaductSupport.Held h in StairSupport.Holding(walking.Concat(laid).ToList(), (x, z) => ground(x, z)))
            Assert.True(h.Share >= DvergrViaduct.HoldMargin, $"{h.Piece.Prefab} at {h.Piece.Position}: support {h.Support:F1} under the margin");

        Func<float, float, float> deeper = (x, z) => x < -6.5f ? 100f : -49f - x;
        Assert.True(StairSupport.Choose(Kit, StairSupport.WalkOf(walking[5], Kit)!.Value, deeper).Refused);
        Assert.Empty(StairSupport.Lay(Kit, walking, deeper, (x, z) => deeper(x, z), width: 4f).Where(p => p.Prefab == "blackmarble_outcorner"));
    }

    /// <summary>
    /// The corner's column steps in on both faces whichever way the corner is turned (every 22.5 degrees), whichever side
    /// the wall is and whichever end of the floor the way comes on at: the high corner of
    /// <see cref="ACornerHeldHighIsAColumnOfOutcornersSteppingIntoTheSlope"/> turned, mirrored across its flight and along it.
    /// Its overhangs face away from the wall side's floor and from the stair.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ACornersColumnStepsInOnBothFacesHoweverItIsTurned(bool wallEast, bool stairAtFarEnd)
    {
        float sx = wallEast ? -1f : 1f, sz = stairAtFarEnd ? -1f : 1f;
        for (int k = 0; k < 16; k++)
        {
            float r = 22.5f * k;
            Vector2 Turn(float x, float z) => StairLayout.Right(r) * x + StairLayout.Forward(r) * z;
            Vector2 Back(float x, float z) => new(Vector2.Dot(new Vector2(x, z), StairLayout.Right(r)), Vector2.Dot(new Vector2(x, z), StairLayout.Forward(r)));
            StructurePiece At(StructurePieceKind kind, string prefab, float x, float y, float z, float yaw)
            {
                Vector2 p = Turn(x, z);
                return Walked(kind, prefab, p.x, y, p.y, StairLayout.Wrap(yaw + r));
            }
            // The base: a 4 m row of stairs from the south onto a square of four floors, the corner floor the far one on the
            // downhill side, the wall on the other; mirrored, the floors keep their heading (a 2 x 2 floor turned 180 is the
            // same floor).
            var walking = new List<StructurePiece>
            {
                At(StructurePieceKind.StairStep, "blackmarble_stair", -1f, 19.5f, -2f * sz, sz > 0 ? 180f : 0f),
                At(StructurePieceKind.StairStep, "blackmarble_stair", 1f, 19.5f, -2f * sz, sz > 0 ? 180f : 0f),
                At(StructurePieceKind.StairFloor, "blackmarble_floor", -1f, 20f, 0f, 0f),
                At(StructurePieceKind.StairFloor, "blackmarble_floor", 1f, 20f, 0f, 0f),
                At(StructurePieceKind.StairFloor, "blackmarble_floor", -1f, 20f, 2f * sz, 0f),
                At(StructurePieceKind.StairFloor, "blackmarble_floor", 1f, 20f, 2f * sz, 0f),
            };
            Func<float, float, float> ground = (x, z) => 12f - sx * Back(x, z).x;
            List<StructurePiece> laid = StairSupport.Lay(Kit, walking, ground, (x, z) => ground(x, z), width: 4f);
            var corners = laid.Where(p => p.Prefab == "blackmarble_outcorner").ToList();
            Assert.True(corners.Count == 4, $"turned {r}, wall east {wallEast}, stair at the far end {stairAtFarEnd}: {corners.Count} outcorners");
            StructurePiece top = corners.OrderByDescending(p => p.Position.y).First();
            Assert.True(Vector2.Distance(new Vector2(top.Position.x, top.Position.z), Turn(sx, 2f * sz)) < 0.01f, $"turned {r}: the top outcorner is off the corner floor's middle");
            Vector2 overhang = StairLayout.Right(top.YawDegrees) + StairLayout.Forward(top.YawDegrees);
            Assert.True(Vector2.Dot(overhang, Turn(sx, 0f)) > 0.5f && Vector2.Dot(overhang, Turn(0f, sz)) > 0.5f,
                $"turned {r}, wall east {wallEast}, stair at the far end {stairAtFarEnd}: the outcorner turned {top.YawDegrees} faces its overhangs in");
            AssertEachOutcornerStandsFlushUnderTheBlockAbove(laid, 1);
            AssertNoCorniceInAnOutcorner(laid);
            StoneArchTurnTests.AssertNoSupportStandsInAWalkedPiece(Kit, walking.Concat(laid).ToList());
        }
    }
}

/// <summary>Stone walls at a corner (in game: the 90 degree wall corner had missing blocks):
/// a landing's open end is walled across, and where that wall meets the wall along the flight the courses interlock, a
/// course ending in a 2x1 turned along the other wall rather than a 1x1, which wall runs through alternating course by
/// course.</summary>
public class StoneWallCornerTests
{
    private static readonly StairKit Stone = StairKit.Stone;

    private static StructurePiece Walked(StructurePieceKind kind, string prefab, float x, float y, float z, float yaw) =>
        new() { Kind = kind, Prefab = prefab, Position = new Vector3(x, y, z), YawDegrees = yaw };

    /// <summary>A wall block's yaw, either way round (each is the same turned half round).</summary>
    private static bool SameYaw(StructurePiece p, float yaw) => Mathf.Abs(StairLayout.Wrap(p.YawDegrees - yaw + 90f) % 180f - 90f) < 1f;

    /// <summary>The wall blocks over a point at a course (centred <paramref name="y"/>).</summary>
    private static List<StructurePiece> Over(IEnumerable<StructurePiece> laid, Vector2 q, float y) => laid.Where(p =>
    {
        if (!p.Prefab.StartsWith("stone_wall_") || Mathf.Abs(p.Position.y - y) > 0.01f) return false;
        BuriedPieces.BoundsOf(p.Prefab, out Vector3 min, out Vector3 max);
        Vector2 d = q - new Vector2(p.Position.x, p.Position.z);
        float x = Vector2.Dot(d, StairLayout.Right(p.YawDegrees)), z = Vector2.Dot(d, StairLayout.Forward(p.YawDegrees));
        return x > min.x && x < max.x && z > min.z && z < max.z;
    }).ToList();

    /// <summary>
    /// A switchback at -1902,6630 (in game: a stair turned 292.5 onto the landing's first floor at -1901.937,211.397,6630.191,
    /// the second floor beside it on its right (uphill) side at -1901.172,6632.039, and the flight back off it; the corner
    /// where the landing's open end met the wall along the flight had its 1x1 closure replaced by hand with a 2x1 "going the
    /// perpendicular direction"), laid as the layout lays its 180 at 4 m: the stair row onto a square of four floors whose far
    /// row is those two floors, a second square beside it on its uphill side, the flight back off that one's side. Walls stand
    /// under the downhill (left) half of the stairs and floors along the flight, and the landing's open end is walled across:
    /// at its corner with the wall along the flight each course has one 2x1 over the corner, never a 1x1, the two walls taking
    /// turns to run through it where both go down; each metre across the end, every course down to the ground under it, has
    /// one block over it; each metre along the downhill half, one on the top course. The ground: 3.5 m under the landing's
    /// downhill edge at its end, rising 1.5 m a metre to the uphill side and a metre a metre back along the flight (as the
    /// in-game courses show: four under the corner, two under the first floor's uphill half); past that the ground stands over
    /// the top course.
    /// </summary>
    [Fact]
    public void ALandingsEndIsWalledAcrossAndBondedAtItsCornerAsLaidByHand()
    {
        Vector2 landing = new(-1901.937f, 6630.191f), along = StairLayout.Forward(292.5f), across = StairLayout.Right(292.5f);
        Func<float, float, float> ground = (x, z) =>
        {
            Vector2 d = new Vector2(x, z) - landing;
            float a = Vector2.Dot(d, along), c = Vector2.Dot(d, across);
            return 208.9f + 1.5f * (c - 0.05f) + Mathf.Max(0f, -0.05f - a);
        };
        List<StructurePiece> walking = BlackMarbleCornerTests.Laid(Stone, 292.5f, new[] { "s", "s", "f", "f", "q-1", "f", "o-1,0" }, 292.5f, -1,
            new Vector3(-1901.937f, 211.397f, 6630.191f), ground);
        BlackMarbleCornerTests.FloorAt(walking, -1901.172f, 6632.039f);
        List<StructurePiece> laid = StairSupport.Lay(Stone, walking, ground, (x, z) => ground(x, z), width: StairWidth.TwoStairsMetres);
        // The top course, under the floors' undersides.
        float top = BlackMarbleCornerTests.FloorAt(walking, landing.x, landing.y).Position.y - 1f;
        // The corner: each course one 2x1 over it, along the flight or across the end, taking turns while the end's wall goes down.
        Vector2 cornerCell = landing + along * 0.5f - across * 0.5f, endCell = landing + along * 0.5f + across * 0.5f;
        int courses = 0;
        bool? before = null;
        for (; Over(laid, cornerCell, top - courses).Count > 0; courses++)
        {
            StructurePiece block = Assert.Single(Over(laid, cornerCell, top - courses));
            Assert.Equal("stone_wall_2x1", block.Prefab);
            Assert.True(SameYaw(block, 202.5f) || SameYaw(block, 292.5f), $"block at {block.Position} turned {block.YawDegrees}");
            bool through = SameYaw(block, 202.5f);
            if (before.HasValue && Over(laid, endCell, top - courses).Count > 0)
                Assert.True(through != before.Value, $"courses {courses - 1} and {courses} both {(through ? "along the flight" : "across the end")}");
            before = through;
        }
        Assert.Equal(4, courses);
        Assert.DoesNotContain(laid, p => p.Prefab == "stone_wall_1x1" && Over(new[] { p }, cornerCell, p.Position.y).Count > 0);
        // The landing's end: each metre across it, every course down to the ground under it, has one block over it.
        foreach (var (c, down) in new[] { (-0.5f, 4), (0.5f, 2), (1.5f, 0), (2.5f, 0) })
        {
            Vector2 q = landing + along * 0.5f + across * c;
            for (int k = 0; k < down; k++)
                Assert.True(Over(laid, q, top - k).Count == 1, $"{Over(laid, q, top - k).Count} blocks at {c} across, course {k}");
            Assert.True(Over(laid, q, top - down).Count == 0, $"a block under the {down} courses at {c} across: {string.Join(", ", Over(laid, q, top - down).Select(p => $"{p.Prefab} {p.Position} {p.YawDegrees}"))}");
        }
        // Along the flight: each metre of the downhill half, from the stair row to the landing's end, has one block on the top course.
        for (float a = -3.5f; a < 1f; a += 1f)
            Assert.True(Over(laid, landing + along * a - across * 0.5f, top).Count == 1, $"{Over(laid, landing + along * a - across * 0.5f, top).Count} blocks at {a} along");
        StoneArchTurnTests.AssertNoSupportStandsInAWalkedPiece(Stone, walking.Concat(laid).ToList());
    }

    /// <summary>
    /// A wall's corner over several courses: three rows of stairs climbing north onto a 4 m floor row whose far end is open, the
    /// ground 1.2 m under all of it, falling a little to the east (the downhill side): the wall under each lane's east half and
    /// the wall across the floor row's far end meet at the north-east corner, five courses deep. Each course has one block
    /// over the corner, never a 1x1: the wall along the flight runs through it on one course, the wall across the end,
    /// turned, the next, and so on down. Across the end one block stands over each of the row's other joints and its far
    /// end too.
    /// </summary>
    [Fact]
    public void AWallsCornerIsBondedCourseByCourseWithNoGapAndNoOneByOne()
    {
        var walking = new List<StructurePiece>();
        foreach (float x in new[] { -1f, 1f })
        {
            for (int i = 0; i < 3; i++)
                walking.Add(Walked(StructurePieceKind.StairStep, "stone_stair", x, 1f + i, 1f + 2f * i, 180f));
            walking.Add(Walked(StructurePieceKind.StairFloor, "stone_floor_2x2", x, 3.5f, 7f, 0f));
        }
        Func<float, float, float> ground = (x, z) => -1.2f - 0.01f * x;
        List<StructurePiece> laid = StairSupport.Lay(Stone, walking, ground, (x, z) => ground(x, z), width: 4f);
        Vector2 corner = new(1.5f, 7.5f), joint = new(-0.5f, 7.5f), mouth = new(-1.5f, 7.5f);
        var through = new List<bool>();
        for (int k = 0; k < 5; k++)
        {
            float y = 2.5f - k;
            StructurePiece block = Assert.Single(Over(laid, corner, y));
            Assert.Equal("stone_wall_2x1", block.Prefab);
            Assert.Single(Over(laid, joint, y));
            Assert.Single(Over(laid, mouth, y));
            // Along the flight (turned 270) or across the end (turned 0).
            Assert.True(SameYaw(block, 270f) || SameYaw(block, 0f), $"block at {block.Position} turned {block.YawDegrees}");
            through.Add(SameYaw(block, 270f));
        }
        Assert.Empty(Over(laid, corner, -2.5f));
        for (int k = 1; k < through.Count; k++)
            Assert.True(through[k] != through[k - 1], $"courses {k - 1} and {k} both {(through[k] ? "along the flight" : "across the end")}");
        // Every metre along each lane's flight wall, every course, has one block over it.
        foreach (float lane in new[] { -0.5f, 1.5f })
            for (int cell = 0; cell < 8; cell++)
            {
                float top = Mathf.Min(3f, 1f + cell / 2);
                for (float y = top - 0.5f; y > -2f; y -= 1f)
                    Assert.True(Over(laid, new Vector2(lane, cell + 0.5f), y).Count == 1, $"lane {lane} cell {cell}, course at {y}");
            }
        StoneArchTurnTests.AssertNoSupportStandsInAWalkedPiece(Stone, walking.Concat(laid).ToList());
    }
}

/// <summary>A staircase laid weathered (StairWear, the Structures.Weathered setting): worn as a location's, some rails gone,
/// nothing anything rests on missing.</summary>
public class StairWearTests
{
    private static List<StructurePiece> Dressed(bool weathered)
    {
        // On a slope a metre under the flight as it climbs, so its kit holds every piece up (StairKit.Dress).
        Func<float, float, float> slope = (x, z) => 0.5f * z - 1f;
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 0f, new[] { 0f, 0f, 0f, 0f, 22.5f, 22.5f, 22.5f, 22.5f, 22.5f, 22.5f },
            StairKit.Stone, slope);
        StairRun run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(plan.End.x, plan.End.z), StairWidth.TwoStairsMetres, plan, StairKit.Stone);
        return StairKit.Stone.Dress(run, slope, (x, z) => slope(x, z), weathered);
    }

    [Fact]
    public void WeatheredSomeRailsAreGoneAndEveryPieceIsWornButNothingAnythingRestsOn()
    {
        List<StructurePiece> whole = Dressed(false), worn = Dressed(true);
        Assert.All(whole, p => Assert.Equal(1f, p.HealthFraction));
        Assert.All(worn, p => Assert.InRange(p.HealthFraction, BridgeLayout.LocationDamageMin, BridgeLayout.LocationDamageMax));
        // Every stair, floor, filler, support and post is still there; only rails went.
        foreach (StructurePieceKind kind in whole.Select(p => p.Kind).Distinct().Where(k => k != StructurePieceKind.Beam))
            Assert.Equal(whole.Count(p => p.Kind == kind), worn.Count(p => p.Kind == kind));
        int rails = whole.Count(p => p.Kind == StructurePieceKind.Beam), left = worn.Count(p => p.Kind == StructurePieceKind.Beam);
        Assert.InRange(left, 1, rails - 1);
        Assert.All(worn.Where(p => p.Kind == StructurePieceKind.Beam), r => Assert.Contains(whole, w => Vector3.Distance(w.Position, r.Position) < 0.001f && w.Prefab == r.Prefab));
    }

    [Fact]
    public void AStaircaseIsWornTheSameWayEveryTime()
    {
        List<StructurePiece> a = Dressed(true), b = Dressed(true);
        Assert.Equal(a.Select(p => (p.Prefab, p.Position, p.HealthFraction)), b.Select(p => (p.Prefab, p.Position, p.HealthFraction)));
    }

    /// <summary>
    /// Weathered black marble staircases also occasionally drop top-only masonry parapet pieces (slopes,
    /// top caps, top floor-edge blocks carrying nothing above them) at <see cref="StairWear.RailLoss"/>, while keeping
    /// every load-bearing lower parapet course so nothing floats and full <see cref="SupportGraph"/> stability holds.
    /// </summary>
    [Fact]
    public void WeatheredBlackMarbleParapetsDropTopOnlyPiecesAndKeepFullSupportStability()
    {
        // Tall elevated black marble flight with a floor landing so parapets have BOTH top-only pieces (slopes, top caps,
        // top floor parapet blocks) AND load-bearing lower parapet courses underneath them.
        Func<float, float, float> slope = (x, z) => 0.5f * z - 3.5f;
        var kinds = new[]
        {
            StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Stair,
            StairPieceKind.Landing, StairPieceKind.Landing,
            StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Stair,
            StairPieceKind.Stair, StairPieceKind.Stair,
        };
        float[] headings = Enumerable.Repeat(0f, kinds.Length).ToArray();
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 0f, headings, StairKit.BlackMarble, slope, kinds);
        StairRun run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(plan.End.x, plan.End.z), StairWidth.TwoStairsMetres, plan, StairKit.BlackMarble);

        List<StructurePiece> whole = StairKit.BlackMarble.Dress(run, slope, (x, z) => slope(x, z), weathered: false);
        List<StructurePiece> worn = StairKit.BlackMarble.Dress(run, slope, (x, z) => slope(x, z), weathered: true);

        // Walking pieces and supports are untouched; some top-only parapet pieces are removed.
        foreach (StructurePieceKind kind in whole.Select(p => p.Kind).Distinct().Where(k => k != StructurePieceKind.Beam))
            Assert.Equal(whole.Count(p => p.Kind == kind), worn.Count(p => p.Kind == kind));

        int wholeParapets = whole.Count(p => p.Kind == StructurePieceKind.Beam && StairRailing.IsParapet(p.Prefab));
        int wornParapets = worn.Count(p => p.Kind == StructurePieceKind.Beam && StairRailing.IsParapet(p.Prefab));
        Assert.InRange(wornParapets, 1, wholeParapets - 1);

        // Every lower 2x2x2 course is kept.
        Assert.Equal(
            whole.Count(p => p.Kind == StructurePieceKind.Beam && p.Prefab == StairRailing.ParapetCoursePrefab),
            worn.Count(p => p.Kind == StructurePieceKind.Beam && p.Prefab == StairRailing.ParapetCoursePrefab));

        // Full SupportGraph structural stability holds across every remaining piece (stairs, floors, supports, and remaining parapets).
        List<StructurePiece> structural = worn.Where(p => p.Kind != StructurePieceKind.Flair).ToList();
        List<ViaductSupport.Held> held = StairSupport.Holding(structural, (x, z) => slope(x, z));
        Assert.All(held, h => Assert.True(h.Share >= DvergrViaduct.HoldMargin,
            $"{h.Piece.Kind} {h.Piece.Prefab} at {h.Piece.Position} weak after weathering: share {h.Share:F2}"));
    }

    /// <summary>
    /// Weathered, a flight off a viaduct's deck of <see cref="StairWear.ShortDeckFlightRises"/> rises
    /// or fewer keeps every parapet piece, each one worn (damaged, never gone); the same flight that is no deck flight, and a
    /// longer deck flight, lose some (<see cref="StairWear.RailLoss"/>).
    /// </summary>
    [Fact]
    public void WeatheredShortDeckFlightKeepsEveryParapetPieceWhileLongerFlightsLoseSome()
    {
        Func<float, float, float> slope = (x, z) => 0.5f * z - 6f;
        int Parapets(List<StructurePiece> pieces) => pieces.Count(p => p.Kind == StructurePieceKind.Beam && StairRailing.IsParapet(p.Prefab));
        (List<StructurePiece> whole, List<StructurePiece> worn) Dressed(int rises, bool deck)
        {
            StairPieceKind[] kinds = Enumerable.Repeat(StairPieceKind.Stair, rises).ToArray();
            StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 0f, new float[rises], StairKit.BlackMarble, slope, kinds);
            StairRun run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(plan.End.x, plan.End.z), StairWidth.TwoStairsMetres, plan, StairKit.BlackMarble);
            // Its top on the deck's edge, the deck's surface there.
            if (deck) run.DeckTop = (new Vector2(plan.End.x, plan.End.z), new Vector2(0f, 1f), plan.End.y);
            return (StairKit.BlackMarble.Dress(run, slope, (x, z) => slope(x, z), weathered: false),
                StairKit.BlackMarble.Dress(run, slope, (x, z) => slope(x, z), weathered: true));
        }

        foreach (int rises in new[] { 3, StairWear.ShortDeckFlightRises })
        {
            var (whole, worn) = Dressed(rises, deck: true);
            Assert.True(Parapets(whole) > 0, $"{rises} rises: no parapet laid");
            Assert.Equal(whole.Select(p => (p.Prefab, p.Position)), worn.Select(p => (p.Prefab, p.Position)));
            Assert.All(worn, p => Assert.InRange(p.HealthFraction, BridgeLayout.LocationDamageMin, BridgeLayout.LocationDamageMax));
            // The same flight, no deck flight: some of its parapet gone.
            var (plainWhole, plainWorn) = Dressed(rises, deck: false);
            Assert.True(Parapets(plainWorn) < Parapets(plainWhole), $"{rises} rises, not off a deck: weathering dropped no parapet piece");
        }
        var (longWhole, longWorn) = Dressed(StairWear.ShortDeckFlightRises + 2, deck: true);
        Assert.InRange(Parapets(longWorn), 1, Parapets(longWhole) - 1);
    }

    [Fact]
    public void WeatheredSettingAppliesToBothBridgeDeckFlightsAndStandaloneStairs()
    {
        Func<float, float, float> slope = (x, z) => 0.5f * z - 2f;
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 0f, new float[2], StairKit.Stone, slope,
            new[] { StairPieceKind.Stair, StairPieceKind.Stair });
        StairRun deckRun = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(plan.End.x, plan.End.z), StairWidth.TwoStairsMetres, plan, StairKit.Stone);
        deckRun.DeckTop = (new Vector2(plan.End.x, plan.End.z), new Vector2(0f, 1f), plan.End.y);
        StairRun plainRun = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(plan.End.x, plan.End.z), StairWidth.TwoStairsMetres, plan, StairKit.Stone);

        var weathered = RoadRules.Default with { Weathered = true };
        var unweathered = RoadRules.Default with { Weathered = false };

        Assert.True(StructureWear.Enabled(weathered));
        Assert.False(StructureWear.Enabled(unweathered));

        try
        {
            RoadNetworkPersistence.NetworkGenerated(weathered);
            List<StructurePiece> weatheredDeck = StairKit.Stone.Dress(deckRun, slope, (x, z) => slope(x, z), weathered: null);
            List<StructurePiece> weatheredPlain = StairKit.Stone.Dress(plainRun, slope, (x, z) => slope(x, z), weathered: null);
            Assert.All(weatheredDeck, p => Assert.InRange(p.HealthFraction, BridgeLayout.LocationDamageMin, BridgeLayout.LocationDamageMax));
            Assert.All(weatheredPlain, p => Assert.InRange(p.HealthFraction, BridgeLayout.LocationDamageMin, BridgeLayout.LocationDamageMax));

            RoadNetworkPersistence.NetworkGenerated(unweathered);
            List<StructurePiece> wholeDeck = StairKit.Stone.Dress(deckRun, slope, (x, z) => slope(x, z), weathered: null);
            List<StructurePiece> wholePlain = StairKit.Stone.Dress(plainRun, slope, (x, z) => slope(x, z), weathered: null);
            Assert.All(wholeDeck, p => Assert.Equal(1f, p.HealthFraction));
            Assert.All(wholePlain, p => Assert.Equal(1f, p.HealthFraction));
        }
        finally
        {
            RoadNetworkPersistence.Reset();
        }
    }
}

/// <summary>A staircase's railing (StairRailing, a hand-built railing prototype): both sides, from one stair in from the road,
/// never across the way on.</summary>
public class StairRailingTests
{
    private static List<StructurePiece> Rails(StairPlan plan, out StairRun run, Vector2? to = null)
    {
        run = StairRun.FromPlan(new Vector2(0f, 0f), to ?? new Vector2(plan.End.x, plan.End.z), StairWidth.TwoStairsMetres, plan, StairKit.Stone);
        return StairRailing.Lay(StairKit.Stone, run.Pieces, run.Ends, (x, z) => -50f);
    }

    [Fact]
    public void EachPostIsSquareToItsPieceAndToTheUpperWhereTwoShareIt()
    {
        // Three stairs north from (0, 0) at 10 m, then three turned 45 degrees; the turn's joint posts are shared by the
        // third stair (below) and the fourth (above, its underside 13 m).
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 10f, new[] { 0f, 0f, 0f, 45f, 45f, 45f }, StairKit.Stone, (x, z) => -50f);
        var posts = Rails(plan, out _).Where(p => p.Prefab == BridgeLayout.RailPostPrefab).ToList();
        Assert.NotEmpty(posts);
        float Bottom(StructurePiece p) => p.Position.y - BridgeLayout.RailHeight / 2f;
        Assert.All(posts.Where(p => Bottom(p) < 12.99f), p => Assert.Equal(0f, p.YawDegrees, 3));
        Assert.All(posts.Where(p => Bottom(p) > 13.01f), p => Assert.Equal(45f, p.YawDegrees, 3));
        // The turn's inner corner (right of the third row's top, half the staircase's width across, (2, 6)) is shared: square
        // to the fourth row, above.
        float half = StairWidth.TwoStairsMetres / 2f;
        StructurePiece inner = Assert.Single(posts, p => Mathf.Abs(Bottom(p) - 13f) < 0.01f && Mathf.Abs(p.Position.x - half) < 0.05f && Mathf.Abs(p.Position.z - 6f) < 0.05f);
        Assert.Equal(45f, inner.YawDegrees, 3);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(90f)]
    public void ALandingLaidOnPastTheRoadsEndHasNoRailTheRoadWouldMeet(float turn)
    {
        // Four stairs north from (0, 0), the road's end at the top of the fourth (0, 8), and a landing of two floor rows on past
        // it, a square, or the square with a row turned on its second row (in game: a top landing railed on its far side, across
        // the road coming onto it). A row turned on the row before it pivots on its corner and lies half over that row
        // (StairLayout.TurnOff, floor on floor): turned on the square's first row it would hang half over the top stair, so the
        // turned row is laid on the second, within the square.
        var s = StairPieceKind.Stair; var f = StairPieceKind.Landing;
        StairPlan plan = turn == 0f
            ? StairLayout.LayFlight(new Vector2(0f, 0f), 10f, new[] { 0f, 0f, 0f, 0f, 0f, 0f }, StairKit.Stone, (x, z) => -50f, new[] { s, s, s, s, f, f })
            : StairLayout.LayFlight(new Vector2(0f, 0f), 10f, new[] { 0f, 0f, 0f, 0f, 0f, 0f, turn }, StairKit.Stone, (x, z) => -50f, new[] { s, s, s, s, f, f, f });
        // The road comes on at the landing's level: the ground past the top stair stands there, the road's surface on it.
        var run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 8f), StairWidth.TwoStairsMetres, plan, StairKit.Stone);
        RoadSpatialGrid.Clear();
        RoadWhere((x, z) => z >= 8f, 14f, -20f, 20f, 0f, 30f);
        List<StructurePiece> rails;
        try { rails = StairRailing.Lay(StairKit.Stone, run.Pieces, run.Ends, (x, z) => z >= 8 ? 14f : -50f); }
        finally { RoadSpatialGrid.Clear(); }
        var level = rails.Where(p => p.Prefab == StairRailing.LevelRailPrefab).ToList();
        Assert.True(level.Count == 0, string.Join(" ", level.Select(p => FormattableString.Invariant($"{p.Position} yaw {p.YawDegrees}"))));
        // Every stair railed both sides, down to the road and up to the landing: a handrail and a lower rail each.
        Assert.Equal(16, rails.Count(p => p.Prefab == BridgeLayout.StairRailPrefab));
    }

    /// <summary>
    /// A railing post is left out as standing wholly in the staircase's supports only where its measured box (wood_pole's,
    /// BuriedPieces.DataOf: 0.4 m square) is, corner by corner: a wall course whose face runs 0.15 m inside a post's middle
    /// leaves half of it clear, and the post is laid.
    /// </summary>
    [Fact]
    public void APostHalfInAWallIsLaid()
    {
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 10f, Enumerable.Repeat(0f, 6).ToList(), StairKit.Stone, (x, z) => -50f);
        var run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(plan.End.x, plan.End.z), StairWidth.TwoStairsMetres, plan, StairKit.Stone);
        List<StructurePiece> open = StairRailing.Lay(StairKit.Stone, run.Pieces, run.Ends, (x, z) => -50f);
        StructurePiece post = open.Where(p => p.Prefab == BridgeLayout.RailPostPrefab).OrderBy(p => p.Position.y).ElementAt(4);
        Assert.Equal(0f, post.YawDegrees, 3);
        float bottom = post.Position.y - BridgeLayout.RailHeight * 0.5f;
        // A 2 x 1 x 2 course over the post's whole height, its face 0.15 m inside the post's middle along x.
        var course = new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "stone_floor_2x2",
            Position = new Vector3(post.Position.x + 1f - 0.15f, bottom + 0.5f, post.Position.z) };
        List<StructurePiece> walled = StairRailing.Lay(StairKit.Stone, run.Pieces, run.Ends, (x, z) => -50f, new[] { course });
        Assert.Contains(walled, p => p.Prefab == BridgeLayout.RailPostPrefab && Vector3.Distance(p.Position, post.Position) < 0.01f);
        // Wholly inside it (its face 0.25 m past the post's middle): left out.
        course.Position = new Vector3(post.Position.x + 1f - 0.25f, bottom + 0.5f, post.Position.z);
        List<StructurePiece> inside = StairRailing.Lay(StairKit.Stone, run.Pieces, run.Ends, (x, z) => -50f, new[] { course });
        Assert.DoesNotContain(inside, p => p.Prefab == BridgeLayout.RailPostPrefab && Vector3.Distance(p.Position, post.Position) < 0.01f);
    }

    [Fact]
    public void AStraightFlightIsRailedOnBothSidesRightDownToTheRoad()
    {
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 10f, Enumerable.Repeat(0f, 6).ToList(), StairKit.Stone, (x, z) => -50f);
        List<StructurePiece> rails = Rails(plan, out _);
        var sloped = rails.Where(p => p.Prefab == BridgeLayout.StairRailPrefab).ToList();
        // Six stairs, every one railed (the end ones too, standing clear of the ground): two rails each side, the
        // handrail a metre over the walking line and the lower rail a metre under it.
        Assert.Equal(24, sloped.Count);
        Assert.Equal(12, sloped.Count(p => p.Position.x > 0.9f));
        Assert.Equal(12, sloped.Count(p => p.Position.x < -0.9f));
        // Its posts on its two outer sides, half its width out (none on the line between its lanes: StairLanes).
        Assert.All(rails.Where(p => p.Prefab == BridgeLayout.RailPostPrefab), p => Assert.Equal(StairWidth.TwoStairsMetres / 2f, Mathf.Abs(p.Position.x), 3));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(22.5f)]
    [InlineData(45f)]
    [InlineData(-90f)]
    public void NoRailCrossesTheWayFromOnePieceToTheNext(float turn)
    {
        var s = StairPieceKind.Stair; var f = StairPieceKind.Landing;
        float t = StairLayout.Wrap(turn);
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 10f, new[] { 0f, 0f, 0f, 0f, t, t, t }, StairKit.Stone, (x, z) => -50f,
            new[] { s, s, s, f, s, s, s });
        List<StructurePiece> rails = Rails(plan, out StairRun run);
        // The way on: each walked piece's middle to the next's, through a turn's wedge filler as laid.
        var walked = run.Pieces.Where(p => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller)
            .Select(p => StairSupport.WalkOf(p, StairKit.Stone)!.Value).ToList();
        for (int i = 1; i < walked.Count; i++)
        {
            Vector2 a = walked[i - 1].At(walked[i - 1].Depth / 2f, 0f), b = walked[i].At(walked[i].Depth / 2f, 0f);
            foreach (StructurePiece rail in rails.Where(p => p.Prefab is StairRailing.LevelRailPrefab or StairRailing.ShortRailPrefab))
            {
                Vector2 c = new(rail.Position.x, rail.Position.z), d = StairLayout.Right(rail.YawDegrees);
                Assert.False(Crosses(a, b, c - d, c + d), $"rail at {rail.Position} yaw {rail.YawDegrees} crosses the way {a} -> {b}");
            }
        }
    }

    [Fact]
    public void AWalkwayJoggedFortyFiveDegreesIsRailedOnTheInsideOfEachJog()
    {
        // In game: a cave's approach at 1578,6933 (-> 1598.44,6918.11): three stairs up east-south-east from
        // 1577.996,153.226,6934.286 onto a walkway of floors, kinked east and back, then jogged south-south-east and back, each
        // jog's floors pivoting on their shared outer corner and overlapping on the inside; then a stair up south onto a top
        // floor. Its jogs stood open on their insides, railed there by hand. Laid here as the layout lays it at 4 m from that
        // first stair's foot.
        var s = StairPieceKind.Stair; var f = StairPieceKind.Landing;
        StairRun run = Laid(new Vector2(1578.08f, 6933.43f), new Vector2(1598.44f, 6918.11f), StairFoot(1577.996f, 6934.286f, 247.5f), 153.226f,
            new[] { 67.5f, 67.5f, 112.5f, 112.5f, 112.5f, 112.5f, 90f, 112.5f, 112.5f, 157.5f, 157.5f, 157.5f, 157.5f, 112.5f, 112.5f, 180f, 225f },
            new[] { s, s, s, f, f, f, f, f, f, f, f, f, f, f, f, s, f });
        List<StructurePiece> rails = Railing(run);
        List<StairSupport.Walk> rows = RowWalks(run);
        // The jog south-south-east (turned right, its inside the right) and the jog back (turned left, its inside the left):
        // the inside of each railed without a break at both heights, from the first row's inner back corner along its edge to
        // where the next row's edge runs on out of it and along that to its inner far corner, rail to rail and post to post.
        foreach (var (before, side) in new[] { (8, 1f), (12, -1f) })
        {
            StairSupport.Walk a = rows[before], b = rows[before + 1];
            float surface = a.Surface(0f, StairKit.Stone);
            foreach (float y in new[] { surface, surface + 1f })
                AssertRailedBetween(rails, y, a.At(0f, side * a.Across / 2f), b.At(b.Depth, side * b.Across / 2f));
        }
    }

    [Fact]
    public void ABlackMarbleTurnFloorJoggedFortyFiveDegreesIsRailedOnTheInsideOfTheJog()
    {
        // In game: a black marble staircase's foot at 8872,-88 (-> 8856,-112): two stairs down south onto a floor, a second
        // floor jogged 45 degrees south-west overlapping it, its turn's filler floor, and the next flight turned square up
        // north-west, its top stair's top at 8866.877,40.073,-88.659; the jog stood open on its inside, railed there by hand.
        // Laid here as the layout lays it at 4 m, walked down from that top: the flight, the square of floors off whose side
        // the jogged floor row lies, turned on the second of two floor rows (the row a floor row turns on), and the two stairs.
        StairRun run = LaidDown(new Vector2(8872f, -88f), new Vector2(8856f, -112f), new Vector2(8866.877f, -88.659f), 40.073f, 157.5f,
            StairPieceKind.Stair, new[] { "s", "s", "s-1", "f", "f", "q-1", "f-2", "f", "s", "s" }, StairKit.BlackMarble);
        run.Kit = StairKit.BlackMarble;
        List<StructurePiece> rails = Railing(run, StairKit.Stone);
        List<StairSupport.Walk> rows = RowWalks(run, StairKit.BlackMarble);
        // The floor row heading south and the row jogged south-west on it (turned right, its inside the right): the inside
        // railed without a break at both heights, from the first's inner back corner to the jogged row's inner far corner.
        StairSupport.Walk a = rows[3], b = rows[4];
        Assert.Equal(45f, Mathf.DeltaAngle(a.Heading, b.Heading), 3);
        float surface = a.Surface(0f, StairKit.Stone);
        foreach (float y in new[] { surface, surface + 1f })
            AssertRailedBetween(rails, y, a.At(0f, a.Across / 2f), b.At(b.Depth, b.Across / 2f));
    }

    [Fact]
    public void AnEndRowOfFloorsIsRailedOnItsSidesUnlessItIsFlushWithTheGroundAllRound()
    {
        // In game, one rule at both kinds of end: a black marble staircase's top floor at -5381.3,5362.0 where the road carries
        // on; and a cave's approach's last floor at 5046.8,-5892.6 on the cave's landing, the ground round it 0.4-0.7 m under it.
        // Laid here as the layout lays each at 4 m from its first recorded stair. A 4 m staircase's end row is left straight on
        // alone (StairRailing.EndRows): with the ground round it 0.76 m under its walk, both its sides are railed; flush with
        // the ground all round (StairRailing.FlushAllRound), both are open.
        var s = StairPieceKind.Stair; var f = StairPieceKind.Landing;
        StairRun road = Laid(new Vector2(-5392f, 5352f), new Vector2(-5380.9f, 5364.4f), StairFoot(-5382.020f, 5360.114f, 202.5f), 62.596f,
            new[] { 22.5f, 22.5f }, new[] { s, f }, StairKit.BlackMarble);
        road.Kit = StairKit.BlackMarble;
        StairRun cave = Laid(new Vector2(5056.35f, -5918.65f), new Vector2(5047.49f, -5893.35f), StairFoot(5042.954f, -5890.229f, 270f), 253.759f,
            new[] { 90f, 135f, 135f }, new[] { s, s, f });
        cave.KeepsLocationRocks = true;
        foreach (var (run, name) in new[] { (road, "road's end"), (cave, "cave's landing") })
        {
            StairKit kit = run.Kit ?? StairKit.Stone;
            StairSupport.Walk end = RowWalks(run, kit).Last();
            float surface = end.Surface(0f, StairKit.Stone);
            Vector2 at = end.At(end.Depth / 2f, 0f);
            Func<int, int, float> Round(float under) => (x, z) => Vector2.Distance(new Vector2(x, z), at) <= 6f ? surface - under : surface - 20f;
            List<StructurePiece> under = Railing(run, StairKit.Stone, Round(0.76f));
            foreach (float y in new[] { surface, surface + 1f })
                foreach (float side in new[] { -1f, 1f })
                    AssertSideRailed(under, end, side, y);
            List<StructurePiece> flush = Railing(run, StairKit.Stone, Round(0f));
            foreach (float side in new[] { -1f, 1f })
            {
                Vector2 mid = end.At(end.Depth / 2f, side * end.Across / 2f);
                Assert.DoesNotContain(flush, r => r.Prefab is StairRailing.LevelRailPrefab or StairRailing.ShortRailPrefab
                    && Vector2.Distance(new Vector2(r.Position.x, r.Position.z), mid) < 0.6f && r.Position.y >= surface - 0.05f);
            }
        }
    }

    // Staircases laid as in game, piece by piece, and the rails placed by hand to show
    // what was missing, each found in what the kit lays (StairKit.Dress, so the railing is judged as it is built).

    private static StructurePiece Walked(StructurePieceKind kind, string prefab, float x, float y, float z, float yaw) =>
        new() { Kind = kind, Prefab = prefab, Position = new Vector3(x, y, z), YawDegrees = yaw };

    private static StructurePiece Step(float x, float y, float z, float yaw, string prefab = "stone_stair") =>
        Walked(StructurePieceKind.StairStep, prefab, x, y, z, yaw);

    /// <summary>A flight of <paramref name="count"/> stairs as the layout lays them: the first at (x, y, z), each next a run on
    /// up its heading and a rise higher.</summary>
    private static IEnumerable<StructurePiece> Flight(float x, float y, float z, float yaw, int count, string prefab = "stone_stair")
    {
        Vector2 on = StairLayout.Forward(StairLayout.Wrap(yaw + 180f)) * StairLayout.PieceRun;
        for (int i = 0; i < count; i++) yield return Step(x + on.x * i, y + i * StairLayout.PieceRise, z + on.y * i, yaw, prefab);
    }

    /// <summary>A 4 m staircase's row for each of <paramref name="pieces"/>, laid on one centre line: its two 2 m lanes a metre either side of the piece's
    /// middle, across its heading (<paramref name="yaw"/> the stairs' yaw).</summary>
    private static IEnumerable<StructurePiece> Lanes(IEnumerable<StructurePiece> pieces, float yaw)
    {
        Vector2 across = StairLayout.Right(StairLayout.Wrap(yaw + 180f));
        foreach (StructurePiece p in pieces)
            foreach (float side in new[] { -1f, 1f })
                yield return Walked(p.Kind, p.Prefab, p.Position.x + across.x * side, p.Position.y, p.Position.z + across.y * side, p.YawDegrees);
    }

    /// <summary>A 4 m staircase from <paramref name="from"/> to <paramref name="to"/> as the layout lays it (StairLayout.LayFlight at
    /// StairWidth.TwoStairsMetres): its first row's back edge's middle at <paramref name="foot"/> and
    /// <paramref name="height"/>, a row on each of <paramref name="headings"/> (a stair, or the kind <paramref name="kinds"/>
    /// gives), each turn's wedge filled as the layout fills it.</summary>
    private static StairRun Laid(Vector2 from, Vector2 to, Vector2 foot, float height, float[] headings, StairPieceKind[]? kinds = null,
        StairKit? kit = null)
    {
        StairKit k = kit ?? StairKit.Stone;
        StairPlan plan = StairLayout.LayFlight(foot, height, headings, k, (x, z) => -50f, kinds);
        return StairRun.FromPlan(from, to, StairWidth.TwoStairsMetres, plan, k);
    }

    /// <summary>A 4 m staircase walked down from its top row (StairLayout.LayDownForTests at StairWidth.TwoStairsMetres): the top
    /// row's far edge's middle at <paramref name="top"/> and <paramref name="height"/> (its underside), walked down
    /// <paramref name="heading"/>, then <paramref name="moves"/> as the search makes them (a square turn off a square floor's
    /// side, the 180 as two), the run laid foot first.</summary>
    private static StairRun LaidDown(Vector2 from, Vector2 to, Vector2 top, float height, float heading, StairPieceKind kind,
        IReadOnlyList<string> moves, StairKit? kit = null)
    {
        StairKit k = kit ?? StairKit.Stone;
        var start = new StairContinuation(top, heading, height, kind, 1);
        StairPlan plan = StairLayout.LayDownForTests(start, moves, StairWidth.TwoStairsMetres, k, (x, z) => -50f);
        return StairRun.FromPlan(from, to, StairWidth.TwoStairsMetres, plan, k);
    }

    /// <summary>The back edge's middle of a stair recorded at (<paramref name="x"/>, <paramref name="z"/>) turned
    /// <paramref name="yaw"/>: where a flight laid up from it starts.</summary>
    private static Vector2 StairFoot(float x, float z, float yaw) =>
        new Vector2(x, z) - StairLayout.Forward(StairLayout.Wrap(yaw + 180f)) * (StairLayout.PieceRun / 2f);

    /// <summary>Each row of <paramref name="run"/>'s stairs and floors walked as one walk across its lanes (StairLanes.Rows,
    /// StairLanes.Joined), in the order laid.</summary>
    private static List<StairSupport.Walk> RowWalks(StairRun run, StairKit? kit = null)
    {
        List<StructurePiece> walked = run.Pieces.FindAll(p => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor);
        List<StairSupport.Walk> walks = walked.ConvertAll(p => StairSupport.WalkOf(p, kit ?? StairKit.Stone)!.Value);
        return StairLanes.Rows(walks, run.Width).ConvertAll(r => StairLanes.Joined(walks, r));
    }

    /// <summary>Whether <paramref name="rails"/> hold <paramref name="prefab"/> at <paramref name="at"/> and height
    /// <paramref name="y"/>, as <see cref="AssertHas"/>.</summary>
    private static void AssertHas(List<StructurePiece> rails, string prefab, Vector2 at, float y, float yaw, float symmetry = 360f) =>
        AssertHas(rails, prefab, at.x, y, at.y, yaw, symmetry);

    /// <summary>The railing <paramref name="kit"/> lays over <paramref name="run"/>, on finished ground
    /// <paramref name="ground"/> (far below by default), round the supports it lays (StairKit.Dress's railing, read whether
    /// or not the support rule would let the kit build the staircase: these layouts are the railing's, hung in the air).</summary>
    internal static List<StructurePiece> Railing(StairRun run, StairKit? kit = null, Func<int, int, float>? ground = null,
        IReadOnlyList<StructurePiece>? beside = null, Func<float, float, float>? natural = null)
    {
        Func<int, int, float> finished = ground ?? ((x, z) => -50f);
        StairKit k = kit ?? StairKit.Stone;
        List<StructurePiece> walking = run.Pieces.FindAll(p => p.Kind != StructurePieceKind.StairSupport);
        // At the run's width, as StairKit.Dress lays it.
        List<StructurePiece> supports = StairSupport.Lay(k, walking, natural ?? ((x, z) => finished(Mathf.FloorToInt(x), Mathf.FloorToInt(z))), finished,
            width: run.Width);
        return StairRailing.Lay(k, walking, run.Ends, finished, supports, beside, width: run.Width)
            .Where(p => p.Kind is StructurePieceKind.Beam or StructurePieceKind.Post).ToList();
    }

    /// <summary>A road's surface stored at <paramref name="height"/> where <paramref name="level"/> holds, over the box from
    /// (<paramref name="minX"/>, <paramref name="minZ"/>) to (<paramref name="maxX"/>, <paramref name="maxZ"/>): roads running
    /// east-west every half metre, each point kept where the ground is level a metre and a half round it, so the road's half
    /// width reaches at most half a metre past where it is. For a fixture that had the road as ground level with the floor: a
    /// wide staircase's end row's side opens where the road's surface is level with it (StairEnds.RoadLevelPast),
    /// not on level ground. Cleared with RoadSpatialGrid.Clear.</summary>
    private static void RoadWhere(Func<float, float, bool> level, float height, float minX, float maxX, float minZ, float maxZ)
    {
        bool Inside(float x, float z) => level(x, z) && level(x - 1.5f, z) && level(x + 1.5f, z) && level(x, z - 1.5f) && level(x, z + 1.5f);
        void Commit(List<Vector2> points)
        {
            if (points.Count >= 2)
                RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(points, points.Select(_ => height).ToList(),
                    RoadConstants.RoadWidth, 15f, false));
        }
        for (float z = minZ; z <= maxZ + 0.001f; z += 0.5f)
        {
            var points = new List<Vector2>();
            for (float x = minX; x <= maxX + 0.001f; x += 0.5f)
            {
                if (Inside(x, z)) { points.Add(new Vector2(x, z)); continue; }
                Commit(points);
                points = new List<Vector2>();
            }
            Commit(points);
        }
    }

    /// <summary>Whether <paramref name="rails"/> hold <paramref name="prefab"/> at (x, y, z) within 5 cm, turned
    /// <paramref name="yaw"/> within a degree, a piece looking the same every <paramref name="symmetry"/> degrees.</summary>
    private static bool Has(List<StructurePiece> rails, string prefab, float x, float y, float z, float yaw, float symmetry = 360f) =>
        rails.Any(p => p.Prefab == prefab && Vector3.Distance(p.Position, new Vector3(x, y, z)) < 0.05f
            && Mathf.Abs(((p.YawDegrees - yaw + symmetry / 2f) % symmetry + symmetry) % symmetry - symmetry / 2f) < 1f);

    private static void AssertHas(List<StructurePiece> rails, string prefab, float x, float y, float z, float yaw, float symmetry = 360f) =>
        Assert.True(Has(rails, prefab, x, y, z, yaw, symmetry), FormattableString.Invariant($"no {prefab} at ({x}, {y}, {z}) yaw {yaw}"));

    private static void AssertHasNone(List<StructurePiece> rails, float x, float y, float z) =>
        Assert.DoesNotContain(rails, p => Vector3.Distance(p.Position, new Vector3(x, y, z)) < 0.05f);

    /// <summary>Re-maps a Stone stair run's walking pieces onto another same-geometry kit (e.g. BlackMarble) for railing comparison.</summary>
    private static StairRun AsKit(StairRun run, StairKit kit)
    {
        var copy = new StairRun { From = run.From, To = run.To, FromMeet = run.FromMeet, ToMeet = run.ToMeet, Width = run.Width, Kit = kit };
        copy.Pieces.AddRange(AsKitPieces(run.Pieces, kit));
        return copy;
    }

    private static List<StructurePiece> AsKitPieces(IReadOnlyList<StructurePiece> pieces, StairKit kit) =>
        pieces.Select(p => new StructurePiece
        {
            Kind = p.Kind,
            Position = p.Position,
            YawDegrees = p.YawDegrees,
            Prefab = p.Prefab switch
            {
                "stone_stair" => kit.Stair,
                "stone_floor_2x2" => kit.Floor,
                "stone_wall_2x1" => kit.WallStretcher ?? p.Prefab,
                "stone_wall_1x1" => kit.WallHeader ?? p.Prefab,
                _ => p.Prefab,
            },
        }).ToList();

    /// <summary>A staircase as the game saved it and its ground (Fixtures/stair-ends-*.txt: run, meets, pieces, ground rows).</summary>
    private static (StairRun run, Func<int, int, float> ground) SavedStaircase(string name)
    {
        var run = new StairRun();
        var vertices = new Dictionary<(int, int), float>();
        static float F(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
        foreach (string line in System.IO.File.ReadAllLines(System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", name)))
        {
            string[] f = line.Split(',');
            switch (f[0])
            {
                case "run": run.From = new Vector2(F(f[1]), F(f[2])); run.To = new Vector2(F(f[3]), F(f[4])); run.Width = F(f[5]); run.KeepsLocationRocks = f[6] == "True"; break;
                case "meets": run.FromMeet = new Vector2(F(f[1]), F(f[2])); run.ToMeet = new Vector2(F(f[3]), F(f[4])); break;
                case "piece": run.Pieces.Add(Walked((StructurePieceKind)Enum.Parse(typeof(StructurePieceKind), f[1]), f[2], F(f[3]), F(f[4]), F(f[5]), F(f[6]))); break;
                case "ground": vertices[((int)F(f[1]), (int)F(f[2]))] = F(f[3]); break;
            }
        }
        return (run, (x, z) => vertices.TryGetValue((x, z), out float h) ? h : float.NaN);
    }

    [Fact]
    public void AFlightIsRailedRightDownToItsFootFloorAndUpToItsTopFloor()
    {
        // A staircase down onto a stone tower's landing (StoneTowerRuins05, -1916.8,6724.3), as the game saved it, on its
        // finished ground (stair-ends-l.txt), without a second top floor (one floor onto its road).
        // Its lowest stair (yaw 270) steps down through a turn's 2 x 2 filler onto its foot floor on the landing: its north
        // side over ground 0.3 m under its walking line, its south side over a drop of 2-3 m. Its top stair (yaw 247.5) steps
        // up through a turn's fillers onto its top floor: one side over ground 0.45 m under it, the other over a drop of 3.7 m.
        // Left open on their sides over the ground near walking height, both were railed again by hand ("the bottom step ...
        // probably doesn't need the one set of railings that is mostly level" was a mistake): a flight is railed right down to
        // and up to its end floors.
        var (run, ground) = SavedStaircase("stair-ends-l.txt");
        run.Pieces.RemoveAt(run.Pieces.Count - 1);
        List<StructurePiece> rails = Railing(run, ground: ground);
        foreach (float y in new[] { 276.940f, 277.940f })
        {
            // The lowest stair, railed on both sides as built by hand: two sloped rails on its north side as on its south...
            AssertHas(rails, BridgeLayout.StairRailPrefab, -1901.090f, y, 6716.517f, 0f, 180f);
            AssertHas(rails, BridgeLayout.StairRailPrefab, -1901.090f, y, 6714.517f, 0f, 180f);
            // ...and the end floor itself open on its side over the tower's level ground, as it was.
            AssertHasNone(rails, -1904.090f, y, 6717.517f);
        }
        // The post at the stair's foot on that side, where the floor's rail meets it (added by hand at -1902.09,6716.52).
        Assert.Contains(rails, p => p.Prefab == BridgeLayout.RailPostPrefab && Vector3.Distance(p.Position, new Vector3(-1902.090f, 277.440f, 6716.517f)) < 0.05f);
        // The top stair, railed on both its sides.
        Vector2 top = new(-1872.3174f, 6729.7515f), across = StairLayout.Right(67.5f);
        foreach (float side in new[] { 1f, -1f })
        {
            Vector2 at = top + across * side;
            foreach (float y in new[] { 290.940f, 291.940f })
                AssertHas(rails, BridgeLayout.StairRailPrefab, at.x, y, at.y, 337.5f, 180f);
        }
    }

    [Fact]
    public void ATopStairUnderTheLipIsRailedBesideTheBank()
    {
        // In game: a mountain cave's approach (MountainCave02, foot -799.1,7489.1, top -781.6,7486.0), its top: a flight
        // climbing south-east from -785.873,162.769,7489.068, a turn's filler, one stair east-south-east and the top floor.
        // The bank rises beside the stairs' north-east side under the lip, the ground falls away on the other. The top stair
        // stood open on its bank side, the flight's rail stopping a stair short of the top floor: "the railing on the stairs
        // near the top could use 1 more leg ... it isn't level, we have a 2x2 block landing at the end". Laid here as the
        // layout lays it at 4 m from that first stair's foot.
        StairRun run = Laid(new Vector2(-799.1f, 7489.1f), new Vector2(-781.6f, 7486.0f), StairFoot(-785.8725f, 7489.0675f, 315f), 162.769f,
            new[] { 135f, 135f, 112.5f, 112.5f }, new[] { StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Landing });
        run.KeepsLocationRocks = true;
        StairSupport.Walk stair = RowWalks(run)[2];
        Vector2 middle = stair.At(stair.Depth / 2f, 0f), bank = -StairLayout.Right(112.5f);
        float edge = stair.Across / 2f;
        // The bank: level with the top stair's middle out to its row's north-east edge, rising on past it; far under elsewhere.
        float Ground(int x, int z)
        {
            float off = Vector2.Dot(new Vector2(x, z) - middle, bank);
            return off > edge ? 165.2f + (off - edge) * 0.8f : off < -edge ? 150f : 164.8f;
        }
        List<StructurePiece> rails = Railing(run, ground: Ground);
        // The top stair railed on its bank side, on its row's outer edge, at both heights.
        foreach (float y in new[] { stair.Underside, stair.Underside + 1f })
            AssertHas(rails, BridgeLayout.StairRailPrefab, middle + bank * edge, y, 22.5f, 180f);
        // Its post at the top floor's corner.
        Vector2 corner = stair.At(stair.Depth, -edge);
        Assert.Contains(rails, p => p.Prefab == BridgeLayout.RailPostPrefab
            && Vector3.Distance(p.Position, new Vector3(corner.x, stair.Underside + 1.5f, corner.y)) < 0.05f);
    }

    [Fact]
    public void ARestBetweenTwoFlightsIsRailedOnLevelSidesAsTheFlightsAre()
    {
        // A black marble road staircase (1520,-6072 -> 1536,-6072) as laid in game, on that centre line as a 4 m staircase: the
        // flight climbing east-south-east onto a floor at its recorded end, then on past it, a stair and its top floor (the end
        // read in game at 1539.0,41.00,-6073.2).
        // The floor is a rest between two flights, not an end: in game it stood open along both its sides with the flights
        // either side railed. Railed as the flights are, whatever the drop: here the ground level with it on both sides.
        var run = new StairRun { From = new Vector2(1520f, -6072f), To = new Vector2(1536f, -6072f), Width = StairWidth.TwoStairsMetres,
            FromMeet = new Vector2(1520f, -6072f), ToMeet = new Vector2(1538.5251f, -6072.971f) };
        run.Pieces.AddRange(Lanes(new[]
        {
            Step(1532.5198f, 38f, -6070.4844f, 292.5f, "blackmarble_stair"),
            Step(1534.3676f, 39f, -6071.2495f, 292.5f, "blackmarble_stair"),
            Walked(StructurePieceKind.StairFloor, "blackmarble_floor", 1536.2153f, 39.5f, -6072.0146f, 112.5f),
            Step(1538.0630f, 40f, -6072.7800f, 292.5f, "blackmarble_stair"),
            Walked(StructurePieceKind.StairFloor, "blackmarble_floor", 1539.9108f, 40.5f, -6073.5454f, 112.5f),
        }, 292.5f));
        Vector2 rest = new(1536.2153f, -6072.0146f), across = StairLayout.Right(112.5f);
        // Level with the rest (its top 40.0) beside both its sides, else far under.
        float Ground(int x, int z) => Vector2.Distance(new Vector2(x, z), rest + across * 2.5f) < 1.6f
            || Vector2.Distance(new Vector2(x, z), rest - across * 2.5f) < 1.6f ? 39.9f : 20f;
        List<StructurePiece> rails = Railing(run, StairKit.Stone, Ground);
        foreach (float side in new[] { 1f, -1f })
        {
            Vector2 middle = rest + across * 2f * side;
            foreach (float y in new[] { 40f, 41f })
                AssertHas(rails, StairRailing.LevelRailPrefab, middle.x, y, middle.y, 22.5f, 180f);
        }
    }

    [Fact]
    public void EveryFlightRailHasALowerRailAMetreUnderIt()
    {
        // The tower 2 approach (StoneTowerRuins05_leet, -1917,6724): the flight's centre line through stairs 40007 and 40008 at
        // yaw 112.5, one more either side, as a 4 m staircase: a lane a metre either side of that line.
        var run = new StairRun { From = new Vector2(-1925f, 6707f), To = new Vector2(-1938f, 6713f), Width = StairWidth.TwoStairsMetres };
        run.Pieces.AddRange(Lanes(Flight(-1928.983f, 260.813f, 6709.169f, 112.5f, 4), 112.5f));
        List<StructurePiece> rails = Railing(run);
        // The kit's handrails on the row's two outer edges, a metre further out than a single lane's, and the lower rails a metre
        // under each, both sides.
        Vector2 across = StairLayout.Right(292.5f);
        foreach (var (x, y, z, side) in new[] { (-1931.214f, 262.813f, 6709.010f, -1f), (-1933.061f, 263.813f, 6709.775f, -1f),
                     (-1930.448f, 262.813f, 6710.858f, 1f), (-1932.296f, 263.813f, 6711.623f, 1f) })
        {
            Vector2 at = new Vector2(x, z) + across * side;
            AssertHas(rails, BridgeLayout.StairRailPrefab, at.x, y, at.y, 202.5f);
            AssertHas(rails, BridgeLayout.StairRailPrefab, at.x, y - 1f, at.y, 202.5f);
        }
        // Every sloped rail has its twin, a metre under or over it, and none stands on the line between the lanes (2 m off the centre line).
        var sloped = rails.Where(p => p.Prefab == BridgeLayout.StairRailPrefab).ToList();
        Assert.Equal(16, sloped.Count);
        Assert.All(sloped, r => Assert.True(Mathf.Abs(Vector2.Dot(new Vector2(r.Position.x + 1928.983f, r.Position.z - 6709.169f), across)) > 1.9f, $"rail at {r.Position} is on the line between the lanes"));
        Assert.All(sloped, r => Assert.Contains(sloped, t => Vector2.Distance(new Vector2(t.Position.x, t.Position.z), new Vector2(r.Position.x, r.Position.z)) < 0.01f
            && Mathf.Abs(Mathf.Abs(t.Position.y - r.Position.y) - BridgeLayout.RailHeight) < 0.01f));
    }

    [Fact]
    public void AnEndStepInTheGroundHasNoRailingWhichStartsAtTheFirstStepStandingClear()
    {
        // The foot of the MountainCave02 approach (-3008,-1792; staircase -3006.11,-1748.94 -> -3010.32,-1782.8) as a 4 m
        // staircase on that centre line: its first row's underside at 110.468, the finished ground 111.44 over it and beside it on
        // both sides (its rails lay in the snow); the ground falls away under the next.
        var run = new StairRun { From = new Vector2(-3006.11f, -1748.94f), To = new Vector2(-3020f, -1755f), Width = StairWidth.TwoStairsMetres };
        run.Pieces.AddRange(Lanes(Flight(-3005.183f, 110.468f, -1748.560f, 67.5f, 4), 67.5f));
        var first = new Vector2(-3005.183f, -1748.560f);
        List<StructurePiece> rails = Railing(run, ground: (x, z) => Vector2.Distance(new Vector2(x, z), first) < 5f ? 111.44f : 100f);
        // The rails stand on the row's outer edges, a metre further out than a single lane's.
        Vector2 across = StairLayout.Right(247.5f);
        Vector2 Out(float x, float z)
        {
            var p = new Vector2(x, z);
            return p + across * Math.Sign(Vector2.Dot(p - first, across));
        }
        // Its rails lay in the snow, at the ground (111.468 and their posts); none now, nor any under them.
        foreach (float y in new[] { 111.468f, 110.468f })
        {
            Vector2 a = Out(-3004.801f, -1749.484f), b = Out(-3005.566f, -1747.636f);
            AssertHasNone(rails, a.x, y, a.y);
            AssertHasNone(rails, b.x, y, b.y);
        }
        Assert.DoesNotContain(rails, p => p.Position.y < 111.468f);
        // The second stair is railed both sides from its foot, where the first stair's top was, posts and all.
        Vector2 left = Out(-3006.649f, -1750.249f), right = Out(-3007.414f, -1748.401f);
        AssertHas(rails, BridgeLayout.StairRailPrefab, left.x, 112.468f, left.y, 157.5f);
        AssertHas(rails, BridgeLayout.StairRailPrefab, right.x, 112.468f, right.y, 157.5f);
        AssertHas(rails, BridgeLayout.StairRailPrefab, left.x, 111.468f, left.y, 157.5f);
        Vector2 postA = Out(-3005.725f, -1749.866f), postB = Out(-3006.490f, -1748.019f);
        AssertHas(rails, BridgeLayout.RailPostPrefab, postA.x, 111.968f, postA.y, 67.5f, 90f);
        AssertHas(rails, BridgeLayout.RailPostPrefab, postB.x, 111.968f, postB.y, 67.5f, 90f);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(3f)]
    public void AStaircaseEndingOnALocationsLandingIsRailedButOnTheSideFacingTheLocation(float pastTheEdge)
    {
        // The top of the tower 2 approach (-1934,6713): two stairs heading east from -1928.524,274.813,6713.475, then the top floor
        // turned 45 degrees toward the location. Laid here as the layout lays it at 4 m; its end recorded as generation records a
        // climbing approach's (RoadNetworkGenerator.RunOf: the meet on the top row's exit edge, RoadStairRuns.TopOf), the span's
        // end on that edge or on past the landing's lip. Its two sides railed at both heights; its far edge, the way onto the
        // location, open across the whole row; nothing across the walk onto it and on to the location.
        var s = StairPieceKind.Stair; var f = StairPieceKind.Landing;
        StairRun run = Laid(new Vector2(-1934f, 6713f), default, StairFoot(-1928.524f, 6713.475f, 270f), 274.813f,
            new[] { 90f, 90f, 45f }, new[] { s, s, f });
        run.KeepsLocationRocks = true;
        List<StairSupport.Walk> rows = RowWalks(run);
        StairSupport.Walk stair = rows[1], floor = rows[2];
        Vector2 toLocation = StairLayout.Forward(45f);
        run.ToMeet = floor.At(floor.Depth, 0f);
        run.To = floor.At(floor.Depth, 0f) + toLocation * pastTheEdge;
        List<StructurePiece> rails = Railing(run, ground: LandingAhead(RowOf(run, run.Pieces.Last(p => p.Kind == StructurePieceKind.StairFloor))));
        AssertTopFloorOpenOnItsWayOff(rails, stair, floor);
        Vector2 middle = floor.At(floor.Depth / 2f, 0f);
        Assert.Null(RailAcross(rails, middle, run.To + toLocation));
    }

    /// <summary>Whether a level rail of <paramref name="rails"/> crosses the walked line <paramref name="a"/> to <paramref name="b"/>.</summary>
    private static StructurePiece? RailAcross(List<StructurePiece> rails, Vector2 a, Vector2 b)
    {
        foreach (StructurePiece rail in rails.Where(p => p.Prefab is StairRailing.LevelRailPrefab or StairRailing.ShortRailPrefab))
        {
            Vector2 c = new(rail.Position.x, rail.Position.z), d = StairLayout.Right(rail.YawDegrees) * (rail.Prefab == StairRailing.ShortRailPrefab ? 0.5f : 1f);
            if (Crosses(a, b, c - d, c + d)) return rail;
        }
        return null;
    }

    /// <summary>The ground of a location's landing level with the top of <paramref name="floor"/> (a tenth under it) on from its
    /// far edge, out to 2.45 m round a point 1.5 m past it, the vertices a step off it all that edge's samples read; far below
    /// elsewhere. A location's end floor is open where the landing stands at walking height past it, as a road's (StairRailing's
    /// Ways.Road); over a drop it is railed.</summary>
    private static Func<int, int, float> LandingAhead(StructurePiece floor, StairKit? kit = null)
    {
        StairSupport.Walk w = StairSupport.WalkOf(floor, kit ?? StairKit.Stone)!.Value;
        Vector2 ahead = w.At(w.Depth + 1.5f, 0f);
        float level = w.Surface(0f, kit ?? StairKit.Stone) - 0.1f;
        return (x, z) => Vector2.Distance(new Vector2(x, z), ahead) <= 2.45f ? level : -50f;
    }

    /// <summary><see cref="LandingAhead(StructurePiece, StairKit?)"/> past each of a row's lanes <paramref name="floors"/>.</summary>
    private static Func<int, int, float> LandingAhead(IReadOnlyList<StructurePiece> floors, StairKit? kit = null)
    {
        List<Func<int, int, float>> each = floors.Select(f => LandingAhead(f, kit)).ToList();
        return (x, z) => each.Max(g => g(x, z));
    }

    /// <summary>The lanes of the row <paramref name="piece"/> is in (StairLanes.Rows at <paramref name="run"/>'s width), or
    /// the piece alone.</summary>
    private static List<StructurePiece> RowOf(StairRun run, StructurePiece piece, StairKit? kit = null)
    {
        List<StructurePiece> walked = run.Pieces.FindAll(p => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor);
        List<StairSupport.Walk> walks = walked.ConvertAll(p => StairSupport.WalkOf(p, kit ?? StairKit.Stone)!.Value);
        int i = walked.IndexOf(piece);
        List<int>? row = StairLanes.Rows(walks, run.Width).FirstOrDefault(r => r.Contains(i));
        return row == null ? new List<StructurePiece> { piece } : row.ConvertAll(j => walked[j]);
    }

    /// <summary>The row <paramref name="piece"/> is in walked as one walk across its lanes (StairLanes.Joined).</summary>
    private static StairSupport.Walk RowWalk(StairRun run, StructurePiece piece, StairKit? kit = null)
    {
        List<StairSupport.Walk> walks = RowOf(run, piece, kit).ConvertAll(p => StairSupport.WalkOf(p, kit ?? StairKit.Stone)!.Value);
        return StairLanes.Joined(walks, Enumerable.Range(0, walks.Count).ToList());
    }

    [Fact]
    public void AnApproachsTopFloorLaidOnPastItsRecordedEndIsOpenWhereTheWalkLeavesIt()
    {
        // In game: the top of an approach staircase onto a stone tower (StoneTowerRuins05_leet, -1916.81,6724.33; staircase
        // -1926.95,6699.84), recorded to the last stair's top (-1930.73,6719.25), the top floor laid on past it turned 45
        // degrees; railed on three sides, across the way off it onto the landing too (a railing across the stairs, not just on
        // the side, which should never happen). Laid here as the layout lays it at 4 m from the recorded flight's foot (two
        // stairs north from -1932.441,273.845,6714.124, one turned north-east, the floor), its end recorded at the last
        // stair's top.
        StairRun run = ApproachTop();
        List<StairSupport.Walk> rows = RowWalks(run);
        StairSupport.Walk stair = rows[2], floor = rows[3];
        run.To = stair.At(stair.Depth, 0f);
        List<StructurePiece> rails = Railing(run, ground: LandingAhead(RowOf(run, run.Pieces.Last(p => p.Kind == StructurePieceKind.StairFloor))));
        AssertTopFloorOpenOnItsWayOff(rails, stair, floor);
    }

    /// <summary>The same top floor row, the span's end back on an earlier stair and its meet on the top row's exit edge (as
    /// generation records a climbing approach's, RoadNetworkGenerator.RunOf), where the finished ground past it is not known
    /// (NaN: a location placed after the staircase, a run with no expected location): the way off it is left open across the
    /// whole row, as at a road's end (StairRailing's TakenOver, one rule), and its sides railed.</summary>
    [Fact]
    public void AnApproachsTopFloorIsOpenWhereTheWalkLeavesItOntoGroundNotKnown()
    {
        StairRun run = ApproachTop();
        List<StairSupport.Walk> rows = RowWalks(run);
        StairSupport.Walk stair = rows[2], floor = rows[3];
        run.To = rows[1].At(1f, 0f);
        run.ToMeet = floor.At(floor.Depth, 0f);
        Func<int, int, float> landing = LandingAhead(RowOf(run, run.Pieces.Last(p => p.Kind == StructurePieceKind.StairFloor)));
        List<StructurePiece> rails = Railing(run, ground: (x, z) => landing(x, z) > -50f ? float.NaN : -50f);
        AssertTopFloorOpenOnItsWayOff(rails, stair, floor);
    }

    /// <summary>The approach's top of <see cref="AnApproachsTopFloorLaidOnPastItsRecordedEndIsOpenWhereTheWalkLeavesIt"/> as the
    /// layout lays it at 4 m, its end not yet recorded.</summary>
    private static StairRun ApproachTop()
    {
        var s = StairPieceKind.Stair; var f = StairPieceKind.Landing;
        StairRun run = Laid(new Vector2(-1926.95f, 6699.84f), default, StairFoot(-1932.441f, 6714.124f, 180f), 273.845f,
            new[] { 0f, 0f, 45f, 45f }, new[] { s, s, s, f });
        run.KeepsLocationRocks = true;
        return run;
    }

    /// <summary>A top floor row's two sides railed at both heights on its outer edges, its far edge (the way off it) open and
    /// nothing across the walk from the last stair onto it and on off it.</summary>
    private static void AssertTopFloorOpenOnItsWayOff(List<StructurePiece> rails, StairSupport.Walk stair, StairSupport.Walk floor)
    {
        float surface = floor.Surface(0f, StairKit.Stone), half = floor.Across / 2f;
        foreach (float side in new[] { -1f, 1f })
            foreach (float y in new[] { surface, surface + 1f })
                AssertHas(rails, StairRailing.LevelRailPrefab, floor.At(floor.Depth / 2f, side * half), y, 135f, 180f);
        foreach (float across in new[] { -half / 2f, half / 2f })
        {
            Vector2 far = floor.At(floor.Depth, across);
            AssertHasNone(rails, far.x, surface, far.y);
            AssertHasNone(rails, far.x, surface + 1f, far.y);
        }
        Vector2 middle = floor.At(floor.Depth / 2f, 0f);
        Assert.Null(RailAcross(rails, stair.At(stair.Depth / 2f, 0f), middle));
        Assert.Null(RailAcross(rails, middle, middle + floor.Dir * 2f));
    }

    [Fact]
    public void AConnectorFloorBetweenTwoStaircasesMeetingEndToEndIsRailedOnBothSides()
    {
        // In game: a black marble staircase (-6880,-3672 -> -6920,-3656) climbs onto a 2x2 floor at
        // -6920.993,-3653.766 (yaw 292.5), and the next (-6920,-3656 -> -6928,-3640) goes on down from its far edge (the 2x2
        // connector with the stairs on each side looked right); its railing was missing on one side: railed on its downhill side, its
        // uphill side bare, the road's end the two share (-6920,-3656) judged to come onto it there, over ground a step or so
        // under it. Laid here as the layout lays both at 4 m (EndToEnd: the upper from its recorded stair's foot at
        // -6916.838,55.547,-3654.990, the lower walked down from the floor row's far edge); the ground assumed: 1.25 m under the
        // floor on its uphill side, 3.5 m on the other.
        var (six, five) = EndToEnd(new Vector2(-6880f, -3672f), new Vector2(-6920f, -3656f), new Vector2(-6928f, -3640f),
            StairFoot(-6916.838f, -3654.990f, 90f), 55.547f);
        StairSupport.Walk floor = RowWalks(six, StairKit.BlackMarble).Last();
        Vector2 centre = floor.At(floor.Depth / 2f, 0f);
        float surface = floor.Surface(0f, StairKit.Stone);
        Func<int, int, float> ground = (x, z) => Vector2.Dot(new Vector2(x, z) - centre, floor.Right) > 0f ? surface - 3.5f : surface - 1.25f;
        AssertConnectorRailedOnBothSides(six, five, ground);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASquareTurnOntoTheFloorTheRoadComesOntoIsRailedRoundItsOuterCornerAndOpenAlongTheWalk(bool level)
    {
        // In game: a black marble staircase's foot (5784,5632 -> 5768,5656), its last stair (yaw 292.5) turning square onto
        // the floor the road comes onto (yaw 202.5) across a 2 x 2 filler; the road's last point at 5769.646,5655.557 off the
        // floor's far edge. The floor stood on ground at walking height, bare as the road's end leaves it; the filler stood
        // bare round its outer corner over a 6 m drop. Railed by hand: a post at the corner (5767.766,5650.859) and one at
        // the floor's corner (5768.532,5652.707), rails from the stair's corner post round to it. Laid here in stone as the
        // layout lays the turn at 4 m, walked down from the top stair's top (5773.582,56.528,5648.621): two stairs, the square
        // of floors and the floor row off its side the road comes onto, the road's last point 1.5 m off that row's far edge.
        // The ground: the road's (painted, level with the floor) beside and past the floor row, 6 m under the walk elsewhere;
        // with level, the road's all round.
        StairRun run = LaidDown(new Vector2(5784f, 5632f), new Vector2(5768f, 5656f), new Vector2(5773.582f, 5648.621f), 56.528f, 315f,
            StairPieceKind.Stair, new[] { "s", "s-1", "f", "f", "q1" });
        List<StairSupport.Walk> rows = RowWalks(run);
        StairSupport.Walk floor = rows[0], back = rows[1], front = rows[2], stair = rows[3];
        Vector2 toRoad = -floor.Dir, meet = floor.At(-1.5f, 0f);
        run.ToMeet = meet;
        bool Road(float x, float z) => level || Vector2.Dot(new Vector2(x, z) - floor.At(floor.Depth, 0f), toRoad) > -0.5f;
        List<StructurePiece> rails;
        RoadSpatialGrid.Clear();
        RoadWhere(Road, 54.4f, 5755f, 5785f, 5640f, 5670f);
        try { rails = Railing(run, StairKit.Stone, (x, z) => Road(x, z) ? 54.4f : 48.4f); }
        finally { RoadSpatialGrid.Clear(); }
        // The walk comes off the floor row onto the square across its north-north-east side and leaves it up the stair across
        // its east-south-east side: round its outer corner at both heights, as the floors' edges are railed, from the stair's
        // corner post to the corner's and on to the floor row's.
        float surface = back.Surface(0f, StairKit.Stone), half = back.Across / 2f;
        Vector2 stairCorner = front.At(front.Depth, half), outer = back.At(0f, half), floorCorner = back.At(0f, -half);
        foreach (float y in new[] { surface, surface + 1f })
        {
            AssertRailedBetween(rails, y, stairCorner, outer);
            AssertRailedBetween(rails, y, outer, floorCorner);
        }
        foreach (Vector2 p in new[] { stairCorner, outer, floorCorner })
            Assert.Single(rails, r => r.Prefab == BridgeLayout.RailPostPrefab && Vector3.Distance(r.Position, new Vector3(p.x, surface + 0.5f, p.y)) < 0.05f);
        // Open along the walk: off the stair onto the square, on to the floor row and off it to the road; the floor row's sides bare.
        Vector2 square = (back.At(back.Depth / 2f, 0f) + front.At(front.Depth / 2f, 0f)) * 0.5f, middle = floor.At(floor.Depth / 2f, 0f);
        Assert.Null(RailAcross(rails, stair.At(stair.Depth / 2f, 0f), square));
        Assert.Null(RailAcross(rails, square, middle));
        Assert.Null(RailAcross(rails, middle, meet));
        foreach (float y in new[] { surface, surface + 1f })
            foreach (float side in new[] { -1f, 1f })
            {
                Vector2 at = floor.At(floor.Depth / 2f, side * half);
                AssertHasNone(rails, at.x, y, at.y);
            }
    }

    // In game: a stone staircase (-1869.46,6734.31 -> -1903,6718) down from its road onto a stone tower's landing
    // (StoneTowerRuins05_leet, -1916.81,276.85,6724.33). Its last stair (yaw 292.5) faces the tower, turns square on a 2 x 2
    // filler onto its foot floor (yaw 202.5), walked on north-north-east to the end recorded on its far edge (-1903,6718),
    // where a bank rises over it; the tower's level ground lies west-north-west, past a dip off the floor's side. Laid: that
    // side railed, the bank side open. Fixed by hand: the side rails taken away, a stone_floor_2x2 laid on that side level
    // with the floor, joining it to the tower's ground, a rail across the bank side. Laid here as the layout lays it at 4
    // m (LandingFoot), walked down from its top stair's top; the ground the saved staircase holds, the tower's level past it.
    private static readonly Vector2 Tower = new(-1916.81f, 6724.33f);
    private static readonly Vector2 LandingEnd = new(-1903f, 6718f);

    /// <summary>The ground the saved staircase holds round the landing; the tower's level ground (276.85) on west of it, a
    /// slope falling away east. <paramref name="sunk"/> lowers the tower's side of the landing (west of -1903.5 m).</summary>
    private static Func<int, int, float> LandingGround(float sunk = 0f)
    {
        var held = new Dictionary<(int, int), float>();
        foreach (var (x, z, h) in new[]
        {
            (-1907, 6713, 276.26f), (-1906, 6713, 275.70f), (-1905, 6713, 274.69f), (-1904, 6713, 273.54f),
            (-1903, 6713, 272.56f), (-1902, 6713, 271.84f), (-1900, 6713, 272.29f), (-1899, 6713, 272.80f),
            (-1907, 6714, 276.53f), (-1906, 6714, 276.10f), (-1905, 6714, 275.41f), (-1904, 6714, 274.36f),
            (-1903, 6714, 273.63f), (-1902, 6714, 273.19f), (-1901, 6714, 273.11f), (-1900, 6714, 273.50f),
            (-1899, 6714, 274.15f), (-1907, 6715, 276.65f), (-1906, 6715, 276.36f), (-1905, 6715, 275.74f),
            (-1904, 6715, 274.83f), (-1903, 6715, 274.34f), (-1902, 6715, 274.06f), (-1901, 6715, 274.01f),
            (-1900, 6715, 274.61f), (-1899, 6715, 275.45f), (-1907, 6716, 276.83f), (-1906, 6716, 276.50f),
            (-1905, 6716, 276.02f), (-1904, 6716, 275.24f), (-1903, 6716, 275.00f), (-1902, 6716, 274.89f),
            (-1901, 6716, 275.01f), (-1900, 6716, 275.72f), (-1899, 6716, 276.61f), (-1907, 6717, 276.77f),
            (-1906, 6717, 276.64f), (-1905, 6717, 276.36f), (-1904, 6717, 275.90f), (-1903, 6717, 275.84f),
            (-1902, 6717, 276.01f), (-1901, 6717, 276.39f), (-1900, 6717, 277.10f), (-1899, 6717, 277.96f),
            (-1906, 6718, 276.75f), (-1905, 6718, 276.69f), (-1904, 6718, 276.69f), (-1903, 6718, 276.96f),
            (-1902, 6718, 277.44f), (-1901, 6718, 278.04f), (-1900, 6718, 278.43f), (-1899, 6718, 279.16f),
            (-1906, 6719, 276.83f), (-1905, 6719, 276.91f), (-1904, 6719, 277.17f), (-1903, 6719, 277.69f),
            (-1902, 6719, 278.43f), (-1901, 6719, 279.22f), (-1905, 6720, 277.03f), (-1904, 6720, 277.40f),
            (-1903, 6720, 278.03f), (-1902, 6720, 278.97f)
        })
            held[(x, z)] = h;
        return (x, z) => (held.TryGetValue((x, z), out float h) ? h : x <= -1905 ? 276.85f : 270f) - (x <= -1904 ? sunk : 0f);
    }

    [Fact]
    public void ALocationsLandingWhoseFootStepsOffStraightOnGetsNoFloorOffItsSide()
    {
        // The staircase laid at 4 m (LandingFoot) on the ground the saved staircase holds, the foot finished by the one foot
        // owner (RoadStairRuns.FinishLocationFoot: StairLayout.FinishFoot, judged by the end reader straight on): its foot row
        // already steps off straight on onto the bank, so nothing is laid (in game a twin finisher laid a floor off its side
        // facing the tower, by hand at -1905.230,276.457,6717.842). The walk out straight on across its far edge, the end
        // recorded (the bank side), open.
        Func<int, int, float> ground = LandingGround();
        StairRun run = LandingFoot(ground, out Vector2? meet, out int laid, out int finished);
        Assert.Null(meet);
        Assert.Equal(laid, finished);
        List<StructurePiece> rails = StairKit.Stone.Dress(run, (x, z) => ground(Mathf.FloorToInt(x), Mathf.FloorToInt(z)), ground, false)
            .Where(p => p.Kind == StructurePieceKind.Beam).ToList();
        AssertFootOpenStraightOn(rails, RowWalks(run)[0]);
    }

    [Fact]
    public void ALocationsLandingOverADeeperDipGetsNoFloorAndIsRailedAsBefore()
    {
        // The same landing, the staircase laid at 4 m (LandingFoot), with the ground on from the foot row's side facing the
        // tower a metre and a half lower, the dip and the level ground past it both more than a step (StairLayout.StepUp) under
        // the floor: the foot steps off straight on onto the bank, so nothing is laid (RoadStairRuns.FinishLocationFoot), and
        // the side facing the tower is over the ledge: railed there, as a road's end floor over a drop, and the walk out
        // straight on across its far edge (the bank side) open.
        StairSupport.Walk laidOut = RowWalks(LandingFoot(LandingGround(), out _, out _, out _))[0];
        Vector2 toward = laidOut.Right, sideOf = laidOut.At(laidOut.Depth / 2f, laidOut.Across / 2f);
        Func<int, int, float> held = LandingGround();
        Func<int, int, float> ground = (x, z) => held(x, z) - (Vector2.Dot(new Vector2(x, z) - sideOf, toward) >= 0f ? 1.5f : 0f);
        StairRun run = LandingFoot(ground, out Vector2? meet, out int laid, out int finished);
        Assert.Null(meet);
        Assert.Equal(laid, finished);
        List<StructurePiece> rails = StairKit.Stone.Dress(run, (x, z) => ground(Mathf.FloorToInt(x), Mathf.FloorToInt(z)), ground, false)
            .Where(p => p.Kind == StructurePieceKind.Beam).ToList();
        StairSupport.Walk foot = RowWalks(run)[0];
        AssertHas(rails, StairRailing.LevelRailPrefab, sideOf, foot.Surface(0f, StairKit.Stone) + 1f, foot.Heading + 90f, 180f);
        AssertFootOpenStraightOn(rails, foot);
    }

    /// <summary>A location's landing's foot row <paramref name="foot"/> (its far edge the way out, at along 0 as laid up from
    /// it) open straight on across both its lanes' far edges at both heights, nothing across the walk out.</summary>
    private static void AssertFootOpenStraightOn(List<StructurePiece> rails, StairSupport.Walk foot)
    {
        float surface = foot.Surface(0f, StairKit.Stone);
        foreach (float y in new[] { surface, surface + 1f })
            foreach (float across in new[] { -foot.Across / 4f, foot.Across / 4f })
            {
                Vector2 out_ = foot.At(0f, across);
                AssertHasNone(rails, out_.x, y, out_.y);
            }
        Vector2 middle = foot.At(foot.Depth / 2f, 0f);
        Assert.Null(RailAcross(rails.Where(p => p.Kind == StructurePieceKind.Beam).ToList(), middle, middle - foot.Dir * 2f));
    }

    /// <summary>Ground level with the landing's foot floor all round (276.85, a tenth under its walking surface), but rising by
    /// <paramref name="rise"/> from the floor's side facing the tower on (a mound or a cave's mouth there).</summary>
    private static Func<int, int, float> GroundRisingTowardTheTower(float rise)
    {
        Vector2 floor = new(-1903.383f, 6717.076f), toward = (new Vector2(-1904.307f, 6717.459f) - floor).normalized;
        return (x, z) => 276.85f + (Vector2.Dot(new Vector2(x, z) - floor, toward) >= 1f ? rise : 0f);
    }

    [Fact]
    public void ALocationsLandingWhoseSideFacingTheLocationAbutsARiseIsOpenThereAndStraightOn()
    {
        // The landing on level ground but for a rise 0.8 m over its floor on from its side facing the tower (a mound or a
        // cave's mouth, from the foot row's side on), the staircase laid at 4 m (LandingFoot). Nothing is laid (the foot steps off straight on). Railed as a
        // road's end floor, only over a drop (StairRailing.LedgeDrop), the foot row's side abutting the rise is open, as is the
        // walk straight on across its far edge.
        StairSupport.Walk laidOut = RowWalks(LandingFoot(GroundRisingTowardTheTower(0f), out _, out _, out _))[0];
        Vector2 toward = laidOut.Right, sideOf = laidOut.At(laidOut.Depth / 2f, laidOut.Across / 2f);
        Func<int, int, float> ground = (x, z) => 276.85f + (Vector2.Dot(new Vector2(x, z) - sideOf, toward) >= 0f ? 0.8f : 0f);
        StairRun run = LandingFoot(ground, out Vector2? meet, out int laid, out int finished);
        Assert.Null(meet);
        Assert.Equal(laid, finished);
        List<StructurePiece> rails = StairKit.Stone.Dress(run, (x, z) => ground(Mathf.FloorToInt(x), Mathf.FloorToInt(z)), ground, false)
            .Where(p => p.Kind is StructurePieceKind.Beam or StructurePieceKind.Post).ToList();
        StairSupport.Walk foot = RowWalks(run)[0];
        float surface = foot.Surface(0f, StairKit.Stone);
        foreach (float y in new[] { surface, surface + 1f })
        {
            Vector2 facing = foot.At(foot.Depth / 2f, foot.Across / 2f);
            AssertHasNone(rails, facing.x, y, facing.y);
            foreach (float across in new[] { -foot.Across / 4f, foot.Across / 4f })
            {
                Vector2 out_ = foot.At(0f, across);
                AssertHasNone(rails, out_.x, y, out_.y);
            }
        }
    }

    [Fact]
    public void ALocationsLandingOnLevelGroundIsOpenIntoTheLocationAndStraightOn()
    {
        // The landing on level ground all round, the staircase laid at 4 m (LandingFoot): the foot row open on its side facing
        // the tower, straight on across its far edge, and on its other side too: a location's end floor is railed as a road's,
        // only over a drop (StairRailing.LedgeDrop). The foot steps off straight on level with the ground: finished as it is by
        // the one foot owner (RoadStairRuns.FinishLocationFoot), nothing laid.
        Func<int, int, float> ground = GroundRisingTowardTheTower(0f);
        StairRun run = LandingFoot(ground, out Vector2? meet, out int laid, out int finished);
        Assert.Null(meet);
        Assert.Equal(laid, finished);
        List<StructurePiece> rails = StairKit.Stone.Dress(run, (x, z) => ground(Mathf.FloorToInt(x), Mathf.FloorToInt(z)), ground, false)
            .Where(p => p.Kind == StructurePieceKind.Beam).ToList();
        StairSupport.Walk foot = RowWalks(run)[0];
        float surface = foot.Surface(0f, StairKit.Stone);
        foreach (float y in new[] { surface, surface + 1f })
        {
            foreach (float side in new[] { -1f, 1f })
            {
                Vector2 at = foot.At(foot.Depth / 2f, side * foot.Across / 2f);
                AssertHasNone(rails, at.x, y, at.y);
            }
            foreach (float across in new[] { -foot.Across / 4f, foot.Across / 4f })
            {
                Vector2 out_ = foot.At(0f, across);
                AssertHasNone(rails, out_.x, y, out_.y);
            }
        }
    }

    /// <summary>The staircase of the stone tower's landing as the layout lays it at 4 m, walked down from its top stair's top
    /// (-1896.381,279.957,6714.922): the stair, one turned west-south-west, one turned west-north-west, the square of floors
    /// and the foot row off its side heading north-north-east (its walk on toward the end recorded, its side facing the
    /// tower's level ground on the west-north-west), on <paramref name="ground"/>; then finished at the location
    /// (RoadStairRuns.FinishLocationFoot, the one foot owner): <paramref name="meet"/> where the location meets a finish laid,
    /// if any, <paramref name="laid"/> and <paramref name="finished"/> its pieces before and after.</summary>
    private static StairRun LandingFoot(Func<int, int, float> ground, out Vector2? meet, out int laid, out int finished)
    {
        StairPlan plan = StairLayout.LayDownForTests(new StairContinuation(new Vector2(-1896.381f, 6714.922f), 270f, 279.957f, StairPieceKind.Stair),
            new[] { "s", "s-1", "s+2", "f", "f", "q1" }, StairWidth.TwoStairsMetres, StairKit.Stone, (x, z) => -50f);
        plan.StartsOnFloor = true;
        plan.Width = StairWidth.TwoStairsMetres;
        plan.StartHeading = 202.5f;
        laid = plan.Pieces.Count;
        meet = RoadStairRuns.FinishLocationFoot(plan, (x, z) => BuriedPieces.MeshHeight(x, z, ground), _ => true, out _, TestRecord.Current);
        finished = plan.Pieces.Count;
        plan.LocationMeet = meet;
        StairRun run = StairRun.FromPlan(new Vector2(-1869.46f, 6734.31f), LandingEnd, StairWidth.TwoStairsMetres, plan, StairKit.Stone);
        run.KeepsLocationRocks = true;
        run.ToMeet = meet;
        run.To = RowWalks(run)[0].At(0f, 0f);
        return run;
    }

    [Fact]
    public void TwoStaircasesMeetingEndToEndInAStraightLineAreRailedOnBothSidesOfTheirJoint()
    {
        // In game: a black marble staircase (5808,5648 -> 5784,5632) climbs onto its top floor at 5784.552,5635.472
        // (yaw 292.5) and the next (5784,5632 -> 5768,5656) goes on down straight from its far edge, its top stair at
        // 5782.705,5636.237; the floor railed on both sides, over a drop, nothing across the walk. Laid here as the layout lays
        // both at 4 m (EndToEnd: the upper from its recorded stair's foot at 5788.707,60.528,5634.248).
        var (up, down) = EndToEnd(new Vector2(5808f, 5648f), new Vector2(5784f, 5632f), new Vector2(5768f, 5656f),
            StairFoot(5788.707f, 5634.248f, 90f), 60.528f);
        AssertConnectorRailedOnBothSides(up, down, (x, z) => 35f);
    }

    /// <summary>Two black marble staircases met end to end on a floor row as the layout lays them at 4 m: the upper from
    /// <paramref name="from"/> to <paramref name="meet"/>, a stair climbing west from <paramref name="foot"/> at
    /// <paramref name="height"/>, one turned west-north-west and the floor row; the lower from <paramref name="meet"/> to
    /// <paramref name="to"/>, walked down from the floor row's far edge: a stair on west-north-west, one turned north-north-west.</summary>
    private static (StairRun upper, StairRun lower) EndToEnd(Vector2 from, Vector2 meet, Vector2 to, Vector2 foot, float height)
    {
        var s = StairPieceKind.Stair; var f = StairPieceKind.Landing;
        StairRun upper = Laid(from, meet, foot, height, new[] { 270f, 292.5f, 292.5f }, new[] { s, s, f }, StairKit.BlackMarble);
        upper.Kit = StairKit.BlackMarble;
        StairSupport.Walk floor = RowWalks(upper, StairKit.BlackMarble).Last();
        StairRun lower = LaidDown(meet, to, floor.At(floor.Depth, 0f), floor.Surface(0f, StairKit.BlackMarble), 292.5f, StairPieceKind.Landing,
            new[] { "s", "s+2" }, StairKit.BlackMarble);
        lower.Kit = StairKit.BlackMarble;
        return (upper, lower);
    }

    /// <summary>The floor row <paramref name="upper"/> ends on, <paramref name="lower"/> met at its far edge, railed (in wood) on
    /// both its sides at both heights, nothing across the walk up onto it and on down.</summary>
    private static void AssertConnectorRailedOnBothSides(StairRun upper, StairRun lower, Func<int, int, float> ground)
    {
        List<StructurePiece> beside;
        StairStructures.Reset();
        try
        {
            StairStructures.Add(upper);
            StairStructures.Add(lower);
            beside = StairStructures.MetAtEnds(upper);
        }
        finally { StairStructures.Reset(); }
        List<StairSupport.Walk> rows = RowWalks(upper, StairKit.BlackMarble);
        StairSupport.Walk stair = rows[rows.Count - 2], floor = rows[rows.Count - 1], next = RowWalks(lower, StairKit.BlackMarble).Last();
        Assert.Contains(beside, p => Vector2.Distance(new Vector2(p.Position.x, p.Position.z), next.At(next.Depth / 2f, next.Across / 4f)) < 0.01f);
        List<StructurePiece> rails = Railing(upper, StairKit.Stone, ground, beside);
        float surface = floor.Surface(0f, StairKit.Stone);
        foreach (float side in new[] { -1f, 1f })
            foreach (float y in new[] { surface, surface + 1f })
                AssertHas(rails, StairRailing.LevelRailPrefab, floor.At(floor.Depth / 2f, side * floor.Across / 2f), y, 202.5f, 180f);
        Vector2 centre = floor.At(floor.Depth / 2f, 0f);
        Assert.Null(RailAcross(rails, stair.At(stair.Depth / 2f, 0f), centre));
        Assert.Null(RailAcross(rails, centre, next.At(next.Depth / 2f, 0f)));
    }

    [Fact]
    public void TwoStaircasesMeetingAtTheTopAreRailedRoundTheirLandingButNotAcrossTheWalk()
    {
        // In game: a black marble staircase (3944,-6144 -> 3912,-6144) climbs from the south-east (its stairs from
        // 3916.938,66.5,-6150.583) onto two floors at 3913.549,-6146.429 and 3913.549,-6144.429 (yaw 0); the next (3912,-6144 ->
        // 3880,-6160) leaves from the north floor's west edge, its top stair at 3911.549,-6144.429. The first one's railing
        // railed that edge, across the walk onto the next, and left the landing's north and east edges bare over ground a
        // step or so under them; by hand the one was removed and the others added. Laid here in stone as the layout lays both
        // at 4 m (MetAtTheTop: the landing a square of floors, the next staircase walked down off its west side); the ground
        // assumed: 1 m under the landing to its north and east, 8 m under it to its west.
        var (top, down, square) = MetAtTheTop();
        float west = square.At(0f, -square.Across / 2f).x;
        AssertRailedRoundTheLandingTheyMeetOn(top, down, square, (x, z) => x <= west ? 60.5f : 67.5f);
    }

    [Fact]
    public void TwoStaircasesMeetingAtTheTopAreRailedRoundTheirLandingWhereABankStandsOverIt()
    {
        // In game: the same top as the test before, the staircases (3944,-6144 -> 3912,-6144) and
        // (3912,-6144 -> 3880,-6160) on a later build. The landing's north floor stood bare on its north and east edges, the south
        // floor's east edge railed; both edges' rails and the corner post were added by hand. The finished ground
        // there stands over the landing, not under it: 68.914 at 3913.5,-6142.4, 68.926 at 3915.6,-6144.4 and 69.538 at
        // 3915.6,-6142.4 (cli_ground_height), the landing's walking surface at 68.5. Laid here as the test before lays it;
        // the ground: the plane through those three over the landing's north half, as the test before (1 m under the
        // landing) south of it, 8 m under it to its west.
        var (top, down, square) = MetAtTheTop();
        float west = square.At(0f, -square.Across / 2f).x, middle = square.At(square.Depth, 0f).y;
        // The plane through the three heights: 0.297 m a metre east, 0.306 m a metre north.
        AssertRailedRoundTheLandingTheyMeetOn(top, down, square, (x, z) => x <= west ? 60.5f : z < middle ? 67.5f
            : 68.914f + 0.297f * (x - 3913.5f) + 0.306f * (z + 6142.4f));
    }

    /// <summary>The two staircases of <see cref="TwoStaircasesMeetingAtTheTopAreRailedRoundTheirLandingButNotAcrossTheWalk"/> as
    /// the layout lays them at 4 m: the upper from its recorded stairs' foot, a stair north-north-west, one turned
    /// west-north-west and two floor rows turned north onto it (the landing, a square); the lower walked down west off the
    /// square's west side, a stair and one turned north-west. The landing is returned as one walk (its two rows).</summary>
    private static (StairRun top, StairRun down, StairSupport.Walk square) MetAtTheTop()
    {
        var s = StairPieceKind.Stair; var f = StairPieceKind.Landing;
        StairRun top = Laid(new Vector2(3944f, -6144f), new Vector2(3912f, -6144f), StairFoot(3916.938f, -6150.583f, 157.5f), 66.5f,
            new[] { 337.5f, 292.5f, 0f, 0f }, new[] { s, s, f, f });
        List<StairSupport.Walk> rows = RowWalks(top);
        StairSupport.Walk a = rows[2];
        var square = new StairSupport.Walk(a.Back, a.Heading, a.Depth * 2f, a.Across, a.Underside, false, a.Thickness);
        StairRun down = LaidDown(new Vector2(3912f, -6144f), new Vector2(3880f, -6160f), square.At(square.Depth / 2f, -square.Across / 2f),
            a.Surface(0f, StairKit.Stone), 270f, StairPieceKind.Landing, new[] { "s", "s+2" });
        return (top, down, square);
    }

    /// <summary>The landing <paramref name="top"/> ends on (<paramref name="square"/>), <paramref name="down"/> leaving across its
    /// west side: railed along its north and east sides at both heights with their posts, nothing across its west side, the
    /// walk on, nor across the walk up onto it; in black marble, no wood and nothing across the walk on either.</summary>
    private static void AssertRailedRoundTheLandingTheyMeetOn(StairRun top, StairRun down, StairSupport.Walk square, Func<int, int, float> ground)
    {
        List<StructurePiece> beside;
        StairStructures.Reset();
        try
        {
            StairStructures.Add(top);
            StairStructures.Add(down);
            beside = StairStructures.MetAtEnds(top);
        }
        finally { StairStructures.Reset(); }
        List<StructurePiece> rails = Railing(top, StairKit.Stone, ground, beside);
        StairSupport.Walk stair = RowWalks(top)[1], next = RowWalks(down).Last();
        Vector2 centre = square.At(square.Depth / 2f, 0f), on = next.At(next.Depth / 2f, 0f);
        // BlackMarble parapet also leaves the walk onto the next staircase open and lays zero wood pieces.
        List<StructurePiece> bmRails = Railing(AsKit(top, StairKit.BlackMarble), StairKit.BlackMarble, ground, AsKitPieces(beside, StairKit.BlackMarble));
        Assert.DoesNotContain(bmRails, p => p.Kind == StructurePieceKind.Post || p.Prefab.StartsWith("wood_", StringComparison.Ordinal));
        Assert.Null(RailAcross(bmRails, centre, on));
        float surface = square.Surface(0f, StairKit.Stone), half = square.Across / 2f;
        Vector2 northWest = square.At(square.Depth, -half), northEast = square.At(square.Depth, half), southEast = square.At(0f, half);
        foreach (float y in new[] { surface, surface + 1f })
        {
            // Its north and east sides, round its outer corner.
            AssertRailedBetween(rails, y, northWest, northEast);
            AssertRailedBetween(rails, y, northEast, southEast);
            // Never across the walk off its west side onto the next staircase's top stairs.
            foreach (float along in new[] { square.Depth / 4f, square.Depth * 3f / 4f })
            {
                Vector2 w = square.At(along, -half);
                AssertHasNone(rails, w.x, y, w.y);
            }
        }
        AssertHas(rails, BridgeLayout.RailPostPrefab, northEast, surface + 0.5f, 0f, 90f);
        AssertHas(rails, BridgeLayout.RailPostPrefab, southEast, surface + 0.5f, 0f, 90f);
        // Nothing across the walk: up the upper staircase's top stair onto the landing, across it and down the next.
        Assert.Null(RailAcross(rails, stair.At(stair.Depth / 2f, 0f), centre));
        Assert.Null(RailAcross(rails, centre, on));
    }

    [Fact]
    public void TwoStaircasesMeetingOnARidgeAreRailedAlongItWhereTheGroundStandsLevelBesideIt()
    {
        // In game: black marble staircases (1576,-6160 -> 1600,-6184) and (1600,-6184 -> 1624,-6200) meet on a ridge, floors in
        // a row turned 45 degrees (walking surface 59.861): the first's top stair onto the row's one side, the second's off its
        // other side. No floor edge railed; standing beside the floors 0.1 m over the ground, the ridge joining two staircases
        // wants railings. Laid here as the layout lays them at 4 m: the first walked down from the row's north-east end (a 4 m
        // landing 8 m along the ridge, the stair onto it off its side), the second down from the landing's other side; the two
        // met end to end where generation records a ridge's meet (RoadStairRuns: the second's top row's edge). The ground: 59.7
        // along the ridge, 0.16 m under the floors, falling 2 m a metre past 2.6 m off its line to either side.
        Vector2 centre = new(1601.867f, -6184.914f), u = new Vector2(1f, 1f).normalized, v = new Vector2(1f, -1f).normalized;
        Vector2 At(float a, float b) => centre + u * a + v * b;
        StairPieceKind landing = StairPieceKind.Landing;
        StairRun up = LaidDown(new Vector2(1576f, -6160f), At(2f, 2f), At(4f, 0f), 59.861f, 225f, landing,
            new[] { "f", "f", "f", "f", "o1,0", "s" }, StairKit.BlackMarble);
        StairRun down = LaidDown(At(2f, 2f), new Vector2(1624f, -6200f), At(2f, 2f), 59.861f, 135f, landing,
            new[] { "s", "s+2" }, StairKit.BlackMarble);
        up.Kit = down.Kit = StairKit.BlackMarble;
        Func<int, int, float> ground = (x, z) =>
        {
            float off = Mathf.Abs(Vector2.Dot(new Vector2(x, z) - centre, v));
            return off <= 2.6f ? 59.7f : 59.7f - 2f * (off - 2.6f);
        };
        List<StructurePiece> beside;
        StairStructures.Reset();
        try
        {
            StairStructures.Add(up);
            StairStructures.Add(down);
            beside = StairStructures.MetAtEnds(up);
        }
        finally { StairStructures.Reset(); }
        List<StructurePiece> rails = Railing(up, StairKit.Stone, ground, beside);
        // BlackMarble parapet also leaves the ridge walk open and lays zero wood pieces.
        List<StructurePiece> bmRails = StairKit.BlackMarble.Dress(up, (x, z) => ground(Mathf.FloorToInt(x), Mathf.FloorToInt(z)), ground, false, beside: beside)
            .Where(p => p.Kind is StructurePieceKind.Beam or StructurePieceKind.Post).ToList();
        Assert.DoesNotContain(bmRails, p => p.Kind == StructurePieceKind.Post || p.Prefab.StartsWith("wood_", StringComparison.Ordinal));
        Assert.Null(RailAcross(bmRails, At(-3f, 0f), At(3f, 0f)));
        foreach (float y in new[] { 59.861f, 60.861f })
        {
            // Every edge not walked across: the landing's long sides where no staircase comes on or goes off, and both its ends.
            foreach (Vector2 p in new[] { At(-3f, 2f), At(-1f, 2f), At(1f, -2f), At(3f, -2f) })
                AssertHas(rails, StairRailing.LevelRailPrefab, p.x, y, p.y, 135f, 180f);
            foreach (Vector2 p in new[] { At(-4f, -1f), At(-4f, 1f), At(4f, -1f), At(4f, 1f) })
                AssertHas(rails, StairRailing.LevelRailPrefab, p.x, y, p.y, 45f, 180f);
            // Never where the walk comes on from the first staircase or goes off onto the second.
            foreach (Vector2 p in new[] { At(-3f, -2f), At(-1f, -2f), At(1f, 2f), At(3f, 2f) })
                AssertHasNone(rails, p.x, y, p.y);
        }
        // Nothing across the walk: up the first's top stair onto the landing, along it and down the second's.
        Assert.Null(RailAcross(rails, At(-2f, -3f), At(-2f, 0f)));
        Assert.Null(RailAcross(rails, At(-3f, 0f), At(3f, 0f)));
        Assert.Null(RailAcross(rails, At(2f, 0f), At(2f, 3f)));
    }

    [Theory]
    [InlineData(0.8f)]
    [InlineData(0.25f)]
    public void TheFlatFloorsFromARoadsEndToTheFirstStairAreRailedOnBothSides(float eastUnder)
    {
        // In game: a black marble staircase's foot, the road's end at 1808,-6616 (92.6), six flat floors laid on north from it
        // to the first stair (the first at 1807.894,92.187,-6613.504), at 92.187 (walking surface 92.687), the second and third
        // jogged 22.5 degrees east. Railed on their west side only, over a drop of about 3 m (the ground at 89.8 to 89.9 a few
        // metres west); the east side, the hillside, bare. The road's end meets only the first floor (within its ring's reach);
        // the five on past it were taken as the road's too, railed only over a 1.5 m ledge. Laid here as the layout lays it at
        // 4 m from the first floor's back edge; the ground: the road's, 92.6 and painted, round its end; 89.8 west of the
        // floors' line; east of it eastUnder under their walking surface (its height there not read in game; railed either way).
        var s = StairPieceKind.Stair; var f = StairPieceKind.Landing;
        StairRun run = Laid(new Vector2(1808f, -6616f), new Vector2(1776f, -6552f), new Vector2(1807.894f, -6614.504f), 92.687f,
            new[] { 0f, 22.5f, 22.5f, 0f, 0f, 0f, 337.5f, 337.5f }, new[] { f, f, f, f, f, f, s, f }, StairKit.BlackMarble);
        run.Kit = StairKit.BlackMarble;
        float east = 92.687f - eastUnder;
        List<StructurePiece> rails;
        RoadSpatialGrid.Clear();
        RoadWhere((x, z) => z <= -6613f, 92.6f, 1795f, 1820f, -6630f, -6613f);
        try { rails = Railing(run, StairKit.Stone, (x, z) => z <= -6613 ? 92.6f : x <= 1809 ? 89.8f : east); }
        finally { RoadSpatialGrid.Clear(); }
        List<StairSupport.Walk> rows = RowWalks(run, StairKit.BlackMarble);
        float surface = rows[0].Surface(0f, StairKit.Stone);
        foreach (float y in new[] { surface, surface + 1f })
        {
            // The second to sixth floor rows: railed on both sides, west as in game and east, however level the ground beside them.
            foreach (StairSupport.Walk row in rows.Skip(1).Take(5))
                foreach (float side in new[] { -1f, 1f })
                    AssertSideRailed(rails, row, side, y);
            // The floor row the road's end meets stays open to it: across its back edge and on its east.
            StairSupport.Walk first = rows[0];
            foreach (Vector2 at in new[] { first.At(0f, -first.Across / 4f), first.At(0f, first.Across / 4f), first.At(first.Depth / 2f, first.Across / 2f) })
                AssertHasNone(rails, at.x, y, at.y);
        }
        // Nothing across the walk up the floors to the first stair.
        Assert.Null(RailAcross(rails, rows[0].At(-0.5f, 0f), rows[0].At(rows[0].Depth / 2f, 0f)));
        for (int i = 1; i < 7; i++)
            Assert.Null(RailAcross(rails, rows[i - 1].At(rows[i - 1].Depth / 2f, 0f), rows[i].At(rows[i].Depth / 2f, 0f)));
    }

    [Fact]
    public void TheFlatFloorsFromTheFirstStairToARoadsEndAtTheTopAreRailedOnBothSides()
    {
        // In game: the same staircase's top, the road's end at 1776,-6552 (107.7), four flat floors at 107.187
        // (walking surface 107.687) from the last stair to it, three turned 315, the fourth 292.5. No floor edge railed; the
        // ground stood a little under the floors to their south-west, under their edge to the north-east. The road's end meets
        // only the top floor. The pieces as laid; the ground: the road's round its end, 107.5 south-west of the floors' line,
        // 106.687 north-east of it.
        var run = new StairRun { From = new Vector2(1808f, -6616f), To = new Vector2(1776f, -6552f), Width = 2f, Kit = StairKit.BlackMarble };
        run.Pieces.Add(Step(1782.417f, 106.687f, -6558.874f, 112.5f, "blackmarble_stair"));
        run.Pieces.Add(Walked(StructurePieceKind.StairFloor, "blackmarble_floor", 1780.569f, 107.187f, -6558.109f, 292.5f));
        run.Pieces.Add(Walked(StructurePieceKind.StairFloor, "blackmarble_floor", 1779.262f, 107.187f, -6557.236f, 315f));
        run.Pieces.Add(Walked(StructurePieceKind.StairFloor, "blackmarble_floor", 1777.848f, 107.187f, -6555.822f, 315f));
        run.Pieces.Add(Walked(StructurePieceKind.StairFloor, "blackmarble_floor", 1776.434f, 107.187f, -6554.408f, 315f));
        Vector2 top = new(1776.434f, -6554.408f), northEast = new Vector2(1f, 1f).normalized;
        List<StructurePiece> rails = Railing(run, StairKit.Stone, (x, z) =>
        {
            var p = new Vector2(x, z);
            if (Vector2.Distance(p, new Vector2(1775f, -6552.6f)) <= 2f) return 107.7f;
            return Vector2.Dot(p - top, northEast) > 0.5f ? 106.687f : 107.5f;
        });
        foreach (float y in new[] { 107.687f, 108.687f })
        {
            // The three floors on past the one the road meets: railed on both sides, over the drop and beside the level ground;
            // on the inside of the jog between the last stair's floor and the next, each to where it meets the other's edge.
            AssertHas(rails, StairRailing.LevelRailPrefab, 1778.555f, y, -6555.115f, 45f, 180f);
            AssertHas(rails, StairRailing.LevelRailPrefab, 1779.829f, y, -6556.389f, 45f, 180f);
            AssertHas(rails, StairRailing.LevelRailPrefab, 1781.135f, y, -6557.261f, 22.5f, 180f);
            AssertHas(rails, StairRailing.LevelRailPrefab, 1777.141f, y, -6556.529f, 45f, 180f);
            AssertHas(rails, StairRailing.LevelRailPrefab, 1778.555f, y, -6557.943f, 45f, 180f);
            AssertHas(rails, StairRailing.LevelRailPrefab, 1780.186f, y, -6559.033f, 22.5f, 180f);
            // The top floor, the road's, open to it: on its north-east (under 1.5 m to the ground) and across its exit.
            AssertHasNone(rails, 1777.141f, y, -6553.701f);
            AssertHasNone(rails, 1775.727f, y, -6553.701f);
        }
        Assert.Null(RailAcross(rails, new Vector2(1781.5f, -6558.5f), new Vector2(1775.0f, -6552.6f)));
    }

    /// <summary>Whether the side <paramref name="side"/> (-1 left, 1 right) of floor row <paramref name="row"/> is railed at
    /// <paramref name="y"/>: a level or short rail along its outer edge, square to the row, its middle within the row's depth
    /// (a jog's inside railed to where it meets the other row's edge).</summary>
    private static void AssertSideRailed(List<StructurePiece> rails, StairSupport.Walk row, float side, float y)
    {
        bool On(StructurePiece p)
        {
            Vector2 d = new Vector2(p.Position.x, p.Position.z) - row.Back;
            float along = Vector2.Dot(d, row.Dir), across = Vector2.Dot(d, row.Right);
            float turn = Mathf.Abs(Mathf.DeltaAngle(p.YawDegrees, row.Heading + 90f));
            return p.Prefab is StairRailing.LevelRailPrefab or StairRailing.ShortRailPrefab && Mathf.Abs(p.Position.y - y) < 0.05f
                && Mathf.Abs(across - side * row.Across / 2f) < 0.05f && along > 0f && along < row.Depth && (turn < 1f || turn > 179f);
        }
        Vector2 mid = row.At(row.Depth / 2f, side * row.Across / 2f);
        Assert.True(rails.Any(On), FormattableString.Invariant($"no rail along the side of the row at ({mid.x:F3}, {y:F3}, {mid.y:F3})"));
    }

    /// <summary>
    /// The one rule at a staircase's two ends: no rail ever crosses the walk where it leaves the staircase, at its foot onto
    /// the road and at its top onto a location's landing, whichever way its top is turned and wherever its end was recorded
    /// (the top floor's near edge, where a finished top leaves it, or its far edge); the top floor railed on its two sides.
    /// </summary>
    [Theory]
    [InlineData(0f, false, false)]
    [InlineData(22.5f, false, false)]
    [InlineData(45f, false, false)]
    [InlineData(67.5f, false, false)]
    [InlineData(-45f, false, false)]
    [InlineData(22.5f, true, false)]
    [InlineData(45f, true, false)]
    [InlineData(67.5f, true, false)]
    [InlineData(-67.5f, true, false)]
    [InlineData(0f, false, true)]
    [InlineData(45f, false, true)]
    [InlineData(22.5f, true, true)]
    [InlineData(67.5f, true, true)]
    public void NoRailCrossesTheWalkAtEitherEndOfAStaircaseWhateverWayItsTopIsTurned(float turn, bool floorTurned, bool recordedAtFarEdge)
    {
        // Four stairs north from (0, 0) at 10 m, then (the last flight turned, or the top floor alone) two more and the top floor.
        var s = StairPieceKind.Stair; var f = StairPieceKind.Landing;
        float t = StairLayout.Wrap(turn);
        float[] headings = floorTurned ? new[] { 0f, 0f, 0f, 0f, 0f, 0f, t } : new[] { 0f, 0f, 0f, 0f, t, t, t };
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 10f, headings, StairKit.Stone, (x, z) => -50f, new[] { s, s, s, s, s, s, f });
        var run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 0f), StairWidth.TwoStairsMetres, plan, StairKit.Stone);
        // Each row walked as one walk across its lanes (StairLanes).
        StructurePiece top = run.Pieces.Last(p => p.Kind == StructurePieceKind.StairFloor);
        StairSupport.Walk floor = RowWalk(run, top);
        run.To = floor.At(recordedAtFarEdge ? floor.Depth : 0f, 0f);
        run.KeepsLocationRocks = true;
        // The location's landing level with the top floor past it, as an approach's top meets it: past each of its lanes.
        List<StructurePiece> rails = Railing(run, ground: LandingAhead(RowOf(run, top)));
        StairSupport.Walk first = RowWalk(run, run.Pieces.First(p => p.Kind == StructurePieceKind.StairStep));
        // At the foot: from the road onto the first stair.
        Vector2 middle = first.At(first.Depth / 2f, 0f);
        Assert.Null(RailAcross(rails, middle - first.Dir * 2f, middle));
        // At the top: from the last walked piece under it onto the floor, and across it on onto the landing.
        Vector2 centre = floor.At(floor.Depth / 2f, 0f);
        StructurePiece? across = RailAcross(rails, centre, centre + floor.Dir * 2.5f);
        Assert.True(across == null, FormattableString.Invariant($"rail at {across?.Position} yaw {across?.YawDegrees} across the way off the top floor"));
        StairSupport.Walk last = RowWalk(run, run.Pieces.Last(p => p.Kind == StructurePieceKind.StairStep));
        Assert.Null(RailAcross(rails, last.At(last.Depth / 2f, 0f), centre));
        // The top floor's two sides railed, at both heights.
        float surface = floor.Surface(0f, StairKit.Stone);
        foreach (int side in new[] { -1, 1 })
        {
            Vector2 edge = floor.At(floor.Depth / 2f, side * floor.Across / 2f);
            foreach (float y in new[] { surface, surface + BridgeLayout.RailHeight })
                Assert.True(Has(rails, StairRailing.LevelRailPrefab, edge.x, y, edge.y, floor.Heading + 90f, 180f),
                    FormattableString.Invariant($"no rail on the top floor's side at ({edge.x:F2}, {y:F2}, {edge.y:F2})"));
        }
    }

    [Fact]
    public void ARoadsStaircaseLeavesItsTopLandingBareWhereTheRoadComesOntoItPastItsRecordedEnd()
    {
        // Staircase -1880,6632 -> -1944,6608, its top as laid: stairs climbing north-west to a floor laid on past the recorded
        // end (the path point, on the top stair); the road comes onto the floor's far edge, its last point -1882.819,6633.985.
        var s = StairPieceKind.Stair; var f = StairPieceKind.Landing;
        StairPlan plan = StairLayout.LayFlight(new Vector2(-1877.162f, 6628.328f), 220.897f, new[] { 315f, 315f, 315f, 315f }, StairKit.Stone,
            (x, z) => -50f, new[] { s, s, s, f });
        var run = StairRun.FromPlan(new Vector2(-1880f, 6632f), new Vector2(-1877.162f, 6628.328f), StairWidth.TwoStairsMetres, plan, StairKit.Stone);
        run.FromMeet = new Vector2(plan.End.x, plan.End.z);
        Assert.True(Vector2.Distance(run.FromMeet.Value, new Vector2(-1882.819f, 6633.985f)) < 0.01f);
        // The road comes on at the floor's level: the ground past the top stair stands there.
        Vector2 top = new(-1881.405f, 6632.571f), up = StairLayout.Forward(315f);
        bool Past(float x, float z) => Vector2.Dot(new Vector2(x, z) - top, up) >= 0f;
        RoadSpatialGrid.Clear();
        RoadWhere(Past, 223.897f, -1900f, -1860f, 6615f, 6655f);
        List<StructurePiece> rails;
        try { rails = Railing(run, ground: (x, z) => Past(x, z) ? 223.897f : -50f); }
        finally { RoadSpatialGrid.Clear(); }
        // None of the floor's rails, across the road (its far edge) and either side of it (in game at 223.897 and 224.897):
        // the floor row's edges, its lanes walked as one (StairLanes).
        StairSupport.Walk floor = RowWalk(run, run.Pieces.Last(p => p.Kind == StructurePieceKind.StairFloor));
        foreach (Vector2 at in new[] { floor.At(floor.Depth, 0f), floor.At(floor.Depth / 2f, floor.Across / 2f), floor.At(floor.Depth / 2f, -floor.Across / 2f) })
            Assert.DoesNotContain(rails, p => Vector2.Distance(new Vector2(p.Position.x, p.Position.z), at) < 0.05f);
        Assert.DoesNotContain(rails, p => p.Prefab == StairRailing.LevelRailPrefab);
        // The top stair is railed both sides up to the floor, on its row's two outer sides.
        StairSupport.Walk stair = RowWalk(run, run.Pieces.Last(p => p.Kind == StructurePieceKind.StairStep));
        foreach (float side in new[] { -1f, 1f })
        {
            Vector2 at = stair.At(stair.Depth / 2f, side * stair.Across / 2f);
            AssertHas(rails, BridgeLayout.StairRailPrefab, at.x, 223.897f, at.y, 225f);
        }
    }

    [Fact]
    public void ASwitchbacksLegsAreRailedAlongTheLineTheyShareTheirCrossedRailsOneRoofTop()
    {
        // In game: a switchback at -1904,6608 (-1912,6611 -> -1912,6613): the lower leg climbing east-south-east onto two
        // floors, the upper leg back west-north-west beside it, its top stair's top at -1907.934,188.897,6611.171; the legs'
        // rails on the line they share added by hand (ids 1724xx-1725xx). Laid here as the layout lays the switchback at 4 m,
        // walked down from that top: the upper leg, the 180 as two squares (a square, a floor row off its side and one on) and
        // the lower leg off the second's side, on the upper leg's left as in game.
        StairRun run = LaidDown(new Vector2(-1912f, 6611f), new Vector2(-1912f, 6613f), new Vector2(-1907.934f, 6611.171f), 188.897f, 112.5f,
            StairPieceKind.Stair, new[] { "s", "s", "f", "f", "q1", "f", "o1,0", "s" });
        List<StructurePiece> rails = Railing(run);
        List<StairSupport.Walk> rows = RowWalks(run);
        StairSupport.Walk low0 = rows[0], low1 = rows[1], up0 = rows[6], up1 = rows[7];
        // The line the legs share: each leg's left side.
        Vector2 cross = up0.At(up0.Depth / 2f, -up0.Across / 2f);
        Assert.True(Vector2.Distance(cross, low1.At(low1.Depth / 2f, -low1.Across / 2f)) < 0.01f);
        // Both legs railed on both sides, handrail and lower rail, on the shared line too ...
        foreach (var (row, yaw) in new[] { (low0, 22.5f), (low1, 22.5f), (up0, 202.5f), (up1, 202.5f) })
            foreach (float side in new[] { -1f, 1f })
                foreach (float y in new[] { row.Underside, row.Underside + 1f })
                {
                    Vector2 at = row.At(row.Depth / 2f, side * row.Across / 2f);
                    if (Vector2.Distance(at, cross) < 0.01f && Mathf.Abs(y - up0.Underside) < 0.01f) continue;
                    AssertHas(rails, BridgeLayout.StairRailPrefab, at, y, yaw);
                }
        // ... a post where the shared line meets the landing, and one roof top where the lower leg's handrail and the upper
        // leg's lower rail cross, in place of the two.
        AssertHas(rails, BridgeLayout.RailPostPrefab, low1.At(low1.Depth, -low1.Across / 2f), low1.Underside + 1.5f, 22.5f, 90f);
        AssertHas(rails, StairRailing.CrossedRailPrefab, cross, up0.Underside, 202.5f);
        Assert.Single(rails, p => Vector3.Distance(p.Position, new Vector3(cross.x, up0.Underside, cross.y)) < 0.05f);
        // The landing's floors are walked across: no rail between them, nor across either leg's way onto them.
        for (int i = 2; i < rows.Count; i++)
            Assert.Null(RailAcross(rails, rows[i - 1].At(rows[i - 1].Depth / 2f, 0f), rows[i].At(rows[i].Depth / 2f, 0f)));
    }

    [Fact]
    public void ASwitchbacksLowerLegIsRailedAllAlongTheUpperLegBesideIt()
    {
        // In game: the MountainCave02 approach's switchback (-3006,-1767 -> -3004,-1772): the lower leg turns west along the
        // line z = -1770.816 it shares with the upper leg coming back east (its top stair's top at -3007.752,124.468,-1771.816),
        // where neither had a rail beside -3012.752. Laid here as the layout lays the switchback at 4 m, walked down from that
        // top: the upper leg's three stairs, the 180 as two squares and the lower leg off the second's side, turned south-west
        // at its foot, on the upper leg's left as in game.
        StairRun run = LaidDown(new Vector2(-3006f, -1767f), new Vector2(-3004f, -1772f), new Vector2(-3007.752f, -1771.816f), 124.468f, 270f,
            StairPieceKind.Stair, new[] { "s", "s", "s", "f", "f", "q1", "f", "o1,0", "s-2" });
        List<StructurePiece> rails = Railing(run);
        List<StairSupport.Walk> rows = RowWalks(run);
        StairSupport.Walk low = rows[1], up0 = rows[6], up1 = rows[7];
        // The line the legs share: each leg's left side.
        Vector2 beside = up0.At(up0.Depth / 2f, -up0.Across / 2f);
        Assert.True(Vector2.Distance(beside, low.At(low.Depth / 2f, -low.Across / 2f)) < 0.01f);
        // Beside the lower leg's top stair on the shared line: its lower rail, the crossed pair as one roof top, the upper leg's
        // handrail; a post where the line meets the landing.
        AssertHas(rails, BridgeLayout.StairRailPrefab, beside, low.Underside, 180f);
        AssertHas(rails, StairRailing.CrossedRailPrefab, beside, up0.Underside, 0f);
        AssertHas(rails, BridgeLayout.StairRailPrefab, beside, up0.Underside + 1f, 0f);
        AssertHas(rails, BridgeLayout.RailPostPrefab, low.At(low.Depth, -low.Across / 2f), low.Underside + 1.5f, 0f, 90f);
        // And on up the upper leg.
        AssertHas(rails, BridgeLayout.StairRailPrefab, up1.At(up1.Depth / 2f, -up1.Across / 2f), up1.Underside + 1f, 0f);
    }

    [Fact]
    public void ASquareTurnsCornerFloorIsRailedOnItsOutsideToo()
    {
        // In game: a black marble staircase at -9253,-804 (-9240,-815 -> -9265,-800): a stair north-west onto a floor, the 90
        // degree turn's wedge a 2 x 2 floor filled on past it, and the flight off to the south-west (its top stair's top at
        // -9256.603,80.275,-807.273); the corner floor's outside railed by hand (ids 1950xx-1951xx) with its corner post.
        // Laid here in stone as the layout lays the turn at 4 m, walked down from that top: the flight, the square of floors
        // and the stair off its side.
        StairRun run = LaidDown(new Vector2(-9240f, -815f), new Vector2(-9265f, -800f), new Vector2(-9256.603f, -807.273f), 80.275f, 45f,
            StairPieceKind.Stair, new[] { "s", "s", "f", "f", "o1,0" });
        List<StructurePiece> rails = Railing(run, StairKit.Stone);
        List<StairSupport.Walk> rows = RowWalks(run);
        // The stair comes onto the square across its south-east side, the flight leaves across its south-west side: its two
        // outer sides railed at both heights, from the stair's corner round the outer corner to the flight's, its corner post.
        StairSupport.Walk near = rows[1], far = rows[2];
        Vector2 east = near.At(0f, -near.Across / 2f), north = near.At(0f, near.Across / 2f), west = far.At(far.Depth, far.Across / 2f);
        float surface = near.Surface(0f, StairKit.Stone);
        foreach (float y in new[] { surface, surface + 1f })
        {
            AssertRailedBetween(rails, y, east, north);
            AssertRailedBetween(rails, y, north, west);
        }
        AssertHas(rails, BridgeLayout.RailPostPrefab, north, surface + 0.5f, 315f, 90f);
        // The flight's first stair's lower rails, both sides.
        StairSupport.Walk next = rows[3];
        foreach (float side in new[] { -1f, 1f })
            AssertHas(rails, BridgeLayout.StairRailPrefab, next.At(next.Depth / 2f, side * next.Across / 2f), next.Underside, 135f);
    }

    private static StructurePiece Support(string prefab, float x, float y, float z, float yaw) =>
        new() { Kind = StructurePieceKind.StairSupport, Prefab = prefab, Position = new Vector3(x, y, z), YawDegrees = yaw };

    [Theory]
    [InlineData(22.5f, false, false)]
    [InlineData(45f, false, false)]
    [InlineData(67.5f, false, false)]
    [InlineData(-22.5f, false, false)]
    [InlineData(-45f, false, false)]
    [InlineData(-67.5f, false, false)]
    [InlineData(22.5f, true, false)]
    [InlineData(45f, true, false)]
    [InlineData(-22.5f, true, false)]
    [InlineData(-45f, true, false)]
    [InlineData(45f, false, true)]
    [InlineData(-67.5f, false, true)]
    [InlineData(22.5f, true, true)]
    [InlineData(45f, true, true)]
    [InlineData(-45f, true, true)]
    public void EveryTurnsOuterCornerIsRailedPostToPostAndItsInnerCornerHasItsPost(float turn, bool legOverhead, bool marble)
    {
        // Three rows of stairs north from (0, 0) at 10 m, then three turned; with legOverhead, a switchback's upper leg (a row
        // of two lanes) coming back beside the turned flight on its outer side, 2 m over it, over its outer corner (at
        // -1858,6890).
        StairKit kit = marble ? StairKit.BlackMarble : StairKit.Stone;
        string stair = marble ? "blackmarble_stair" : "stone_stair";
        float t = StairLayout.Wrap(turn), outer = turn > 0f ? -1f : 1f, width = StairWidth.TwoStairsMetres, half = width / 2f;
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 10f, new[] { 0f, 0f, 0f, t, t, t }, kit, (x, z) => -50f);
        var run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(plan.End.x, plan.End.z), width, plan, kit);
        // The turned flight's first row's outer lane.
        StructurePiece upper = run.Pieces.Where(s => s.Kind == StructurePieceKind.StairStep && Mathf.Abs(s.Position.y - 13f) < 0.01f)
            .OrderByDescending(s => Vector2.Dot(new Vector2(s.Position.x, s.Position.z), StairLayout.Right(t) * outer)).First();
        StairSupport.Walk u = StairSupport.WalkOf(upper, kit)!.Value;
        // The lower flight's outer top corner, and the upper's outer back corner: the turn pivots on the inner corner
        // (-outer * half, 6), the upper flight's outer back corner the staircase's width across from it.
        Vector2 p = new(outer * half, 6f), q = new Vector2(-outer * half, 6f) + StairLayout.Right(t) * (width * outer);
        if (legOverhead)
            foreach (float across in new[] { u.Across, 2f * u.Across })
            {
                Vector2 c = u.At(u.Depth / 2f - 1f, outer * across);
                run.Pieces.Add(Step(c.x, 15f, c.y, StairLayout.Wrap(upper.YawDegrees + 180f), stair));
            }
        List<StructurePiece> rails = Railing(run, kit);
        if (kit.Railing == StairKit.RailingKind.Parapet)
        {
            Assert.DoesNotContain(rails, r => r.Kind == StructurePieceKind.Post || r.Prefab.StartsWith("wood_", StringComparison.Ordinal));
            Assert.Contains(rails, r => r.Prefab is StairRailing.ParapetHalfCoursePrefab or StairRailing.ParapetCapPrefab && Mathf.Abs(r.Position.y - 13.5f) < 0.05f);
            Assert.Contains(rails, r => r.Prefab == StairRailing.ParapetPrefab);
            return;
        }
        var level = rails.Where(r => r.Prefab is StairRailing.ShortRailPrefab or StairRailing.LevelRailPrefab).ToList();
        var posts = rails.Where(r => r.Prefab == BridgeLayout.RailPostPrefab && Mathf.Abs(r.Position.y - BridgeLayout.RailHeight / 2f - 13f) < 0.01f)
            .Select(r => new Vector2(r.Position.x, r.Position.z)).ToList();
        foreach (float y in new[] { 13f, 13f + BridgeLayout.RailHeight })
        {
            // From the lower flight's outer top corner, rail to rail, each ending on a post (or by one, within a joint), to
            // the upper flight's outer back corner (or a post standing in for it).
            var at = level.Where(r => Mathf.Abs(r.Position.y - y) < 0.01f).ToList();
            var reached = new List<Vector2> { p };
            for (int grew = 1; grew > 0;)
            {
                grew = 0;
                foreach (StructurePiece r in at.ToList())
                {
                    if (!reached.Any(x => Spans(r, x) || RailEnds(r).Any(e => Vector2.Distance(e, x) < 0.45f))) continue;
                    at.Remove(r);
                    grew++;
                    reached.AddRange(RailEnds(r));
                    reached.AddRange(posts.Where(x => Spans(r, x)));
                }
            }
            Assert.True(reached.Any(x => Vector2.Distance(x, q) < 0.45f),
                FormattableString.Invariant($"turn {turn}: no railing at {y} from {p} round to {q}; reached {string.Join(" ", reached)}"));
        }
        Assert.Contains(posts, x => Vector2.Distance(x, new Vector2(-outer * half, 6f)) < 0.05f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OfTwoFloorsAtTheRoadsEndOnlyTheOneOverTheLedgeIsRailedAndNotWhereTheRoadComesOn(bool marble)
    {
        // Four stairs north from (0, 0) at 10 m, two floors on past them to the road's end at (0, 12); the ground at the
        // floors' level from z = 11 on (the far floor on it, the road coming on over its far edge), 64 m under them nearer
        // (a black marble top at -6934.9,-3706.2).
        StairKit kit = marble ? StairKit.BlackMarble : StairKit.Stone;
        var s = StairPieceKind.Stair; var f = StairPieceKind.Landing;
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 10f, new[] { 0f, 0f, 0f, 0f, 0f, 0f }, kit, (x, z) => -50f,
            new[] { s, s, s, s, f, f });
        var run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 12f), StairWidth.TwoStairsMetres, plan, kit);
        RoadSpatialGrid.Clear();
        RoadWhere((x, z) => z >= 11f, 14f, -20f, 20f, 0f, 30f);
        List<StructurePiece> rails;
        try { rails = Railing(run, kit, (x, z) => z >= 11 ? 14f : -50f); }
        finally { RoadSpatialGrid.Clear(); }
        float half = StairWidth.TwoStairsMetres / 2f;
        if (kit.Railing == StairKit.RailingKind.Parapet)
        {
            Assert.DoesNotContain(rails, r => r.Kind == StructurePieceKind.Post || r.Prefab.StartsWith("wood_", StringComparison.Ordinal));
            var topBlocks = rails.Where(r => r.Prefab == StairRailing.ParapetHalfCoursePrefab && Mathf.Abs(r.Position.y - 14.5f) < 0.01f).ToList();
            Assert.Single(topBlocks, r => Vector2.Distance(new Vector2(r.Position.x, r.Position.z), new Vector2(-(half + 0.5f), 9f)) < 0.05f);
            Assert.Single(topBlocks, r => Vector2.Distance(new Vector2(r.Position.x, r.Position.z), new Vector2(half + 0.5f, 9f)) < 0.05f);
            Assert.Equal(2, topBlocks.Count);
            return;
        }
        var level = rails.Where(r => r.Prefab == StairRailing.LevelRailPrefab).ToList();
        // The near floor row's two outer sides (half the staircase's width out), at both heights; nothing on the far floor,
        // nor across the way.
        foreach (float y in new[] { 14f, 15f })
        {
            Assert.Single(level, r => Mathf.Abs(r.Position.y - y) < 0.01f && Vector2.Distance(new Vector2(r.Position.x, r.Position.z), new Vector2(-half, 9f)) < 0.01f);
            Assert.Single(level, r => Mathf.Abs(r.Position.y - y) < 0.01f && Vector2.Distance(new Vector2(r.Position.x, r.Position.z), new Vector2(half, 9f)) < 0.01f);
        }
        Assert.Equal(4, level.Count);
        Assert.Equal(4, rails.Count(r => r.Prefab == BridgeLayout.RailPostPrefab && Mathf.Abs(r.Position.y - 14.5f) < 0.01f && r.Position.z > 7.9f));
    }

    [Fact]
    public void AFlightRestingOnTheSlopeDownToTheRoadIsRailedRightDown()
    {
        // In game at -9220,-789: a staircase's foot, three stairs climbing south-south-west from the road, each resting on
        // the slope (no supports under them), then a 22.5 degree turn west-south-west; the flight stood bare both sides. Laid
        // here as the layout lays it at 4 m from the recorded first stair's foot (-9223.234,61.275,-790.152).
        Vector2 foot = StairFoot(-9223.617f, -791.076f, 22.5f), up = StairLayout.Forward(202.5f);
        StairRun run = Laid(new Vector2(-9220f, -789f), new Vector2(-9240f, -800f), foot, 61.275f, new[] { 202.5f, 202.5f, 202.5f, 247.5f, 247.5f });
        // The ground rising 1 m every 2 m up the flight, at each step's underside under its middle, the road at its foot.
        float Ground(int x, int z) => 61.275f + Mathf.Clamp(Vector2.Dot(new Vector2(x, z) - foot, up), 0f, 6f) / 2f - 0.5f;
        List<StructurePiece> rails = Railing(run, ground: Ground);
        // Both sides' handrails and lower rails down all three, on the rows' outer edges, and their posts at each row's foot.
        List<StairSupport.Walk> rows = RowWalks(run);
        foreach (StairSupport.Walk row in rows.Take(3))
            foreach (float side in new[] { -1f, 1f })
            {
                AssertHas(rails, BridgeLayout.StairRailPrefab, row.At(row.Depth / 2f, side * row.Across / 2f), row.Underside, 112.5f);
                AssertHas(rails, BridgeLayout.StairRailPrefab, row.At(row.Depth / 2f, side * row.Across / 2f), row.Underside + 1f, 112.5f);
                AssertHas(rails, BridgeLayout.RailPostPrefab, row.At(0f, side * row.Across / 2f), row.Underside + 0.5f, 22.5f, 90f);
            }
    }

    [Theory]
    [InlineData(45f)]
    [InlineData(-22.5f)]
    [InlineData(67.5f)]
    [InlineData(90f)]
    public void AStaircaseTurnedOffTheAxesIsRailedAsOnThem(float turn)
    {
        // This staircase's pieces all sit on a grid turned 22.5 degrees; the railing does not depend on that: the same flight,
        // turned and with a landing, laid heading north and heading 22.5 degrees east of it, railed alike piece for piece.
        var s = StairPieceKind.Stair; var f = StairPieceKind.Landing;
        List<StructurePiece> Laid(float h)
        {
            float t = StairLayout.Wrap(h + turn);
            StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 10f, new[] { h, h, h, t, t, t, t, t }, StairKit.Stone, (x, z) => -50f,
                new[] { s, s, s, s, s, f, s, s });
            return Rails(plan, out _);
        }
        List<StructurePiece> north = Laid(0f), turned = Laid(22.5f);
        Assert.Equal(north.Count, turned.Count);
        foreach (StructurePiece r in north)
        {
            Vector2 at = StairLayout.Forward(22.5f) * r.Position.z + StairLayout.Right(22.5f) * r.Position.x;
            Assert.True(turned.Any(o => o.Prefab == r.Prefab && Vector3.Distance(o.Position, new Vector3(at.x, r.Position.y, at.y)) < 0.02f),
                FormattableString.Invariant($"no {r.Prefab} turned from {r.Position}"));
        }
    }


    /// <summary>Whether <paramref name="rails"/> close the way from <paramref name="from"/> to <paramref name="to"/> at
    /// <paramref name="y"/> without a break a player passes: level and short rails at that height joined end to end (or one
    /// reaching the next's end, or a post standing on it), and the posts between (standing half a rail's height from it), each within 0.45 m of the last (a post is 0.4 m square, a player 0.49 m across).</summary>
    private static void AssertRailedBetween(List<StructurePiece> rails, float y, Vector2 from, Vector2 to)
    {
        var level = rails.Where(r => r.Prefab is StairRailing.ShortRailPrefab or StairRailing.LevelRailPrefab && Mathf.Abs(r.Position.y - y) < 0.01f).ToList();
        var posts = rails.Where(r => r.Prefab == BridgeLayout.RailPostPrefab && Mathf.Abs(r.Position.y - y) < 0.6f).Select(r => new Vector2(r.Position.x, r.Position.z)).ToList();
        var reached = new List<Vector2> { from };
        for (int grew = 1; grew > 0;)
        {
            grew = 0;
            foreach (StructurePiece r in level.ToList())
            {
                if (!reached.Any(x => Spans(r, x) || RailEnds(r).Any(e => Vector2.Distance(e, x) < 0.45f))) continue;
                level.Remove(r);
                grew++;
                reached.AddRange(RailEnds(r));
            }
            foreach (Vector2 p in posts.ToList())
            {
                if (!reached.Any(x => Vector2.Distance(x, p) < 0.45f)) continue;
                posts.Remove(p);
                grew++;
                reached.Add(p);
            }
        }
        Assert.True(reached.Any(x => Vector2.Distance(x, to) < 0.45f),
            FormattableString.Invariant($"no railing at {y:F3} from {from} to {to}; reached {string.Join(" ", reached)}"));
    }
    private static Vector2[] RailEnds(StructurePiece r)
    {
        Vector2 c = new(r.Position.x, r.Position.z), d = StairLayout.Right(r.YawDegrees) * (r.Prefab == StairRailing.ShortRailPrefab ? 0.5f : 1f);
        return new[] { c - d, c + d };
    }

    /// <summary>Whether level rail <paramref name="r"/> reaches <paramref name="p"/>: its line within 0.1 m of it, between its ends.</summary>
    private static bool Spans(StructurePiece r, Vector2 p)
    {
        if (r.Prefab is not (StairRailing.ShortRailPrefab or StairRailing.LevelRailPrefab)) return false;
        float half = r.Prefab == StairRailing.ShortRailPrefab ? 0.5f : 1f;
        Vector2 c = new(r.Position.x, r.Position.z), d = StairLayout.Right(r.YawDegrees);
        float along = Vector2.Dot(p - c, d);
        return Mathf.Abs(along) <= half + 0.02f && (p - c - d * along).magnitude < 0.1f;
    }

    private static bool Crosses(Vector2 p1, Vector2 p2, Vector2 q1, Vector2 q2)
    {
        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
        float d1 = Cross(q2 - q1, p1 - q1), d2 = Cross(q2 - q1, p2 - q1), d3 = Cross(p2 - p1, q1 - p1), d4 = Cross(p2 - p1, q2 - p1);
        return d1 * d2 < 0f && d3 * d4 < 0f;
    }
}
