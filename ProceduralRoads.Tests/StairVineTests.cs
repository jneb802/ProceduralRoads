using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Vines on black marble staircases, hung as the Dvergr viaduct hangs its corbels' (Vines.OnCorbel): a curtain
/// down one cornice column of a walking piece at the viaduct's chance, a vine on each course still laid, none in the
/// ground, none in the headroom over a walked surface, never read by the support rule.
/// </summary>
public class StairVineTests
{
    private static readonly StairKit Marble = StairKit.BlackMarble;

    /// <summary>A bank rising west a metre a metre, at 9.2 m under the flight's west edge (x = -1) at z = 1, rising with the flight half
    /// a metre a metre north: 0.8 m under each stair there, so the cornice columns back onto it from their top course
    /// (StairSupport.StandsFree: a free-standing column is straight and hangs no vine).</summary>
    private static float Slope(float x, float z) => 8.7f + z / 2f + (-1f - x);

    /// <summary>A flight of <paramref name="n"/> black marble stairs climbing +z from (0, 10, 0) along the slope, a stair a
    /// rise up and a run on.</summary>
    private static List<StructurePiece> Flight(int n) => Enumerable.Range(0, n).Select(i => new StructurePiece
    {
        Kind = StructurePieceKind.StairStep, Prefab = Marble.Stair, Position = new Vector3(0f, 10f + i, 1f + 2f * i), YawDegrees = 180f,
    }).ToList();

    private static Heightmap.Biome Mistlands(float x, float z) => Heightmap.Biome.Mistlands;

    private static List<StructurePiece> Vines(IReadOnlyList<StructurePiece> walking, out List<StructurePiece> supports,
        Func<float, float, Heightmap.Biome>? biomeAt = null)
    {
        var vines = new List<StructurePiece>();
        supports = StairSupport.Lay(Marble, walking, Slope, (x, z) => Slope(x, z), vines: vines, biomeAt: biomeAt ?? Mistlands);
        return vines;
    }

    [Fact]
    public void ACorbelsVineIsTheViaductsVanillaOne()
    {
        // Mistlands_Viaduct1's middle pier on a deck heading +z (DvergrViaduct.PierVines): the corbel at du 5, v -0.5, 3 m
        // under the deck, turned 270, carries the vine at du 5.55, 2.96 m under it, turned 180, pitched 26 degrees, hanging.
        // On a deck heading 0, along is +z and v is -x.
        var corbel = new StructurePiece { Kind = StructurePieceKind.ViaductPier, Prefab = DvergrViaduct.Corbel, Position = new Vector3(0.5f, -3f, 5f), YawDegrees = 270f };
        StructurePiece vine = ProceduralRoads.Vines.OnCorbel(corbel);
        Assert.Equal(ProceduralRoads.Vines.Prefab, vine.Prefab);
        Assert.Equal(StructurePieceKind.Flair, vine.Kind);
        Assert.Equal(5.55f, vine.Position.z, 3);
        Assert.Equal(0.5f, vine.Position.x, 3);
        Assert.Equal(-2.96f, vine.Position.y, 3);
        Assert.Equal(180f, vine.YawDegrees, 3);
        Assert.Equal(-26f, vine.PitchDegrees, 3);
        Assert.Equal(180f, vine.RollDegrees, 3);
        // The corbel on the pier's other side (du -5, turned 90) carries curtain 2's vine at du -5.55, turned 0.
        StructurePiece other = ProceduralRoads.Vines.OnCorbel(new StructurePiece { Prefab = DvergrViaduct.Corbel, Position = new Vector3(0.5f, -3f, -5f), YawDegrees = 90f });
        Assert.Equal(-5.55f, other.Position.z, 3);
        Assert.Equal(0f, other.YawDegrees, 3);
    }

