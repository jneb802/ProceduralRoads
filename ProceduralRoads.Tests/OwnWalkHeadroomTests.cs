using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A staircase over its own lower rows (a small overlap seen from above is fine): allowed only with a
/// player's headroom over them, the one headroom (StairLayout.ClearanceOf's walking box, RockClearances.Bottom to RockClearances.Top,
/// RoadRockPolicy.ClearanceHeight over RoadRockPolicy.ClearanceLift); StairLayout.OverItsOwnWalk, read by RoadStairRuns.Blocked and
/// StairKeepOut.WalkRefusal. No number of its own: the cases are built from the owners' values.
/// </summary>
[Collection("RoadStatics")]
public sealed class OwnWalkHeadroomTests
{
    /// <summary>A generated staircase on a ridge top (at 9080,-423) as laid: black marble, one full turn of 9 m, its top
    /// fillers (rows 64-67, 41.05) over its own fillers 20/21 (34.05) and its top floors over 25/26, 5 m and more over them.</summary>
    private static readonly (string kind, string prefab, float x, float y, float z, float yaw)[] CoiledTower =
    {
        ("StairFloor", "blackmarble_floor", 9087.000f, 32.053f, -431.000f, 0.00f),
        ("StairFloor", "blackmarble_floor", 9089.000f, 32.053f, -431.000f, 0.00f),
        ("StairFloor", "blackmarble_floor", 9087.307f, 32.053f, -429.459f, 22.50f),
        ("StairFloor", "blackmarble_floor", 9089.154f, 32.053f, -430.224f, 22.50f),
        ("StairFloor", "blackmarble_floor", 9088.072f, 32.053f, -427.611f, 22.50f),
        ("StairFloor", "blackmarble_floor", 9089.920f, 32.053f, -428.376f, 22.50f),
        ("StairFloor", "blackmarble_floor", 9088.227f, 32.053f, -426.835f, 0.00f),
        ("StairFloor", "blackmarble_floor", 9090.227f, 32.053f, -426.835f, 0.00f),
        ("StairFiller", "blackmarble_floor", 9088.227f, 32.053f, -424.835f, 0.00f),
        ("StairFiller", "blackmarble_2x1x1", 9088.837f, 32.053f, -423.255f, 112.50f),
        ("StairFiller", "blackmarble_floor", 9090.223f, 32.053f, -423.829f, 292.50f),
        ("StairFiller", "blackmarble_floor", 9090.227f, 32.053f, -424.835f, 0.00f),
        ("StairStep", "blackmarble_stair", 9086.686f, 32.553f, -424.529f, 112.50f),
        ("StairStep", "blackmarble_stair", 9087.451f, 32.553f, -422.681f, 112.50f),
        ("StairFiller", "blackmarble_floor", 9084.838f, 33.053f, -423.763f, 292.50f),
        ("StairFiller", "blackmarble_floor", 9085.604f, 33.053f, -421.916f, 292.50f),
        ("StairFiller", "blackmarble_floor", 9085.155f, 33.053f, -421.916f, 247.50f),
        ("StairStep", "blackmarble_stair", 9084.072f, 33.553f, -424.529f, 67.50f),
        ("StairStep", "blackmarble_stair", 9083.307f, 33.553f, -422.681f, 67.50f),
        ("StairFiller", "blackmarble_floor", 9082.225f, 34.053f, -425.294f, 247.50f),
        ("StairFiller", "blackmarble_floor", 9081.459f, 34.053f, -423.446f, 247.50f),
        ("StairFiller", "blackmarble_floor", 9081.143f, 34.053f, -423.763f, 202.50f),
        ("StairStep", "blackmarble_stair", 9082.225f, 34.553f, -426.376f, 22.50f),
        ("StairStep", "blackmarble_stair", 9080.377f, 34.553f, -425.611f, 22.50f),
        ("StairFiller", "blackmarble_floor", 9081.459f, 35.053f, -428.224f, 202.50f),
        ("StairFiller", "blackmarble_floor", 9079.611f, 35.053f, -427.459f, 202.50f),
        ("StairFiller", "blackmarble_floor", 9079.611f, 35.053f, -427.907f, 157.50f),
        ("StairStep", "blackmarble_stair", 9082.225f, 35.553f, -428.990f, 337.50f),
        ("StairStep", "blackmarble_stair", 9080.377f, 35.553f, -429.755f, 337.50f),
        ("StairFloor", "blackmarble_floor", 9082.990f, 36.053f, -430.837f, 157.50f),
        ("StairFloor", "blackmarble_floor", 9081.143f, 36.053f, -431.603f, 157.50f),
        ("StairFiller", "blackmarble_2x1x1", 9083.564f, 36.053f, -432.223f, 337.50f),
        ("StairFiller", "blackmarble_2x1x1", 9081.717f, 36.053f, -432.988f, 337.50f),
        ("StairFiller", "blackmarble_2x1x1", 9081.822f, 36.053f, -433.146f, 315.00f),
        ("StairStep", "blackmarble_stair", 9084.297f, 36.553f, -432.793f, 315.00f),
        ("StairStep", "blackmarble_stair", 9082.883f, 36.553f, -434.207f, 315.00f),
        ("StairFloor", "blackmarble_floor", 9085.711f, 37.053f, -434.207f, 135.00f),
        ("StairFloor", "blackmarble_floor", 9084.297f, 37.053f, -435.621f, 135.00f),
        ("StairFloor", "blackmarble_floor", 9087.125f, 37.053f, -435.621f, 135.00f),
        ("StairFloor", "blackmarble_floor", 9085.711f, 37.053f, -437.035f, 135.00f),
        ("StairFloor", "blackmarble_floor", 9084.297f, 37.053f, -438.450f, 225.00f),
        ("StairFloor", "blackmarble_floor", 9082.883f, 37.053f, -437.035f, 225.00f),
        ("StairFloor", "blackmarble_floor", 9082.883f, 37.053f, -439.864f, 225.00f),
        ("StairFloor", "blackmarble_floor", 9081.469f, 37.053f, -438.450f, 225.00f),
        ("StairStep", "blackmarble_stair", 9080.055f, 37.553f, -437.035f, 135.00f),
        ("StairStep", "blackmarble_stair", 9081.469f, 37.553f, -435.621f, 135.00f),
        ("StairFloor", "blackmarble_floor", 9078.641f, 38.053f, -435.621f, 315.00f),
        ("StairFloor", "blackmarble_floor", 9080.055f, 38.053f, -434.207f, 315.00f),
        ("StairStep", "blackmarble_stair", 9077.227f, 38.553f, -434.207f, 135.00f),
        ("StairStep", "blackmarble_stair", 9078.641f, 38.553f, -432.793f, 135.00f),
        ("StairFiller", "blackmarble_floor", 9077.227f, 39.053f, -431.379f, 315.00f),
        ("StairFiller", "blackmarble_floor", 9075.812f, 39.053f, -432.793f, 315.00f),
        ("StairFiller", "blackmarble_floor", 9075.641f, 39.053f, -432.379f, 0.00f),
        ("StairStep", "blackmarble_stair", 9075.641f, 39.553f, -430.379f, 180.00f),
        ("StairStep", "blackmarble_stair", 9077.641f, 39.553f, -430.379f, 180.00f),
        ("StairFloor", "blackmarble_floor", 9075.641f, 40.053f, -428.379f, 0.00f),
        ("StairFloor", "blackmarble_floor", 9077.641f, 40.053f, -428.379f, 0.00f),
        ("StairFloor", "blackmarble_floor", 9075.641f, 40.053f, -426.379f, 0.00f),
        ("StairFloor", "blackmarble_floor", 9077.641f, 40.053f, -426.379f, 0.00f),
        ("StairFiller", "blackmarble_floor", 9077.641f, 40.053f, -424.379f, 0.00f),
        ("StairFiller", "blackmarble_floor", 9075.641f, 40.053f, -424.379f, 0.00f),
        ("StairFiller", "blackmarble_floor", 9075.812f, 40.053f, -423.964f, 45.00f),
        ("StairStep", "blackmarble_stair", 9077.227f, 40.553f, -422.550f, 225.00f),
        ("StairStep", "blackmarble_stair", 9078.641f, 40.553f, -423.964f, 225.00f),
        ("StairFiller", "blackmarble_floor", 9078.641f, 41.053f, -421.136f, 45.00f),
        ("StairFiller", "blackmarble_2x1x1", 9080.189f, 41.053f, -420.450f, 157.50f),
        ("StairFiller", "blackmarble_floor", 9080.764f, 41.053f, -421.836f, 337.50f),
        ("StairFiller", "blackmarble_floor", 9080.055f, 41.053f, -422.550f, 45.00f),
        ("StairFloor", "blackmarble_floor", 9077.768f, 41.053f, -419.829f, 337.50f),
        ("StairFloor", "blackmarble_floor", 9079.615f, 41.053f, -419.064f, 337.50f),
    };

