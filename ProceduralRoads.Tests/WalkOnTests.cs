using System;
using System.Collections.Generic;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Walk-on (WalkOn): a road's end kept at a placed Location's ring, or laid onto its fallback landing, gets a walk on to
/// its entrance kept clear of rock: to the nearest entrance landing where the ground does not stand in the line of sight from a
/// player's eye at the end to one at the landing (rock in it is cleared, earth is not), else to its ring; as wide as what ends there (a 4 m road, a 2 m or 4 m staircase); read by the rock pass as road boxes on the
/// Location's approach (RockClearances.Near), and saved with the network. The numbers are a Mistlands_DvergrTownEntrance2 in
/// game: centre (5760, 3264), turn 157.5, root 42.5; its road kept at its ring at (5750.7, 3223.3), 39.8, its ring 37.2 m out,
/// the entrance landing about (5765, 3240) at 42.1, with world boulders between the two the road only carved its width through.
/// </summary>
public sealed class WalkOnTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private static readonly Vector2 Centre = new(5760f, 3264f);
    private static readonly Vector2 End = new(5750.7f, 3223.3f);
    private const float Yaw = 157.5f, Root = 42.5f, Ring = 37.2f, EndHeight = 39.8f, LandingHeight = 42.1f;
    private static readonly LevelOp Flat = new(0f, 0f, 0f, 8f, false, 12f);

    public WalkOnTests()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        WalkOn.Reset();
    }

    public void Dispose()
    {
        WalkOn.Reset();
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        _scope.Dispose();
    }

    private static PlacedLocationShape Entrance() =>
        PlacedLocationShape.Of(Centre, Yaw, Flat, 0f, null, prefab: "Mistlands_DvergrTownEntrance2", entrance: 0);

    /// <summary>The ground rising evenly from the end's height to the landing's along the walk (about 10 %, as in game).</summary>
    private static Func<float, float, float> Ramp(Vector2 landing) => (x, z) =>
    {
        float t = Mathf.Clamp01(Vector2.Dot(new Vector2(x, z) - End, landing - End) / (landing - End).sqrMagnitude);
        return Mathf.Lerp(EndHeight, LandingHeight, t);
    };

    private static PlacedLocation Placed(Func<float, float, float> ground)
    {
        PlacedLocationShape entrance = Entrance();
        return new PlacedLocation
        {
            Record = new PlacedLocationRecord { Prefab = "Mistlands_DvergrTownEntrance2", Centre = Centre, Yaw = Yaw, Root = Root },
            Ground = ground, Shape = entrance, Entrances = new[] { entrance },
        };
    }

    /// <summary>The Location's entrance landing as placed is the game's, within a couple of metres (the input the rule reads).</summary>
    [Fact]
    public void TheEntranceLandingIsWhereTheGamePlacedIt()
    {
        Vector2 landing = Entrance().Landing;
        Assert.True(Vector2.Distance(landing, new Vector2(5765f, 3240f)) < 3f, $"landing {landing}");
    }

    /// <summary>Only rock in the way (the ground under the line of sight; the world's boulders are not ground): the walk goes on to
    /// the entrance landing, at 2 m and 4 m alike; it is recorded, and the rock pass reads it as road boxes on
    /// the Location's approach, one every step, each the width's paint edge either side, standing on the ground the carve reads
    /// there and opened to the sky.</summary>
    [Fact]
    public void OnlyRockInTheWayGoesOnToTheEntranceAndIsClearedAsRoadBoxes()
    {
        const float width = 4f;
        Vector2 landing = Entrance().Landing;
        PlacedLocation placed = Placed(Ramp(landing));
        WalkOn.Corridor? planned = WalkOn.Plan(placed, End, width, Ring, placed.Ground, out string why);
        Assert.True(planned.HasValue, why);
        WalkOn.Corridor c = planned!.Value;
        Assert.True(c.ToEntrance);
        Assert.Equal(landing, c.To);
        Assert.Equal(End, c.From);
        Assert.Equal(width, c.Width);

        WalkOn.Record(placed, End, width, Ring, "ring-offlevel", log: false);
        Assert.Single(WalkOn.All);
        Vector2 mid = (End + landing) * 0.5f;
        Assert.True(StructurePlans.AnyStructureNear(new Vector3(mid.x, 0f, mid.y), 1f));

        bool Ground(Vector3 at, out float h) { h = placed.Ground(at.x, at.z); return true; }
        List<RockClearance> boxes = RockClearances.Near(new Vector3(mid.x, 0f, mid.y), 40f, Ground, out int misses);
        Assert.Equal(0, misses);
        Assert.Equal(Mathf.CeilToInt(c.Length / WalkOn.Step) + 1, boxes.Count);
        foreach (RockClearance box in boxes)
        {
            Assert.True(box.KeepsLocationRocks);
            Assert.False(box.WholeOnly);
            Assert.Equal(RoadProfile.PaintEdge(width), box.Half.x, 3);
            Assert.Equal(RockClearances.ClearanceHalfLength, box.Half.z, 3);
            Assert.Equal(placed.Ground(box.Centre.x, box.Centre.z), box.Surface, 3);
            Assert.Equal(RockClearances.Bottom(box.Surface), box.Centre.y - box.Half.y, 3);
            Assert.Equal(RockClearances.Top(box.Surface), box.Top, 3);
            Assert.True(box.ToTheSky);
        }
        // The zones an append that records it reaches hold every corner of every box.
        var zones = new HashSet<Vector2s>();
        WalkOn.AddZones(zones);
        foreach (RockClearance box in boxes)
            foreach (var (x, z) in new[] { (-1f, -1f), (-1f, 1f), (1f, -1f), (1f, 1f) })
                Assert.Contains(ZoneSystem.GetZone(box.Centre + box.Turn * new Vector3(x * box.Half.x, 0f, z * box.Half.z)), zones);
        var none = new HashSet<Vector2s>();
        WalkOn.AddZones(none, since: WalkOn.Count);
        WalkOn.AddZones(none, island: 3);
        Assert.Empty(none);
    }

    /// <summary>Whether a point is inside a turned box.</summary>
    private static bool Inside(RockClearance box, Vector3 p)
    {
        Vector3 d = p - box.Centre, across = box.Turn * new Vector3(1f, 0f, 0f), along = box.Turn * new Vector3(0f, 0f, 1f);
        float x = d.x * across.x + d.y * across.y + d.z * across.z, z = d.x * along.x + d.y * along.y + d.z * along.z;
        return Mathf.Abs(x) <= box.Half.x + 1e-4f && Mathf.Abs(d.y) <= box.Half.y + 1e-4f && Mathf.Abs(z) <= box.Half.z + 1e-4f;
    }

    /// <summary>
    /// A fractured boulder arching over the road (in game, cliff_mistlands2 at (-8904.5, 64.2, 2665.7) over the road to a
    /// Mistlands_DvergrTownEntrance1, carved to a 2 m tunnel): inside a Location's area its chunks over the road go at any height,
    /// up to the rock's top, over the road's width and no wider; outside one the box is the usual one, the
    /// walker's headroom only, the arch kept. A walk on is opened whatever the area. At 2 m and 4 m alike.
    /// </summary>
    [Fact]
    public void ABoulderArchingOverTheRoadInALocationAreaIsOpenedToTheSky()
    {
        const float width = 4f;
        const float surface = 64.2f, rockTop = 80f;
        var at = new Vector2(-8904.5f, 2665.7f);
        Vector2 dir = new Vector2(0.3f, 1f).normalized;
        RockClearance road = RockClearances.Box(at, dir, RoadProfile.PaintEdge(width), surface, RoadRockPolicy.ClearanceHeight,
            wholeOnly: false, keepsLocationRocks: false);
        Vector3 across = road.Turn * new Vector3(1f, 0f, 0f);
        var arch = new Vector3(at.x, surface + 6f, at.y);                      // the arch, 6 m over the road
        Vector3 beside = arch + across * (RoadProfile.PaintEdge(width) + 1f);  // a chunk beside the road, as high
        Vector3 inTunnel = new(at.x, surface + 1f, at.y);

        RockClearance opened = RockClearances.OpenedFor(road, rockInLocationArea: true, rockTop);
        Assert.True(Inside(opened, arch));
        Assert.True(Inside(opened, inTunnel));
        Assert.True(Inside(opened, new Vector3(at.x, rockTop - 0.1f, at.y)));
        Assert.False(Inside(opened, beside));
        Assert.Equal(road.Centre.y - road.Half.y, opened.Centre.y - opened.Half.y, 3);
        Assert.Equal(rockTop, opened.Top, 3);
        Assert.Equal(road.Half.x, opened.Half.x, 3);
        Assert.Equal(road.Half.z, opened.Half.z, 3);

        RockClearance outside = RockClearances.OpenedFor(road, rockInLocationArea: false, rockTop);
        Assert.Equal(road.Top, outside.Top, 3);
        Assert.False(Inside(outside, arch));
        Assert.True(Inside(outside, inTunnel));

        RockClearance walk = RockClearances.Box(at, dir, RoadProfile.PaintEdge(width), surface, RoadRockPolicy.ClearanceHeight,
            wholeOnly: false, keepsLocationRocks: true, toTheSky: true);
        Assert.True(Inside(RockClearances.OpenedFor(walk, rockInLocationArea: false, rockTop), arch));
        // A rock no taller than the box: nothing to open.
        Assert.Equal(road.Top, RockClearances.OpenedFor(road, true, road.Top - 0.5f).Top, 3);
    }

    /// <summary>No slope test: a walk down into a 3 m ditch and up its 75 % side, the ground under the line of sight all along,
    /// still goes on to the entrance; the ground is left as the game made it.</summary>
    [Fact]
    public void SteepGroundUnderTheLineOfSightStillGoesToTheEntrance()
    {
        const float width = 4f;
        Vector2 landing = Entrance().Landing;
        Func<float, float, float> ramp = Ramp(landing);
        Vector2 middle = Vector2.Lerp(End, landing, 0.5f);
        Func<float, float, float> ditch = (x, z) => ramp(x, z) - Mathf.Max(0f, 3f - 0.75f * Vector2.Distance(new Vector2(x, z), middle));
        PlacedLocation placed = Placed(ditch);
        WalkOn.Corridor? planned = WalkOn.Plan(placed, End, width, Ring, placed.Ground, out string why);
        Assert.True(planned.HasValue, why);
        Assert.True(planned!.Value.ToEntrance, why);
        Assert.Equal(landing, planned.Value.To);
    }

    /// <summary>The ground standing in the line of sight (a 3 m bank across the walk, over a player's eye) stops it at the ring,
    /// at 2 m and 4 m alike: just inside it, on the way to the entrance; the bank is not cut. From an end already within the
    /// ring (a fallback landing), there is none.</summary>
    [Fact]
    public void TerrainInTheLineOfSightStopsAtTheRing()
    {
        const float width = 4f;
        Vector2 landing = Entrance().Landing;
        Func<float, float, float> ramp = Ramp(landing);
        Vector2 wall = Vector2.Lerp(End, landing, 0.6f);
        Func<float, float, float> walled = (x, z) =>
            ramp(x, z) + (Mathf.Abs(Vector2.Dot(new Vector2(x, z) - wall, (landing - End).normalized)) < 2f ? 3f : 0f);
        Assert.NotNull(WalkOn.TerrainBlocks(new List<Vector2> { End, wall, landing },
            new List<float> { walled(End.x, End.y), walled(wall.x, wall.y), walled(landing.x, landing.y) }));
        PlacedLocation placed = Placed(walled);
        WalkOn.Corridor? planned = WalkOn.Plan(placed, End, width, Ring, placed.Ground, out string why);
        Assert.True(planned.HasValue, why);
        WalkOn.Corridor c = planned!.Value;
        Assert.False(c.ToEntrance);
        Assert.True(Vector2.Distance(c.To, Centre) <= Ring);
        Assert.True(Vector2.Distance(c.To, Centre) > Ring - WalkOn.Step);
        Assert.True(c.Length < Vector2.Distance(End, landing));

        Vector2 inside = Centre + (End - Centre).normalized * (Ring - 5f);
        Assert.Null(WalkOn.Plan(placed, inside, width, Ring, placed.Ground, out _));
        Assert.Null(WalkOn.Plan(placed, inside, width, 0f, placed.Ground, out _));
    }

    /// <summary>An end on the landing already gets none.</summary>
    [Fact]
    public void NoneOnTheLanding()
    {
        Vector2 landing = Entrance().Landing;
        PlacedLocation placed = Placed(Ramp(landing));
        Assert.Null(WalkOn.Plan(placed, landing + new Vector2(0.5f, 0f), 4f, Ring, placed.Ground, out _));
    }

    /// <summary>The corridors saved with the network read back as they were, in one order; a damaged record throws.</summary>
    [Fact]
    public void TheCorridorsRoundTripThroughTheSave()
    {
        Vector2 landing = Entrance().Landing;
        PlacedLocation placed = Placed(Ramp(landing));
        WalkOn.Record(placed, End, 4f, Ring, "ring", log: false);
        WalkOn.Record(placed, End + new Vector2(-3f, 1f), 2f, Ring, "ring", log: false);
        List<WalkOn.Corridor> before = WalkOn.All;
        byte[] saved = WalkOn.Serialize();
        WalkOn.Reset();
        Assert.Empty(WalkOn.All);
        WalkOn.Load(saved);
        List<WalkOn.Corridor> after = WalkOn.All;
        Assert.Equal(before.Count, after.Count);
        for (int i = 0; i < before.Count; i++)
        {
            Assert.Equal(before[i].From, after[i].From);
            Assert.Equal(before[i].To, after[i].To);
            Assert.Equal(before[i].Width, after[i].Width);
            Assert.Equal(before[i].Location, after[i].Location);
            Assert.Equal(before[i].ToEntrance, after[i].ToEntrance);
        }
        saved[0] = 9;
        Assert.ThrowsAny<Exception>(() => WalkOn.Load(saved));
        Assert.Equal(2, WalkOn.All.Count);
        WalkOn.Load(null);
        Assert.Empty(WalkOn.All);
    }

    /// <summary>A corridor an island hidden while it builds records (CrossIslandReads.Hide) is its worker's alone: off a worker
    /// and on another island's, no list, probe, rock box or save holds it, until its show makes it everyone's
    /// (WalkOn.FoldStaged); forgotten with it, nothing of it is left.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHiddenIslandsCorridorIsItsWorkersAloneUntilItsShow(bool shown)
    {
        const int hidden = 3;
        Vector2 landing = Entrance().Landing;
        PlacedLocation placed = Placed(Ramp(landing));
        Vector2 aside = End + new Vector2(-3f, 1f);
        T On<T>(int island, Func<T> read) { CrossIslandReads.Current = island; try { return read(); } finally { CrossIslandReads.Current = 0; } }
        int Boxes()
        {
            var boxes = new List<RockClearance>();
            int misses = 0;
            WalkOn.AddBoxes(new Vector3(End.x, 0f, End.y), 60f, (Vector3 _, out float h) => { h = EndHeight; return true; }, boxes, ref misses);
            return boxes.Count;
        }
        try
        {
            WalkOn.Record(placed, End, 4f, Ring, "ring", log: false);
            byte[] saved = WalkOn.Serialize();
            int boxes = Boxes();
            CrossIslandReads.Hide(hidden);
            On(hidden, () => { WalkOn.Record(placed, aside, 2f, Ring, "ring", log: false); return 0; });
            Assert.Equal(2, On(hidden, () => WalkOn.All.Count));
            Assert.True(On(hidden, () => WalkOn.AnyNear(new Vector3(aside.x, 0f, aside.y), 0.5f)));
            foreach (int reader in new[] { 0, hidden + 1 })
            {
                Assert.Single(On(reader, () => WalkOn.All));
                Assert.False(On(reader, () => WalkOn.AnyNear(new Vector3(aside.x, 0f, aside.y), 0.5f)));
            }
            Assert.Equal(saved, WalkOn.Serialize());
            Assert.Equal(boxes, Boxes());

            if (shown)
            {
                CrossIslandReads.Show(hidden);
                WalkOn.FoldStaged(hidden);
                Assert.Equal(2, WalkOn.All.Count);
                Assert.Equal(2, On(hidden + 1, () => WalkOn.All.Count));
            }
            else
            {
                WalkOn.ForgetStaged(t => t == hidden);
                CrossIslandReads.Discard(hidden);
                Assert.Single(On(hidden, () => WalkOn.All));
                Assert.Equal(saved, WalkOn.Serialize());
            }
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); }
    }
}