    [Fact]
    public void EveryVineHangsOnACorniceLaidOverTheGroundAndUnderTheWalk()
    {
        List<StructurePiece> walking = Flight(24);
        List<StructurePiece> vines = Vines(walking, out List<StructurePiece> supports);
        Assert.NotEmpty(vines);
        List<StructurePiece> cornices = supports.Where(p => p.Prefab == "blackmarble_out_1").ToList();
        foreach (StructurePiece v in vines)
        {
            Assert.Contains(cornices, c => Vector3.Distance(ProceduralRoads.Vines.OnCorbel(c).Position, v.Position) < 0.001f
                && Mathf.Abs(ProceduralRoads.Vines.OnCorbel(c).YawDegrees - v.YawDegrees) < 0.01f);
            Assert.True(v.Position.y >= Slope(v.Position.x, v.Position.z), $"vine at {v.Position} in the ground");
            // Its leaves (1.26 m over it at most) stay under the walking surface of the stair over it.
            StructurePiece over = walking.Single(s => Mathf.Abs(v.Position.z - s.Position.z) <= 1f);
            Assert.True(v.Position.y + 1.26f < over.Position.y + 0.75f, $"vine at {v.Position} over the walk of the stair at {over.Position}");
            // Hanging off the open, downhill side: its local +z into the stone, west.
            Vector3 into = StructurePlacement.Rotation(v) * new Vector3(0f, 0f, 1f);
            Assert.True(into.x < -0.8f, $"vine at {v.Position} faces {into}");
        }
    }

    [Fact]
    public void ACurtainIsOneColumnOfAPieceAtTheViaductsChanceTheSameOnEveryLaying()
    {
        List<StructurePiece> walking = Flight(40);
        List<StructurePiece> vines = Vines(walking, out _);
        // One column a piece: its upper half's, at z 1.5 m along it.
        var curtains = vines.Select(v => walking.Single(s => Mathf.Abs(v.Position.z - s.Position.z) <= 1f)).Distinct().ToList();
        Assert.All(vines, v => Assert.Equal(1.5f, v.Position.z % 2f, 2));
        Assert.NotEmpty(curtains);
        // The curtain's roll: the viaduct's 40 %, per piece.
        int there = Enumerable.Range(0, 2000).Count(i => StairWear.Roll(new Vector3(i * 2f, 10f + i, -i * 2f), StairWear.RoleVine) < ProceduralRoads.Vines.CurtainChance);
        Assert.InRange(there, 720, 880);
        // Each curtain hangs a vine on every course of its column whose vine's origin is out of the ground.
        foreach (StructurePiece s in curtains)
        {
            var mine = vines.Where(v => Mathf.Abs(v.Position.z - s.Position.z) <= 1f).OrderByDescending(v => v.Position.y).ToList();
            for (int i = 1; i < mine.Count; i++) Assert.Equal(2f, mine[i - 1].Position.y - mine[i].Position.y, 3);
        }
        string Sig(List<StructurePiece> ps) => string.Join("|", ps.Select(p => FormattableString.Invariant($"{p.Position.x:F3},{p.Position.y:F3},{p.Position.z:F3}/{p.YawDegrees:F1}")));
        Assert.Equal(Sig(vines), Sig(Vines(Flight(40), out _)));
    }

    [Fact]
    public void ACurtainReachesDownToTheGround()
    {
        // As vanilla's Mistlands Dvergr structures drape theirs to the grass: the lowest vine of a curtain whose origin is
        // out of the ground is hung, however near the ground it stands; none has its origin in it.
        List<StructurePiece> walking = Flight(40);
        List<StructurePiece> vines = Vines(walking, out List<StructurePiece> supports);
        Assert.True(vines.Min(v => v.Position.y - Slope(v.Position.x, v.Position.z)) < ProceduralRoads.Vines.ViaductGroundClear, $"lowest vine {vines.Min(v => v.Position.y - Slope(v.Position.x, v.Position.z))} over the ground");
        var hung = new HashSet<Vector3>(vines.Select(v => v.Position));
        var curtains = vines.Select(v => walking.Single(s => Mathf.Abs(v.Position.z - s.Position.z) <= 1f)).Distinct().ToList();
        foreach (StructurePiece c in supports.Where(p => p.Prefab == "blackmarble_out_1"))
        {
            StructurePiece vine = ProceduralRoads.Vines.OnCorbel(c);
            if (!curtains.Any(s => Mathf.Abs(vine.Position.z - s.Position.z) <= 0.6f && vine.Position.z > s.Position.z)) continue;
            bool outOfGround = vine.Position.y >= Slope(vine.Position.x, vine.Position.z);
            Assert.True(outOfGround == hung.Contains(vine.Position), $"cornice at {c.Position}: vine at {vine.Position} hung {hung.Contains(vine.Position)}");
        }
    }

