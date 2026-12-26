using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Bridges. With bridges
/// off nothing changes. With bridges on the pathfinder jumps a river where
/// there is no cheaper way around, the crossing is detected and left
/// unpaved, the wooden bridge planned at it stands on its own support and
/// leaves the fairway open, and the crossings survive a save and load.
/// </summary>
public class BridgeTests
{
    // ---- worlds ----

    /// <summary>A ship-sailable river: flat 4 m deep bed for |x| &lt; 35.
    /// The west bank rises gently over 10 m to a plateau at 32; the east
    /// bank is a wet shelf up to x = 41, then a step up to a plateau at
    /// 32 + EastRise, so the two banks differ in height by EastRise. The
    /// river core covers |x| &lt; 40 and the first dry cells outside it sit
    /// at |x| = 48: a 96 m jump. Sea beyond |x| = 220 and |y| = 120, so
    /// there is no way around.</summary>
    internal sealed class WideRiverWorld : WorldGenerator
    {
        public float EastRise;
        /// <summary>The land's biome; Meadows has the deep channel read as ocean (DvergrWoodBridgeTests puts the river in the
        /// Mistlands).</summary>
        public Heightmap.Biome Biome = Heightmap.Biome.Meadows;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 220f || Mathf.Abs(wy) > 120f) return 20f;
            float ax = Mathf.Abs(wx);
            if (ax <= 35f) return 26f;
            if (wx < 0f)
                return ax >= 45f ? 32f : Mathf.Lerp(26f, 32f, (ax - 35f) / 10f);
            return ax < 41f ? Mathf.Lerp(26f, 30.4f, (ax - 35f) / 6f) : 32f + EastRise;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            Biome != Heightmap.Biome.Meadows ? Biome   // the channel too: the game's biome reads the base height, not the river's
            : GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Clamp01(1f - Mathf.Abs(wx) / 80f);
            width = weight > 0f ? 160f : 0f;
        }
    }

    /// <summary>The wide river ends at y = 600 and land continues north to
    /// y = 700, so the road can go around. The ground is rough everywhere
    /// except the level crossing approach, so the detour is honestly dear.</summary>
    private sealed class RiverWithAnEndWorld : WorldGenerator
    {
        private static float Hash(int x, int y)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263);
                h = (h ^ (h >> 13)) * 1274126177u;
                return (h & 0xFFFF) / 65535f;
            }
        }
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 220f || wy < -120f || wy > 700f) return 20f;
            float ax = Mathf.Abs(wx);
            bool approach = ax <= 60f && Mathf.Abs(wy) <= 20f;
            float rough = approach ? 0f : (Hash(Mathf.FloorToInt(wx / 6f), Mathf.FloorToInt(wy / 6f)) - 0.5f) * 7f;
            if (wy > 600f) return 33f + rough;
            if (ax <= 35f) return 26f;
            if (ax >= 45f) return 33f + rough;
            return Mathf.Lerp(26f, 33f, (ax - 35f) / 10f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = wy > 600f ? 0f : Mathf.Clamp01(1f - Mathf.Abs(wx) / 80f);
            width = weight > 0f ? 160f : 0f;
        }
    }

    /// <summary>The synthetic island's river (<see cref="SyntheticWorld"/>) with the land no higher than <see cref="Top"/>, so
    /// the generated railed bridge over it stands on columns the support rule holds: the tests on it are about what a bridge
    /// does once built (its plans, zones, walk, rocks). On the island's plateau (48 m) its tallest columns stand about 22 m
    /// over the bed, and the rule breaks the bridge in both railed kits, so it is not built (BridgeStructures.KitAmong).
    /// <para>Its land runs <see cref="Strip"/> north and south of the road's line, sea beyond: a search across it floods the near
    /// bank before it buys a bridge and asks the bridge ends' gates of every jump it reaches, about 820 on the whole island
    /// (about 9 s) and about 70 on the strip (about 1 s), and finds the same crossing. A test that reads the whole island (its
    /// locations, a network generated over it, an island regenerated) takes <see cref="HeldRiverIsland"/>.</para></summary>
    internal sealed class HeldRiver : SyntheticWorld
    {
        public const float Top = 38f;
        private readonly float _strip;
        public HeldRiver(float strip) { _strip = strip; HasRiver = true; HasMountain = false; }
        public override float GetHeight(float x, float z) => Mathf.Abs(z) > _strip ? 0f : Mathf.Min(base.GetHeight(x, z), Top);
    }

    /// <summary>How far north and south of the road's line the held river's land runs (<see cref="HeldRiver"/>).</summary>
    internal const float Strip = 40f;

    internal static SyntheticWorld HeldRiverWorld() => new HeldRiver(Strip);

    /// <summary>The held river on the whole island, for the tests that read the island (<see cref="HeldRiver"/>).</summary>
    internal static SyntheticWorld HeldRiverIsland() => new HeldRiver(float.PositiveInfinity);

    /// <summary>The synthetic island's river (<see cref="SyntheticWorld"/>) with the land no higher than <see cref="Top"/>: its
    /// straight crossing's columns stand tall enough that the support rule breaks both railed kits (no kit stands in its deck,
    /// RoadNetworkGenerator.WithNoKit), its banks low enough that the road meets the deck's ends (on the island's plateau,
    /// 48 m, the crossing's ends are refused first, in a trench: the end site, BridgeTests' trench pin). The tests on it are
    /// about a deck with no kit. Its land runs <see cref="Strip"/> north and south of the road's line, sea beyond: wide enough
    /// for the searches round a deck with no kit to cross further along the river (as on the whole island), narrow enough to
    /// halve the bridge ends' gates the search asks (<see cref="HeldRiver"/>).</summary>
    internal sealed class NoKitRiver : SyntheticWorld
    {
        public const float Top = 41f;
        public const float Strip = 150f;
        public NoKitRiver() { HasRiver = true; HasMountain = false; }
        public override float GetHeight(float x, float z) => Mathf.Abs(z) > Strip ? 0f : Mathf.Min(base.GetHeight(x, z), Top);
    }

    internal static SyntheticWorld NoKitRiverWorld() => new NoKitRiver();

    /// <summary>A lake: 40 m of water with no river under it, across the whole world.</summary>
    private sealed class LakeWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => Mathf.Abs(wx) < 20f ? 27f : 33f;
    }

    /// <summary>A pathfinder with bridges and fords on or off, at the configured grade cap: the search the generator
    /// runs. CrossingsMoveWhenTheGradeIsCapped records how the cap moves a crossing, and the cap's own behaviour is
    /// tested in RoadGradeRoadTests.</summary>
    private static RoadPathfinder Pathfinder(WorldGenerator world, bool bridges, RoadRules? rules = null) =>
        new RoadPathfinder(world, rules ?? RoadRules.Plain) { Fords = bridges, Bridges = bridges };

    /// <summary>The one long segment of a path whose middle lies over river core.</summary>
    private static (Vector2 a, Vector2 b)? FindJump(List<Vector2> path, WorldGenerator world)
    {
        for (int i = 1; i < path.Count; i++)
        {
            if (Vector2.Distance(path[i - 1], path[i]) <= RoadPathfinder.CellSize * 1.5f) continue;
            Vector2 mid = (path[i - 1] + path[i]) * 0.5f;
            world.GetRiverWeight(mid.x, mid.y, out float w, out _);
            if (w > RoadConstants.RiverImpassableThreshold) return (path[i - 1], path[i]);
        }
        return null;
    }

    /// <summary>The same fixture, reachable from the pier-height tests.</summary>
    internal static (RoadCrossing crossing, WorldGenerator world) WideCrossingForPierTests(float eastRise)
    {
        var (c, w) = WideCrossing(eastRise);
        return (c, w);
    }

    /// <summary>The wide river's crossing, in the railed kit the two-kit draw gives it: its deep channel reads as ocean, where
    /// the stone kit may be drawn too, and the tests here are the wooden kits' (the stone kit's are StoneBridgeTests').</summary>
    private static (RoadCrossing crossing, WideRiverWorld world) WideCrossing(float eastRise = 0f)
    {
        var world = new WideRiverWorld { EastRise = eastRise };
        var path = Pathfinder(world, true).FindPath(new Vector2(-160f, 0f), new Vector2(160f, 0f));
        Assert.NotNull(path);
        var crossing = Assert.Single(RoadCrossingDetector.Detect(path!, world, RoadRules.Plain, true));
        crossing.Kit = BridgeLayout.PickKit(crossing, world.GetSeed(), new[] { BridgeStructures.Kit.WoodRail, BridgeStructures.Kit.WoodBraced });
        return (crossing, world);
    }

    // ---- pathfinder ----

    [Fact]
    public void WithBridgesOffRiversBlockAsBefore()
    {
        Assert.Null(Pathfinder(new SyntheticWorld { HasRiver = true, HasMountain = false }, false)
            .FindPath(new Vector2(-300f, 0f), new Vector2(400f, 0f)));
        Assert.Null(Pathfinder(new WideRiverWorld(), false)
            .FindPath(new Vector2(-160f, 0f), new Vector2(160f, 0f)));
    }

    /// <summary>The synthetic island's river with no mountain, on a strip of land (<see cref="RiverStrip"/>), and the plain search across it with bridges on, made once
    /// (a pure answer of the world and the rules; about 2 s at 4 m, nearly all of it the bridge ends' gates): the pathfinder's
    /// jump (<see cref="WithBridgesOnTheRiverIsJumpedInOneSegment"/>) and the detector's crossing on it
    /// (<see cref="TheCrossingHasDryBanksOnTheJumpAndASailableFairway"/>) read the same path, and so does the pathfinder's own
    /// river pin (RoadPathfinderTests.ARiverIsFordedOrBridged: the same search, at the pathfinder's defaults).</summary>
    internal static readonly SyntheticWorld RiverIsland = new RiverStrip();

    /// <summary>The synthetic island's river on land running 150 m north and south of the road's line, sea beyond: the search
    /// still jumps the river in one segment and asks the bridge ends' gates of fewer jumps (about 2 s, not 8).</summary>
    private sealed class RiverStrip : SyntheticWorld
    {
        public RiverStrip() { HasRiver = true; HasMountain = false; }
        public override float GetHeight(float x, float z) => Mathf.Abs(z) > 150f ? 0f : base.GetHeight(x, z);
    }
    internal static readonly Lazy<List<Vector2>?> RiverIslandPath =
        new(() => Pathfinder(RiverIsland, true).FindPath(new Vector2(-300f, 0f), new Vector2(400f, 0f)));

    [Fact]
    public void WithBridgesOnTheRiverIsJumpedInOneSegment()
    {
        var world = RiverIsland;
        var path = RiverIslandPath.Value;
        Assert.NotNull(path);

        var jump = FindJump(path!, world);
        Assert.True(jump.HasValue, "Expected one jump across the river");
        float length = Vector2.Distance(jump!.Value.a, jump.Value.b);
        Assert.InRange(length, RoadPathfinder.CellSize * 2f, RoadConstants.MaxBridgeCrossingCells * RoadPathfinder.CellSize);

        // Both ends of the jump are ordinary road cells, and so is every other waypoint.
        foreach (Vector2 p in path!)
        {
            world.GetRiverWeight(p.x, p.y, out float weight, out _);
            Assert.True(weight <= RoadConstants.RiverImpassableThreshold, $"Waypoint {p} sits in the river core");
            Assert.True(world.GetHeight(p.x, p.y) >= RoadConstants.ShallowWaterHeight, $"Waypoint {p} is in the water");
        }
    }

    [Fact]
    public void AWideSailableRiverIsBridgedStraightAcross()
    {
        var world = new WideRiverWorld();
        var path = Pathfinder(world, true).FindPath(new Vector2(-160f, 0f), new Vector2(160f, 0f));
        Assert.NotNull(path);
        var jump = FindJump(path!, world);
        Assert.True(jump.HasValue);
        float dx = Mathf.Abs(jump!.Value.a.x - jump.Value.b.x);
        float dy = Mathf.Abs(jump.Value.a.y - jump.Value.b.y);
        // The search's gates: its jump lands on the banks' gates, 85 m across, not the dry cells at |x| = 48
        // (90-100 m) an ungated search would take.
        Assert.InRange(dx, 84f, 86f);
        Assert.True(dy <= dx * 0.15f, $"Jump is oblique: dx={dx:F0} dy={dy:F0}");
    }

    [Fact]
    public void LakesAreNotBridged()
    {
        Assert.Null(Pathfinder(new LakeWorld(), true).FindPath(new Vector2(-100f, 0f), new Vector2(100f, 0f)));
    }

    [Fact]
    public void ARiverWiderThanTheCapStillBlocks()
    {
        var world = new SyntheticWorld { HasRiver = true, HasMountain = false, RiverHalfWidth = 170f }; // core 170 m > 128 m cap
        Assert.Null(Pathfinder(world, true).FindPath(new Vector2(-300f, 0f), new Vector2(400f, 0f)));
    }

    [Fact]
    public void BanksMustBeNearLevel()
    {
        Assert.NotNull(Pathfinder(new WideRiverWorld { EastRise = RoadConstants.MaxBridgeBankDelta - 1f }, true)
            .FindPath(new Vector2(-160f, 0f), new Vector2(160f, 0f)));
        Assert.Null(Pathfinder(new WideRiverWorld { EastRise = RoadConstants.MaxBridgeBankDelta + 1f }, true)
            .FindPath(new Vector2(-160f, 0f), new Vector2(160f, 0f)));
    }

    [Fact]
    public void ABridgeIsALastResort()
    {
        // The road goes around the river's end over 1.5 km of rough ground
        // rather than build a 96 m bridge: bridges appear where a river is
        // the only way.
        var world = new RiverWithAnEndWorld();
        var path = Pathfinder(world, true).FindPath(new Vector2(-160f, 0f), new Vector2(160f, 0f));
        Assert.NotNull(path);
        Assert.False(FindJump(path!, world).HasValue, "Path bridged the river instead of going around its end");
        Assert.True(path!.Any(p => p.y > 600f), "Path did not go around the river's end");

        // Cheap bridges are taken where dear ones are not: the lever works.
        var cheap = new RoadPathfinder(world, RoadRules.Plain) { Bridges = true, BridgeCostFixed = 1000f, BridgeCostPerMeter = 10f };
        var cheapPath = cheap.FindPath(new Vector2(-160f, 0f), new Vector2(160f, 0f));
        Assert.NotNull(cheapPath);
        Assert.True(FindJump(cheapPath!, world).HasValue, "A cheap bridge should be taken");
    }

    // ---- crossing detection ----

    [Fact]
    public void ACappedSearchCrossesOnceOnDryBanksWhereverTheCapTakesIt()
    {
        // The interaction the crossing fixtures above hold out, stated once
        // where it can be seen. The search's gates meet a
        // steep end with its end steps; capped or not, the road crosses the
        // river once, on dry banks both sides. The cap may move the crossing
        // (every bank cell pays its water
        // price, and here the capped road's way onto the uncapped crossing pays
        // more than a crossing further along the river).
        var world = new SyntheticWorld { HasRiver = true, HasMountain = false };
        var from = new Vector2(-300f, 0f);
        var to = new Vector2(400f, 0f);

        // Road only: a staircase would climb the bank where the cap refuses road.
        var uncapped = new RoadPathfinder(world, RoadRules.Plain) { Fords = true, Bridges = true, MaxGrade = 0f, Stairs = false }.FindPath(from, to);
        var capped = new RoadPathfinder(world, RoadRules.Plain) { Fords = true, Bridges = true, MaxGrade = 0.2f, Stairs = false }.FindPath(from, to);
        Assert.NotNull(uncapped);
        Assert.NotNull(capped);

        foreach (var (path, which) in new[] { (uncapped!, "uncapped"), (capped!, "capped") })
        {
            var crossing = Assert.Single(RoadCrossingDetector.Detect(path, world, RoadRules.Plain, true));
            Assert.True(RoadCrossingDetector.IsRoadGround(crossing.FromBank, world), $"{which} crossing FromBank is not road ground");
            Assert.True(RoadCrossingDetector.IsRoadGround(crossing.ToBank, world), $"{which} crossing ToBank is not road ground");
        }
    }

    [Fact]
    public void TheCrossingHasDryBanksOnTheJumpAndASailableFairway()
    {
        var world = RiverIsland;
        var path = RiverIslandPath.Value;
        Assert.NotNull(path);

        var crossing = Assert.Single(RoadCrossingDetector.Detect(path!, world, RoadRules.Plain, true));
        Assert.True(crossing.ToIndex > crossing.FromIndex);
        Assert.True(RoadCrossingDetector.IsRoadGround(crossing.FromBank, world), "FromBank is not road ground");
        Assert.True(RoadCrossingDetector.IsRoadGround(crossing.ToBank, world), "ToBank is not road ground");
        Assert.InRange(crossing.Width, 4f, 40f);
        Assert.True(crossing.RiverbedHeight < RoadConstants.DeepWaterHeight, $"Riverbed {crossing.RiverbedHeight:F1} is not deep water");
        Assert.True(crossing.FairwayWidth > 0f, "Expected a sailable fairway");
        world.GetRiverWeight(crossing.FairwayCenter.x, crossing.FairwayCenter.y, out float w, out _);
        Assert.True(w > 0f, "Fairway centre is not in the river");
        Assert.Equal(RoadConstants.SeaLevel, crossing.WaterLevel);
        Assert.InRange(crossing.Direction.magnitude, 0.99f, 1.01f);

        // The crossing stands on a heading the vanilla hammer can build on,
        // not on the road's own bearing.
        Assert.True(BridgeLayout.HeadingIsPlaceable(BridgeLayout.YawDegrees(crossing.Direction)),
            $"heading {BridgeLayout.YawDegrees(crossing.Direction):F2} is not a multiple of {BridgeLayout.PlaceableHeadingStep}");

        // So the banks do not lie ON the road: turning the line walks each
        // bridgehead along the shore, and the painter bends the road out to
        // meet it. A rigid turn moves a bridgehead half the span times
        // sin(half a step); the banks are re-found on the turned line, so the
        // shore's own shape can add to that.
        float rigidTurn = crossing.Width * 0.5f * Mathf.Sin(BridgeLayout.PlaceableHeadingStep * 0.5f * Mathf.PI / 180f);
        foreach (Vector2 bank in new[] { crossing.FromBank, crossing.ToBank })
        {
            float nearest = float.MaxValue;
            for (int i = 1; i < path!.Count; i++)
            {
                Vector2 a = path[i - 1], b = path[i];
                float len = Vector2.Distance(a, b);
                if (len < 0.01f) continue;
                float t = Mathf.Clamp01(Vector2.Dot(bank - a, b - a) / (len * len));
                nearest = Mathf.Min(nearest, Vector2.Distance(bank, Vector2.Lerp(a, b, t)));
            }
            Assert.True(nearest <= rigidTurn + 1.5f,
                $"Bank {bank} is {nearest:F2} m off the road; a {crossing.Width:F1} m crossing turned onto a placeable heading allows {rigidTurn:F2} m");
        }

        var again = RoadCrossingDetector.Detect(new List<Vector2>(path), world, RoadRules.Plain, true);
        Assert.Equal(crossing.FromBank, Assert.Single(again).FromBank);
        Assert.Equal(crossing.FairwayWidth, again[0].FairwayWidth);
    }

    [Fact]
    public void ADryPathHasNoCrossings()
    {
        var world = new SyntheticWorld { HasRiver = false, HasMountain = false };
        var path = Pathfinder(world, true).FindPath(new Vector2(-300f, -100f), new Vector2(200f, 150f));
        Assert.NotNull(path);
        Assert.Empty(RoadCrossingDetector.Detect(path!, world, RoadRules.Plain, true));
    }

    // ---- generation ----

    private static void SetPathfinder(RoadPathfinder? pathfinder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, pathfinder);

    private static void TearDownGeneration()
    {
        SetPathfinder(null);
        RoadNetworkGenerator.Reset();
    }

    [Fact]
    public void GenerateRoadLeavesTheWaterUnpavedAndRecordsTheCrossing()
    {
        var world = HeldRiverWorld();
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true));
        try
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Cross river"));
            var crossing = Assert.Single(RoadNetworkGenerator.GetRoadCrossings());

            // No road terrain lands in the river...
            RoadSpatialGrid.GetRoadWeight(crossing.FairwayCenter.x, crossing.FairwayCenter.y, out float wetWeight, out _);
            Assert.Equal(0f, wetWeight);

            // ...while both banks are served by painted road.
            foreach (Vector2 bank in new[] { crossing.FromBank, crossing.ToBank })
                Assert.True(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(bank.x, 0f, bank.y), 6f).Count > 0,
                    $"No road within 6 m of the bank at {bank}");
        }
        finally { TearDownGeneration(); }
    }

    [Fact]
    public void WithBridgesOffGenerationIsUnchanged()
    {
        // A dry road comes out the same with the feature on or off, and a
        // river with bridges off stays uncrossed with no crossing recorded.
        var dry = new SyntheticWorld { HasRiver = false, HasMountain = false };
        using var scope = new ValheimWorldScope().WithWorld(dry);
        try
        {
            byte[]? Generate(bool bridges)
            {
                RoadNetworkGenerator.Reset();
                SetPathfinder(Pathfinder(dry, bridges));
                Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, -100f), 0f, new Vector2(200f, 150f), 0f, 4f, TestRecord.Current, "Dry"));
                Assert.Empty(RoadNetworkGenerator.GetRoadCrossings());
                return RoadSpatialGrid.SerializeAllRoadPoints();
            }
            byte[]? on = Generate(true);
            byte[]? off = Generate(false);
            Assert.NotNull(on);
            Assert.Equal(on, off);

            var river = new SyntheticWorld { HasRiver = true, HasMountain = false };
            scope.WithWorld(river);
            RoadNetworkGenerator.Reset();
            SetPathfinder(Pathfinder(river, false));
            Assert.False(RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Blocked"));
            Assert.Empty(RoadNetworkGenerator.GetRoadCrossings());
        }
        finally { TearDownGeneration(); }
    }

    // ---- layout ----

    [Fact]
    public void ThePlanIsDeterministic()
    {
        var (crossing, world) = WideCrossing();
        var a = BridgeStructures.Solve(crossing, world, 12345, TestRecord.Current);
        var b = BridgeStructures.Solve(crossing, world, 12345, TestRecord.Current);
        Assert.NotEmpty(a);
        Assert.Equal(a.Count, b.Count);
        for (int i = 0; i < a.Count; i++)
        {
            Assert.Equal(a[i].Prefab, b[i].Prefab);
            Assert.Equal(a[i].Position, b[i].Position);
            Assert.Equal(a[i].HealthFraction, b[i].HealthFraction);
        }
        var c = BridgeStructures.Solve(crossing, world, 99999, TestRecord.Current);
        Assert.True(c.Count != a.Count || c.Where((p, i) => Vector3.Distance(p.Position, a[i].Position) > 0f || p.HealthFraction != a[i].HealthFraction).Any(),
            "Different seeds should ruin the bridge differently");
    }

    [Theory]
    [InlineData(80f)]      // a whole number of spans: nothing to trim
    [InlineData(80.05f)]   // the bank falls 5 cm past a station
    [InlineData(80.6f)]    // and 60 cm past one
    [InlineData(81.5f)]    // far enough past to be a station in its own right
    [InlineData(2f)]       // one bay
    [InlineData(2.05f)]    // one bay and a stub
    public void NoTwoStationsStandInsideEachOther(float width)
    {
        float[] alongs = BridgeLayout.StationsAlong(width);

        Assert.Equal(0f, alongs[0]);
        for (int i = 0; i + 1 < alongs.Length; i++)
        {
            float bay = alongs[i + 1] - alongs[i];
            Assert.True(bay >= BridgeLayout.DeckSpan * 0.5f,
                $"width {width}: bay {i} is {bay:F3} m, so two stations stand inside each other " +
                $"and a {BridgeLayout.DeckSpan} m plate is laid across it");
            Assert.True(bay <= BridgeLayout.DeckSpan + 0.001f,
                $"width {width}: bay {i} is {bay:F3} m, longer than a deck plate, so the deck has a hole");
        }
        // The deck stops on the span grid, never past the crossing the
        // pathfinder priced, and never more than one stair run short of the
        // far bank -- the stair crosses that remainder in a single step.
        // net48 is the mod's real target and has no index-from-end operator,
        // so the suite cannot use one: it compiles on net10.0 and fails there.
        float end = alongs[alongs.Length - 1];
        Assert.True(end <= width + 0.001f, $"width {width}: built {end:F3} m, past the accepted span");
        Assert.True(width - end < BridgeLayout.DeckSpan,
            $"width {width}: {width - end:F3} m left unbridged, more than one stair run");
    }

    [Fact]
    public void AWidthOfWholeSpansIsLaidOutUntrimmed()
    {
        // The trim must not touch the common case: a width of whole spans is
        // laid out as whole spans, with nothing trimmed.
        foreach (float width in new[] { 8f, 14f, 40f, 64f, 80f })
        {
            float[] alongs = BridgeLayout.StationsAlong(width);
            Assert.Equal(Mathf.CeilToInt(width / BridgeLayout.DeckSpan) + 1, alongs.Length);
            for (int i = 0; i < alongs.Length; i++)
                Assert.Equal(i * BridgeLayout.DeckSpan, alongs[i], 3);
        }
    }

    [Fact]
    public void TheFarBankStationIsNotDoubledInAPlan()
    {
        // The same defect seen in game, measured the way the two-client census
        // measured it: two beams at one place. 80.05 m is the width that put
        // two stations' pieces inside each other on the bank.
        var world = new WideRiverWorld();
        foreach (float width in new[] { 80f, 80.05f, 80.6f, 79.3f })
        {
            float half = width / 2f;
            var crossing = RoadCrossing.Between(
                new Vector2(-half, 0f), new Vector2(half, 0f), 26f, new Vector2(0f, 0f), 60f,
                CrossingKind.Bridge);
            // The stringers on one edge of the deck, end to end.
            var beams = BridgeStructures.SolveComplete(crossing, world, 4242, TestRecord.Current)
                .Where(p => p.Prefab == BridgeLayout.BeamPrefab && Mathf.Abs(p.Position.y - BridgeLayout.DeckHeight(crossing, world)) < 0.01f && p.Position.z > 0f)
                .OrderBy(p => p.Position.x).ToList();
            Assert.NotEmpty(beams);
            for (int i = 0; i + 1 < beams.Count; i++)
            {
                float gap = Vector3.Distance(beams[i].Position, beams[i + 1].Position);
                Assert.True(gap >= BridgeLayout.DeckSpan * 0.5f,
                    $"width {width}: two stringers {gap:F3} m apart at x={beams[i].Position.x:F2}");
            }
        }
    }

    [Fact]
    public void TheNavigationGapIsLeftOpen()
    {
        var (crossing, world) = WideCrossing();
        Assert.True(crossing.FairwayWidth >= 60f, "The whole 4 m deep bed is sailable");
        var plan = BridgeStructures.Solve(crossing, world, 42, TestRecord.Current);
        Assert.NotEmpty(plan);

        BridgeLayout.ShipWay? way = BridgeLayout.NavigationGap(crossing, world);
        Assert.True(way.HasValue, "The crossing is over a river");
        float? river = way!.Value.Centre;
        float gapHalf = way.Value.DeckWidth * 0.5f;
        foreach (var piece in plan)
        {
            float along = crossing.Along(new Vector2(piece.Position.x, piece.Position.z));
            float reach = piece.Kind == StructurePieceKind.Deck ? BridgeLayout.DeckSpan * 0.5f : 0f;
            Assert.True(Mathf.Abs(along - river!.Value) - reach >= gapHalf - 0.01f,
                $"{piece.Kind} at along={along:F1} inside the {way.Value.DeckWidth:F1} m navigation gap around {river.Value:F1}");
        }

        // Piers march in from BOTH banks: a ruined bridge, not two abutments.
        int west = plan.Count(p => p.Kind == StructurePieceKind.Post && p.Position.x < 0f);
        int east = plan.Count(p => p.Kind == StructurePieceKind.Post && p.Position.x > 0f);
        Assert.True(west >= 4 && east >= 4, $"Piers west={west} east={east}");
        Assert.Contains(plan, p => p.Kind == StructurePieceKind.Deck);
        Assert.Contains(plan, p => p.Kind == StructurePieceKind.Beam);
    }

    [Fact]
    public void TheDeckStaysAboveTheWaterAndIsLevelAtTheHigherBank()
    {
        var (crossing, world) = WideCrossing(eastRise: 1.5f);
        var plan = BridgeStructures.Solve(crossing, world, 7, TestRecord.Current);
        (float fromH, float toH) = BridgeLayout.DeckEndHeights(crossing, world);
        // Each end at its bank's ground, no lower than a step over the road's floor (BridgeLayout.MinDeck).
        float min = BridgeLayout.MinDeck(crossing.WaterLevel);
        // The bank's ground as the game renders it (RoadNetworkGenerator.GroundBeforeRoads: the 1 m vertices joined by the mesh):
        // a bank point on the ramp between vertices reads the mesh there, not the ramp's own line.
        float fromG = Mathf.Max(RoadNetworkGenerator.GroundBeforeRoads(crossing.FromBank.x, crossing.FromBank.y, world), min), toG = Mathf.Max(RoadNetworkGenerator.GroundBeforeRoads(crossing.ToBank.x, crossing.ToBank.y, world), min);
        Assert.InRange(fromH, fromG - 0.01f, fromG + 0.01f);
        Assert.InRange(toH, toG - 0.01f, toG + 0.01f);

        // The deck is LEVEL, at the higher bank: a pitched wood_floor is one
        // the vanilla hammer cannot place, so it cannot be repaired. The drop
        // to the lower bank is the stair run's job.
        float deckLevel = BridgeLayout.DeckHeight(crossing, world);
        Assert.InRange(deckLevel, Mathf.Max(fromH, toH) - 0.01f, Mathf.Max(fromH, toH) + 0.01f);
        foreach (var deck in plan.Where(p => p.Kind == StructurePieceKind.Deck))
        {
            Assert.True(deck.Position.y >= crossing.WaterLevel + BridgeLayout.DeckFreeboard - 0.01f, "Deck below the freeboard");
            Assert.InRange(deck.Position.y, deckLevel - 0.01f, deckLevel + 0.01f);
            Assert.Equal(0f, deck.PitchDegrees);
        }

        // Each END OF DECK carries a station, and is met by a stair down into
        // the bank (its deck flight's, a staircase's, not the kit's).
        // The far end of the deck is the last whole span, which is at or just
        // inside the far bank -- the stair crosses the remainder, rather than
        // a beam AT the far bank, which would stack two stations there.
        // An end whose bank stands at the deck's height (the higher bank's) takes no stairs: the one end owner
        // (StructureEnds.Decide) meets it flush; the lower bank's end takes the stairs its bank takes.
        Vector2 deckEnd = crossing.FromBank + crossing.Direction * BridgeLayout.BuiltLength(crossing.Width);
        var (naturalNear, naturalFar) = StructureEnds.Natural(crossing, world, TestRecord.Current);
        // Neither end takes steps: the deck is read at the higher bank's point on the rendered mesh, part way up its wall,
        // within a step of the lower bank's land, and the road is cut down to the deck into the higher bank's land.
        Assert.Equal((0, 0), (naturalNear.Steps, naturalFar.Steps));
        foreach ((Vector2 end, float deckH) in new[] { (crossing.FromBank, deckLevel), (deckEnd, deckLevel) })
        {
            // Each end station carries the deck's two stringers, one on each edge, and the stair comes two abreast.
            Vector2 across = new(-crossing.Direction.y, crossing.Direction.x);
            Assert.Equal(2, plan.Count(p => p.Prefab == BridgeLayout.BeamPrefab && Mathf.Abs(p.Position.y - deckH) < 0.01f
                && BridgeLayout.SnapPoints(p).Any(q => new[] { -1f, 1f }.Any(e => Vector2.Distance(new Vector2(q.x, q.z), end + across * (e * BridgeLayout.DeckHalfWidth)) < 0.01f))));
            // No stairs past the end: the end's steps are its deck flight's (a staircase), not the kit's.
            Vector2 outward = end == crossing.FromBank ? -crossing.Direction : crossing.Direction;
            Assert.DoesNotContain(plan, p => p.Kind == StructurePieceKind.Stair
                && Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - end, outward) > 0f);
        }

        // Ruin flavour across seeds: toppled debris on the bed, never standing.
        // Debris is rare on purpose: a station has to die OUTSIDE the
        // navigation gap (~3% each, since survival is high near the banks and
        // the gap swallows the mid-span deaths), then not rot into a stub, then
        // topple. Measured at 12% of seeds on this crossing; 100 seeds makes a
        // miss astronomically unlikely without lowering the bar.
        bool anyDebris = false;
        for (int seed = 1; seed <= 100 && !anyDebris; seed++)
            foreach (var d in BridgeStructures.Solve(crossing, world, seed, TestRecord.Current).Where(p => p.Kind == StructurePieceKind.Debris))
            {
                anyDebris = true;
                Assert.True(d.PitchDegrees > 30f, "Debris should be toppled");
            }
        Assert.True(anyDebris, "no debris in 100 seeds");

        Assert.All(plan, p => Assert.InRange(p.HealthFraction, BridgeLayout.RuinHealthMin - 0.001f, BridgeLayout.RuinHealthMax + 0.001f));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(1.5f)]
    [InlineData(2.4f)]
    public void EveryPieceIsGroundedOrConnected(float eastRise)
    {
        var (crossing, world) = WideCrossing(eastRise);
        for (int seed = 1; seed <= 25; seed++)
        {
            var plan = BridgeStructures.Solve(crossing, world, seed, TestRecord.Current);
            var floaters = Floaters(plan, world);
            Assert.True(floaters.Count == 0, $"rise {eastRise} seed {seed}: {floaters.Count} of {plan.Count} pieces float: " +
                string.Join("; ", floaters.Take(4).Select(i => $"{plan[i].Kind} at ({plan[i].Position.x:F1},{plan[i].Position.y:F1},{plan[i].Position.z:F1})")));
        }
    }

    [Fact]
    public void OnlyCrossingsWithTheSameBanksShareABridge()
    {
        var a = RoadCrossing.Between(new Vector2(-40f, 0f), new Vector2(40f, 0f), 26f, new Vector2(0f, 0f), 60f);
        var reversed = RoadCrossing.Between(new Vector2(40f, 0.2f), new Vector2(-40f, -0.2f), 26f, new Vector2(0f, 0f), 60f);
        var parallel = RoadCrossing.Between(new Vector2(-40f, 6f), new Vector2(40f, 6f), 26f, new Vector2(0f, 6f), 60f);
        var angled = RoadCrossing.Between(new Vector2(-40f, 0f), new Vector2(30f, 25f), 26f, new Vector2(0f, 12f), 60f);
        Assert.Single(BridgeLayout.DistinctSites(new[] { a, reversed }));
        Assert.Equal(2, BridgeLayout.DistinctSites(new[] { a, parallel }).Count);
        Assert.Equal(2, BridgeLayout.DistinctSites(new[] { a, angled }).Count);
        Assert.Equal(3, BridgeLayout.DistinctSites(new[] { a, parallel, angled, reversed }).Count);
    }

    [Fact]
    public void ALaterRoadJoinsTheFirstBridgeInsteadOfBuildingAParallelOne()
    {
        var world = new WideRiverWorld();
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        try
        {
            // Alone, the second road would cross at its own latitude.
            var alone = Pathfinder(world, true).FindPath(new Vector2(-160f, 40f), new Vector2(160f, 40f));
            Assert.NotNull(alone);
            var aloneJump = FindJump(alone!, world)!.Value;

            SetPathfinder(Pathfinder(world, true));
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-160f, 0f), 0f, new Vector2(160f, 0f), 0f, 4f, TestRecord.Current, "first"));
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-160f, 40f), 0f, new Vector2(160f, 40f), 0f, 4f, TestRecord.Current, "second"));

            // The second road crosses on the first's bridge: one crossing, the first road's (RoadRide: a road riding another
            // builds no crossing of its own there), and none of its own anywhere else; the bridge's banks carry road.
            var crossings = RoadNetworkGenerator.GetRoadCrossings();
            Assert.Single(crossings);
            Assert.True(Mathf.Abs(aloneJump.a.y - crossings[0].FromBank.y) > RoadCrossing.SharedBankRadius,
                $"the lone second road already crossed where the first does (y={aloneJump.a.y:F0})");
            foreach (Vector2 bank in new[] { crossings[0].FromBank, crossings[0].ToBank })
                Assert.NotEmpty(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(bank.x, 0f, bank.y), 3f));

            // Sharing saves half the bridge price: a third road from twice as
            // far away still comes to the first bridge rather than pay for its own.
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-160f, 80f), 0f, new Vector2(160f, 80f), 0f, 4f, TestRecord.Current, "third"), RoadSpatialGrid.LastRefusal);
            Assert.Single(crossings);
            Assert.Equal(BridgeStructures.Solve(crossings[0], world, 0, TestRecord.Current).Count, StructurePlans.TotalPlannedPieces);
        }
        finally { TearDownGeneration(); }
    }

    /// <summary>A road that rides another's bridge may write at its banks (RoadNetworkGenerator.UnderAPlannedStructure leaves out its
    /// own crossings): the bridge is solved before the road is stored, so a walk that first comes near it later reads the bodies one
    /// that came before would have.</summary>
    [Fact]
    public void ABridgeIsSolvedBeforeALaterRoadSharingItIsStored()
    {
        var world = new WideRiverWorld();
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        try
        {
            SetPathfinder(Pathfinder(world, true));
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-160f, 0f), 0f, new Vector2(160f, 0f), 0f, 4f, TestRecord.Current, "first"));
            RoadCrossing bridge = Assert.Single(RoadNetworkGenerator.LaidStructures());
            IslandMemos.End(0);
            int solved = -1;
            RoadNetworkGenerator.WhileStoringRoad = _ => solved = IslandMemos.Mine.Structures.Count;
            string before = Key(StairKeepOut.Built(bridge, world, TestRecord.Current));
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-160f, 40f), 0f, new Vector2(160f, 40f), 0f, 4f, TestRecord.Current, "second"));
            Assert.Single(RoadNetworkGenerator.LaidStructures());
            Assert.Equal(1, solved);
            Assert.Equal(before, Key(StairKeepOut.OfStructure(bridge, world, whole: true, TestRecord.Current)));
        }
        finally { RoadNetworkGenerator.WhileStoringRoad = null; TearDownGeneration(); }

        static string Key(StairKeepOut? k) => string.Join("|", k!.Boxes.Select(b => FormattableString.Invariant($"{b.Centre} {b.U} {b.HalfU} {b.HalfV} {b.Low} {b.High} {b.Kind}")));
    }

    // ---- channels and spits ----

    /// <summary>Two 4 m deep channels with a low spit between them.</summary>
    private sealed class TwinChannelWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 300f || Mathf.Abs(wy) > 300f) return 20f;
            float ax = Mathf.Abs(wx);
            if (ax < 20f) return 30.6f;
            if (ax < 60f) return 25f;
            if (ax < 66f) return 33f;
            return 44f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            float ax = Mathf.Abs(wx);
            weight = ax >= 20f && ax < 60f ? 1f : 0f;
            width = weight > 0f ? 80f : 0f;
        }
    }

    private static List<Vector2> StraightPath(float from, float to, float step)
    {
        List<Vector2> path = new();
        for (float x = from; x <= to; x += step)
            path.Add(new Vector2(x, 0f));
        return path;
    }

    /// <summary>
    /// Plans a hand-made route around its crossings the way the generator does
    /// (RoadNetworkGenerator.PlanRoadPathWithCrossings, which cuts the route at
    /// each crossing's interval in RoadNetworkGenerator.PlanPieces), at the
    /// configured grade cap, and stores what it planned (RoadSpatialGrid.CommitRoad).
    /// The plan, or null where a piece was refused (RoadSpatialGrid.LastRefusal says why).
    /// </summary>
    internal static List<RoadSpatialGrid.PlannedPath>? PaintWithCrossings(List<Vector2> path, List<RoadCrossing> crossings)
    {
        var plans = RoadNetworkGenerator.PlanRoadPathWithCrossings(path, crossings, 4f, RoadRules.Plain, null, null);
        if (plans != null) RoadSpatialGrid.CommitRoad(plans);
        return plans;
    }

    private static RoadCrossing BridgeSpanning(float fromBank, float toBank, int fromIndex, int toIndex)
    {
        RoadCrossing crossing = RoadCrossing.Between(
            new Vector2(fromBank, 0f), new Vector2(toBank, 0f), 25f,
            new Vector2((fromBank + toBank) * 0.5f, 0f), Mathf.Abs(toBank - fromBank) * 0.75f,
            CrossingKind.Bridge);
        crossing.FromIndex = fromIndex;
        crossing.ToIndex = toIndex;
        return crossing;
    }

    [Fact]
    public void TwoCrossingsWhoseSpansOverlapAreStillPainted()
    {
        // A bridge's banks walk outward to the bank tops, and a swamp bridge's
        // walk on to dry ground, so one crossing's span on the path can reach
        // past the start of the next one. Painting must not assume the spans
        // are disjoint (a throw there would lose a whole world's generation).
        var world = new TwinChannelWorld();
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        try
        {
            List<Vector2> path = StraightPath(-160f, 160f, 8f);
            var plans = PaintWithCrossings(path, new List<RoadCrossing>
            {
                BridgeSpanning(-72f, 8f, 11, 21),
                BridgeSpanning(-8f, 72f, 19, 29),
            });
            // Two structures standing on each other's ends: planning reaches the cut at the overlapping intervals
            // (RoadNetworkGenerator.PlanPieces), never throws there, lays the road outside both and never paints
            // under a deck.
            Assert.True(plans != null, RoadSpatialGrid.LastRefusal);
            foreach (float x in new[] { -140f, 140f })
                Assert.True(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(x, 0f, 0f), 8f).Count > 0,
                    $"no road painted at x={x}");
            foreach (float x in new[] { -40f, 40f })
            {
                RoadSpatialGrid.GetRoadWeight(x, 0f, out float weight, out _);
                Assert.Equal(0f, weight);
            }
        }
        finally { TearDownGeneration(); }
    }

    [Fact]
    public void ACrossingSwallowedByAWiderOneIsSkipped()
    {
        var world = new TwinChannelWorld();
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        try
        {
            List<Vector2> path = StraightPath(-160f, 160f, 8f);
            var plans = PaintWithCrossings(path, new List<RoadCrossing>
            {
                BridgeSpanning(-72f, 72f, 11, 29),
                BridgeSpanning(-8f, 8f, 19, 21),
            });
            Assert.True(plans != null, RoadSpatialGrid.LastRefusal);

            foreach (float x in new[] { -140f, 140f })
                Assert.True(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(x, 0f, 0f), 8f).Count > 0,
                    $"no road painted at x={x}");
            RoadSpatialGrid.GetRoadWeight(0f, 0f, out float weight, out _);
            Assert.Equal(0f, weight);
        }
        finally { TearDownGeneration(); }
    }


    /// <summary>A 64 m wide knee-deep channel: longer than a ford, shallow enough for one.</summary>
    private sealed class LongShallowWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 220f || Mathf.Abs(wy) > 120f) return 20f;
            return Mathf.Abs(wx) < 32f ? 29.5f : 33f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Abs(wx) < 32f ? 1f : 0f;
            width = 64f;
        }
    }

    [Fact]
    public void ALongShallowCrossingStaysABridgeEvenWithFordsOff()
    {
        var world = new LongShallowWorld();
        var pathfinder = new RoadPathfinder(world, RoadRules.Plain) { Fords = false, Bridges = true, BridgeCostFixed = 100f, BridgeCostPerMeter = 1f };
        var path = pathfinder.FindPath(new Vector2(-64f, 0f), new Vector2(64f, 0f));
        Assert.NotNull(path);
        var crossing = Assert.Single(RoadCrossingDetector.Detect(path!, world, RoadRules.Plain, bridges: true, fords: false));
        Assert.Equal(CrossingKind.Bridge, crossing.Kind);
        // With fords on it is still a bridge: the jump is longer than a ford.
        Assert.Equal(CrossingKind.Bridge, Assert.Single(RoadCrossingDetector.Detect(path!, world, RoadRules.Plain, bridges: true, fords: true)).Kind);
        Assert.NotEmpty(BridgeStructures.Solve(crossing, world, 1, TestRecord.Current));
    }

    [Fact]
    public void ASegmentOverDeepWaterIsABridgeWithBridgesOnAndNothingWithout()
    {
        // An ordinary move whose interior dips into a 4 m channel: with
        // bridges on it is a (small) bridge; with bridges off it is left as
        // it is, not raised into a causeway over sailable water.
        var world = new DeepDipWorld();
        var segment = new List<Vector2> { new(-8f, 0f), new(8f, -16f) };
        var crossing = Assert.Single(RoadCrossingDetector.Detect(segment, world, RoadRules.Plain, bridges: true, fords: true));
        Assert.Equal(CrossingKind.Bridge, crossing.Kind);
        Assert.Empty(RoadCrossingDetector.Detect(segment, world, RoadRules.Plain, bridges: false, fords: true));
    }

    /// <summary>A knee-deep gully with a 4 m deep channel at x = 2..6.</summary>
    private sealed class DeepDipWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 100f || Mathf.Abs(wy) > 100f) return 20f;
            if (Mathf.Abs(wx) >= 12f) return 33f;
            return Mathf.Abs(wx - 4f) < 2f ? 26f : 29.5f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Abs(wx) < 12f ? 1f : 0f;
            width = 24f;
        }
    }

    [Fact]
    public void ParallelCrossingsFourMetresApartGetSeparateBridges()
    {
        var a = RoadCrossing.Between(new Vector2(-40f, 0f), new Vector2(40f, 0f), 26f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
        var b = RoadCrossing.Between(new Vector2(-40f, 4f), new Vector2(40f, 4f), 26f, new Vector2(0f, 4f), 60f, CrossingKind.Bridge);
        var same = RoadCrossing.Between(new Vector2(40f, 0.2f), new Vector2(-40f, -0.2f), 26f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
        Assert.Equal(2, BridgeLayout.DistinctSites(new[] { a, b }).Count);
        Assert.Single(BridgeLayout.DistinctSites(new[] { a, same }));

        // A crossing snapped onto a site takes its banks in its own order.
        b.SnapTo(a);
        Assert.Equal(a.FromBank, b.FromBank);
        Assert.Equal(a.ToBank, b.ToBank);
        Assert.Single(BridgeLayout.DistinctSites(new[] { a, b }));
        var reversed = RoadCrossing.Between(new Vector2(41f, 3f), new Vector2(-41f, 3f), 26f, new Vector2(0f, 3f), 60f, CrossingKind.Bridge);
        reversed.SnapTo(a);
        Assert.Equal(a.ToBank, reversed.FromBank);
        Assert.Equal(a.FromBank, reversed.ToBank);
    }

    // ---- plans and spawned zones ----

    /// <summary>
    /// A generated wooden bridge the support rule breaks is not built, and no road is stored over it (docs/OWNERS.md, a
    /// structure's final support): over the synthetic island's river with its land no higher than <see cref="NoKitRiver.Top"/>
    /// (on its plateau the crossing's ends are refused first, in a trench), its tallest columns over the 18 m measured ceiling
    /// a station has a column under, the rule breaks pieces of both railed kits, and in the
    /// Meadows no other kit fits, so the crossing would have no kit (RoadNetworkGenerator.WithNoKit). The road is searched
    /// again without it (the crossing bans) and crosses elsewhere in a kit that stands, or is refused past the bans: never
    /// stored over a deck with no structure. The same river with its land no higher than <see cref="HeldRiver.Top"/> is built
    /// where it is.
    /// </summary>
    [Fact]
    public void AGeneratedWoodenBridgeTheRuleBreaksIsNotBuilt()
    {
        var lines = new List<string>();
        BepInEx.Logging.ManualLogSource.Captured = lines;
        var world = NoKitRiverWorld();
        using (new ValheimWorldScope().WithWorld(world))
        {
            RoadNetworkGenerator.Reset();
            SetPathfinder(Pathfinder(world, true));
            try
            {
                bool built = RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Cross river");
                Assert.Equal((2, 0), RoadNetworkGenerator.DecksWithNoKit);
                // Searched again without it (twice on this river), the road crosses further along it, off the straight line by
                // more than a road's width, in a railed kit the rule holds: a road with a bridge, never one over a deck with no kit.
                Assert.True(built, RoadSpatialGrid.LastRefusal);
                RoadCrossing crossing = Assert.Single(RoadNetworkGenerator.GetRoadCrossings(), BridgeStructures.HasDeck);
                Assert.True(Mathf.Abs(crossing.Center.y) > RoadConstants.RoadWidth, $"crossed at {crossing.Center}, where the rule breaks every kit");
                Assert.NotNull(BridgeStructures.RailedKitOf(BridgeStructures.KitFor(crossing, world, TestRecord.Current)));
                Assert.False(BridgeStructures.BuiltInNoKit(crossing, world, TestRecord.Current));
                Assert.NotEmpty(BridgeStructures.Solve(crossing, world, world.GetSeed(), TestRecord.Current));
                // The deck searched round was read before the road was stored, its record not said: the one record is the
                // built bridge's.
                string record = Assert.Single(lines, l => l.Contains("[SUPPORT]"));
                Assert.DoesNotContain("response refused, no kit", record);
            }
            finally { BepInEx.Logging.ManualLogSource.Captured = null; TearDownGeneration(); }
        }

        var held = HeldRiverWorld();
        using var heldScope = new ValheimWorldScope().WithWorld(held);
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(held, true));
        try
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Cross river"));
            var crossing = Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
            Assert.NotNull(BridgeStructures.RailedKitOf(BridgeStructures.KitFor(crossing, held, TestRecord.Current)));
            Assert.True(StructurePlans.TotalPlannedPieces > 0);
        }
        finally { TearDownGeneration(); }
    }

    /// <summary>
    /// Generation's crossing ban and the final check read a deck's no-kit verdict on one ground (docs/OWNERS.md, the refusals
    /// of a road as planned): the ground as the road would be stored, its own earthwork at the deck's ends in it
    /// (RoadTerrainModifier.AsStored over the one assembly of what it writes, RoadNetworkGenerator.Written). Over the
    /// synthetic island's river the straight crossing's deck has no kit: the ban that searches the road again round it reads
    /// it so, and so does every no-kit verdict asked, the ban's and the final check's alike.
    /// </summary>
    [Fact]
    public void TheCrossingBanReadsTheNoKitVerdictOnTheGroundTheFinalCheckReads()
    {
        var world = NoKitRiverWorld();
        using (new ValheimWorldScope().WithWorld(world))
        {
            RoadNetworkGenerator.Reset();
            SetPathfinder(Pathfinder(world, true));
            try
            {
                RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Cross river");
                Assert.Equal(2, RoadNetworkGenerator.DecksWithNoKit.searchedRound);
                Assert.True(RoadNetworkGenerator.CrossingReads.BanAssemblies >= 1, "the ban read no assembly of what the road writes");
                var (asked, asStored) = RoadNetworkGenerator.CrossingReads.NoKit;
                Assert.True(asked > RoadNetworkGenerator.CrossingReads.BanAssemblies, $"{asked} verdict(s) asked: the final check asked none");
                Assert.Equal(asked, asStored);
            }
            finally { TearDownGeneration(); }
        }
    }

    /// <summary>
    /// Every crossing check reads one ground (docs/OWNERS.md, the refusals of a road as planned): the built-road verdict
    /// (RoadNetworkGenerator.BuiltRefusal) and the another-location verdict (RoadNetworkGenerator.InAnotherLocation) are read, as the
    /// no-kit verdict is, on the road as it would be stored (RoadTerrainModifier.AsStored over what it writes), by generation's
    /// crossing bans (the one assembly they make, BanWritten) and by its final check (RoadRefusal, its Written) alike.
    /// </summary>
    [Fact]
    public void EveryCrossingCheckReadsTheRoadsWrittenGroundOnTheBanAndTheFinalCheck()
    {
        var world = HeldRiverWorld();
        using (new ValheimWorldScope().WithWorld(world))
        {
            RoadNetworkGenerator.Reset();
            SetPathfinder(Pathfinder(world, true));
            try
            {
                RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Cross river");
                int bans = RoadNetworkGenerator.CrossingReads.BanAssemblies;
                Assert.True(bans >= 1, "the ban read no assembly of what the road writes");
                foreach (var (name, (asked, asStored)) in new[] { ("built-road", RoadNetworkGenerator.CrossingReads.Built), ("another-location", RoadNetworkGenerator.CrossingReads.InLocation) })
                {
                    Assert.True(asked > bans, $"{name}: {asked} verdict(s) asked over {bans} ban assemblies: the final check asked none");
                    Assert.Equal(asked, asStored);
                }
            }
            finally { TearDownGeneration(); }
        }
    }

    /// <summary>
    /// A deck no kit stands in is refused alike on the paths that store a road (docs/OWNERS.md, a structure's final support):
    /// over the synthetic island's river, where the rule breaks both railed kits of the straight crossing and no
    /// other kit fits, a marked manual road, which has no other route, is refused for it by the one list of a road's
    /// refusals as planned (RoadNetworkGenerator.BuiltRoadRefusal, naming WithNoKit), and generation between the same points
    /// searches the road again without it and never stores a road over it nor over any other deck with no kit. Both ask
    /// BridgeStructures.BuiltInNoKit.
    /// </summary>
    /// <summary>
    /// The synthetic island's river on its plateau (48 m, <see cref="SyntheticWorld"/>): the straight crossing's road is
    /// refused at its ends, in a trench (RoadNetworkGenerator.TrenchRoadRefusal: the end site's earthwork cuts the road
    /// under the ground on both sides), before any deck is read for a kit: a marked road is refused so, and generation stores
    /// no road.
    /// </summary>
    [Fact]
    public void OnThePlateauTheRiversCrossingIsRefusedInATrenchAtItsEnds()
    {
        var world = new SyntheticWorld { HasRiver = true, HasMountain = false };
        using var scope = new ValheimWorldScope().WithWorld(world);
        scope.WithZoneSystem();
        scope.WithZdos().WithNetwork(server: true);
        Vector2[] marks = { new(-300f, 0f), new(400f, 0f) };
        RoadNetworkGenerator.Reset();
        try
        {
            var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-400f, -200f), Max = new Vector2(480f, 200f) };
            for (int x = -50; x <= 60; x++) for (int z = -25; z <= 25; z++) island.Cells.Add(new Vector2Int(x, z));
            RoadTerrainModifier.ResetForWorld();
            RoadNetworkGenerator.MarkLocationsReady();
            var refused = Assert.Throws<InvalidOperationException>(() => ManualRoads.Prepare(RoadRules.Plain, marks, false, new[] { island }));
            Assert.Contains(RoadNetworkGenerator.TrenchRoadRefusal, refused.Message);
            Assert.DoesNotContain(RoadNetworkGenerator.DeckWithNoKit, refused.Message);

            RoadNetworkGenerator.Reset();
            SetPathfinder(Pathfinder(world, true));
            Assert.False(RoadNetworkGenerator.GenerateRoad(marks[0], 0f, marks[1], 0f, 4f, TestRecord.Current, "Cross river"));
            Assert.Empty(RoadNetworkGenerator.GetRoadCrossings());
        }
        finally { TearDownGeneration(); }
    }

    [Fact]
    public void AGeneratedAndAMarkedRoadAreRefusedTheSameDeckWithNoKit()
    {
        var world = NoKitRiverWorld();
        using var scope = new ValheimWorldScope().WithWorld(world);
        scope.WithZoneSystem();
        scope.WithZdos().WithNetwork(server: true);
        Vector2[] marks = { new(-300f, 0f), new(400f, 0f) };
        RoadNetworkGenerator.Reset();
        try
        {
            var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-400f, -200f), Max = new Vector2(480f, 200f) };
            for (int x = -50; x <= 60; x++) for (int z = -25; z <= 25; z++) island.Cells.Add(new Vector2Int(x, z));
            RoadTerrainModifier.ResetForWorld();
            RoadNetworkGenerator.MarkLocationsReady();
            var refused = Assert.Throws<InvalidOperationException>(() => ManualRoads.Prepare(RoadRules.Plain, marks, false, new[] { island }));
            Assert.Contains(RoadNetworkGenerator.DeckWithNoKit, refused.Message);
            var banks = System.Text.RegularExpressions.Regex.Match(refused.Message,
                @"\((-?[0-9.]+), (-?[0-9.]+)\) -> \((-?[0-9.]+), (-?[0-9.]+)\)");
            Assert.True(banks.Success, refused.Message);
            float F(int g) => float.Parse(banks.Groups[g].Value, System.Globalization.CultureInfo.InvariantCulture);
            Vector2 from = new(F(1), F(2)), to = new(F(3), F(4));

            RoadNetworkGenerator.Reset();
            SetPathfinder(Pathfinder(world, true));
            RoadNetworkGenerator.GenerateRoad(marks[0], 0f, marks[1], 0f, 4f, TestRecord.Current, "Cross river");
            Assert.True(RoadNetworkGenerator.DecksWithNoKit.searchedRound > 0, "generation did not search round the deck with no kit");
            foreach (RoadCrossing c in RoadNetworkGenerator.GetRoadCrossings().Where(BridgeStructures.HasDeck))
            {
                Assert.False(BridgeStructures.BuiltInNoKit(c, world, TestRecord.Current), $"stored over a deck with no kit {c.FromBank} -> {c.ToBank}");
                bool same = (Vector2.Distance(c.FromBank, from) < 1f && Vector2.Distance(c.ToBank, to) < 1f)
                    || (Vector2.Distance(c.FromBank, to) < 1f && Vector2.Distance(c.ToBank, from) < 1f);
                Assert.False(same, $"generation stored the deck the marked road was refused for, {from} -> {to}");
            }
        }
        finally { TearDownGeneration(); }
    }

    [Fact]
    public void PlansAreBucketedByZoneAndSpawnedZonesAreRemembered()
    {
        var world = HeldRiverWorld();
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true));
        try
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Cross river"));
            var crossing = Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
            var plan = BridgeStructures.Solve(crossing, world, world.GetSeed(), TestRecord.Current);
            Assert.NotEmpty(plan);
            Assert.Equal(plan.Count, StructurePlans.TotalPlannedPieces);
            Assert.True(StructurePlans.PlannedZoneCount >= 1);

            Vector2s zone = ZoneSystem.GetZone(plan[0].Position);
            Assert.True(StructurePlans.PlannedPieceCount(zone) > 0);
            Assert.Equal(plan.Count(p => ZoneSystem.GetZone(p.Position) == zone), StructurePlans.PlannedPieceCount(zone));
            Assert.Null(StructurePlans.PlanFor(new Vector2s(500, 500)));

            Assert.False(StructurePlans.IsSpawned(zone));
            StructurePlans.MarkSpawned(zone);
            Assert.True(StructurePlans.IsSpawned(zone));
            Assert.Contains(zone, StructurePlans.SpawnedZones);

            StructurePlans.ForgetSpawned();
            Assert.False(StructurePlans.IsSpawned(zone));
            Assert.Equal(plan.Count, StructurePlans.TotalPlannedPieces);

            StructurePlans.MarkSpawned(zone);
            RoadNetworkGenerator.Reset();
            Assert.Empty(StructurePlans.SpawnedZones);
            Assert.Equal(0, StructurePlans.TotalPlannedPieces);
        }
        finally { TearDownGeneration(); }
    }

    /// <summary>Bridges reach the zone pipeline as a structure source: the
    /// structure plans hand out no clear areas for them, and the rock
    /// clearance over their walks.</summary>
    [Fact]
    public void BridgesGiveTheirClearAreasAndDeckClearancesThroughTheStructurePlans()
    {
        var world = HeldRiverWorld();
        using var worldScope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true));
        try
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Cross river"));
            var crossing = Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
            Assert.Contains(StructurePlans.Sources, s => s is BridgeStructures);

            // No clear areas: a bridge keeps vegetation off its walk (BridgeWalkClearingTests).
            foreach (Vector2s zone in StructurePlans.PlannedZones)
                Assert.Empty(StructurePlans.ClearAreas(zone));

            // Deck clearance near the middle, rock removed whole; none far away (BridgeRockClearanceIsItsWalk).
            Assert.Equal(CrossingKind.Bridge, crossing.Kind);
            {
                Vector2 mid = (crossing.FromBank + crossing.ToBank) * 0.5f;
                var deck = StructurePlans.ClearancesNear(new Vector3(mid.x, 0f, mid.y), 10f);
                Assert.NotEmpty(deck);
                Assert.All(deck, c => Assert.True(c.WholeOnly));
                Assert.Empty(StructurePlans.ClearancesNear(new Vector3(mid.x + 2000f, 0f, mid.y), 10f));
            }
        }
        finally { TearDownGeneration(); }
    }

    // ---- vegetation on a bridge's walk (6ab) ----

    /// <summary>A generated bridge's zone as both clearings read it (RoadClearAreaManager.AddRoadAreas, GetOrCreateRoadCentres),
    /// and the verdicts of generation (RoadClearAreaManager.OnRoad) and the server bake (VegetationClearing.ShouldRemove) for
    /// one piece of vegetation, which must agree.</summary>
    private static bool Removed(Vector2s zone, string prefab, Vector2 at, VegetationClearing.Body? body)
    {
        var areas = RoadClearAreaManager.AddRoadAreas(zone, new List<ZoneSystem.ClearArea>());
        var road = RoadClearAreaManager.GetOrCreateRoadCentres(zone);
        float yaw = 0f;
        bool generation = RoadClearAreaManager.OnRoad(areas, road, new Vector3(at.x, 0f, at.y), prefab, 1f, ref yaw, body: body);
        bool bake = VegetationClearing.ShouldRemove(prefab.GetStableHashCode(), at, false, new HashSet<int> { prefab.GetStableHashCode() },
            areas, new List<VegetationClearing.Footprint>(), new List<VegetationClearing.Footprint>(), road, 1f, body: body);
        Assert.Equal(generation, bake);
        return generation;
    }

    /// <summary>
    /// A bridge clears the vegetation that stands on its walk (its deck and end steps, as laid: BridgeStructures.WalkOf) and
    /// reaches the walk or its headroom, by how high the vegetation stands (its colliders, VegetationClearing.Body): a bush
    /// or a grown tree under the deck that reaches neither is kept, one reaching up into it goes, one whose height is not
    /// known (no collider) goes where it stands on the walk. A tree in the way of a support only, under the walk, is kept;
    /// a rock on the walk is the rock clearing's. Generation and the server bake judge alike.
    /// </summary>
    [Fact]
    public void ABridgeClearsVegetationOnItsWalkAndItsHeadroomOnly()
    {
        var world = HeldRiverWorld();
        using var worldScope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true));
        try
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Cross river"));
            Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
            int bush = "Bush01_0".GetStableHashCode();
            bool decks = false, supports = false;
            foreach (Vector2s zone in StructurePlans.PlannedZones)
            {
                var areas = RoadClearAreaManager.AddRoadAreas(zone, new List<ZoneSystem.ClearArea>());
                List<StructurePiece> plan = StructurePlans.PlanFor(zone)!;
                foreach (StructurePiece deck in plan.Where(p => p.Kind == StructurePieceKind.Deck))
                {
                    StairSupport.Walk walk = BridgeStructures.WalkOf(deck, float.NaN)!.Value;
                    Vector2 middle = walk.At(walk.Depth / 2f, 0f);
                    // Off the road's own clear areas: the walk alone decides.
                    if (VegetationClearing.InsideClearArea(areas, new Vector3(middle.x, 0f, middle.y), bush)) continue;
                    decks = true;
                    float under = walk.Underside;
                    var below = new VegetationClearing.Body(under - 3f, under - 0.5f);
                    var into = new VegetationClearing.Body(under - 3f, under + 0.5f);
                    Assert.False(Removed(zone, "Bush01_0", middle, below), $"bush under the deck at {middle}");
                    Assert.True(Removed(zone, "Bush01_0", middle, into), $"bush up into the deck at {middle}");
                    Assert.True(Removed(zone, "Bush01_0", middle, null), $"bush of no known height on the deck at {middle}");
                    Assert.False(Removed(zone, "Beech1", middle, below), $"tree under the deck at {middle}");
                    Assert.True(Removed(zone, "Beech1", middle, into), $"tree through the deck at {middle}");
                    Assert.False(Removed(zone, "rock4_coast", middle, into), $"rock on the deck at {middle}");
                }
                // A support under the walk: a tree in its way that reaches no walk stays.
                foreach (StructurePiece post in plan.Where(p => p.Kind == StructurePieceKind.Post))
                {
                    Vector2 at = new(post.Position.x, post.Position.z);
                    if (VegetationClearing.InsideClearArea(areas, new Vector3(at.x, 0f, at.y), bush)) continue;
                    // Off the road's own reach (its road centres have no band): the walk alone decides.
                    VegetationClearing.IsGrownTree("Beech1", out float trunk);
                    if (VegetationClearing.TrunkReachesRoad(RoadClearAreaManager.GetOrCreateRoadCentres(zone).Where(c => float.IsNaN(c.Bottom)).ToList(), at, trunk, 1f))
                        continue;
                    // The tree stands through the post (a 2 m pole, its origin at its middle) and under every walk near.
                    float lowest = StructurePlans.WalksNear(zone).Min(w => w.Underside), top = Mathf.Min(post.Position.y, lowest - 0.5f);
                    if (top <= post.Position.y - 1f) continue;
                    supports = true;
                    Assert.False(Removed(zone, "Beech1", at, new VegetationClearing.Body(post.Position.y - 4f, top)),
                        $"tree at the support at {post.Position}");
                }
            }
            Assert.True(decks, "no deck piece off the road");
            Assert.True(supports, "no support under the walk");
        }
        finally { TearDownGeneration(); }
    }

    /// <summary>A bridge's walk is each laid piece's own (BridgeStructures.AddWalks): the order the pieces come in changes
    /// nothing.</summary>
    [Fact]
    public void ABridgesWalkDoesNotHangOnItsPiecesOrder()
    {
        var world = HeldRiverWorld();
        using var worldScope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true));
        try
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Cross river"));
            var source = new BridgeStructures();
            static List<string> Key(List<StairSupport.Walk> walks) => walks.Select(w =>
                FormattableString.Invariant($"{w.Back.x:R} {w.Back.y:R} {w.Heading:R} {w.Depth:R} {w.Across:R} {w.Underside:R} {w.Walking(w.Depth):R}")).OrderBy(k => k).ToList();
            foreach (Vector2s zone in StructurePlans.PlannedZones)
            {
                var pieces = new List<StructurePiece>(StructurePlans.PlanFor(zone)!);
                var forward = new List<StairSupport.Walk>();
                var backward = new List<StairSupport.Walk>();
                source.AddWalks(pieces, forward);
                pieces.Reverse();
                source.AddWalks(pieces, backward);
                Assert.Equal(Key(forward), Key(backward));
            }
        }
        finally { TearDownGeneration(); }
    }

    /// <summary>What of a bridge is walked (BridgeStructures.WalkOf): every kit's deck pieces, at their own footprint and top;
    /// the viaduct's course and its iron walk, not its floors under the course nor the iron plate; never a post, beam, pier,
    /// parapet, debris or flair, nor a step: an end's steps are its deck flight's (StructureEnds.ShortFlight), walked as a
    /// staircase's are (StructurePiece.Walked, StairSupport.WalkOf), so a bridge has no stair walk of its own.</summary>
    [Fact]
    public void ABridgesWalkIsItsDeckAsLaid()
    {
        const float deck = 20f;
        StructurePiece P(StructurePieceKind kind, string prefab, float y, float yaw = 0f) =>
            new() { Kind = kind, Prefab = prefab, Position = new Vector3(10f, y, 5f), YawDegrees = yaw };
        // A railed kit's floor: its measured bounds, its top the walk.
        var floor = BridgeStructures.WalkOf(P(StructurePieceKind.Deck, BridgeLayout.DeckPrefab, deck, 90f), float.NaN)!.Value;
        BuriedPieces.BoundsOf(BridgeLayout.DeckPrefab, out Vector3 min, out Vector3 max);
        Assert.Equal(deck + max.y, floor.Walking(floor.Depth), 4);
        Assert.Equal(deck + min.y, floor.Underside, 4);
        Assert.Equal(max.x - min.x, floor.Across, 4);
        // The Dvergr wood kit's plank, 6 m across the deck, its top the walk.
        var plank = BridgeStructures.WalkOf(P(StructurePieceKind.Deck, DvergrWoodBridge.Plank, deck - DvergrWoodBridge.BeamDepth * 0.5f), float.NaN)!.Value;
        Assert.Equal(DvergrWoodBridge.BeamLength, plank.Across, 4);
        Assert.Equal(DvergrWoodBridge.BeamWidth, plank.Depth, 4);
        Assert.Equal(deck, plank.Walking(plank.Depth), 4);
        // The viaduct: its course and its iron walk; not its own floors under the course, nor the plate.
        Assert.NotNull(BridgeStructures.WalkOf(P(StructurePieceKind.ViaductDeck, DvergrViaduct.Block, deck - DvergrViaduct.CourseDrop, 90f), deck));
        Assert.NotNull(BridgeStructures.WalkOf(P(StructurePieceKind.ViaductDeck, DvergrViaduct.Floor, deck - DvergrViaduct.IronDeckDrop), deck));
        Assert.Null(BridgeStructures.WalkOf(P(StructurePieceKind.ViaductDeck, DvergrViaduct.Floor, deck - DvergrViaduct.FloorDrop), deck));
        Assert.Null(BridgeStructures.WalkOf(P(StructurePieceKind.ViaductDeck, DvergrViaduct.Screen, deck - DvergrViaduct.CourseDrop), deck));
        foreach (StructurePieceKind other in new[] { StructurePieceKind.Post, StructurePieceKind.Beam, StructurePieceKind.Debris, StructurePieceKind.ViaductPier,
                     StructurePieceKind.ViaductParapet, StructurePieceKind.Flair, StructurePieceKind.Stair })
            Assert.Null(BridgeStructures.WalkOf(P(other, DvergrViaduct.Block, deck), deck));
    }

    // ---- rock on a bridge's walk ----

    private static bool Inside(RockClearance box, Vector3 p)
    {
        Vector3 d = Quaternion.Inverse(box.Turn) * (p - box.Centre);
        return Mathf.Abs(d.x) <= box.Half.x + 1e-4f && Mathf.Abs(d.y) <= box.Half.y + 1e-4f && Mathf.Abs(d.z) <= box.Half.z + 1e-4f;
    }

    /// <summary>
    /// A bridge's rock clearance is its walk as laid (BridgeStructures.AddClearances over BridgeStructures.WalkOf), given to
    /// the rock pass as it is (RockClearances.Near), rock removed whole: over each deck piece its own footprint, from the
    /// deck's bottom in its kit (BridgeStructures.DeckDepth) to a walker's headroom over its top (RockClearances.Top); over
    /// each end step laid as its flight (StructureEnds.ShortFlight) its staircase's walking box (StairStructures.AddClearances,
    /// as any staircase's). A rock touching a rail or a post beside the walk only is in none.
    /// </summary>
    [Fact]
    public void BridgeRockClearanceIsItsWalk()
    {
        int decks = 0, steps = 0, rails = 0;
        // A river's bridge (its ends met level), and a ford's footbridge (a step at each end).
        foreach (bool ford in new[] { false, true })
        {
            WorldGenerator world = ford ? new GullyWorld { HalfWidth = SteppedFordHalfWidth } : HeldRiverWorld();
            using var worldScope = new ValheimWorldScope().WithWorld(world);
            RoadNetworkGenerator.Reset();
            SetPathfinder(Pathfinder(world, true, ford ? RoadRules.Plain.Fords(0f, 0f, 1f) : null));
            try
            {
                Assert.True(ford ? RoadNetworkGenerator.GenerateRoad(SteppedFordFrom, 0f, SteppedFordTo, 0f, 4f, TestRecord.Current, "ford")
                    : RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Cross river"));
                CheckRockClearance(ref decks, ref steps, ref rails);
            }
            finally { TearDownGeneration(); }
        }
        Assert.True(decks > 0 && steps > 0 && rails > 0, $"decks {decks}, steps {steps}, rails {rails}");
    }

    private static void CheckRockClearance(ref int decks, ref int steps, ref int rails)
    {
        RockClearances.GroundAt none = (Vector3 _, out float h) => { h = float.NaN; return false; };
        foreach (Vector2s zone in StructurePlans.PlannedZones)
            foreach (StructurePiece piece in StructurePlans.PlanFor(zone)!)
            {
                StairSupport.Walk? walked = BridgeStructures.WalkOf(piece, float.NaN);
                Vector3 at = piece.Position;
                var boxes = RockClearances.Near(at, 1f, none, out _).FindAll(b => b.WholeOnly);
                if (walked is StairSupport.Walk walk && piece.Kind == StructurePieceKind.Deck)
                {
                    decks++;
                    float top = walk.Walking(walk.Depth);
                    Vector2 middle = walk.At(walk.Depth / 2f, 0f);
                    Assert.Contains(boxes, b =>
                        Mathf.Abs(b.Centre.x - middle.x) < 1e-3f && Mathf.Abs(b.Centre.z - middle.y) < 1e-3f
                        && Mathf.Abs(b.Half.x - walk.Across / 2f) < 1e-4f && Mathf.Abs(b.Half.z - walk.Depth / 2f) < 1e-4f
                        && Mathf.Abs(b.Centre.y - b.Half.y - (top - BridgeStructures.DeckDepth(piece.Kit!.Value))) < 1e-3f
                        && Mathf.Abs(b.Top - RockClearances.Top(top)) < 1e-3f
                        && Vector2.Distance(new Vector2((b.Turn * new Vector3(0f, 0f, 1f)).x, (b.Turn * new Vector3(0f, 0f, 1f)).z), StairLayout.Forward(walk.Heading)) < 1e-3f);
                }
                else if (piece.Staircase is StairRun && piece.Kind == StructurePieceKind.StairStep)
                {
                    // An end's steps laid as its flight (StructureEnds.ShortFlight): its staircase's walking box, a metre over
                    // the step's foot (StairStructures.AddClearances).
                    // A 4 m end's lanes are one row box with one walker's corridor through the row's middle (StairStructures.RowsOf).
                    steps++;
                    var run = (StairRun)piece.Staircase;
                    Vector2 at2 = new(at.x, at.z);
                    StairClearance row = StairStructures.RowsOf(run.Clearances, run.Width, at2, StairLayout.PieceRun).First(r =>
                        Mathf.Abs(Vector2.Dot(at2 - new Vector2(r.Centre.x, r.Centre.z), StairLayout.Right(r.YawDegrees))) <= r.Half.x + 1e-3f
                        && Mathf.Abs(Vector2.Dot(at2 - new Vector2(r.Centre.x, r.Centre.z), StairLayout.Forward(r.YawDegrees))) <= r.Half.z + 1e-3f);
                    var middle = new Vector3(row.Centre.x, at.y + 1f, row.Centre.z);
                    Assert.Contains(RockClearances.Near(middle, 1f, none, out _), b => Inside(b, middle));
                }
                else if (piece.Kind == StructurePieceKind.Post && piece.Position.y > StructurePlans.WalksNear(zone).Min(w => w.Walking(w.Depth)))
                {
                    // A railing post standing over the walk: a rock touching it at its far side, off the walk, is in no box.
                    var walks = StructurePlans.WalksNear(zone);
                    if (VegetationClearing.OnWalk(walks, new Vector2(at.x, at.z), null)) continue;
                    Vector2 off = new Vector2(at.x, at.z);
                    StairSupport.Walk nearest = walks.OrderBy(w => Vector2.Distance(w.At(w.Depth / 2f, 0f), off)).First();
                    Vector2 away = (off - nearest.At(nearest.Depth / 2f, 0f)).normalized * 0.5f;
                    var rock = new Vector3(off.x + away.x, at.y, off.y + away.y);
                    if (VegetationClearing.OnWalk(walks, new Vector2(rock.x, rock.z), null)) continue;
                    rails++;
                    Assert.DoesNotContain(RockClearances.Near(rock, 1f, none, out _), b => b.WholeOnly && Inside(b, rock));
                }
            }
    }

    /// <summary>The rock pass's zone gate asks the structure plans, not the zone's road points or its neighbours: a
    /// zone holding only a bridge's middle (no road, far from both banks' zones' centres) is looked at; a zone
    /// NetworkCutoff leaves alone is not (so cliff_mistlands2 rocks under a 103 m bridge's middle are cleared).</summary>
    [Fact]
    public void TheRockPassLooksAtEveryZoneAStructureIsIn_ExceptCutoffZones()
    {
        var world = HeldRiverWorld();
        using var worldScope = new ValheimWorldScope().WithWorld(world).WithZoneSystem();
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true));
        try
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Cross river"));
            var crossing = Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
            Assert.Equal(CrossingKind.Bridge, crossing.Kind);
            Vector2 mid = (crossing.FromBank + crossing.ToBank) * 0.5f;
            var midZone = ZoneSystem.GetZone(new Vector3(mid.x, 0f, mid.y));
            Vector3 midCentre = ZoneSystem.GetZonePos(midZone);

            // Only a structure makes this zone worth a look when it carries no road of its own: a zone with the
            // bridge in reach is looked at, a distant one is not.
            Assert.True(StructurePlans.AnyStructureNear(new Vector3(mid.x, 0f, mid.y), RoadRockPolicy.ZoneCornerReach));
            Assert.True(RoadRockPolicy.ZoneNeedsLook(midZone, midCentre, RoadRockPolicy.ZoneCornerReach));
            var far = new Vector2s(midZone.x + 40, midZone.y + 40);
            Assert.False(RoadRockPolicy.ZoneNeedsLook(far, ZoneSystem.GetZonePos(far), RoadRockPolicy.ZoneCornerReach));

            // A bridge's deck points are published through the plans for the zone's own reach, with no road point.
            var deck = StructurePlans.ClearancesNear(midCentre, RoadRockPolicy.ZoneCornerReach);
            Assert.NotEmpty(deck);
            // Keep the planned bridge while isolating the roadless middle-zone case from its approaches' terrain points.
            RoadSpatialGrid.Clear();
            Assert.True(RoadRockPolicy.ZoneNeedsLook(midZone, midCentre, RoadRockPolicy.ZoneCornerReach));
            Assert.Empty(RoadSpatialGrid.GetRoadPointsNearPosition(midCentre, RoadRockPolicy.ZoneCornerReach));
            int probes = 0;
            Assert.Equal(1, ServerBakePlanner.ProbeGhostRocks(midCentre, RoadRockPolicy.ZoneCornerReach, settle: false,
                () => { probes++; return 1; }));
            Assert.Equal(1, probes);
            Assert.Equal(0, ServerBakePlanner.ProbeGhostRocks(ZoneSystem.GetZonePos(far), RoadRockPolicy.ZoneCornerReach,
                settle: false, () => { probes++; return 1; }));
            Assert.Equal(1, probes);
            Assert.Equal(1, ServerBakePlanner.ProbeGhostRocks(ZoneSystem.GetZonePos(far), RoadRockPolicy.ZoneCornerReach,
                settle: true, () => { probes++; return 1; }));
            Assert.Equal(2, probes);

            // The same zone, left as the players found it: its rocks stay.
            NetworkCutoff.SnapshotWorld(new[] { midZone });
            NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing); NetworkCutoff.UseNewNetwork();
            try { Assert.False(RoadRockPolicy.ZoneNeedsLook(midZone, midCentre, RoadRockPolicy.ZoneCornerReach)); }
            finally { NetworkCutoff.Forget(); }
            Assert.True(RoadRockPolicy.ZoneNeedsLook(midZone, midCentre, RoadRockPolicy.ZoneCornerReach));
        }
        finally { TearDownGeneration(); }
    }

    /// <summary>A structure's middle with no road points still makes neighbouring vegetation generation read its walk.
    /// The saved-world queue and road_bake must visit those same zones, so their saved trees get that judgment too.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void TheBakeQueuesAStructureWalksNeighbourAsGenerationReadsIt(int side)
    {
        var world = HeldRiverWorld();
        using var worldScope = new ValheimWorldScope().WithWorld(world).WithZoneSystem();
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true));
        try
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Cross river"));
            var crossing = Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
            Vector2 mid = (crossing.FromBank + crossing.ToBank) * 0.5f;
            var midZone = ZoneSystem.GetZone(new Vector3(mid.x, 0f, mid.y));
            var neighbour = new Vector2s(midZone.x, midZone.y + side);
            var deck = StructurePlans.PlanFor(midZone)!.First(p => p.Kind == StructurePieceKind.Deck);
            // Place one planned deck's origin just inside the border, keeping it in its existing zone bucket.
            deck.Position.z = ZoneSystem.GetZonePos(midZone).z + side * (RoadConstants.HalfZoneSize - 1f);
            Assert.DoesNotContain(neighbour, StructurePlans.PlannedZones);
            Assert.NotEmpty(StructurePlans.WalksNear(neighbour));
            // Isolate the walk's reach from the approaches' road and terrain points.
            RoadSpatialGrid.Clear();
            RoadClearAreaManager.ClearCache();
            Assert.Empty(RoadClearAreaManager.ZonesReached());

            var generation = RoadClearAreaManager.ForGeneration(neighbour, new List<ZoneSystem.ClearArea>(), judged: true,
                out var generationRoad, out _);
            var bake = RoadClearAreaManager.ForBake(neighbour, -1, out var bakeRoad);
            Assert.NotEmpty(generation.Walks);
            Assert.Equal(generation.Walks.ToArray(), bake.Walks.ToArray());
            Assert.Equal(generationRoad.Select(c => (c.Centre, c.HalfWidth, c.Height)),
                bakeRoad.Select(c => (c.Centre, c.HalfWidth, c.Height)));
            var queued = ServerBakePlanner.NetworkZones(out int roadZones);
            Assert.Equal(0, roadZones);
            Assert.Contains(neighbour, queued);
            var far = new Vector2s(midZone.x + 40, midZone.y + 40);
            Assert.Empty(StructurePlans.WalksNear(far));
            Assert.DoesNotContain(far, queued);
        }
        finally { RoadClearAreaManager.ClearCache(); TearDownGeneration(); }
    }

    /// <summary>Burial can leave a stored walking box with no emitted piece. Generation still reads that box, so its
    /// own zone and neighbour must also reach the saved-world queue.</summary>
    [Fact]
    public void AStoredStairWalkWhoseStaircaseLaysNothingIsNeitherClearedNorQueued()
    {
        using var worldScope = new ValheimWorldScope().WithWorld(HeldRiverWorld()).WithZoneSystem();
        RoadNetworkGenerator.Reset();
        try
        {
            var run = new StairRun();
            var box = new StairClearance(new Vector3(0f, 10f, RoadConstants.HalfZoneSize - 1f), new Vector3(1f, 1f, 1f), 0f, 10f);
            run.Clearances.Add(box);
            StairStructures.Add(run);
            Assert.Empty(StructurePlans.PlannedZones);
            var own = ZoneSystem.GetZone(box.Centre);
            var neighbour = new Vector2s(own.x, own.y + 1);
            var queued = ServerBakePlanner.NetworkZones(out int roadZones);
            Assert.Equal(0, roadZones);
            foreach (var zone in new[] { own, neighbour })
            {
                var generation = RoadClearAreaManager.ForGeneration(zone, new List<ZoneSystem.ClearArea>(), judged: true, out _, out _);
                // A staircase that lays no piece clears nothing (the owner's X16 decision): generation reads no walk for it,
                // and the bake queues no zone for it, as both read the one inventory (StructurePlans.StairWalks).
                Assert.Empty(generation.Walks);
                Assert.DoesNotContain(zone, queued);
            }
        }
        finally { RoadClearAreaManager.ClearCache(); TearDownGeneration(); }
    }

    /// <summary>A river jump asks the cutoff as every other step of the search does (NetworkCutoff.AvoidsSegment, bank to
    /// bank as built): over the wide river (core |x| &lt; 40, banks at |x| = 48) the zone under the middle of the search's
    /// bridge holds water only. Left alone by the network being planned, the search buys no jump over it, both banks
    /// outside it, and the road crosses elsewhere, rather than relying on the
    /// bridge's refusal when built (its pieces in that zone) to send the generator round again.</summary>
    [Fact]
    public void ABridgeDoesNotFlyOverAZoneTheNetworkLeavesAlone()
    {
        var world = new WideRiverWorld();
        using var worldScope = new ValheimWorldScope().WithWorld(world).WithZoneSystem();
        var from = new Vector2(-150f, 0f);
        var to = new Vector2(150f, 0f);
        static Vector2s Zone(Vector2 p) => ZoneSystem.GetZone(new Vector3(p.x, 0f, p.y));
        static bool Over(Vector2 a, Vector2 b, Vector2s zone)
        {
            float length = Vector2.Distance(a, b);
            for (float s = 0f; s <= length; s += 1f)
                if (Zone(Vector2.Lerp(a, b, s / length)) == zone) return true;
            return false;
        }
        RoadNetworkGenerator.Reset();
        NetworkCutoff.Forget();
        try
        {
            // The fixture: unprotected, the search's jump has a zone under its middle that holds neither bank.
            var (a, b) = FindJump(Pathfinder(world, true).FindPath(from, to)!, world)!.Value;
            Vector2s middle = Zone((a + b) * 0.5f);
            Assert.NotEqual(middle, Zone(a));
            Assert.NotEqual(middle, Zone(b));

            NetworkCutoff.SnapshotWorld(new[] { middle });
            NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.IncludeExplored(new[] { middle }));
            List<Vector2>? path = Pathfinder(world, true).FindPath(from, to);
            Assert.NotNull(path);
            for (int i = 1; i < path!.Count; i++)
                Assert.False(Over(path[i - 1], path[i], middle), $"the search's step {path[i - 1]} -> {path[i]} goes over the zone left alone");
            SetPathfinder(Pathfinder(world, true));
            Assert.True(RoadNetworkGenerator.GenerateRoad(from, 0f, to, 0f, 4f, TestRecord.Current, "Cross river"));
            Assert.NotEmpty(RoadNetworkGenerator.GetRoadCrossings());
            Assert.DoesNotContain(RoadNetworkGenerator.GetRoadCrossings(), c => Over(c.FromBank, c.ToBank, middle));
        }
        finally { NetworkCutoff.Forget(); TearDownGeneration(); }
    }

    /// <summary>A ford built as a footbridge has a deck too: its clearances come through the plans like a bridge's.</summary>
    [Fact]
    public void ASpannedFordPublishesItsDeckClearance()
    {
        var world = new GullyWorld();
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true, RoadRules.Plain.Fords(0f, 0f, 1f)));
        try
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(80f, 0f), 0f, 4f, TestRecord.Current, "ford"));
            var crossing = Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
            Assert.Equal(FordStyle.Span, crossing.Style);
            Vector2 mid = (crossing.FromBank + crossing.ToBank) * 0.5f;
            var deck = StructurePlans.ClearancesNear(new Vector3(mid.x, 0f, mid.y), 10f);
            Assert.NotEmpty(deck);
            Assert.All(deck, c => Assert.True(c.WholeOnly));
        }
        finally { TearDownGeneration(); }
    }

    [Fact]
    public void ARespawnRebuildsEveryGeneratedZone_NotOnlyTheOnesWithATerrainMesh()
    {
        // The decision a respawn makes, apart from the game: which planned
        // zones need their pieces put back. It must be answered from what the
        // WORLD has generated, because on a dedicated server the engine's
        // loaded zones are the block around a sentinel reference position and
        // the players' surroundings are ghost zones with no Heightmap at all.
        var world = HeldRiverWorld();
        using var scope = new ValheimWorldScope().WithWorld(world).WithZdos();
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true));
        try
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Cross river"));
            Assert.True(StructurePlans.PlannedZoneCount >= 1);
            var planned = StructurePlans.PlannedZones;

            // Nothing generated yet: those zones get their pieces when they are
            // generated, so a respawn must not try to build them now.
            Assert.Empty(StructurePlans.ZonesNeedingPieces(_ => false));

            // Everything generated, nothing recorded as spawned: all of them.
            Assert.Equal(planned.Count, StructurePlans.ZonesNeedingPieces(_ => true).Count);

            // A zone already rebuilt by the loaded-zone pass is left alone, so
            // the two passes cannot spawn one zone twice.
            StructurePlans.MarkSpawned(planned[0]);
            var need = StructurePlans.ZonesNeedingPieces(_ => true);
            Assert.DoesNotContain(planned[0], need);
            Assert.Equal(planned.Count - 1, need.Count);

            // And a zone the world has not generated stays out even when it is
            // the only one left.
            StructurePlans.ForgetSpawned();
            Assert.Equal(new List<Vector2s> { planned[0] },
                StructurePlans.ZonesNeedingPieces(z => z == planned[0]));
        }
        finally { TearDownGeneration(); }
    }

    [Fact]
    public void SpawnedZonesSurviveASaveAndLoadEvenOnALoadedNetwork()
    {
        var world = HeldRiverWorld();
        using var scope = new ValheimWorldScope().WithWorld(world).WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true));
        try
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Cross river"));
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadNetworkPersistence.EnsureMetadataInstance();
            var zoneA = new Vector2s(12, 0);
            StructurePlans.MarkSpawned(zoneA);
            typeof(RoadNetworkGenerator).GetField("m_roadsGenerated", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, true); typeof(RoadNetworkGenerator).GetField("m_networkDirty", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, true);
            RoadNetworkGenerator.SaveGlobalRoadData();

            // Next session: the network loads, another zone spawns its bridge,
            // and only the zone record is saved (the network was not generated).
            RoadNetworkGenerator.Reset();
            Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
            RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
            Assert.True(StructurePlans.IsSpawned(zoneA));
            Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
            var zoneB = new Vector2s(13, 0);
            StructurePlans.MarkSpawned(zoneB);
            RoadNetworkGenerator.SaveBridgeZones();

            RoadNetworkGenerator.Reset();
            Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
            Assert.True(StructurePlans.IsSpawned(zoneA));
            Assert.True(StructurePlans.IsSpawned(zoneB));
            Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
        }
        finally
        {
            RoadNetworkPersistence.Reset();
            TearDownGeneration();
        }
    }

    [Fact]
    public void ARejectedIslandRegenerationKeepsTheBridges()
    {
        var world = HeldRiverIsland();
        using var scope = new ValheimWorldScope().WithWorld(world);
        scope.WithZoneSystem();
        var zones = ZoneSystem.instance!;
        TestLocations.Add(zones, new ZoneSystem.LocationInstance
        {
            m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>("StartTemple"), m_exteriorRadius = 25f },
            m_position = new Vector3(-200f, world.GetHeight(-200f, 0f), 0f),
        });

        scope.WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true));
        try
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-300f, 0f), 0f, new Vector2(400f, 0f), 0f, 4f, TestRecord.Current, "Cross river"));
            var zone = new Vector2s(12, 0);
            StructurePlans.MarkSpawned(zone);

            // Nothing to regenerate here: an ocean point, then an island with no locations.
            Assert.False(RoadNetworkGenerator.RegenerateIslandAt(RoadRules.Plain, new Vector3(3000f, 0f, 3000f), out string ocean));
            Assert.Contains("No island", ocean);
            Assert.False(RoadNetworkGenerator.RegenerateIslandAt(RoadRules.Plain, Vector3.zero, out string empty));
            Assert.Contains("no road-eligible", empty);

            Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
            Assert.True(StructurePlans.IsSpawned(zone));
            Assert.True(StructurePlans.TotalPlannedPieces > 0);
        }
        finally
        {
            TearDownGeneration();
        }
    }

    [Fact]
    public void RendersTheBridge()
    {
        var (crossing, world) = WideCrossing();
        var path = Pathfinder(world, true).FindPath(new Vector2(-160f, 0f), new Vector2(160f, 0f))!;
        var plan = BridgeStructures.Solve(crossing, world, 42, TestRecord.Current);
        var paths = new List<(List<Vector2>, byte, byte, byte)> { (path, 220, 40, 40) };
        var markers = new List<(Vector2, byte, byte, byte)>();
        foreach (var piece in plan)
        {
            (byte r, byte g, byte b) c = piece.Kind switch
            {
                StructurePieceKind.Post => ((byte)230, (byte)180, (byte)60),
                StructurePieceKind.Deck => ((byte)250, (byte)240, (byte)120),
                _ => ((byte)200, (byte)80, (byte)80),
            };
            markers.Add((new Vector2(piece.Position.x, piece.Position.z), c.r, c.g, c.b));
        }
        string output = System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(typeof(BridgeTests).Assembly.Location)!, "debug-bridge.bmp");
        WorldRenderer.Render(world, paths, markers, output, -120f, 120f, 0.5f);
        Assert.True(System.IO.File.Exists(output));
    }

    // ---- persistence ----

    [Fact]
    public void CrossingsSurviveASaveAndLoad()
    {
        var world = new SyntheticWorld { HasRiver = false, HasMountain = false };
        using var scope = new ValheimWorldScope().WithWorld(world).WithZdos();
        RoadSpatialGrid.Clear();
        try
        {
            RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(-40f, 0f), new(40f, 0f) }, 4f, world, RoadRules.Plain);
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadNetworkPersistence.EnsureMetadataInstance();

            var saved = new List<RoadCrossing>
            {
                RoadCrossing.Between(new Vector2(-42.5f, 0f), new Vector2(42.5f, 0f), 26f, new Vector2(0.5f, 0f), 79f),
                RoadCrossing.Between(new Vector2(100f, 50f), new Vector2(100f, 62f), 28.5f, new Vector2(100f, 56f), 0f),
            };
            RoadNetworkPersistence.SaveGlobalRoadData(new List<(Vector2 position, string label)>(), saved, new HashSet<Vector2s> { new(3, 4) });

            RoadSpatialGrid.Clear();
            var loaded = new List<RoadCrossing> { saved[0] }; // stale content is replaced
            var zones = new HashSet<Vector2s>();
            Assert.True(RoadNetworkPersistence.TryLoadGlobalRoadData(new List<(Vector2 position, string label)>(), loaded, zones));
            Assert.Equal(2, loaded.Count);
            Assert.Equal(new HashSet<Vector2s> { new(3, 4) }, zones);
            for (int i = 0; i < 2; i++)
            {
                Assert.Equal(saved[i].FromBank, loaded[i].FromBank);
                Assert.Equal(saved[i].ToBank, loaded[i].ToBank);
                Assert.Equal(saved[i].RiverbedHeight, loaded[i].RiverbedHeight);
                Assert.Equal(saved[i].FairwayCenter, loaded[i].FairwayCenter);
                Assert.Equal(saved[i].FairwayWidth, loaded[i].FairwayWidth);
                Assert.Equal(saved[i].Width, loaded[i].Width);
                Assert.Equal(saved[i].Center, loaded[i].Center);
                Assert.Equal(saved[i].Direction, loaded[i].Direction);
            }

            // A network saved without crossings loads back with none.
            RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(-40f, 0f), new(40f, 0f) }, 4f, world, RoadRules.Plain);
            RoadNetworkPersistence.SaveGlobalRoadData(new List<(Vector2 position, string label)>(), new List<RoadCrossing>(), new HashSet<Vector2s>());
            Assert.True(RoadNetworkPersistence.TryLoadGlobalRoadData(new List<(Vector2 position, string label)>(), loaded, zones));
            Assert.Empty(loaded);
            Assert.Empty(zones);
        }
        finally
        {
            RoadNetworkPersistence.Reset();
            RoadSpatialGrid.Clear();
        }
    }

    [Fact]
    public void AWholeNetworkWithABridgeSavesAndReloadsItsCrossings()
    {
        // Spawn temple and boss altar on opposite sides of the synthetic
        // river: the only road between them crosses it.
        var world = HeldRiverIsland();
        using var scope = new ValheimWorldScope().WithWorld(world);
        scope.WithZoneSystem();
        var zones = ZoneSystem.instance!;
        foreach ((string name, float x, float z, float radius) in new[] { ("StartTemple", -200f, 0f, 25f), ("Eikthyrnir", 300f, 0f, 10f) })
        {
            TestLocations.Add(zones, new ZoneSystem.LocationInstance
            {
                m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(name), m_exteriorRadius = radius },
                m_position = new Vector3(x, world.GetHeight(x, z), z),
            });
        }

        scope.WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        try
        {
            RoadNetworkGenerator.GenerateRoads(RoadRules.Plain, force: true);
            Assert.True(RoadSpatialGrid.TotalRoadPoints > 0, "no roads generated");
            var crossings = RoadNetworkGenerator.GetRoadCrossings();
            Assert.NotEmpty(crossings);
            Vector2 bank = crossings[0].FromBank;

            RoadNetworkGenerator.SaveGlobalRoadData();
            RoadNetworkGenerator.Reset();
            Assert.Empty(RoadNetworkGenerator.GetRoadCrossings());
            Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData(), "saved network did not load back");
            Assert.Equal(crossings.Count, RoadNetworkGenerator.GetRoadCrossings().Count);
            Assert.Equal(bank, RoadNetworkGenerator.GetRoadCrossings()[0].FromBank);
        }
        finally
        {
            RoadNetworkGenerator.Reset();
        }
    }

    // ---- fords ----

    /// <summary>A knee-deep gully: bed at Bed for |x| &lt; HalfWidth, banks at 33.
    /// River core under it, so it is a crossing, not a puddle.</summary>
    /// <summary>A gully whose banks the footbridge's ends step down onto: its walls half a metre off the 1 m vertices, the
    /// bank read on the rendered mesh a step and more under the span's deck. At 12 m the bank point reads the mesh
    /// part way up the wall and the ends take no steps.</summary>
    private const float SteppedFordHalfWidth = 12.5f;
    /// <summary>The stepped ford's road: across the gully on a slant (its ends 128 m apart along the river), so its banks are
    /// met off the wall's vertices as above. Straight across, the search crosses square on the cells' line and the bank point
    /// lands on the wall's top edge: the ends take no steps.</summary>
    private static readonly Vector2 SteppedFordFrom = new(-80f, -64f), SteppedFordTo = new(80f, 64f);

    private sealed class GullyWorld : WorldGenerator
    {
        public float Bed = 29.5f;
        public float HalfWidth = 12f;
        public Heightmap.Biome Land = Heightmap.Biome.Meadows;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 100f || Mathf.Abs(wy) > 100f) return 20f;
            return Mathf.Abs(wx) < HalfWidth ? Bed : 33f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Land;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Clamp01(1f - Mathf.Abs(wx) / (HalfWidth * 2f));
            width = weight > 0f ? HalfWidth * 4f : 0f;
        }
    }

    [Fact]
    public void ASpannedFordIsALowFootbridgeWithSteps()
    {
        // With bridges on a ford may be spanned: the water stays unpaved and
        // a footbridge on posts carries the road, a step at each end. The road
        // crosses the gully on a slant (SteppedFordFrom/To).
        var world = new GullyWorld { HalfWidth = SteppedFordHalfWidth };
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        SetPathfinder(Pathfinder(world, true, RoadRules.Plain.Fords(0f, 0f, 1f)));
        try
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(SteppedFordFrom, 0f, SteppedFordTo, 0f, 4f, TestRecord.Current, "ford"));
            var crossing = Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
            Assert.Equal(CrossingKind.Ford, crossing.Kind);
            Assert.Equal(FordStyle.Span, crossing.Style);
            Assert.Empty(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(crossing.Center.x, 0f, crossing.Center.y), 3f));

            // The same seed StructurePlans uses, or the two ruins differ and so
            // do the counts compared below.
            var plan = BridgeStructures.Solve(crossing, world, world.GetSeed(), TestRecord.Current);
            Assert.Contains(plan, p => p.Kind == StructurePieceKind.Deck);
            // A rise over its bank's ground as the game renders it (RoadNetworkGenerator.GroundBeforeRoads).
            float deck = RoadNetworkGenerator.GroundBeforeRoads(crossing.FromBank.x, crossing.FromBank.y, world) + RoadConstants.FordSpanDeckRise;
            Assert.All(plan.Where(p => p.Kind == StructurePieceKind.Deck), d => Assert.True(d.Position.y >= deck - 0.05f, $"deck at {d.Position.y}, under {deck}"));
            // Two abreast at an end with stairs: two top steps meet the deck there. A span is low (StructureEnds.Low): both
            // ends are met by their step.
            Assert.Equal((false, false), MetEnds.Level(crossing, world));
            Assert.Equal(4, StairStructures.Runs.SelectMany(r => r.Pieces).Count(p => p.Kind == StructurePieceKind.StairStep && Mathf.Abs(p.Position.y + 1f - deck) < 0.05f));
            Assert.Empty(Floaters(plan, world));
            // Every planned piece but its ends' flights' (StructureEnds.ShortFlight, staircases').
            Assert.Equal(plan.Count, StructurePlans.PlannedZones.SelectMany(z => StructurePlans.PlanFor(z)!).Count(p => p.Staircase == null));

            // Without bridges the same site is an ordinary ford, no span offered.
            var fordsOnly = RoadCrossingDetector.Detect(Pathfinder(world, true).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f))!, world, RoadRules.Plain.Fords(0f, 0f, 1f), false);
            Assert.Equal(CrossingKind.Ford, Assert.Single(fordsOnly).Kind);
            Assert.NotEqual(FordStyle.Span, fordsOnly[0].Style);
        }
        finally { TearDownGeneration(); }
    }

    // ---- a crossing the pathfinder commits to ----

    private sealed class BiomeRiverWorld : WorldGenerator
    {
        public float HalfWidth = 40f;           // > 24 m: needs a BRIDGE jump
        public float Bed = 26f;                 // deeper than wading: a bridge crossing
        public Heightmap.Biome EastBiome = Heightmap.Biome.Mistlands;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 220f || Mathf.Abs(wy) > 120f) return 20f;
            float ax = Mathf.Abs(wx);
            if (ax <= HalfWidth) return Bed;
            if (ax >= HalfWidth + 10f) return 33f;
            return Mathf.Lerp(Bed, 33f, (ax - HalfWidth) / 10f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean
            : wx > 0f ? EastBiome : Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Clamp01(1f - Mathf.Abs(wx) / (HalfWidth * 2f));
            width = weight > 0f ? HalfWidth * 4f : 0f;
        }
    }

    [Fact]
    public void ACrossingThePathfinderCommitsToAlwaysGetsADeck()
    {
        // The invariant that keeps a road walkable: if the pathfinder accepts a
        // jump and prices it as a bridge, the layout must return a real deck for
        // it. An empty plan here is a road that leads into deep water with
        // nothing built over it, and nothing downstream would notice -- the
        // route is already committed by the time the pieces are solved. The two
        // sides must agree about every crossing, whatever the banks are made of.
        foreach (var world in new[]
                 {
                     new BiomeRiverWorld(),                                        // steep, jagged far bank
                     new BiomeRiverWorld { EastBiome = Heightmap.Biome.Meadows },   // open far bank
                     new BiomeRiverWorld { EastBiome = Heightmap.Biome.Swamp },     // low, wet far bank
                 })
        {
            var path = Pathfinder(world, true).FindPath(new Vector2(-160f, 0f), new Vector2(160f, 0f));
            Assert.NotNull(path);
            var crossing = Assert.Single(RoadCrossingDetector.Detect(path!, world, RoadRules.Plain, true));
            Assert.Equal(CrossingKind.Bridge, crossing.Kind);
            Assert.NotEmpty(BridgeStructures.Solve(crossing, world, 1, TestRecord.Current));
        }

        // A shallow jump is a ford, and a ford builds nothing by design.
        var ford = new BiomeRiverWorld { HalfWidth = 12f, Bed = RoadConstants.SeaLevel - RoadConstants.FordWadeDepth + 0.1f };
        var fordPath = Pathfinder(ford, true).FindPath(new Vector2(-160f, 0f), new Vector2(160f, 0f));
        Assert.NotNull(fordPath);
    }

    // ---- high bridge ----

    /// <summary>A gorge: water |x| &lt; 20, a wet shelf to |x| = 24, then a
    /// 4.5 m cliff up to a plateau at 36 on both sides.</summary>
    private sealed class GorgeWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 220f || Mathf.Abs(wy) > 120f) return 20f;
            float ax = Mathf.Abs(wx);
            if (ax < 20f) return 26f;
            if (ax < 24f) return 31.5f;
            if (ax < 28f) return Mathf.Lerp(31.5f, 36f, (ax - 24f) / 4f);
            return 36f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Clamp01(1f - Mathf.Abs(wx) / 48f);
            width = weight > 0f ? 96f : 0f;
        }
    }

    [Fact]
    public void ADeckSpringsFromTheBankTopsWhereTheRoadClimbsACliffOnBothSides()
    {
        var world = new GorgeWorld();
        var path = Pathfinder(world, true).FindPath(new Vector2(-160f, 0f), new Vector2(160f, 0f));
        Assert.NotNull(path);
        var crossing = Assert.Single(RoadCrossingDetector.Detect(path!, world, RoadRules.Plain, true));
        Assert.Equal(CrossingKind.Bridge, crossing.Kind);
        foreach (Vector2 bank in new[] { crossing.FromBank, crossing.ToBank })
            Assert.True(world.GetHeight(bank.x, bank.y) >= 35.9f, $"bank {bank} is at {world.GetHeight(bank.x, bank.y):F1}, not on the top");

        // POSITIVE CONTROL for the water-edge fallback in RoadCrossing.Build.
        // That fallback exists because the bank-top climb walks the ROAD, which
        // bends, and can hand back a heading no hammer could turn to; when it
        // does, the water's edge is preferred. It must not become a retreat
        // from high bridges. Here the tops ARE placeable, so the climb stands
        // -- asserted just above -- and the heading is on the grid.
        float topHeading = BridgeLayout.YawDegrees(crossing.Direction);
        Assert.True(BridgeLayout.HeadingIsPlaceable(topHeading),
            $"the bank-top crossing stands at {topHeading:F3} deg");

        // And it KEEPS the path interval the climb consumed. The water-edge
        // fallback restores the original interval along with the banks; a
        // retained high bank must not have its indices reset with it, or the
        // painter would pave the approach the deck is standing on.
        Assert.True(world.GetHeight(path![crossing.FromIndex].x, path[crossing.FromIndex].y) >= 35.9f,
            $"the crossing consumes up to path[{crossing.FromIndex}], which is not on the top");
        Assert.True(world.GetHeight(path[crossing.ToIndex].x, path[crossing.ToIndex].y) >= 35.9f,
            $"the crossing resumes at path[{crossing.ToIndex}], which is not on the top");
        Assert.InRange(crossing.Width, 54f, 62f);

        var plan = BridgeStructures.Solve(crossing, world, 3, TestRecord.Current);
        (float fromH, float toH) = BridgeLayout.DeckEndHeights(crossing, world);
        Assert.InRange(fromH, 35.9f, 36.1f);
        Assert.InRange(toH, 35.9f, 36.1f);
        Assert.All(plan.Where(p => p.Kind == StructurePieceKind.Deck), d => Assert.InRange(d.Position.y, 35.9f, 36.1f));
        Assert.Empty(Floaters(plan, world));
        // Piers over the water reach from the deck down to the 26 m bed: at least four segments.
        Assert.True(plan.Count(p => p.Kind == StructurePieceKind.Post && Mathf.Abs(p.Position.x) < 20f) >= 8, "no tall piers over the water");
    }

    // ---- support model (test-side) ----

    private static (float bottom, float top, float reach) Extent(StructurePiece p) => p.Kind switch
    {
        StructurePieceKind.Post => (-BridgeLayout.PostSegment * 0.5f, BridgeLayout.PostSegment * 0.5f, 0.25f),
        StructurePieceKind.Beam => (-0.15f, 0.15f, 1f),
        StructurePieceKind.Deck => (-0.1f, 0f, 1f),
        StructurePieceKind.Stair => (0f, 1f, 1f),      // step: 2 m run, 1 m rise, origin at the foot
        _ => (-0.5f, 0.5f, 1f),
    };

    /// <summary>
    /// Pieces that neither rest on the ground nor connect, through touching
    /// pieces, to one that does. Stricter than the game (it knows nothing of
    /// wood's horizontal reach and demands contact), so a plan that passes
    /// here stands in the game and Valheim's support system has nothing to
    /// knock down when the zone loads.
    /// </summary>
    private static List<int> Floaters(List<StructurePiece> plan, WorldGenerator world)
    {
        const float groundTolerance = 0.15f, contactTolerance = 0.3f;
        int n = plan.Count;
        var ext = plan.Select(Extent).ToArray();
        var supported = new bool[n];
        var queue = new Queue<int>();
        for (int i = 0; i < n; i++)
        {
            Vector3 pos = plan[i].Position;
            if (pos.y + ext[i].bottom <= BiomeBlendedHeight.GetBlendedHeight(pos.x, pos.z, world) + groundTolerance)
            {
                supported[i] = true;
                queue.Enqueue(i);
            }
        }
        while (queue.Count > 0)
        {
            int a = queue.Dequeue();
            for (int b = 0; b < n; b++)
            {
                if (supported[b]) continue;
                float dx = plan[a].Position.x - plan[b].Position.x, dz = plan[a].Position.z - plan[b].Position.z;
                float reach = ext[a].reach + ext[b].reach;
                if (dx * dx + dz * dz > reach * reach) continue;
                float aBottom = plan[a].Position.y + ext[a].bottom, aTop = plan[a].Position.y + ext[a].top;
                float bBottom = plan[b].Position.y + ext[b].bottom, bTop = plan[b].Position.y + ext[b].top;
                if (aBottom <= bTop + contactTolerance && aTop >= bBottom - contactTolerance)
                {
                    supported[b] = true;
                    queue.Enqueue(b);
                }
            }
        }
        return Enumerable.Range(0, n).Where(i => !supported[i]).ToList();
    }

    // ---- respawn while the old pieces are still being destroyed ----

    /// <summary>A zone holding n marked bridge pieces, as a spawned bridge leaves it.</summary>
    private static List<ZDOID> PlacePieces(Vector2s zone, int n)
    {
        var ids = new List<ZDOID>();
        UnityEngine.Vector3 at = ZoneSystem.GetZonePos(zone);
        for (int i = 0; i < n; i++)
        {
            ZDO zdo = ZDOMan.instance!.CreateNewZDO(at, 0);
            zdo.Set(StructurePlans.MarkerHash, 1);
            ids.Add(zdo.m_uid);
        }
        return ids;
    }

    [Fact]
    public void PiecesAwaitingDestructionDoNotCountAsPiecesAlreadyStanding()
    {
        // Destroying a ZDO does not remove it. ZDOMan.DestroyZDO appends the id
        // to m_destroySendList and the removal happens when that queue runs, and
        // ZNetScene.Destroy funnels into the same call. So during a respawn the
        // pieces just condemned are STILL in the sector lookup when the
        // replacement pass asks whether the zone already has a bridge.
        //
        // Answering "yes" there is the bug this guards: the zone is skipped, the
        // old pieces then vanish, and because the skip also recorded the zone as
        // spawned nothing ever puts a bridge back. The crossing is priced into
        // the road and there is nothing over the water.
        using var scope = new ValheimWorldScope().WithZdos();
        try
        {
            var zone = new Vector2s(3, -4);
            List<ZDOID> condemned = PlacePieces(zone, 5);

            // Before the respawn: the pieces are standing, so the zone is built.
            Assert.True(StructurePlans.ZoneHasLivePieces(zone));

            // Mid-respawn: the same ZDOs are still there, but all are condemned.
            Assert.False(StructurePlans.ZoneHasLivePieces(zone, condemned),
                "condemned pieces were mistaken for a bridge that is still standing");

            // A piece that is NOT being retired still counts -- a zone someone
            // else's build already populated must not be doubled up on.
            PlacePieces(zone, 1);
            Assert.True(StructurePlans.ZoneHasLivePieces(zone, condemned));
        }
        finally { StructurePlans.Reset(); }
    }

    [Fact]
    public void AskingWhetherAZoneIsBuiltDoesNotRecordThatItIs()
    {
        // Asking is not recording: a caller that only wants to look must not
        // write a zone off as done, since a written-off zone is skipped for the
        // rest of the session.
        using var scope = new ValheimWorldScope().WithZdos();
        try
        {
            var zone = new Vector2s(7, 7);
            PlacePieces(zone, 2);

            Assert.True(StructurePlans.ZoneHasLivePieces(zone));
            Assert.False(StructurePlans.IsSpawned(zone), "asking recorded the zone as spawned");
        }
        finally { StructurePlans.Reset(); }
    }

    // ---- the swamp shelf ----

    /// <summary>
    /// A swamp the road approaches over a long wade shelf. The shelf sits above
    /// DeepWaterHeight, so ordinary swamp travel crosses it happily, but below
    /// LandingFloor, so a bridge may not spring from it -- which is exactly the
    /// case where a bank gets walked outward to find dry ground. West to east:
    /// dry ground, ShelfLength metres of shelf, the sailable channel, dry again.
    /// </summary>
    private sealed class SwampShelfWorld : WorldGenerator
    {
        public float HalfChannel = 20f;
        public float ShelfLength = 100f;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 260f || Mathf.Abs(wy) > 120f) return 20f;   // bounded, as the other fixtures are
            if (Mathf.Abs(wx) <= HalfChannel) return 26f;                    // sailable channel
            if (wx < -HalfChannel && wx > -HalfChannel - ShelfLength) return 31.0f;  // wade shelf: wet, near-level with the far bank
            return 33f;                                                      // dry ground
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Swamp;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Abs(wx) <= HalfChannel ? 1f : 0f;
            width = weight > 0f ? HalfChannel * 2f : 0f;
        }
    }

    [Fact]
    public void ABridgeIsNeverLongerThanTheSpanTheSearchWasAllowedToAccept()
    {
        // The search measures a jump against MaxBridgeCrossingCells and prices
        // it by its length. In a swamp the banks then get walked outward over
        // the wade shelf to find dry ground -- were that done AFTER the
        // search, a jump accepted at 41 m could come back as a 140.5 m bridge on a
        // 128 m cap, at a price nobody charged for it: this fixture is such a
        // case, so the walk belongs in routing.
        //
        // Whatever the search accepts, the bridge that gets built fits the cap.
        float cap = RoadConstants.MaxBridgeCrossingCells * RoadPathfinder.CellSize;
        foreach (float shelf in new[] { 0f, 30f, 100f, 200f })
        {
            var world = new SwampShelfWorld { ShelfLength = shelf };
            using (new ValheimWorldScope().WithWorld(world))
            {
                var path = Pathfinder(world, true).FindPath(new Vector2(-200f, 0f), new Vector2(200f, 0f));
                Assert.True(path != null, $"shelf {shelf} m: no route at all, so this proves nothing");
                var crossings = RoadCrossingDetector.Detect(path!, world, RoadRules.Plain, true);
                Assert.NotEmpty(crossings);
                foreach (RoadCrossing c in crossings)
                {
                    if (c.Kind != CrossingKind.Bridge)
                        continue;
                    Assert.True(c.Width <= cap + 0.5f,
                        $"shelf {shelf} m: built a {c.Width:F1} m bridge, cap is {cap:F0} m");
                }
            }
        }
    }

    [Fact]
    public void AShelfWithNoDryGroundLeavesTheBanksWhereTheyWere()
    {
        // FirstDryAlongLine gives up and returns the bank it started from when
        // nothing within reach clears the waterline. The span must then be the
        // one the search measured, not something longer.
        var world = new SwampShelfWorld { ShelfLength = 10000f };   // never dry within reach
        var from = new Vector2(-25f, 0f);
        var to = new Vector2(25f, 0f);
        var (f2, t2) = RoadCrossingDetector.ExtendOverShelf(from, to, RoadRules.SwampShelfReach, world);
        Assert.Equal(from.x, f2.x, 3);
        Assert.True(Vector2.Distance(f2, t2) <= RoadRules.SwampShelfReach + Vector2.Distance(from, to) + 0.5f);
    }

    // ---- high banks that stand back from the water ----

    /// <summary>
    /// A gorge: a wide river core, a narrow ledge just above the water at each
    /// side, then the rim standing higher and further back. The search lands on
    /// the ledges; the high-bank placement would rather spring the deck from the
    /// rims, which are further apart.
    /// </summary>
    private sealed class HighRimGorgeWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) =>
            Mathf.Abs(wy) > 80f || Mathf.Abs(wx) > 200f ? 20f
            : Mathf.Abs(wx) <= 56f ? 26f
            : Mathf.Abs(wx) <= 68f ? 32f
            : 36f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Abs(wx) <= 56f ? 1f : 0f;
            width = 112f;
        }
    }

    [Fact]
    public void SpringingFromTheBankTopsNeverPushesABridgePastTheCap()
    {
        // The high-bank placement is a choice about where a sound crossing puts
        // its abutments, not about whether to cross. It also makes the deck
        // longer, and it ran after the search had measured and priced the jump:
        // a 128 m jump came back as a 136.05 m bridge on a 128 m cap. Reported
        // by review with this world.
        //
        // Taking the tops is optional; staying inside the cap is not. Where the
        // rims do not fit, the water's-edge banks stand -- which is the geometry
        // routing accepted, so the road still gets its bridge.
        var world = new HighRimGorgeWorld();
        using var scope = new ValheimWorldScope().WithWorld(world);
        var path = Pathfinder(world, true, RoadRules.Plain with { PathfindingMaxIterations = 100000 }).FindPath(new Vector2(-120f, 0f), new Vector2(120f, 0f));
        Assert.NotNull(path);
        var crossings = RoadCrossingDetector.Detect(path!, world, RoadRules.Plain, true);
        Assert.NotEmpty(crossings);
        float cap = RoadConstants.MaxBridgeCrossingCells * RoadPathfinder.CellSize;
        foreach (RoadCrossing c in crossings)
            Assert.True(c.Width <= cap + 0.5f, $"built a {c.Width:F2} m bridge, cap is {cap:F0} m");
        // and the crossing is still there: the guard trims the placement,
        // it does not withdraw the bridge.
        Assert.Contains(crossings, c => c.Kind == CrossingKind.Bridge);
    }

}