    private static StairPlan Plan(float topLowered = 0f, int topFrom = 64)
    {
        var plan = new StairPlan { Kit = StairKit.BlackMarble.Name, Reached = true };
        for (int i = 0; i < CoiledTower.Length; i++)
        {
            var (kind, prefab, x, y, z, yaw) = CoiledTower[i];
            plan.Pieces.Add(new StairPiece
            {
                Kind = kind switch { "StairStep" => StairPieceKind.Stair, "StairFloor" => StairPieceKind.Landing, _ => StairPieceKind.Filler },
                Prefab = prefab,
                Position = new Vector3(x, i >= topFrom ? y - topLowered : y, z),
                YawDegrees = yaw,
            });
        }
        return plan;
    }

    /// <summary>(a) The coiled tower as laid: its top over its own lower rows with more than a walker's headroom, so it passes; and every
    /// turn's filler beside its stairs (one rise apart, overlapping seen from above) is the walk's own, not over it.</summary>
    [Fact]
    public void AStaircaseOverItsOwnLowerRowsWithAWalkersHeadroomIsAllowed()
    {
        StairPlan plan = Plan();
        // It does pass over itself: its top filler 66 stands over its filler 20, seen from above.
        var (b20, h20, x20, z20, _) = StairLayout.Footprint(plan.Pieces[20]);
        var (b66, h66, x66, z66, _) = StairLayout.Footprint(plan.Pieces[66]);
        Assert.True(StairLayout.Footprints(b20 + StairLayout.Forward(h20) * (z20 / 2f), h20, x20, z20, b66 + StairLayout.Forward(h66) * (z66 / 2f), h66, x66, z66));
        Assert.Null(StairLayout.OverItsOwnWalk(plan));
        // Its lower half alone (turns, fillers and stairs, no row over another) too.
        StairPlan lower = Plan();
        lower.Pieces.RemoveRange(30, lower.Pieces.Count - 30);
        Assert.Null(StairLayout.OverItsOwnWalk(lower));
    }

