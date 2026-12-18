using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A stone staircase between two points, laid out on synthetic ground where
/// the right answer is known: level landings where the ground is gentler, contour-following on ground steeper than a flight,
/// corner pivots by turn type, fillers in the wedge a convex turn opens, and
/// a pillar column under every piece that does not rest on the ground.
/// </summary>
public class StairLayoutTests
{
    private static Func<float, float, float> PlaneAlongZ(float grade) => (x, z) => grade * z;

    private sealed class EndGuardOff : IDisposable
    {
        public EndGuardOff() => RoadRules.AmbientForTests = RoadRules.Ambient with { EndGuardReach = 0f };
        public void Dispose() => RoadRules.AmbientForTests = RoadRules.Ambient with { EndGuardReach = StairLayout.DefaultEndGuardReach };
    }

    /// <summary>The climb up the real Mountain face (<see cref="LongClimbUpARealMountainFaceIsReached"/>): its lower 42 m, which the
    /// 4 m search reaches within StairLayout.MaxExpansions (the whole 82 m face takes about four times that, past the budget). Laid once for the
    /// tests that read it here, in StairSupportTests and in StairSupportAnswersTests, each of which would take 2 s (10 s under
    /// Mono) to lay it again: StairLayout.Build reads its arguments and the layout's settings, which every test puts back, and the
    /// tests only read the plan.</summary>
    internal static readonly Lazy<(StairPlan plan, Func<float, float, float> ground)> Face = new(() =>
    {
        Func<float, float, float> ground = FixtureGround("mountain-face-2m.txt");
        return (StairLayout.Build(new Vector2(-2061.41f, 1504.82f), new Vector2(-2105.92f, 1473.45f), ground), ground);
    });