    [Fact]
    public void NoVineHangsIntoTheHeadroomOverAWalkedSurface()
    {
        List<StructurePiece> walking = Flight(40);
        List<StructurePiece> vines = Vines(walking, out _);
        StructurePiece top = vines.OrderByDescending(v => v.Position.y).First();
        StructurePiece stair = walking.Single(s => Mathf.Abs(top.Position.z - s.Position.z) <= 1f);
        // A floor laid on past the stair's far end with its walk 0.8 m under the stair's underside, into whose headroom the
        // top vine's leaves reach past the stair's end (an odd layout, laid by hand): that vine is not hung.
        var floor = new StructurePiece
        {
            Kind = StructurePieceKind.StairFloor, Prefab = Marble.Floor, YawDegrees = 0f,
            Position = new Vector3(0f, stair.Position.y - 0.8f - Marble.FloorTop, stair.Position.z + 2f),
        };
        var with = new List<StructurePiece>(walking.Where(s => s.Position.z < stair.Position.z + 1.5f)) { floor };
        List<StructurePiece> hung = Vines(with, out List<StructurePiece> supports);
        // Its cornice still laid: the vine is left out for the headroom alone.
        Assert.Contains(supports, c => c.Prefab == "blackmarble_out_1" && Vector3.Distance(ProceduralRoads.Vines.OnCorbel(c).Position, top.Position) < 0.001f);
        Assert.DoesNotContain(hung, v => Vector3.Distance(v.Position, top.Position) < 0.001f);
    }

    /// <summary>A stair's headroom is a road's (RockClearances.Top: the walker's box from its lift to 2.1 m over the walk), not
    /// 2 m over it. The same hand-laid floor past the stair's end, set so the top vine's lowest leaves (1.17 m under its origin)
    /// hang <paramref name="over"/> its walk: 2.05 m over is in its headroom (the vine is left out), 2.15 m is over it (hung).</summary>
    [Theory]
    [InlineData(2.05f, false)]
    [InlineData(2.15f, true)]
    public void AStairsHeadroomIsARoadsBox(float over, bool hangs)
    {
        List<StructurePiece> walking = Flight(40);
        List<StructurePiece> vines = Vines(walking, out _);
        StructurePiece top = vines.OrderByDescending(v => v.Position.y).First();
        StructurePiece stair = walking.Single(s => Mathf.Abs(top.Position.z - s.Position.z) <= 1f);
        var floor = new StructurePiece
        {
            Kind = StructurePieceKind.StairFloor, Prefab = Marble.Floor, YawDegrees = 0f,
            Position = new Vector3(0f, top.Position.y - 1.17f - over - Marble.FloorTop, stair.Position.z + 2f),
        };
        var with = new List<StructurePiece>(walking.Where(s => s.Position.z < stair.Position.z + 1.5f)) { floor };
        List<StructurePiece> hung = Vines(with, out _);
        Assert.Equal(hangs, hung.Any(v => Vector3.Distance(v.Position, top.Position) < 0.001f));
    }

