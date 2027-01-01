using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Onto a placed location's measured entrance (<see cref="PlacedLocationShape.DoorLandings"/>) an approach staircase climbs from
/// the road's end at its ring outside the Mountains too (<see cref="RoadNetworkGenerator.ApproachStairsAt"/>), laid and judged
/// as every approach staircase; onto its fallback none is.
/// </summary>
public partial class LocationsFirstEntranceStairsTests : LocationsFirstTestBase
{
    /// <summary>Outside the Mountains, a road whose end at a location's ring stands under its measured entrance too steeply for a
    /// road onto it (as between Dvergr entrances and their rings, 3-35 m over 9-36 m, past the grade cap): an approach staircase
    /// climbs from it onto the entrance's landing, in the biome's own kit, its top level with the landing, and the location is
    /// landed. Onto the same landing as its fallback (not a measured entrance) no staircase is laid: the road climbs onto it as its own
    /// last stretch, its fill judged by the ridge judge as any road's.</summary>
    [Theory]
    [InlineData(Heightmap.Biome.Plains)]
    [InlineData(Heightmap.Biome.Mistlands)]
    public void AMeasuredEntranceOutsideTheMountainsIsClimbedOnAnApproachStaircase(Heightmap.Biome biome)
    {
        _world.Biome = biome;
        PlacedLocation tower = TowerOnAPlateau(withEntrance: true);
        Vector2 landing = tower.Entrances[0].Landing;

        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, TestRecord.Current, "to the tower"),
            "last refusal: " + (RoadSpatialGrid.LastRefusal ?? "none"));

        Assert.True(PlacedLocations.Landed(tower.Centre));
        StairRun run = Assert.Single(StairStructures.Runs);
        Assert.Same(biome == Heightmap.Biome.Mistlands ? StairKit.BlackMarble : StairKit.Stone, run.Kit);
        float top = run.Pieces.Where(p => p.Kind != StructurePieceKind.StairSupport).Max(p => p.Position.y);
        float level = tower.Ground(landing.x, landing.y);
        Assert.InRange(top, level - StairLayout.ReachHeight - StairLayout.PieceRise, level + StairLayout.ReachHeight);
        Assert.True(RoadNetworkGenerator.Reached(Vector3.zero, 10f, TestRecord.Current));
        Assert.Equal(0, RoadNetworkGenerator.ReachedOffLevelCount);

        tower = TowerOnAPlateau(withEntrance: false);
        RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, TestRecord.Current, "to the tower");
        // Onto its own landing the road itself climbs where it can (every start's road before any staircase,
        // RoadNetworkGenerator.PlanEntryTo), as its own last stretch (RoadNetworkGenerator.PlanWayIn).
        Assert.True(PlacedLocations.Landed(tower.Centre));
    }

    /// <summary>The one owner says so: onto every arrival target of a placed Location (an entrance, its own landing, its fallback) in
    /// every biome; with no target asked, outside the Mountains none.</summary>
    [Fact]
    public void ApproachStairsAreAllowedOntoEveryArrivalTargetInEveryBiome()
    {
        _world.Biome = Heightmap.Biome.BlackForest;
        PlacedLocation with = TowerOnAPlateau(withEntrance: true);
        Assert.True(RoadNetworkGenerator.ApproachStairsAt(with.Centre, with.Record.Prefab, TestRecord.Current, onto: with.Entrances[0]));
        PlacedLocation without = TowerOnAPlateau(withEntrance: false);
        Assert.True(RoadNetworkGenerator.ApproachStairsAt(without.Centre, without.Record.Prefab, TestRecord.Current, onto: without.Shape));
        Assert.False(RoadNetworkGenerator.ApproachStairsAt(without.Centre, without.Record.Prefab, TestRecord.Current));
    }

    /// <summary>A Location whose rule says no staircase serves it (<see cref="LocationRules.Staircase"/>, an exception keyed by its
    /// prefab): the same road to the same entrance that the test above climbs on an approach staircase gets none, in every biome,
    /// the Mountains included, on every rung (the entrance and the fallback); a road may still land on the fallback, but no staircase is built, and the refusal names
    /// the rule. The same tower without the exception still climbs on its staircase.</summary>
    [Theory]
    [InlineData(Heightmap.Biome.Mountain)]
    public void ALocationWhoseRuleSaysNoStaircaseGetsNoneOnAnyRung(Heightmap.Biome biome)
    {
        _world.Biome = biome;
        PlacedLocation tower = TowerOnAPlateau(withEntrance: true, withFallback: true);
        LocationRules.TestExceptions = new Dictionary<string, LocationRules.Rules> { [tower.Record.Prefab] = new(staircase: false) };
        try
        {
            RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, TestRecord.Current, "to the tower");
            Assert.Empty(StairStructures.Runs);
            Assert.Contains($"no staircase to {tower.Record.Prefab} (rule)", EntranceArrivals.FailedAt(tower.Centre) ?? "");
        }
        finally { LocationRules.TestExceptions = null; }

        tower = TowerOnAPlateau(withEntrance: true, withFallback: true);
        RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, TestRecord.Current, "to the tower");
        Assert.NotEmpty(StairStructures.Runs);
    }

    /// <summary>Ground rising 28.8 m, at 0.9, west of x = -26 (a scarp 26 m from the cave, too steep for road even along it, a face a
    /// staircase hugs: on a steeper face its flight stands over 1.85 m proud and is a ridge stair, refused by the road's one judge), so any road
    /// from the west climbs down a staircase whose ends are within the one reach of the cave's landing (<see cref="PlacedLocation.WithinReach"/>).</summary>
    private sealed class ScarpWestOfACave : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) =>
            Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f ? 0f : 50f + Mathf.Clamp((-26f - wx) * 0.9f, 0f, 28.8f);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>A troll cave (<see cref="CaveAt"/>) below the scarp (<see cref="ScarpWestOfACave"/>) as placed first, the ground and shape as a placed
    /// Location has them.</summary>
    /// <summary>Where the cave stands: 36 m south, so the flights the road buys down the scarp end within its reach.</summary>
    private static readonly Vector2 CaveAt = new(0f, -36f);

    private void CaveBelowAScarp(string prefab)
    {
        var world = new ScarpWestOfACave();
        _scope.WithWorld(world);
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        PlacedLocations.Reset();
        var record = new PlacedLocationRecord
        {
            Prefab = prefab, Centre = CaveAt, Yaw = 90f, Root = 50f, RockRadius = 0f,
            Ops = new List<LevelOp>(CaveFloor), X0 = (int)CaveAt.x - 60, Z0 = (int)CaveAt.y - 60, W = 121, H = 121,
        };
        Func<float, float, float> ground = PlacedLocationGround.Sampler(record.Ground((x, z) => world.GetHeight(x, z)), record.X0, record.Z0, record.W, record.H);
        PlacedLocations.Remember(record);
        PlacedLocations.Ready(new PlacedLocation { Record = record, Ground = ground, Shape = PlacedLocationShape.Of(record.Centre, record.Yaw, CaveFloor[0], 0f, null, ground, false, record.Root) });
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(record.Centre, Footprint) });
        RoadStairRuns.ForgetGround();
        LocationLevelling.Source = c => (c - CaveAt).magnitude < 0.5f ? CaveFloor : null;
        SetPathfinder(new RoadPathfinder(world, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });
    }

    /// <summary>A road that ends at a troll cave or a bear cave, whose searched staircase down the scarp ends within the reach of the
    /// cave, gets no staircase: RoadRefusal refuses it as no staircase to the cave (the rule), through GenerateRoad. The same road to a
    /// Location the rule does not name keeps its staircase (no reading of the prefab but the rule's).</summary>
    [Fact]
    public void ARoadEndingAtACaveGetsNoStaircaseOfItsOwnWithinReachOfIt()
    {
        try
        {
            CaveBelowAScarp("MountainCave02");
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-120f, 0f), 0f, CaveAt, 10f, 4f, TestRecord.Current, "to the cave"),
                "control, last refusal: " + (RoadSpatialGrid.LastRefusal ?? "none"));
            Assert.NotEmpty(StairStructures.Runs);

            foreach (string prefab in new[] { "TrollCave02", "BearCave" })
            {
                CaveBelowAScarp(prefab);
                // Every road the planner judges, as it judged it (RoadRefusal's first call), judged again by the one list afterwards.
                var judged = new List<RoadNetworkGenerator.PlannedRoad>();
                RoadNetworkGenerator.RefusedFirst = road => { judged.Add(road); return null; };
                bool built = RoadNetworkGenerator.GenerateRoad(new Vector2(-120f, 0f), 0f, CaveAt, 10f, 4f, TestRecord.Current, "to the cave");
                RoadNetworkGenerator.RefusedFirst = null;
                Assert.Empty(StairStructures.Runs);
                Assert.False(built, $"{prefab}: last refusal: " + (RoadSpatialGrid.LastRefusal ?? "none"));
                Assert.Contains($"no staircase to {prefab} (rule)", judged.ToList().Select(r => RoadNetworkGenerator.RoadRefusal(r, out _, TestRecord.Current)?.Reason));
            }
        }
        finally { RoadNetworkGenerator.RefusedFirst = null; PlacedLocations.Reset(); }
    }

    /// <summary>A through road to another destination, down the same scarp past the cave, keeps its staircase whose ends are within
    /// the cave's reach: the rule bans a road's own staircase only on a road whose end is that cave.</summary>
    [Fact]
    public void AThroughRoadToAnotherDestinationMayClimbPastACave()
    {
        try
        {
            CaveBelowAScarp("TrollCave02");
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-120f, 0f), 0f, new Vector2(26f, -60f), 10f, 4f, TestRecord.Current, "past the cave"),
                "last refusal: " + (RoadSpatialGrid.LastRefusal ?? "none"));
            StairRun run = Assert.Single(StairStructures.Runs);
            Assert.True(PlacedLocations.TryGetReady(CaveAt, out PlacedLocation cave) && (cave.WithinReach(run.From) || cave.WithinReach(run.To)), run.ToString());
        }
        finally { PlacedLocations.Reset(); }
    }

    /// <summary>Every staircase path asks the one owner (<see cref="RoadNetworkGenerator.ApproachStairsAt"/>, which reads
    /// <see cref="LocationRules.For"/>), and for the troll cave and the bear cave it says no on every one: onto each arrival target
    /// of a placed one (its entrance, its fallback; the ladder's way-in and fallback staircases), from a road's end at any height,
    /// and with no target (the gate before a Location is made ready from its predicted ground, PlacedLocations.Predictable), in every biome; a
    /// tower beside them keeps its staircases.</summary>
    [Theory]
    [InlineData("TrollCave02")]
    [InlineData("BearCave")]
    public void NoStaircasePathServesATrollCaveOrABearCave(string cave) => NoStaircasePathServes(cave);

    /// <summary>The same for every crypt (as the troll cave's): no staircase path serves a burial
    /// chamber, Hildir's crypt or the sunken crypt, onto any target, from any height, in any biome.</summary>
    [Theory]
    [InlineData("Crypt2")]
    [InlineData("Crypt3")]
    [InlineData("Crypt4")]
    [InlineData("Hildir_crypt")]
    [InlineData("SunkenCrypt4")]
    public void NoStaircasePathServesACrypt(string crypt) => NoStaircasePathServes(crypt);

    private void NoStaircasePathServes(string cave)
    {
        foreach (Heightmap.Biome biome in new[] { Heightmap.Biome.BlackForest, Heightmap.Biome.Mountain, Heightmap.Biome.Meadows })
        {
            _world.Biome = biome;
            PlacedLocation with = TowerOnAPlateau(withEntrance: true, withFallback: true);
            Assert.True(RoadNetworkGenerator.ApproachStairsAt(with.Centre, with.Record.Prefab, TestRecord.Current, 40f, with.Entrances[0]));
            Assert.True(RoadNetworkGenerator.ApproachStairsAt(with.Centre, with.Record.Prefab, TestRecord.Current, 40f, with.Fallback));
            foreach (PlacedLocationShape? onto in new[] { with.Entrances[0], with.Fallback, null })
                foreach (float? from in new float?[] { null, 40f, 70f })
                    Assert.False(RoadNetworkGenerator.ApproachStairsAt(with.Centre, cave, TestRecord.Current, from, onto), $"{cave} in {biome} from {from}");
            Assert.Equal(biome == Heightmap.Biome.Mountain, RoadNetworkGenerator.ApproachStairsAt(with.Centre, "StoneTower1", TestRecord.Current));
        }
    }
}