    private static StairPiece[] Walked(StairPlan plan) =>
        plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair || p.Kind == StairPieceKind.Landing).ToArray();

    /// <summary>Pieces abreast in a row of the staircase's width (the 4 m kit: two), laid lane by lane, row after row.</summary>
    private static int Lanes => StairLayout.Lanes(StairWidth.TwoStairsMetres);

    /// <summary>Ground that rises exactly as a flight does gets one straight
    /// flight up the fall line: no landings, no turns, nothing to prop up.</summary>
    [Fact]
    public void GroundAtFlightGradeIsOneStraightFlight()
    {
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 20), PlaneAlongZ(0.5f));

        Assert.True(plan.Reached, plan.Reason);
        Assert.Equal(10 * Lanes, plan.Stairs); // ten rows of stairs, a piece a lane
        Assert.Equal(0, plan.Landings);
        Assert.Equal(0, plan.Turns);
        Assert.DoesNotContain(plan.Pieces, p => p.Kind == StairPieceKind.Support);
        Assert.All(Walked(plan), p => Assert.Equal(180f, p.YawDegrees)); // climbing +z, so the piece faces -z
        Assert.Equal(10f, plan.Rise, 3);
    }

    /// <summary>Each stair sits one rise above the last, and a piece's origin is its foot.</summary>
    [Fact]
    public void StairsStepUpOneRiseAtATime()
    {
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 10), PlaneAlongZ(0.5f));
        float[] feet = Walked(plan).Select(p => p.Position.y).ToArray();

        // Row by row: each row's lanes stand at one height, a rise over the row before.
        for (int i = 0; i < feet.Length; i++) Assert.Equal(i / Lanes * StairLayout.PieceRise, feet[i], 3);
        Assert.All(Walked(plan).Take(Lanes), p => Assert.Equal(1f, p.Position.z, 3)); // centred one metre along from the start edge
    }

    /// <summary>Gentle ground climbs the same height but rests on landings in between.</summary>
    [Fact]
    public void GentleGroundMixesLandingsIntoTheFlight()
    {
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 24), PlaneAlongZ(0.25f));

        Assert.True(plan.Reached, plan.Reason);
        Assert.InRange(plan.Rise, 5.5f, 6.5f);
        Assert.True(plan.Landings > 0, "a 0.25 slope should take landings");
        Assert.True(plan.MaxBuried <= 1f, $"buried {plan.MaxBuried:F2}");
    }

    /// <summary>Ground twice as steep as a flight cannot be climbed straight:
    /// the stair crosses the slope, so it walks at least twice the rise.
    /// The goal is off to the side, so one traverse reaches it.</summary>
    [Fact]
    public void SteepGroundIsClimbedAcrossTheContours()
    {
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(17, 10), PlaneAlongZ(1f));

        Assert.True(plan.Reached, plan.Reason);
        Assert.True(plan.WalkedLength >= 2f * (plan.Rise - StairLayout.ReachHeight),
            $"walked {plan.WalkedLength} for a rise of {plan.Rise}");
        Assert.Contains(Walked(plan), p => p.Kind == StairPieceKind.Stair && p.YawDegrees != 180f);
        Assert.True(plan.MaxBuried <= 1.5f, $"buried {plan.MaxBuried:F2}");
    }

    /// <summary>Asked downhill, the same staircase is laid from the bottom.</summary>
    [Fact]
    public void DownhillRequestIsLaidFromTheBottom()
    {
        StairPlan up = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 20), PlaneAlongZ(0.5f));
        StairPlan down = StairLayout.Build(new Vector2(0, 20), new Vector2(0, 0), PlaneAlongZ(0.5f));

        Assert.False(up.Reversed);
        Assert.True(down.Reversed);
        Assert.Equal(up.Pieces.Select(p => (p.Prefab, p.Position, p.YawDegrees)), down.Pieces.Select(p => (p.Prefab, p.Position, p.YawDegrees)));
    }

    [Fact]
    public void SameInputSamePieces()
    {
        Func<float, float, float> hill = (x, z) => 0.8f * z + 2f * Mathf.Sin(x * 0.2f);
        StairPlan a = StairLayout.Build(new Vector2(-3, 0), new Vector2(4, 12), hill);
        StairPlan b = StairLayout.Build(new Vector2(-3, 0), new Vector2(4, 12), hill);

        Assert.Equal(a.Pieces.Select(p => (p.Prefab, p.Position, p.YawDegrees)), b.Pieces.Select(p => (p.Prefab, p.Position, p.YawDegrees)));
    }

    /// <summary>Four metres wide (the one staircase width) is two pieces abreast, one either side of the line: a row of two
    /// stairs for every rise.</summary>
    [Fact]
    public void FourMetresWideIsTwoPiecesAbreast()
    {
        StairPlan wide = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 20), PlaneAlongZ(0.5f));

        Assert.Equal(2, Lanes);
        Assert.Equal(2 * Mathf.RoundToInt(wide.Rise / StairLayout.PieceRise), wide.Stairs);
        Assert.Equal(new[] { -1f, 1f }, Walked(wide).Select(p => p.Position.x).Distinct().OrderBy(x => x).ToArray());
    }

    /// <summary>Every turn, up the slope or down it, pivots on the inside
    /// corner and leaves a wedge on the outside for a filler.</summary>
    [Theory]
    [InlineData(0.3f, 0.15f)]   // climbing +z the right is uphill, and the goal is to the right
    [InlineData(0.5f, -0.3f)]   // climbing +z the right is downhill
    public void EveryTurnPivotsOnTheInsideCornerAndFillsTheWedge(float alongZ, float alongX)
    {
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(8, 12), (x, z) => alongZ * z + alongX * x);

        Assert.True(plan.Reached, plan.Reason);
        Assert.True(plan.Turns > 0);
        Assert.Contains(plan.Pieces, p => p.Kind == StairPieceKind.Filler);
    }

    /// <summary>No two pieces you walk on overlap: stairs overlapped
    /// on the inside of turns that pivoted on the outside corner. Fillers
    /// sit under the next stair by design and are left out.</summary>
    [Theory]
    [InlineData("spur")]
    [InlineData("hollow")]
    [InlineData("steep")]
    [InlineData("gully")]
    [InlineData("hill")]
    public void WalkedPiecesNeverOverlap(string ground)
    {
        Func<float, float, float> g = ground switch
        {
            "spur" => (x, z) => 0.5f * z - 0.3f * x,
            "hollow" => (x, z) => 0.3f * z + 0.15f * x,
            "steep" => (x, z) => z,
            "gully" => Gully,
            _ => (x, z) => 0.8f * z + 2f * Mathf.Sin(x * 0.2f),
        };
        Vector2 to = ground == "gully" ? new Vector2(0, 16) : ground == "steep" ? new Vector2(17, 10) : new Vector2(8, 12);
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), to, g);
        StairPiece[] walked = Walked(plan);

        for (int i = 0; i < walked.Length; i++)
            for (int j = i + 1; j < walked.Length; j++)
            {
                // Only pieces at overlapping heights can collide: a flight passing over another is fine.
                if (Math.Abs(walked[i].Position.y - walked[j].Position.y) >= 1f - 1e-3f) continue;
                // Floors may overlap each other at a turn (it looks better); stairs never.
                if (walked[i].Kind == StairPieceKind.Landing && walked[j].Kind == StairPieceKind.Landing) continue;
                Assert.False(FootprintsOverlap(walked[i], walked[j]),
                    $"{walked[i].Prefab} at {walked[i].Position} yaw {walked[i].YawDegrees} overlaps {walked[j].Prefab} at {walked[j].Position} yaw {walked[j].YawDegrees}");
            }
    }

    /// <summary>Separating-axis test on two 2 x 2 m footprints, shrunk by a
    /// few centimetres so pieces that only share an edge or corner do not count.</summary>
    private static bool FootprintsOverlap(StairPiece a, StairPiece b)
    {
        Vector2[] Corners(StairPiece p)
        {
            Vector2 c = new Vector2(p.Position.x, p.Position.z), f = StairLayout.Forward(p.YawDegrees), r = StairLayout.Right(p.YawDegrees);
            const float h = StairLayout.PieceRun / 2f - 0.05f;
            return new[] { c + f * h + r * h, c + f * h - r * h, c - f * h - r * h, c - f * h + r * h };
        }
        Vector2[] ca = Corners(a), cb = Corners(b);
        foreach (Vector2 axis in new[] { StairLayout.Forward(a.YawDegrees), StairLayout.Right(a.YawDegrees), StairLayout.Forward(b.YawDegrees), StairLayout.Right(b.YawDegrees) })
        {
            float aMin = ca.Min(p => Vector2.Dot(p, axis)), aMax = ca.Max(p => Vector2.Dot(p, axis));
            float bMin = cb.Min(p => Vector2.Dot(p, axis)), bMax = cb.Max(p => Vector2.Dot(p, axis));
            if (aMax <= bMin || bMax <= aMin) return false;
        }
        return true;
    }

    /// <summary>A gully up a face twice as steep as a flight between rock walls, as wide as a 4 m staircase needs to zigzag up it:
    /// each switchback (two 4x4 squares side by side) moves the climb a lane, 4 m, up the face without rising, and the flight
    /// between a square at either wall climbs (W - 8) / 2 m, so a zigzag keeps pace with a face of grade s only where
    /// W >= 8 + 8 s (16 m at 1:1; 20 m here, room to spare). A 12 m gully is too narrow for 4 m.</summary>
    private static float Gully(float x, float z) => z + (Math.Abs(x) > 10f ? 50f : 0f);

    /// <summary>The 4 m staircase climbs the gully, zigzagging on switchbacks or curling round on turning flights, whichever the
    /// search prices lower (both are valid climbs); never buried deep.</summary>
    [Fact]
    public void ASteepGullyWideEnoughForA4mZigzagIsClimbed()
    {
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 16), Gully);

        Assert.True(plan.Reached, plan.Reason);
        Assert.True(plan.Turns > 0, "a face twice as steep as a flight is climbed turning");
        Assert.True(plan.MaxBuried <= 1.5f, $"buried {plan.MaxBuried:F2}");
    }

    /// <summary>A 4 m staircase from a foot in the middle of a 16 m gully at 0.75, shaped (CutFlight): the walls are 8 m off, so
    /// within its first flight it meets one and turns 90 off a square's side. The foot holds only switchbacks for
    /// StairLayout.FirstFlightStairs stairs (StairLayout.OffSideTurnsBack): the 90's flight is free there, the 180's rows are
    /// not. Held as the 180 is, the climb would dig straight up the floor to the cut cap and be refused.</summary>
    [Fact]
    public void AFootInTheMiddleOfANarrowGullyTurnsOffASquareWithinItsFirstFlight()
    {
        const float slope = 0.75f;
        float G(float x, float z) => slope * z + (Math.Abs(x) > 8f ? 50f : 0f);
        bool was = StairLayout.CutFlight;
        StairLayout.CutFlight = true;
        try
        {
            StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 16f / slope), G);
            Assert.True(plan.Reached, plan.Reason);
            Assert.True(plan.Turns > 0, "climbed turning at the gully's walls");
            Assert.True(plan.MaxBuried <= 1.5f, $"buried {plan.MaxBuried:F2}");
        }
        finally { StairLayout.CutFlight = was; }
    }

    /// <summary>A switchback at 4 m, where nothing else fits: a shaft two lanes wide, walled round (StairOneDirectionTests' shaft),
    /// climbed south up its west lane and north up its east one. The flight arrives on one 4x4 square, a second square lies
    /// beside it, and the next flight leaves the second heading back the way it came, a rise higher than the arriving stair:
    /// the 2 m switchback's two floors abreast, each now a square.</summary>
    [Fact]
    public void SwitchbackIsTwoSquaresAbreastAndTheFlightTurnsBack()
    {
        const float spare = 0.15f, width = StairWidth.TwoStairsMetres;
        float Shaft(float x, float z)
        {
            if (Math.Abs(x) > width + spare || z < -spare || z > 18f) return 60f;
            if (z <= width) return 6f;
            return x < 0f ? 0.5f * (16f - Math.Min(z, 16f)) : 6f + 0.5f * (Math.Min(z, 16f) - width);
        }
        StairPlan plan = StairLayout.Build(new Vector2(-width / 2f, 16f), new Vector2(width / 2f, 16f), Shaft, width: width, kit: StairKit.BlackMarble,
            sunkFoot: false, topLandings: 0);
        Assert.True(plan.Reached, plan.Reason);
        Assert.Equal(1, plan.Switchbacks);
        StairPiece[] walked = Walked(plan);
        int first = Array.FindIndex(walked, p => p.Kind == StairPieceKind.Landing), last = Array.FindLastIndex(walked, p => p.Kind == StairPieceKind.Landing);
        Assert.True(first > 0 && last < walked.Length - 1, "the turn is between two flights");
        StairPiece[] floors = walked.Skip(first).Take(last + 1 - first).ToArray();
        // Two squares, each two rows of a floor a lane, all at one height.
        Assert.Equal(4 * Lanes, floors.Length);
        Assert.All(floors, f => Assert.Equal(StairPieceKind.Landing, f.Kind));
        Assert.All(floors, f => Assert.Equal(floors[0].Position.y, f.Position.y, 3));
        // Side by side: the floors span both lanes of the shaft, two squares' width across.
        float across = floors.Max(f => f.Position.x) - floors.Min(f => f.Position.x);
        Assert.Equal(2f * width - StairLayout.PieceRun, across, 3);
        StairPiece arrive = walked[first - 1], leave = walked[last + 1];
        Assert.Equal(arrive.Position.y + StairLayout.PieceRise, leave.Position.y, 3);
        float bend = Math.Abs(StairLayout.Wrap(leave.YawDegrees - arrive.YawDegrees - 180f + 180f) - 180f);
        Assert.True(bend <= StairLayout.MaxSwitchbackBendSteps * StairLayout.HeadingStep + 1e-3f,
            $"leaves {bend} degrees off the reverse heading");
    }

    /// <summary>A 22.5 degree turn on a stair is filled with a flat
    /// 1 m block at the heading before the turn, level with the stair top before it.</summary>
    [Fact]
    public void ShallowTurnIsFilledWithAFlatBlock()
    {
        Func<float, float, float> uphillRight = (x, z) => 0.3f * z + 0.15f * x;
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(8, 12), uphillRight);

        StairPiece[] blocks = plan.Pieces.Where(p => p.Prefab == "stone_wall_2x1").ToArray();
        Assert.All(blocks, block => Assert.Equal(StairPieceKind.Filler, block.Kind));
        Assert.All(plan.Pieces.Where(p => p.Kind == StairPieceKind.Filler), f =>
            Assert.True(f.YawDegrees % StairLayout.HeadingStep < 1e-3f, $"filler yaw {f.YawDegrees} is off the hammer's grid"));
    }

    /// <summary>Every piece walked on has its walking box kept clear of rock: from just over its walk (a road's
    /// ClearanceLift) to 2 m of headroom over its highest walk, never its body under the walk; ClearanceStretches per stair,
    /// following the steps up.</summary>
    [Fact]
    public void EveryWalkedPieceHasAClearanceFromJustOverItsWalkToHeadroom()
    {
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 24), PlaneAlongZ(0.25f));
        int walkedPieces = plan.Pieces.Count(p => p.Kind != StairPieceKind.Support);
        int stairs = plan.Pieces.Count(p => p.Prefab == StairKit.Stone.Stair);

        Assert.Equal(walkedPieces + stairs * (StairLayout.ClearanceStretches - 1), plan.Clearances.Count);
        Assert.All(plan.Clearances, c =>
        {
            // Over a floor's walk, or a stair stretch's highest (half its rise over its middle).
            float over = StairLayout.HighestWalk(c.Centre, c.Half, c.Surface) - c.Surface;
            Assert.True(Mathf.Abs(over) < 1e-3f || Mathf.Abs(over - StairLayout.PieceRise / StairLayout.ClearanceStretches / 2f) < 1e-3f, $"top {over:F3} over the headroom");
            Assert.True(c.Centre.y - c.Half.y > c.Surface - StairLayout.PieceRise / StairLayout.ClearanceStretches / 2f,
                "the box starts over the stretch's lowest walk, never under the piece's body");
            Assert.True(c.Centre.y - c.Half.y <= c.Surface + RoadRockPolicy.ClearanceLift + 1e-3f, "the box starts no higher than a road's over its walk");
        });
        // The first stair's stretches step up a stretch's rise apart.
        Assert.Equal(StairLayout.PieceRise / StairLayout.ClearanceStretches, plan.Clearances[1].Surface - plan.Clearances[0].Surface, 3);
    }

    /// <summary>Real ground: a 42 m climb up a Mountain face of 1:1 to 2:1 (the lower half of its 82 m staircase, seven tenths
    /// of the way to its top: what the 4 m search reaches within its budget), sampled in game on a 2 m grid. The first search
    /// drifted onto a gentle bench beside it and ran out of steps after 30 stairs (a much longer run is wanted).</summary>
    [Fact]
    public void LongClimbUpARealMountainFaceIsReached()
    {
        StairPlan plan = Face.Value.plan;

        Assert.True(plan.Reached, plan.Reason);
        Assert.InRange(plan.Rise, 40f, 44f);
        Assert.True(plan.MaxBuried <= 1.5f, $"buried {plan.MaxBuried:F2}");
        // Mostly hugging the terrain: some lift is fine, a row of tall pillars is not. Float is priced by the search, never
        // capped: the 4 m rows float 3.77 m on this face; a generated test world floats 3.37 m at most (7 of 152 staircases over
        // 2.5 m), none over 4 m.
        Assert.True(plan.MaxFloat <= 4f, $"floats {plan.MaxFloat:F2} m at worst");
        // A small earthwork exposes a buried stretch, but hugging comes first: never deeper than a road's staircase may cut, the
        // terrain's cap RoadStairRuns refuses a shaped staircase past (RoadConstants.TerrainDeltaMax: the bound this bare
        // layout is held to is the one reachable through RoadStairRuns).
        Assert.True(plan.MaxCut <= RoadConstants.TerrainDeltaMax, $"cuts {plan.MaxCut:F2} m deep at worst");
        Assert.All(plan.Pieces, p => Assert.True(p.YawDegrees % StairLayout.HeadingStep < 1e-3f,
            $"{p.Kind} {p.Prefab} yaw {p.YawDegrees} is off the hammer's grid"));
        // Every turn's wedge gets fillers (StairFillerTests checks they cover it).
        Assert.Contains(plan.Pieces, p => p.Kind == StairPieceKind.Filler);
    }

    /// <summary>A landing lines up with the stair below it; the turn comes
    /// as the next stair leaves it. A landing turned 45 degrees off the stair
    /// below left a gap to the stair above. Only a staircase's last row turns off the stair below it.</summary>
    [Theory]
    [InlineData("face")]
    [InlineData("gentle")]
    [InlineData("hill")]
    public void LandingLinesUpWithTheStairBelowIt(string ground)
    {
        StairPlan plan = ground switch
        {
            "face" => Face.Value.plan,
            "gentle" => StairLayout.Build(new Vector2(0, 0), new Vector2(0, 24), PlaneAlongZ(0.25f)),
            _ => StairLayout.Build(new Vector2(-3, 0), new Vector2(14, 22), (x, z) => 0.4f * z + 2f * Mathf.Sin(x * 0.2f)),
        };
        StairPiece[] walked = Walked(plan);
        Assert.Contains(walked, p => p.Kind == StairPieceKind.Landing);
        for (int i = 1; i < walked.Length; i++)
        {
            // A floor after a stair lines up with it (a stair faces back down its flight), save the staircase's last row,
            // which may turn off it as far as a stair off a floor; a floor after a floor may turn, overlapping it.
            if (walked[i].Kind != StairPieceKind.Landing || walked[i - 1].Kind != StairPieceKind.Stair) continue;
            float off = Math.Abs(StairLayout.Wrap(walked[i].YawDegrees - walked[i - 1].YawDegrees) - 180f);
            // The last row: its lanes, the last Lanes pieces laid.
            if (i >= walked.Length - Lanes) Assert.InRange(off, 0f, StairLayout.MaxJoinTurnSteps * StairLayout.HeadingStep + 1e-3f);
            else Assert.Equal(0f, off, 3);
        }
    }

    /// <summary>A road arriving at the foot going the other way from the climb:
    /// the staircase sets off within 45 degrees of the road and switches back,
    /// and finishes lined up with the road leaving the top (a mini switchback at the end so the direction of the
    /// road mostly lines up with the direction of the stairs).</summary>
    [Fact]
    public void ItsEndsLineUpWithTheRoadAtThem()
    {
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 20), PlaneAlongZ(0.5f), arriving: 180f, leaving: 90f);

        Assert.True(plan.Reached, plan.Reason);
        float Off(float a, float b) => Math.Abs(StairLayout.Wrap(a - b + 180f) - 180f);
        Assert.True(Off(plan.StartHeading, 180f) <= 45.01f, $"sets off at {plan.StartHeading}");
        Assert.True(Off(plan.EndHeading, 90f) <= 45.01f, $"finishes at {plan.EndHeading}");
        Assert.True(plan.Switchbacks > 0 || plan.Turns > 0);
        // The first piece really faces the way the plan says (a stair faces back down its flight).
        StairPiece first = Walked(plan)[0];
        Assert.Equal(plan.StartHeading, first.Kind == StairPieceKind.Stair ? StairLayout.Wrap(first.YawDegrees + 180f) : first.YawDegrees, 3);
    }

    /// <summary>Ground from an x z height grid file, bilinear between samples, clamped at its edges.</summary>
    internal static Func<float, float, float> FixtureGround(string name, int step = 2)
    {
        var heights = new System.Collections.Generic.Dictionary<(int, int), float>();
        int minX = int.MaxValue, maxX = int.MinValue, minZ = int.MaxValue, maxZ = int.MinValue;
        foreach (string line in System.IO.File.ReadLines(System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", name)))
        {
            if (line.StartsWith("#") || line.Trim().Length == 0) continue;
            string[] f = line.Split(' ');
            int x = (int)Math.Round(float.Parse(f[0], System.Globalization.CultureInfo.InvariantCulture));
            int z = (int)Math.Round(float.Parse(f[1], System.Globalization.CultureInfo.InvariantCulture));
            heights[(x, z)] = float.Parse(f[2], System.Globalization.CultureInfo.InvariantCulture);
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
        }
        float H(int x, int z) => heights[(Math.Min(Math.Max(x, minX), maxX), Math.Min(Math.Max(z, minZ), maxZ))];
        return (x, z) =>
        {
            int x0 = (int)Math.Floor(x / step) * step, z0 = (int)Math.Floor(z / step) * step;
            float fx = Mathf.Clamp01((x - x0) / step), fz = Mathf.Clamp01((z - z0) / step);
            return H(x0, z0) * (1 - fx) * (1 - fz) + H(x0 + step, z0) * fx * (1 - fz) + H(x0, z0 + step) * (1 - fx) * fz + H(x0 + step, z0 + step) * fx * fz;
        };
    }

    /// <summary>Where the ground covers a walking surface, the plan lowers it to
    /// just under the steps; where the stair stands on or above the ground,
    /// nothing is cut (a small earthwork to expose a buried stretch).</summary>
    [Fact]
    public void BuriedStretchesGetASmallCutAndExposedOnesNone()
    {
        // The burial rule alone: the end guard (TreadsNearEitherEndAreKeptClearOfEarthwork) cuts every row near the ends.
        using var guard = new EndGuardOff();
        StairPlan onGround = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 20), (x, z) => 0.5f * z - 0.2f);
        Assert.Empty(onGround.Cuts);

        // A mound 0.6 m high across the fall line between z 8 and 12 buries part of the flight.
        Func<float, float, float> mound = (x, z) => 0.5f * z + (z > 8f && z < 12f ? 0.6f : 0f);
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 20), mound);
        Assert.True(plan.Reached, plan.Reason);
        Assert.NotEmpty(plan.Cuts);
        Assert.All(plan.Cuts, c => Assert.InRange(c.z, 8f, 12f));
        Assert.All(plan.Cuts, c => Assert.True(mound(c.x, c.z) > c.y, "a cut only lowers ground"));
        Assert.InRange(plan.MaxCut, 0.6f, 0.6f + StairLayout.CutBelowSurface + 1e-3f);
    }

    /// <summary>Ground grazing one edge of a stair is fine; an edge buried
    /// deeper than <see cref="StairCover.ApproachSearch"/> is dug out across the
    /// row, even when most of the walkway is clear (it is fine if some of the stairs are covered, just not all of them;
    /// too much terrain overlap is not wanted).</summary>
    [Theory]
    [InlineData(0.2f, false)]
    [InlineData(0.6f, true)]
    public void AnEdgeInTheSlopeIsDugOutOnlyWhenDeeplyBuried(float bank, bool dug)
    {
        // The burial rule alone: the end guard (TreadsNearEitherEndAreKeptClearOfEarthwork) cuts every row near the ends.
        using var guard = new EndGuardOff();
        // A bank along one side of a straight flight up +z: the outer 0.6 m of its row (x > 1.4 of the 4 m width's half, 2 m).
        float edge = StairWidth.TwoStairsMetres / 2f - 0.6f;
        Func<float, float, float> ground = (x, z) => 0.5f * z + (x > edge ? bank : 0f);
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 20), ground);
        Assert.True(plan.Reached, plan.Reason);
        Assert.Equal(dug, plan.Cuts.Count > 0);
    }

    /// <summary>A gentle valley floor for 100 m, then a face steeper than 1:1:
    /// 230 m of climb over 300 m. Too long for one search; it follows a coarse
    /// route leg by leg (valley bottom to mountain top, with some flex). The staircase climbs its first 125 m (42 m: the
    /// valley and 25 m of the face), the shortest run that follows a route: the whole climb is past what the 4 m search reaches
    /// within its budget, and starting part-way up the valley (z 25 to 150) is not reached either.</summary>
    private static float ValleyThenFace(float x, float z) =>
        z < 100f ? 0.15f * z : 15f + (z - 100f) * 1.05f + 6f * Mathf.Sin(z * 0.05f) + 4f * Mathf.Sin(x * 0.07f);

    /// <summary>The climb from the valley bottom up onto the face (<see cref="ValleyBottomToMountainTopIsReachedAlongACoarseRoute"/>),
    /// laid once for the three tests that read it, as <see cref="Face"/> is: 125 m, past StairLayout.RouteBeyond (120 m), the
    /// shortest climb that follows a route (to z 150, 74 m up, it takes about 28 s; to z 125, 42 m up, 2.4 s).</summary>
    private static readonly Lazy<StairPlan> Valley = new(() => StairLayout.Build(new Vector2(0, 0), new Vector2(40, 125), ValleyThenFace));

    [Fact]
    public void ValleyBottomToMountainTopIsReachedAlongACoarseRoute()
    {
        StairPlan plan = Valley.Value;

        Assert.True(plan.Reached, plan.Reason);
        Assert.True(plan.Waypoints > 1, "a run this long follows a route");
        Assert.InRange(plan.Rise, 40f, 44f);
        // Steeper than 1:1 it climbs turning: switchbacks or turning flights, whichever the search prices lower (both valid;
        // this face is climbed on turning flights).
        Assert.True(plan.Turns > 0, "a face steeper than 1:1 is climbed turning");
        Assert.True(plan.MaxBuried <= StairCover.RoadStaircase + 1e-3f, $"buried {plan.MaxBuried:F2}");
    }

    /// <summary>The coarse route never climbs steeper than a stair flight: up a
    /// face steeper than 1:1 it zigzags, so it is about twice as long as the climb.</summary>
    [Fact]
    public void CoarseRouteIsNeverSteeperThanAFlight()
    {
        var waypoints = StairRoute.Waypoints(new Vector2(0, 0), new Vector2(40, 300), ValleyThenFace);

        Assert.NotNull(waypoints);
        float length = Vector2.Distance(new Vector2(0, 0), waypoints![0]);
        for (int i = 1; i < waypoints.Count; i++) length += Vector2.Distance(waypoints[i - 1], waypoints[i]);
        float climb = ValleyThenFace(40, 300) - ValleyThenFace(0, 0);
        // Waypoints are thinned to about 12 m, which cuts the zigzag corners a little.
        Assert.True(length >= climb / StairRoute.MaxClimb * 0.85f, $"route {length:F0} m for a {climb:F0} m climb");
    }

    /// <summary>Every tread and landing within EndGuardReach of either end has a cut under
    /// it, buried by the natural ground or not: the road meeting a staircase is held at its end
    /// height, so its earthwork never covers the last steps (a top
    /// step 0.8 m under is hard to walk up). Pieces further in on ground below
    /// them get none.</summary>
    [Fact]
    public void TreadsNearEitherEndAreKeptClearOfEarthwork()
    {
        // A slope gentler than a flight: the treads stand over the ground all the way up.
        float Slope(float x, float z) => 40f + 0.4f * z;
        var plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 40), Slope, sunkFoot: true);
        Assert.True(plan.Reached, plan.Reason);
        Vector2 foot = new(0, 0), top = new(plan.End.x, plan.End.z);
        int guarded = 0, inner = 0;
        // The first walked row is the sunk foot, buried on purpose: skipped (its lanes).
        foreach (StairPiece p in Walked(plan).Skip(Lanes))
        {
            var c = new Vector2(p.Position.x, p.Position.z);
            float tread = p.Kind == StairPieceKind.Stair ? p.Position.y + StairLayout.PieceRise / 2f : p.Position.y + StairKit.Stone.FloorTop;
            bool near = Vector2.Distance(c, foot) <= StairLayout.EndGuardReach || Vector2.Distance(c, top) <= StairLayout.EndGuardReach;
            bool cut = plan.Cuts.Exists(k => Vector2.Distance(new Vector2(k.x, k.z), c) < 1f && k.y <= tread);
            if (near) { guarded++; Assert.True(cut, $"no cut under the {p.Kind} at {p.Position}, {Vector2.Distance(c, foot):F1} m from the foot"); }
            else if (!cut) inner++;
        }
        Assert.True(guarded > 0);
        Assert.True(inner > 0, "pieces away from the ends are left as they were");
    }

    /// <summary>The end guard's reach is measured along the walk (StairLayout.GuardEnds): a
    /// staircase folded under a 10 m cliff, its foot 6 m from the top across the flat, walks far past EndGuardReach between its
    /// ends. Its treads in the middle of the walk stand over the flat and within the reach of an end flat, but not along the
    /// walk: they get no cut. The first and last treads of the walk are cut.</summary>
    [Fact]
    public void TheEndGuardReachIsMeasuredAlongTheWalk()
    {
        static float Cliff(float x, float z) => z >= 10f ? 50f : 40f;
        var plan = StairLayout.Build(new Vector2(0, 2), new Vector2(0, 12), Cliff, allowed: p => FloatBits.Abs(p.x) <= 9f); // room to fold a 4 m row
        Assert.True(plan.Reached, plan.Reason);
        StairPiece[] walked = Walked(plan);
        Vector2 foot = new(0, 2), top = new(plan.End.x, plan.End.z);
        int ends = ((int)Math.Ceiling(StairLayout.EndGuardReach / StairLayout.PieceRun) + 1) * Lanes; // rows of lanes
        Assert.True(walked.Length > 2 * ends + 2, $"a walk of {walked.Length} pieces");
        float Tread(StairPiece p) => p.Kind == StairPieceKind.Stair ? p.Position.y + StairLayout.PieceRise / 2f : p.Position.y + StairKit.Stone.FloorTop;
        bool Cut(StairPiece p) => plan.Cuts.Exists(k => Vector2.Distance(new Vector2(k.x, k.z), new Vector2(p.Position.x, p.Position.z)) < 0.5f && k.y <= Tread(p));
        Assert.True(Cut(walked[0]) && Cut(walked[walked.Length - 1]), "the walk's first and last treads are cut");
        int flatNear = 0;
        for (int i = ends; i < walked.Length - ends; i++)
        {
            StairPiece p = walked[i];
            var c = new Vector2(p.Position.x, p.Position.z);
            if (Cliff(c.x, c.y) > Tread(p) - StairLayout.CutBelowSurface) continue;
            if (Vector2.Distance(c, foot) > StairLayout.EndGuardReach && Vector2.Distance(c, top) > StairLayout.EndGuardReach) continue;
            flatNear++;
            Assert.False(Cut(p), $"the {p.Kind} at {p.Position}, walked piece {i} of {walked.Length}, is cut");
        }
        Assert.True(flatNear > 0, "treads within the reach of an end flat, far from both along the walk: " + string.Join(" ", walked.Select(w => $"{w.Kind.ToString()[0]}({w.Position.x:F0},{w.Position.z:F0},{w.Position.y:F1})")));
    }

    /// <summary>A stair flight climbs between two switchbacks: two with only
    /// floors between them made a pad that shuffled the stair 4 m sideways on
    /// the summit run. At 4 m a switchback is the 180 over a landing (two squares, 90 + 90; StairTurns' whole turn over the
    /// landing): MinFlightBetweenSwitchbacks stair rows climb between two, and from the foot (a switchback after the first
    /// stair stood its pad over the road it leaves).</summary>
    [Theory]
    [InlineData("gully")]
    [InlineData("face")]
    [InlineData("valley")]
    public void AFlightClimbsBetweenTwoSwitchbacks(string ground)
    {
        StairPlan plan = ground switch
        {
            "gully" => StairLayout.Build(new Vector2(0, 0), new Vector2(0, 16), Gully),
            "face" => Face.Value.plan,
            _ => Valley.Value,
        };
        Assert.True(plan.Reached, plan.Reason);
        // The walk in rows: a row's lanes are laid one after another, one kind, heading and height.
        var rows = new List<StairPiece>();
        foreach (StairPiece p in Walked(plan))
        {
            StairPiece? last = rows.Count > 0 ? rows[rows.Count - 1] : null;
            if (last is StairPiece l && l.Kind == p.Kind && l.YawDegrees == p.YawDegrees && Math.Abs(l.Position.y - p.Position.y) < 1e-3f) continue;
            rows.Add(p);
        }
        int stairsSinceSwitchback = 0;
        StairPiece? before = null; // the stair row before the landing being walked
        bool onLanding = false;
        foreach (StairPiece row in rows)
        {
            if (row.Kind == StairPieceKind.Landing) { onLanding = true; continue; }
            if (onLanding && before is StairPiece b)
            {
                float whole = Math.Abs(StairLayout.Wrap(row.YawDegrees - b.YawDegrees + 180f) - 180f);
                if (Math.Abs(whole - 180f) < 1e-3f)
                {
                    Assert.True(stairsSinceSwitchback >= StairLayout.MinFlightBetweenSwitchbacks,
                        $"a switchback {stairsSinceSwitchback} stair row(s) after the last one or the foot, at {row.Position}");
                    stairsSinceSwitchback = 0;
                }
            }
            onLanding = false;
            before = row;
            stairsSinceSwitchback++;
        }
    }

    /// <summary>No walked piece lies over another, seen from above, except one in its own row or the row just before it
    /// (floors may overlap at a turn; a 4 m row's lanes are laid one after another): an upper flight over a
    /// lower one has nowhere for its supports to stand.</summary>
    [Theory]
    [InlineData("face")]
    [InlineData("summit")]
    public void NoFlightLiesOverAnother(string ground)
    {
        StairPlan plan = ground == "face"
            ? Face.Value.plan
            : Valley.Value;
        Assert.True(plan.Reached, plan.Reason);
        StairPiece[] walked = Walked(plan);

        static bool Overlap(StairPiece p, StairPiece q)
        {
            Vector2 cp = new(p.Position.x, p.Position.z), cq = new(q.Position.x, q.Position.z);
            Vector2[] axes = { StairLayout.Forward(p.YawDegrees), StairLayout.Right(p.YawDegrees), StairLayout.Forward(q.YawDegrees), StairLayout.Right(q.YawDegrees) };
            foreach (Vector2 axis in axes)
            {
                float r = Math.Abs(Vector2.Dot(StairLayout.Forward(p.YawDegrees), axis)) + Math.Abs(Vector2.Dot(StairLayout.Right(p.YawDegrees), axis))
                        + Math.Abs(Vector2.Dot(StairLayout.Forward(q.YawDegrees), axis)) + Math.Abs(Vector2.Dot(StairLayout.Right(q.YawDegrees), axis));
                if (Math.Abs(Vector2.Dot(cq - cp, axis)) >= r - 0.2f) return false;
            }
            return true;
        }
        // Each walked piece's row: a row's lanes are laid one after another, one kind, heading and height.
        var row = new int[walked.Length];
        for (int k = 1; k < walked.Length; k++)
            row[k] = row[k - 1] + (walked[k].Kind == walked[k - 1].Kind && walked[k].YawDegrees == walked[k - 1].YawDegrees
                && Math.Abs(walked[k].Position.y - walked[k - 1].Position.y) < 1e-3f ? 0 : 1);
        for (int i = 0; i < walked.Length; i++)
            for (int j = i + 1; j < walked.Length; j++)
                if (row[j] - row[i] > 1)
                    Assert.False(Overlap(walked[i], walked[j]), $"{walked[j].Kind} at {walked[j].Position} over {walked[i].Kind} at {walked[i].Position}");
    }

    /// <summary>A staircase ends level with the ground at its own end, not merely
    /// near the goal's height: on a steep slope one stopped 2.4 m under the ground
    /// there and the road leaving it was dug 5 m into the hill.</summary>
    [Fact]
    public void ItEndsLevelWithTheGroundAtItsEnd()
    {
        var (plan, ground) = Face.Value;

        Assert.True(plan.Reached, plan.Reason);
        Assert.InRange(plan.End.y - ground(plan.End.x, plan.End.z), -StairLayout.ReachHeight - 1e-3f, StairLayout.ReachHeight + 1e-3f);
    }

    /// <summary>A generated staircase ends on a floor carried on straight from its
    /// top step, level with it, and the road meets that floor's far edge (a flat 2x2 landing or two
    /// that clips into the road).</summary>
    [Fact]
    public void ItCanEndOnALandingForTheRoad()
    {
        Func<float, float, float> ground = PlaneAlongZ(0.5f);
        StairPlan bare = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 20), ground);
        StairPlan landed = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 20), ground, topLandings: 1);

        Assert.True(landed.Reached, landed.Reason);
        var walkedLanded = Walked(landed);
        StairPiece last = walkedLanded[walkedLanded.Length - 1];
        Assert.Equal(StairPieceKind.Landing, last.Kind);
        Assert.Equal(bare.End.y, landed.End.y, 3);
        Vector2 step = new Vector2(landed.End.x - bare.End.x, landed.End.z - bare.End.z);
        Assert.Equal(StairLayout.PieceRun, step.magnitude, 2);
        Assert.Equal(StairLayout.Wrap(landed.EndHeading), StairLayout.Bearing(new Vector2(0f, 0f), step), 1);
        // Its walking surface is the top step's.
        Assert.Equal(landed.End.y, last.Position.y + StairKit.Stone.FloorTop, 3);
    }

    /// <summary>A generated staircase starts with one more stair sunk a step into the
    /// ground, so the flight comes up out of the road rather than standing on it
    /// with a lip (one extra set of stairs clipped down into the
    /// earth makes it connect better); no earthwork uncovers it.</summary>
    [Fact]
    public void ItCanStartWithAStairSunkIntoTheGround()
    {
        Func<float, float, float> ground = PlaneAlongZ(0.5f);
        StairPlan bare = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 20), ground);
        StairPlan sunk = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 20), ground, sunkFoot: true);

        Assert.True(sunk.Reached, sunk.Reason);
        // One more row (a stair a lane), each lane under the bare flight's first row's.
        for (int l = 0; l < Lanes; l++)
        {
            StairPiece first = Walked(bare)[l];
            StairPiece below = Walked(sunk)[l];
            Assert.Equal(StairPieceKind.Stair, below.Kind);
            Assert.Equal(first.YawDegrees, below.YawDegrees, 3);
            Assert.Equal(first.Position.y - StairLayout.PieceRise, below.Position.y, 3);
            // One run back down the flight.
            Vector2 back = new Vector2(first.Position.x - below.Position.x, first.Position.z - below.Position.z);
            Assert.Equal(StairLayout.PieceRun, back.magnitude, 2);
        }
        // Nothing dug to show it.
        Assert.Equal(bare.Cuts.Count, sunk.Cuts.Count);
        Assert.Equal(Walked(bare).Length + Lanes, Walked(sunk).Length);
    }

    /// <summary>A cliff the stair cannot climb within its piece budget is reported, not faked.</summary>
    [Fact]
    public void UnclimbableCliffIsReportedNotReached()
    {
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 4), (x, z) => z > 2f ? 400f : 0f, maxExpansions: 1000);

        Assert.False(plan.Reached);
        Assert.NotEqual("", plan.Reason);
    }

    /// <summary>A flight that reaches the ledge it climbs to does not end on a switchback: finishing on
    /// the pad turned back the way it came, and the steps down off the top ran back down beside the
    /// flight, two rows wide (MountainCave02 -2560,1536: the double stairs looked like
    /// a bug).</summary>
    [Fact]
    public void AStaircaseDoesNotEndOnASwitchbackFacingBackDownItsFlight()
    {
        // Up a 0.5 face along z to 5 m at z = 10; past it, a ledge at 5 m to the left (x < -1) and a
        // drop to 2 m straight ahead: the floor straight on overhangs the drop, the switchback's
        // second floor stands on the ledge.
        float Ground(float x, float z) => z <= 0f ? 0f : x < -1f && z > 8f ? 5f : z >= 9.9f ? 2f : 0.5f * z;
        Vector2 from = new(0f, 0f), to = new(-3f, 14f);

        // Held to the edge cover an approach is held to, nothing turned off the flight fits onto the ledge.
        StairPlan plan = StairLayout.Build(from, to, Ground, maxBuried: StairCover.ApproachSearch, arriveWithin: 6f);

        Assert.True(plan.Reached, plan.Reason);
        float back = Mathf.Abs(StairLayout.Wrap(plan.EndHeading - StairLayout.Bearing(from, to) + 180f) - 180f);
        Assert.True(back < 90f, $"ends facing {plan.EndHeading} after {plan.Switchbacks} switchback(s): "
            + string.Join(" ", plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair || p.Kind == StairPieceKind.Landing)
                .Select(p => FormattableString.Invariant($"{p.Kind}({p.Position.x:F1},{p.Position.y:F1},{p.Position.z:F1})y{p.YawDegrees}"))));
    }
}