    [Fact]
    public void AStaircaseClimbingOutOfTheMistlandsIntoTheMountainsIsBareUpThere()
    {
        // Vanilla's vines grow only in the Meadows and the Mistlands (RoadRules.Vines): the flight's upper part,
        // past the middle of its vines, stands in the Mountains.
        List<StructurePiece> walking = Flight(40);
        List<StructurePiece> mist = Vines(walking, out _);
        float line = mist.Select(v => v.Position.z).OrderBy(z => z).ElementAt(mist.Count / 2) - 0.1f;
        Heightmap.Biome Biome(float x, float z) => z > line ? Heightmap.Biome.Mountain : Heightmap.Biome.Mistlands;
        List<StructurePiece> split = Vines(walking, out _, Biome);
        Assert.Contains(mist, v => v.Position.z > line);
        Assert.Contains(split, v => v.Position.z <= line);
        Assert.DoesNotContain(split, v => v.Position.z > line);
        // Below the line, the same vines as an all-Mistlands flight.
        Assert.Equal(mist.Where(v => v.Position.z <= line).Select(v => v.Position), split.Select(v => v.Position));
        // The Meadows grow them too (vanilla's woodhouses), any other biome none.
        Assert.NotEmpty(Vines(walking, out _, (x, z) => Heightmap.Biome.Meadows));
        foreach (Heightmap.Biome b in new[] { Heightmap.Biome.Mountain, Heightmap.Biome.BlackForest, Heightmap.Biome.Plains, Heightmap.Biome.DeepNorth, Heightmap.Biome.AshLands, Heightmap.Biome.Swamp })
            Assert.Empty(Vines(walking, out _, (x, z) => b));
    }

    [Fact]
    public void TheSupportRuleNeverReadsAVineAndStoneHasNone()
    {
        List<StructurePiece> walking = Flight(12);
        List<StructurePiece> vines = Vines(walking, out List<StructurePiece> supports);
        Assert.NotEmpty(vines);
        var all = walking.Concat(supports).Concat(vines).ToList();
        Assert.DoesNotContain(StairSupport.Holding(all, (x, z) => Slope(x, z)), h => h.Piece.Kind == StructurePieceKind.Flair);
        // The same supports with vines asked for or not.
        Assert.Equal(supports.Count, StairSupport.Lay(Marble, walking, Slope, (x, z) => Slope(x, z)).Count);
        // Stone lays no cornices: no vines.
        var stone = walking.Select(s => new StructurePiece { Kind = s.Kind, Prefab = StairKit.Stone.Stair, Position = s.Position, YawDegrees = s.YawDegrees }).ToList();
        var none = new List<StructurePiece>();
        StairSupport.Lay(StairKit.Stone, stone, Slope, (x, z) => Slope(x, z), vines: none, biomeAt: Mistlands);
        Assert.Empty(none);
        // No biome to read: none hung.
        StairSupport.Lay(Marble, walking, Slope, (x, z) => Slope(x, z), vines: none);
        Assert.Empty(none);
    }

    /// <summary>Level ground 1.5 m under the flight's foot: the columns of the pieces low enough to wall would stand free of it (StairSupport.StandsFree),
    /// so those are walled straight down in black marble's blocks.</summary>
    private static float Level(float x, float z) => 8.5f;