    /// <summary>(b) The same top lowered into the headroom over fillers 20/21: the top filler's underside half way up the walker's
    /// headroom over their walk (RockClearances.Bottom..Top of their surface): refused, there; lowered to just over the headroom's top it
    /// passes.</summary>
    [Fact]
    public void AStaircaseOverItsOwnLowerRowsWithinAWalkersHeadroomIsRefused()
    {
        float surface = CoiledTower[20].y + StairKit.BlackMarble.FloorTop;
        float underside = CoiledTower[66].y - (StairKit.BlackMarble.FloorThickness - StairKit.BlackMarble.FloorTop);
        float midHeadroom = (RockClearances.Bottom(surface) + RockClearances.Top(surface)) / 2f;
        Vector2? over = StairLayout.OverItsOwnWalk(Plan(underside - midHeadroom));
        Assert.NotNull(over);
        Assert.True(Vector2.Distance(over!.Value, new Vector2(9080.5f, -422.5f)) < 3f, $"at {over}");
        Assert.Null(StairLayout.OverItsOwnWalk(Plan(underside - RockClearances.Top(surface) - 0.01f)));
        Assert.Equal(StairLayout.OverItsOwnWalkSaid, RoadStairRuns.Said(RoadStairRuns.Refusal.OverItsOwnWalk));
    }

