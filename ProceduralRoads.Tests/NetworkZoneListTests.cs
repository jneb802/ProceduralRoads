using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The lists of zones the network owes work (ServerBakePlanner.NetworkZones, RoadSpatialGrid.ZonesChangedSince), read in one pass, hold
/// exactly the zones the one test of each says yes to, asked zone by zone.
/// </summary>
[Collection("RoadStatics")]
public sealed class NetworkZoneListTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly DvergrViaductTests.MistValley _world = new();

    public NetworkZoneListTests()
    {
        _scope.WithWorld(_world).WithZoneSystem();
        foreach ((string name, float x) in new[] { ("StartTemple", -100f), ("Eikthyrnir", 100f) })
            TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
            {
                m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(name), m_exteriorRadius = 10f },
                m_position = new Vector3(x, _world.GetHeight(x, 0f), 0f),
            });
        _scope.WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        PlacedLocations.Remember(new PlacedLocationRecord
        {
            Prefab = "Eikthyrnir", Centre = new Vector2(100f, 0f), Root = _world.GetHeight(100f, 0f), X0 = 40, Z0 = -60, W = 121, H = 121,
        });
    }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        _scope.Dispose();
    }

    private static List<Vector2s> Where(Func<Vector2s, bool> owed)
    {
        var zones = new List<Vector2s>();
        for (int x = -9; x <= 9; x++)
            for (int y = -9; y <= 9; y++)
                if (owed(new Vector2s(x, y))) zones.Add(new Vector2s(x, y));
        return zones;
    }

    private static void Same(Func<Vector2s, bool> owed, IEnumerable<Vector2s> listed)
    {
        List<Vector2s> expected = Where(owed);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, listed.OrderBy(z => z.x).ThenBy(z => z.y));
    }

    /// <summary>What a zone's plants and rocks read of the staircases is what going over every box of every staircase gives, in that order,
    /// before and after a staircase is gone, and only the boxes near the zone are read for it.</summary>
    [Fact]
    public void AZoneReadsTheStaircasesNearItAlone()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.Plain with { Viaducts = false }, force: true);
        var source = new StairStructures();
        void All(int most)
        {
            HashSet<StairRun> laid = StructurePlans.BuildableStaircases();
            List<StairRun> runs = StairStructures.Runs.Where(laid.Contains).ToList();
            int boxes = runs.Sum(r => r.Clearances.Count), zones = 0;
            StairWalkIndex.GivenForTests = 0;
            for (int x = -9; x <= 9; x++)
                for (int y = -9; y <= 9; y++, zones++)
                {
                    var near = new List<Vector2s> { new(x, y), new(x + 1, y), new(x, y + 1) };
                    var walks = new List<StairSupport.Walk>();
                    source.AddWalksNear(near, _ => null, walks);
                    Assert.Equal(runs.SelectMany(r => r.Clearances).Where(b => near.Contains(ZoneSystem.GetZone(b.Centre))).Select(StairStructures.WalkOf), walks);
                    Vector3 centre = ZoneSystem.GetZonePos(new Vector2s(x, y)) + new Vector3(7f, 0f, -5f);
                    foreach (float radius in new[] { 0f, RoadRockPolicy.ZoneCornerReach, 90f })
                    {
                        var c = new Vector2(centre.x, centre.z);
                        float reach = radius + StairLayout.PieceRun;
                        var rows = new List<StructureClearance>();
                        source.AddClearances(centre, radius, rows);
                        Assert.Equal(runs.SelectMany(r => StairStructures.RowsOf(r.Clearances, r.Width, c, reach)
                                .Where(b => Vector2.Distance(new Vector2(b.Centre.x, b.Centre.z), c) <= reach)
                                .Select(b => new StructureClearance(b.Centre, b.Half, b.YawDegrees, b.Surface, wholeOnly: false, r.KeepsLocationRocks, RoadRockPolicy.MinOpening * 0.5f))),
                            rows);
                    }
                }
            Assert.True(StairWalkIndex.GivenForTests <= (long)boxes * zones * 4 * most / 100, $"{StairWalkIndex.GivenForTests} boxes read of the {(long)boxes * zones * 4} that stand");
            Assert.Equal(boxes > 0, StairWalkIndex.GivenForTests > 0);
        }
        Assert.NotEmpty(StairStructures.Runs);
        All(10);
        StairStructures.Forget(new[] { StairStructures.Runs[0] });
        All(10);
        StairStructures.Reset();
        All(0);
    }

    /// <summary>A zone the live rock pass finished with is left finished after an append (RoadRockPolicy.StillFinished) only where a probe of
    /// it would read the same road points and structures' boxes again, however far its largest rock reaches; and an append is looked at
    /// again near it alone.</summary>
    [Fact]
    public void AnAppendIsLookedAtAgainOnlyWhereARocksProbeReadsIt()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.Plain with { Viaducts = false }, force: true);
        StairRun run = StairStructures.Runs[0];
        StairStructures.Forget(new[] { run });
        float[] reaches = { RoadRockPolicy.ZoneCornerReach, 75f, 130f };
        Dictionary<(Vector2s zone, float reach), string> Read()
        {
            var read = new Dictionary<(Vector2s, float), string>();
            for (int x = -9; x <= 9; x++)
                for (int y = -9; y <= 9; y++)
                    foreach (float reach in reaches)
                    {
                        Vector3 centre = ZoneSystem.GetZonePos(new Vector2s(x, y));
                        read[(new Vector2s(x, y), reach)] = string.Join(";",
                            RoadSpatialGrid.GetRoadPointsNearPosition(centre, reach + RockClearances.HeadingReach).Select(p => FormattableString.Invariant($"{p.p.x:R},{p.p.y:R},{p.h:R},{p.w:R}")).OrderBy(p => p, StringComparer.Ordinal))
                            + "|" + string.Join(";", StructurePlans.ClearancesNear(centre, reach).Select(c => FormattableString.Invariant($"{c.Centre.x:R},{c.Centre.z:R},{c.Surface:R}")));
                    }
            return read;
        }
        void Appended(Action append)
        {
            int older = RoadSpatialGrid.RoadNetworkVersion;
            var before = Read();
            append();
            var after = Read();
            RoadSpatialGrid.ScopesMadeForTests = 0;
            int again = 0, changed = 0;
            foreach (var key in before.Keys)
            {
                bool finished = RoadRockPolicy.StillFinished(ZoneSystem.GetZonePos(key.zone), key.reach, older);
                if (!finished) again++;
                if (before[key] == after[key]) continue;
                changed++;
                Assert.False(finished, $"zone {key.zone}, rocks reaching {key.reach} m");
            }
            // The network was gone over for it as it was published (VegetationClearing.AppendPublished), and by no zone asked since.
            Assert.Equal(0, RoadSpatialGrid.ScopesMadeForTests);
            Assert.True(changed > 0 && again < before.Count / 2, $"{again} of {before.Count} looked at again, {changed} changed");
        }
        void Road(float x, float z, IEnumerable<Vector2s>? reached = null) => RoadSpatialGrid.CommitAppend(new[]
        {
            RoadSpatialGrid.PlanRoadPath(new List<Vector2> { new(x - 30f, z - 10f), new(x, z), new(x + 30f, z - 10f) }, 4f, _world, RoadRules.Plain)!,
        }, RoadSpatialGrid.RoadNetworkVersion, reached: reached);
        Appended(() => Road(-300f, 400f));
        Appended(() =>
        {
            StairStructures.Add(run);
            var zones = new HashSet<Vector2s>();
            ManualRoads.StairZones(new[] { run }, zones);
            Road(300f, -400f, zones);
        });
        int now = RoadSpatialGrid.RoadNetworkVersion;
        Assert.True(RoadRockPolicy.StillFinished(default, 46f, now));
        Assert.False(RoadRockPolicy.StillFinished(default, float.PositiveInfinity, now));
        Assert.False(RoadRockPolicy.StillFinished(default, 46f, now + 1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryListHoldsTheZonesItsTestSaysYesTo(bool viaducts)
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.Plain with { Viaducts = viaducts }, force: true);
        Assert.Equal(viaducts, StairStructures.Runs.Count == 0);
        void All()
        {
            Same(zone => RoadSpatialGrid.GetRoadPointsInZone(zone).Count > 0, RoadSpatialGrid.GetZonesWithRoadPoints());
            Same(zone => StructurePlans.WalksNear(zone).Count > 0, StructurePlans.ZonesWithWalks());
            Same(zone => RoadClearAreaManager.Reaches(zone, -1), RoadClearAreaManager.ZonesReached());
        }
        All();

        // Others stand away from it.
        for (int i = 0; i < 12; i++) Add(-450f + 80f * i, -600f);
        // Two roads added, the second beside a zone of the first: what each version owes.
        int first = RoadSpatialGrid.RoadNetworkVersion;
        Add(-60f, 0f);
        int second = RoadSpatialGrid.RoadNetworkVersion;
        // The second raises a point of the network it joins, far from its own.
        RoadSpatialGrid.RoadPoint raised = RoadSpatialGrid.SnapshotAllRoadPoints().First(p => p.IsRoad && p.addition == 0);
        RoadSpatialGrid.PointsCountedForTests = 0;
        Add(-60f, 70f, (raised, raised.h + 0.5f));
        // The cells that append may have written in are read for what it changed, twice (the points' zones, the clearing's), once for every
        // reader (VegetationClearing.AppendPublished), not the whole network twice.
        long written = RoadSpatialGrid.CellsForTests.Where(c => c.Any(p => p.addition == RoadSpatialGrid.AppendCount)).Sum(c => (long)c.Length);
        long read = RoadSpatialGrid.PointsCountedForTests;
        Assert.InRange(read, 2 * written, 2L * RoadSpatialGrid.StoredPointRecords * 2 / 3);
        All();
        void Changed()
        {
            foreach (int older in new[] { first, second })
            {
                int after = RoadSpatialGrid.AppendsCarriedBy(older);
                Same(zone => RoadSpatialGrid.GetRoadPointsInZone(zone).Exists(p => p.addition > after) || RoadClearAreaManager.Reaches(zone, after),
                    RoadSpatialGrid.ZonesChangedSince(older)!);
                Same(zone => RoadSpatialGrid.ZoneChangedSince(zone, older), RoadSpatialGrid.ZonesChangedSince(older)!);
            }
        }
        Changed();
        // Read back from a save, whose appends' cells are not known: the same.
        Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(RoadSpatialGrid.SerializeAllRoadPoints()!));
        Changed();
        Assert.True(RoadSpatialGrid.ZonesChangedSince(second)!.Count < RoadSpatialGrid.ZonesChangedSince(first)!.Count);
        Assert.Empty(RoadSpatialGrid.ZonesChangedSince(RoadSpatialGrid.RoadNetworkVersion)!);

        void Add(float x, float z, params (RoadSpatialGrid.RoadPoint at, float to)[] raise) => RoadSpatialGrid.CommitAppend(new[]
        {
            RoadSpatialGrid.PlanRoadPath(new List<Vector2> { new(x - 30f, 140f + z), new(x, 150f + z), new(x + 30f, 140f + z) }, 4f, _world, RoadRules.Plain)!,
        }, RoadSpatialGrid.RoadNetworkVersion, raised: raise);
    }
}