    [Fact]
    public void AWallHangsVinesDownItsOpenFace()
    {
        List<StructurePiece> walking = Flight(16);
        var vines = new List<StructurePiece>();
        List<StructurePiece> supports = StairSupport.Lay(Marble, walking, Level, (x, z) => Level(x, z), vines: vines, biomeAt: Mistlands);
        List<StructurePiece> blocks = supports.Where(p => p.Prefab is "blackmarble_2x1x1" or "blackmarble_1x1").ToList();
        Assert.NotEmpty(blocks);
        // The walls' vines (level; a cornice's are pitched to its corbel slope, Vines.OnCorbel).
        List<StructurePiece> walled = vines.Where(v => v.PitchDegrees == 0f).ToList();
        Assert.NotEmpty(walled);
        foreach (StructurePiece v in walled)
        {
            // On a wall block still laid, its origin on the block's face, out of the ground, upright and hanging.
            Assert.Contains(blocks, b => ProceduralRoads.Vines.Touches(v, b));
            Assert.True(v.Position.y >= Level(v.Position.x, v.Position.z), $"vine at {v.Position} in the ground");
            Assert.Equal(0f, v.PitchDegrees, 3);
            Assert.Equal(ProceduralRoads.Vines.Hanging, v.RollDegrees, 3);
            // Its local +z into the wall, across the flight: the wall's open face is the flight's edge (x = +-1).
            Vector3 into = StructurePlacement.Rotation(v) * new Vector3(0f, 0f, 1f);
            Assert.True(Mathf.Abs(into.x) > 0.99f && Mathf.Abs(Mathf.Abs(v.Position.x) - 1f) < 0.001f && Math.Sign(into.x) == -Math.Sign(v.Position.x),
                $"vine at {v.Position} faces {into}");
            // At its piece's middle, 2 m apart down from a metre under it.
            StructurePiece over = walking.Single(s => Mathf.Abs(v.Position.z - s.Position.z) <= 1f);
            Assert.Equal(over.Position.z, v.Position.z, 3);
            float k = (over.Position.y - 1f - v.Position.y) / 2f;
            Assert.True(k > -0.001f && Mathf.Abs(k - Mathf.Round(k)) < 0.001f, $"vine at {v.Position} under the stair at {over.Position}");
        }
        // A curtain under a piece at the curtain chance, down to the ground: each curtain's vines every 2 m to its lowest
        // course out of the ground.
        foreach (var curtain in walled.GroupBy(v => v.Position.z))
        {
            List<float> ys = curtain.Select(v => v.Position.y).OrderByDescending(y => y).ToList();
            for (int i = 1; i < ys.Count; i++) Assert.Equal(2f, ys[i - 1] - ys[i], 3);
            Assert.True(ys[ys.Count - 1] - 2f < Level(0f, 0f), $"curtain at z {curtain.Key} stops at {ys[ys.Count - 1]} over the ground");
        }
        // No vines asked for: the same supports, piece for piece.
        string Sig(IEnumerable<StructurePiece> ps) => string.Join("|", ps.Select(p => FormattableString.Invariant($"{p.Prefab}@{p.Position.x:F3},{p.Position.y:F3},{p.Position.z:F3}/{p.YawDegrees:F1}")));
        Assert.Equal(Sig(supports), Sig(StairSupport.Lay(Marble, walking, Level, (x, z) => Level(x, z))));
        // The same flight in stone: walled too, but stone hangs none (StairKit.Vines).
        var stone = walking.Select(s => new StructurePiece { Kind = s.Kind, Prefab = StairKit.Stone.Stair, Position = s.Position, YawDegrees = s.YawDegrees }).ToList();
        var none = new List<StructurePiece>();
        StairSupport.Lay(StairKit.Stone, stone, Level, (x, z) => Level(x, z), vines: none, biomeAt: Mistlands);
        Assert.Empty(none);
    }

    /// <summary>A 4 m flight (two lanes side by side at x = <paramref name="west"/> and 2 m east of it, one wider stair: StairLanes)
    /// of <paramref name="n"/> black marble stairs climbing +z from y 10, z 1, a stair a rise up and a run on.</summary>
    private static List<StructurePiece> WideFlight(int n, float west = -1f) => Enumerable.Range(0, n).SelectMany(i => new[] { west, west + 2f }.Select(x => new StructurePiece
    {
        Kind = StructurePieceKind.StairStep, Prefab = Marble.Stair, Position = new Vector3(x, 10f + i, 1f + 2f * i), YawDegrees = 180f,
    })).ToList();

    /// <summary>Level ground 6 m under the flight's foot: a wide flight of a few stairs stands free of it (StairSupport.StandsFree) and its
    /// walls reach it (StairSupport.MostStraightCourses).</summary>
    private static float Low(float x, float z) => 4f;