    /// <summary>(c) The rule is the search's only: a staircase already laid is never read by it again. Saved with the network and
    /// loaded (RoadNetworkPersistence -> StairStructures.Load, which checks nothing), a staircase that would now be refused for its
    /// headroom comes back whole; and walked again by a later road (RoadStairRuns.Lay's carried and existing spans, Existing), the
    /// road's final reading (StairKeepOut.WalkRefusal) leaves it, as it refuses the same plan newly laid. A saved world never
    /// loses a staircase it has.</summary>
    [Fact]
    public void AStaircaseAlreadyLaidIsNeverRefusedForItsOwnHeadroomOnLoadOrWhenWalkedAgain()
    {
        using var scope = new Valheim.Testing.Doubles.ValheimWorldScope().WithWorld(new FlatWorld());
        float surface = CoiledTower[20].y + StairKit.BlackMarble.FloorTop;
        float underside = CoiledTower[66].y - (StairKit.BlackMarble.FloorThickness - StairKit.BlackMarble.FloorTop);
        StairPlan within = Plan(underside - (RockClearances.Bottom(surface) + RockClearances.Top(surface)) / 2f);
        Assert.NotNull(StairLayout.OverItsOwnWalk(within));

        StairStructures.Reset();
        try
        {
            var run = new StairRun { From = new Vector2(9087f, -431f), To = new Vector2(9079f, -419f), Width = 4f, Kit = StairKit.BlackMarble };
            foreach (StairPiece p in within.Pieces) run.Pieces.Add(StairRun.LaidPiece(p));
            StairStructures.Add(run);
            byte[] saved = StairStructures.Serialize();
            StairStructures.Reset();
            StairStructures.Load(saved);
            StairRun loaded = Assert.Single(StairStructures.Runs);
            Assert.Equal(run.Pieces.Count, loaded.Pieces.Count);
            var replanned = new StairPlan { Kit = StairKit.BlackMarble.Name, Reached = true };
            replanned.Pieces.AddRange(loaded.Pieces.Select(StairRun.PieceOf));
            Assert.NotNull(StairLayout.OverItsOwnWalk(replanned));

            RoadRules rules = RoadRules.Ambient;
            var walkedAgain = new RoadStairSpan { Existing = true, Plan = replanned, Kit = StairKit.BlackMarble };
            Assert.Null(StairKeepOut.WalkRefusal(new[] { walkedAgain }, new List<RoadCrossing>(), WorldGenerator.instance, out _, rules));
            var newlyLaid = new RoadStairSpan { Existing = false, Plan = replanned, Kit = StairKit.BlackMarble };
            Assert.NotNull(StairKeepOut.WalkRefusal(new[] { newlyLaid }, new List<RoadCrossing>(), WorldGenerator.instance, out _, rules));
        }
        finally { StairStructures.Reset(); }
    }

    /// <summary>(d) Two walked pieces cutting into each other are refused, whichever stands
    /// higher: a floor 0.3 m over another on its footprint (its underside under the lower walk's box, its top in it), not
    /// read as the walk's own. A turn's filler beside its own stair stays the walk's own (the coiled tower, (a)).</summary>
    [Fact]
    public void TwoWalkedPiecesCuttingIntoEachOtherAreRefused()
    {
        StairPlan Two(float above) => new()
        {
            Kit = StairKit.BlackMarble.Name, Reached = true,
            Pieces =
            {
                new StairPiece { Kind = StairPieceKind.Landing, Prefab = "blackmarble_floor", Position = new Vector3(0f, 10f, 0f) },
                new StairPiece { Kind = StairPieceKind.Landing, Prefab = "blackmarble_floor", Position = new Vector3(0.5f, 10f + above, 0f) },
            },
        };
        Assert.NotNull(StairLayout.OverItsOwnWalk(Two(0.3f), out string what));
        Assert.Equal(StairLayout.CutsIntoItsWalk, what);
        Assert.NotNull(StairLayout.OverItsOwnWalk(Two(-0.3f)));
        // With a walker's headroom between them it passes (the upper's underside over the lower's box).
        float clear = RockClearances.Top(10f + StairKit.BlackMarble.FloorTop) - (10f - (StairKit.BlackMarble.FloorThickness - StairKit.BlackMarble.FloorTop)) + 0.01f;
        Assert.Null(StairLayout.OverItsOwnWalk(Two(clear)));
    }