    /// <summary>
    /// A wide flight standing free of level ground (StairSupport.StandsFree: walled straight down under both its outer edges, the
    /// outside lane under its downhill half, the inside lane under its uphill half) is open on both faces, so each face hangs its
    /// vines by the same rules and numbers (free-standing supports get vines on both faces): a lane's
    /// curtain down its own wall's outer face, there at its piece's roll, every 2 m from a metre under the stair, on a block still laid.
    /// </summary>
    [Fact]
    public void AWideFlightStandingFreeHangsVinesDownBothItsOuterFaces()
    {
        List<StructurePiece> walking = WideFlight(6);
        var vines = new List<StructurePiece>();
        List<StructurePiece> supports = StairSupport.Lay(Marble, walking, Low, (x, z) => Low(x, z), vines: vines, biomeAt: Mistlands, width: 4f);
        Assert.DoesNotContain(supports, p => p.Prefab == "blackmarble_out_1");
        List<StructurePiece> blocks = supports.Where(p => p.Prefab is "blackmarble_2x1x1" or "blackmarble_1x1").ToList();
        Assert.DoesNotContain(vines, v => v.PitchDegrees != 0f);
        foreach (StructurePiece v in vines)
        {
            // On the row's outer edge (x = +-2), into the wall under it, on a block still laid, out of the ground.
            Vector3 into = StructurePlacement.Rotation(v) * new Vector3(0f, 0f, 1f);
            Assert.True(Mathf.Abs(Mathf.Abs(v.Position.x) - 2f) < 0.001f && into.x * Math.Sign(v.Position.x) < -0.99f, $"vine at {v.Position} faces {into}");
            Assert.Contains(blocks, b => ProceduralRoads.Vines.Touches(v, b));
            Assert.True(v.Position.y >= Low(v.Position.x, v.Position.z), $"vine at {v.Position} in the ground");
        }
        // Both faces hang: the east lane's curtains down the east face and the west lane's down the west face.
        Assert.Contains(vines, v => v.Position.x > 0f);
        Assert.Contains(vines, v => v.Position.x < 0f);
        // Each face by the same rule: a curtain only under a stair of its own lane, every 2 m from a metre (or more) under it.
        foreach (var curtain in vines.GroupBy(v => (Math.Sign(v.Position.x), Mathf.Round(v.Position.z * 1000f))))
        {
            StructurePiece over = walking.Single(s => Math.Sign(s.Position.x) == curtain.Key.Item1 && Mathf.Abs(s.Position.z - curtain.First().Position.z) < 0.001f);
            List<float> ys = curtain.Select(v => v.Position.y).OrderByDescending(y => y).ToList();
            float k = (over.Position.y - 1f - ys[0]) / 2f;
            Assert.True(k > -0.001f && Mathf.Abs(k - Mathf.Round(k)) < 0.001f, $"curtain at {curtain.First().Position} under the stair at {over.Position}");
            for (int i = 1; i < ys.Count; i++) Assert.Equal(2f, ys[i - 1] - ys[i], 3);
        }
        // No vines asked for: the same supports, piece for piece.
        string Sig(IEnumerable<StructurePiece> ps) => string.Join("|", ps.Select(p => FormattableString.Invariant($"{p.Prefab}@{p.Position.x:F3},{p.Position.y:F3},{p.Position.z:F3}/{p.YawDegrees:F1}")));
        Assert.Equal(Sig(supports), Sig(StairSupport.Lay(Marble, walking, Low, (x, z) => Low(x, z), width: 4f)));
    }

    /// <summary>
    /// A wide flight against the bank (its cornice columns back onto the slope: not free-standing) keeps one face: its cornice
    /// curtains down the outside lane's columns on the open side, and the inside lane's wall against the bank hangs none.
    /// </summary>
    [Fact]
    public void AWideFlightAgainstTheBankHangsVinesOnItsOpenSideOnly()
    {
        List<StructurePiece> walking = WideFlight(12, west: 0f);
        var vines = new List<StructurePiece>();
        List<StructurePiece> supports = StairSupport.Lay(Marble, walking, Slope, (x, z) => Slope(x, z), vines: vines, biomeAt: Mistlands, width: 4f);
        Assert.Contains(supports, p => p.Prefab == "blackmarble_out_1");
        Assert.NotEmpty(vines);
        // The bank rises west: every vine east of the row's middle (x = 1), none on the wall against the bank.
        Assert.All(vines, v => Assert.True(v.Position.x > 1f, $"vine at {v.Position} against the bank"));
    }
}