    /// <summary>(e) The search asks the build's judge of its own walk (search == build, the one pass-under rule): a
    /// staircase coiled round a rock pillar to its right comes back over its own first side. Three stairs a side, it is 12 m over
    /// it, held off the pillar by arches (stone) or cornice columns (black marble) clear of the walk under it: the search lets the
    /// row on, and the build lays it. One stair a side, 4 m over: its pieces clear the walk under them, and
    /// a 2 m stone staircase can span that 6 m opening with a 1 m stone arch (3.0 m underside-to-walk clearance &gt;=
    /// 2.0 m headroom + 1.0 m arch), while 4 m stone (10 m span &gt; 6 m), black marble (2 m arch needs &gt;= 4 m clearance), and
    /// wooden kits (posts, no arch) are still refused; level with it, both refuse. Whatever the search lets on, the build lays
    /// (search within build), one stair wide and two.</summary>
    [Theory]
    [InlineData("sss", "s", true)]
    [InlineData("s", "s", false)]
    [InlineData("", "f", false)]
    public void TheSearchLetsARowOnOverItsOwnWalkWhereTheBuildLaysIt(string side, string last, bool passes)
    {
        foreach (float width in new[] { StairLayout.PieceRun, StairWidth.TwoStairsMetres })
            foreach (StairKit kit in StairKit.All)
            {
                float far = 2f + 2f * side.Length + StairLayout.PieceRun;
                // The pillar: east of the first side's rows (their right edge at x = 0), as far round as the coil goes.
                float Ground(float x, float z) => x >= -0.05f && x <= far + 0.05f && z >= -2.05f && z <= 2f * side.Length + 0.05f ? 1000f : 0f;
                var (search, build) = StairLayout.CoilForTests(side, 1, last, width, kit, Ground);
                Assert.True(!search || build, $"{side}/{last} {kit.Name} {width} m: the search lets on what the build refuses");
                bool archBridgeable = side == "s" && kit.ArchSpanPrefab != null && !kit.Cornices && width <= StairLayout.PieceRun;
                bool expected = (passes && !kit.IsWooden && !(kit.Cornices && width > StairLayout.PieceRun)) || archBridgeable;
                Assert.True(search == expected, $"{side}/{last} {kit.Name} {width} m: search {search}, build {build}");
            }
    }

    /// <summary>(f) A stone stair 4.5 m up (walled, its downhill edge within the wall's
    /// height) whose wall under its downhill half would stand on a floor of its own walk under it is held by its arch off the slope
    /// beside it instead, clear of that floor's headroom: no block in the walk, nothing said. With no slope its arch reaches (the ground beside it 0.2 m up), the
    /// wall stays (allowed) and its blocks in the walk are said for a look.</summary>
    [Theory]
    [InlineData(100f, false)]
    [InlineData(0.2f, true)]
    public void AWallInItsOwnWalkIsHeldByItsArchWhereTheArchFitsElseAllowedAndSaid(float slope, bool said)
    {
        StairKit kit = StairKit.Stone;
        var walking = new List<StructurePiece>
        {
            new() { Kind = StructurePieceKind.StairStep, Prefab = kit.Stair, Position = new Vector3(0f, 4.5f, 0f), YawDegrees = 0f },
            new() { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor, Position = new Vector3(-1f, -kit.FloorTop, 0f), YawDegrees = 0f },
        };
        float Ground(float x, float z) => x >= 1f ? slope : 0f;
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> laid = StairSupport.Lay(kit, walking, Ground, (x, z) => Ground(x, z), shortfall);
        // The floor's walking box: from the lift over its walk to a walker's headroom.
        bool InTheFloorsWalk(StructurePiece p)
        {
            StairKeepOut.Box b = StairKeepOut.BodyOf(p);
            return b.High > RockClearances.Bottom(0f) && b.Low < RockClearances.Top(0f) && b.Centre.x > -2f && b.Centre.x < 0f;
        }
        Assert.Equal(said, laid.Exists(InTheFloorsWalk));
        Assert.Equal(said, shortfall.InItsWalk.Count > 0);
        if (!said) Assert.Contains(laid, p => p.Prefab == "stone_arch");
    }

    private sealed class FlatWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => 20f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 166;
    }
}
