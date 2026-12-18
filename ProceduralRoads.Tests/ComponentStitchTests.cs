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
/// Pins component stitching: shared RoadTopology Union-Find (including location-yard ArrivalReach),
/// multi-start budgeted RoadPathfinder.FindPathToNetwork, junction-to-junction GenerateRoad (fromNetwork: true),
/// and RoadNetworkGenerator.StitchComponents in RouteIsland.
/// </summary>
public class ComponentStitchTests
{
    private sealed class SaddleCliffWorld : WorldGenerator
    {
        private readonly Func<float, float, float> m_height;
        public SaddleCliffWorld(Func<float, float, float> height) => m_height = height;
        public override float GetHeight(float x, float z) => m_height(x, z);
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
    }

    private static void WithWorld(Func<float, float, float> height, Action<WorldGenerator, RoadPathfinder, RoadRules> run, RoadRules? customRules = null)
    {
        using var scope = new ValheimWorldScope();
        var world = new SaddleCliffWorld(height);
        scope.WithWorld(world);
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        RoadLocationProtection.Reset();
        RoadRules rules = customRules ?? RoadRules.Plain;
        var finder = new RoadPathfinder(world, rules)
        {
            Stairs = false, Bridges = false, Fords = false, Viaducts = false,
            Meander = 0f, TerrainVarianceThreshold = 1000f,
        };
        var field = typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!;
        field.SetValue(null, finder);
        try { run(world, finder, rules); }
        finally
        {
            field.SetValue(null, null);
            RoadLocationProtection.Reset();
            PlacedLocations.Reset();
            RoadNetworkGenerator.Reset();
        }
    }

    private static RoadTopology.ComponentMap CurrentComponents(IEnumerable<RoadTopology.SourceLocation>? locations = null)
    {
        var points = RoadSpatialGrid.SnapshotVisibleRoadPoints();
        var links = new List<RoadTopology.SourceLink>();
        foreach (RoadCrossing c in RoadNetworkGenerator.CrossingsSnapshot())
            if (!c.Invalid) links.Add((c.FromBank, c.ToBank));
        foreach (StairRun run in StairStructures.Runs)
            links.Add(RoadNetworkGenerator.TopologyLink(run));
        return RoadTopology.BuildComponents(RoadRide.Reach, points, links, locations ?? Array.Empty<RoadTopology.SourceLocation>());
    }

    [Fact]
    public void TwoDisconnectedComponentsSeparatedByCliffWithMidRoadPassAreStitched()
    {
        // Flat 40 m plain split by an impassable 90 m cliff wall along z in [-8, 8], except for a flat 24 m saddle at x in [-12, 12].
        float Height(float x, float z) => Mathf.Abs(z) <= 8f && Mathf.Abs(x) > 12f ? 90f : 40f;

        WithWorld(Height, (world, finder, rules) =>
        {
            var hints = new List<Vector2>();
            // Build two disconnected horizontal roads on opposite sides of the cliff wall.
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-120f, -40f), 0f, new Vector2(120f, -40f), 0f, RoadConstants.RoadWidth, "south", hints, rules));
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-120f, 40f), 0f, new Vector2(120f, 40f), 0f, RoadConstants.RoadWidth, "north", hints, rules));

            Assert.Equal(2, CurrentComponents().Components);

            var locations = new List<(string name, Vector3 position, float radius)>
            {
                ("SouthW", new Vector3(-120f, 40f, -40f), 6f),
                ("SouthE", new Vector3(120f, 40f, -40f), 6f),
                ("NorthW", new Vector3(-120f, 40f, 40f), 6f),
                ("NorthE", new Vector3(120f, 40f, 40f), 6f),
            };

            int stitched = RoadNetworkGenerator.StitchComponents(finder, world, null, 0f, locations, hints, islandId: 1, rules);

            Assert.Equal(1, stitched);
            Assert.Equal(1, CurrentComponents().Components);

            // RoadTopology.Build agrees 1:1: both south and north roads are now one connected network.
            RoadTopology topology = RoadTopology.Build(1, RoadRide.Reach, RoadSpatialGrid.SnapshotVisibleRoadPoints(),
                Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>());
            Assert.Equal(1, topology.Components);
            Assert.True(topology.TryFindRoad(new Vector3(-100f, 0f, -40f), 10f, out string southRoute, out _, out _, out _));
            Assert.True(topology.TryFindRoad(new Vector3(100f, 0f, 40f), 10f, out string northRoute, out _, out _, out _));
            Assert.True(topology.Connected(southRoute, northRoute));
        });
    }

    [Fact]
    public void SharedLocationYardComponentsAreNotRedundantlyStitched()
    {
        WithWorld((_, _) => 40f, (world, finder, rules) =>
        {
            var hints = new List<Vector2>();
            // Two roads arriving on opposite sides of a location at (0, 0) with exterior radius 15 m.
            // ArrivalReach((0, 0), 15) = 15 + Clearance(4) + 4 = 24 m; endpoints at x = -20 and x = +20 are both inside ArrivalReach,
            // while 40 m apart from each other on the raw road grid.
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-90f, 0f), 0f, new Vector2(-20f, 0f), 0f, RoadConstants.RoadWidth, "west", hints, rules));
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(20f, 0f), 0f, new Vector2(90f, 0f), 0f, RoadConstants.RoadWidth, "east", hints, rules));

            // Without the location yard, the two roads look like 2 disconnected raster components.
            Assert.Equal(2, CurrentComponents().Components);

            var locations = new List<(string name, Vector3 position, float radius)>
            {
                ("SharedYard", new Vector3(0f, 40f, 0f), 15f),
            };
            var origin = new Vector2(0f, 0f);
            // The stitch's own yard (RoadNetworkGenerator.Yard): both roads arrive at the location's level, so they join there.
            var sourceLoc = new[] { RoadNetworkGenerator.Yard(origin, 15f) };
            Assert.Equal(1, CurrentComponents(sourceLoc).Components);

            int pointsBefore = RoadSpatialGrid.SnapshotVisibleRoadPoints().Count;
            int stitched = RoadNetworkGenerator.StitchComponents(finder, world, null, 0f, locations, hints, islandId: 1, rules);

            Assert.Equal(0, stitched);
            Assert.Equal(0, RoadNetworkGenerator.ComponentStitchAttempts);
            Assert.Equal(pointsBefore, RoadSpatialGrid.SnapshotVisibleRoadPoints().Count);
        });
    }

    [Fact]
    public void ARoadAtTheRingOffTheLocationsLevelIsStitchedNotYardJoined()
    {
        // The west road runs on a shelf 12 m over the location's ground and stops at its ring, as a road can stop 12.7 m over a
        // Mistlands guard tower's landing; the east road arrives level. The yard joins only the level one,
        // so the stitch is asked for the pair.
        float Height(float x, float z) => x < -19f ? 52f : 40f;

        WithWorld(Height, (world, finder, rules) =>
        {
            var hints = new List<Vector2>();
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-90f, 0f), 0f, new Vector2(-23f, 0f), 0f, RoadConstants.RoadWidth, "west", hints, rules));
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(20f, 0f), 0f, new Vector2(90f, 0f), 0f, RoadConstants.RoadWidth, "east", hints, rules));

            var origin = new Vector2(0f, 0f);
            Assert.Equal(2, CurrentComponents(new[] { RoadNetworkGenerator.Yard(origin, 15f) }).Components);

            var locations = new List<(string name, Vector3 position, float radius)> { ("Tower", new Vector3(0f, 40f, 0f), 15f) };
            RoadNetworkGenerator.StitchComponents(finder, world, null, 0f, locations, hints, islandId: 1, rules);
            Assert.Equal(1, RoadNetworkGenerator.ComponentStitchAttempts);
        });
    }

    [Fact]
    public void ImpassableCliffGapFailsFastWithinBudgetWithoutRegressingExistingRoads()
    {
        // Complete impassable 120 m cliff wall along z in [-12, 12] with no saddle anywhere.
        float Height(float x, float z) => Mathf.Abs(z) <= 12f ? 120f : 40f;

        RoadRules tight = RoadRules.Plain with { PathfindingMaxIterations = 1200 };

        WithWorld(Height, (world, finder, rules) =>
        {
            var hints = new List<Vector2>();
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, -40f), 0f, new Vector2(80f, -40f), 0f, RoadConstants.RoadWidth, "south", hints, rules));
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 40f), 0f, new Vector2(80f, 40f), 0f, RoadConstants.RoadWidth, "north", hints, rules));

            int pointsBefore = RoadSpatialGrid.SnapshotVisibleRoadPoints().Count;
            Assert.Equal(2, CurrentComponents().Components);

            int stitched = RoadNetworkGenerator.StitchComponents(finder, world, null, 0f,
                Array.Empty<(string, Vector3, float)>(), hints, islandId: 1, rules);

            Assert.Equal(0, stitched);
            Assert.Equal(2, CurrentComponents().Components);
            Assert.Equal(pointsBefore, RoadSpatialGrid.SnapshotVisibleRoadPoints().Count);
        }, tight);
    }

    [Fact]
    public void MultiStartFindPathToNetworkPicksPassableStartOverBlockedClosestStart()
    {
        // Start 0 at (0, -32) is closest to target road at z = +32, but boxed in by an impassable 120 m cliff ring.
        // Start 1 at (64, -32) is farther but has an open flat path to z = +32.
        float Height(float x, float z)
        {
            float d0 = Vector2.Distance(new Vector2(x, z), new Vector2(0f, -32f));
            return d0 >= 6f && d0 <= 18f ? 120f : 40f;
        }

        WithWorld(Height, (_, finder, rules) =>
        {
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-40f, 32f), 0f, new Vector2(100f, 32f), 0f, RoadConstants.RoadWidth, "target", null, rules));

            var starts = new (Vector2 at, float cost)[]
            {
                (new Vector2(0f, -32f), 0f),
                (new Vector2(64f, -32f), 0f),
            };
            var hints = new List<Vector2> { new(0f, 32f), new(64f, 32f) };

            List<Vector2>? path = finder.FindPathToNetwork(starts, RoadPathfinder.CellSize, () => false, hints, iterationLimit: 2000);

            Assert.NotNull(path);
            Assert.True(path!.Count >= 2);
            Assert.Equal(1, finder.LastStartIndex);
            Assert.True(Vector2.Distance(path[0], starts[1].at) < 1f);
            Assert.True(Mathf.Abs(path[path.Count - 1].y - 32f) <= RoadPathfinder.CellSize);
        });
    }

    [Fact]
    public void GenerateRoadFromNetworkConnectsTwoRoadsCleanlyAndPassesTheNetworkRejectsMiddleCrossing()
    {
        WithWorld((_, _) => 40f, (_, _, rules) =>
        {
            var hints = new List<Vector2>();
            // Three parallel horizontal roads at z = -60, z = 0, z = +60.
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, -60f), 0f, new Vector2(80f, -60f), 0f, RoadConstants.RoadWidth, "south", hints, rules));
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(80f, 0f), 0f, RoadConstants.RoadWidth, "mid", hints, rules));
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 60f), 0f, new Vector2(80f, 60f), 0f, RoadConstants.RoadWidth, "north", hints, rules));
            Assert.Equal(3, CurrentComponents().Components);

            // Clean junction-to-junction road from south (0, -60) to mid (0, 0) with fromNetwork: true succeeds.
            bool builtClean = RoadNetworkGenerator.GenerateRoad(new Vector2(0f, -60f), 0f, new Vector2(0f, 0f), 0f,
                RoadConstants.RoadWidth, "stitch south->mid", hints, rules, joinedThrough: new Vector2(0f, -4f), fromNetwork: true, iterationLimit: 4000);
            Assert.True(builtClean, $"Expected clean junction-to-junction stitch to succeed, refused: {RoadSpatialGrid.LastRefusal}");
            Assert.Equal(2, CurrentComponents().Components);

            // Attempting to jump straight from south (40, -60) across mid (z=0) to north (40, 60) with t_joiningAt set is refused.
            var joiningAtField = typeof(RoadNetworkGenerator).GetField("t_joiningAt", BindingFlags.NonPublic | BindingFlags.Static)!;
            joiningAtField.SetValue(null, new Vector2(40f, 60f));
            bool builtAcross;
            try
            {
                builtAcross = RoadNetworkGenerator.GenerateRoad(new Vector2(40f, -60f), 0f, new Vector2(40f, 60f), 0f,
                    RoadConstants.RoadWidth, "bad stitch", hints, rules, joinedThrough: new Vector2(40f, 56f), fromNetwork: true, iterationLimit: 4000);
            }
            finally { joiningAtField.SetValue(null, null); }
            Assert.False(builtAcross);
        });
    }

    [Fact]
    public void DeterministicStitchSelectionMatchesAcrossRepeatedRuns()
    {
        float Height(float x, float z) => Mathf.Abs(z) <= 8f && Mathf.Abs(x) > 12f ? 90f : 40f;

        long HashRun()
        {
            long hash = 0;
            WithWorld(Height, (world, finder, rules) =>
            {
                var hints = new List<Vector2>();
                Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-120f, -40f), 0f, new Vector2(120f, -40f), 0f, RoadConstants.RoadWidth, "south", hints, rules));
                Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-120f, 40f), 0f, new Vector2(120f, 40f), 0f, RoadConstants.RoadWidth, "north", hints, rules));
                Assert.Equal(1, RoadNetworkGenerator.StitchComponents(finder, world, null, 0f, Array.Empty<(string, Vector3, float)>(), hints, islandId: 1, rules));
                RoadTopology topology = RoadTopology.Build(1, RoadRide.Reach, RoadSpatialGrid.SnapshotVisibleRoadPoints(),
                    Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>());
                Assert.Equal(1, topology.Components);
                hash = topology.Hash;
            });
            return hash;
        }

        Assert.Equal(HashRun(), HashRun());
    }

    [Fact]
    public void EndToEndRouteIslandStitchesTwoDisconnectedSubNetworks()
    {
        // Four destinations on opposite sides of a cliff wall with only a mid-road saddle at x in [-12, 12],
        // plus cul-de-sac cliff spurs below NorthW and NorthE (z in (10, 48] at x = +/-450) that trap greedy
        // endpoint-to-network joins under the 350-iter budget while leaving both z = -60 and z = +60 wide open
        // (1000 m straight = ~250 iters). Connect splits into two components (SouthW-SouthE and NorthW-NorthE);
        // RouteIsland's StitchComponents seeds the mid-road frontier near x = 0 and stitches through the 120 m saddle.
        float Height(float x, float z)
        {
            if (Mathf.Abs(z) <= 10f && Mathf.Abs(x) > 12f) return 140f;
            if (z > 10f && z <= 48f && (Mathf.Abs(x + 450f) <= 10f || Mathf.Abs(x - 450f) <= 10f)) return 140f;
            return 40f;
        }

        RoadRules rules = RoadRules.Plain with { PathfindingMaxIterations = 350 };
        WithWorld(Height, (_, _, r) =>
        {
            var locations = new List<(string name, Vector3 position, float radius)>
            {
                ("SouthW", new Vector3(-500f, 40f, -60f), 6f),
                ("SouthE", new Vector3(500f, 40f, -60f), 6f),
                ("NorthW", new Vector3(-500f, 40f, 60f), 6f),
                ("NorthE", new Vector3(500f, 40f, 60f), 6f),
            };

            RoadNetworkGenerator.GenerateRoutedRoads(null, 0f, locations, r, replace: null, islandId: 24);

            Assert.True(RoadNetworkGenerator.ComponentsStitched >= 1,
                $"Expected RouteIsland to stitch the two split components, got ComponentsStitched={RoadNetworkGenerator.ComponentsStitched}, Components={CurrentComponents().Components}");
            Assert.Equal(1, CurrentComponents().Components);

            RoadTopology topology = RoadTopology.Build(1, RoadRide.Reach, RoadSpatialGrid.SnapshotVisibleRoadPoints(),
                Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>());
            Assert.Equal(1, topology.Components);
            Assert.True(topology.TryFindRoad(new Vector3(-420f, 0f, -60f), 15f, out string southRoute, out _, out _, out _));
            Assert.True(topology.TryFindRoad(new Vector3(420f, 0f, 60f), 15f, out string northRoute, out _, out _, out _));
            Assert.True(topology.Connected(southRoute, northRoute));
        }, rules);
    }

    /// <summary>A road laid as generation stores one: its points stored, told to the owners' record and to
    /// <see cref="RoadNetworkGenerator.PieceCommitted"/>, and recorded as laid. Returns its number in the laid record.</summary>
    internal static int Lay(List<RoadTopology.SourcePoint> road, string label)
    {
        var points = road.ConvertAll(p => p.Position);
        float length = 0f;
        for (int i = 1; i < points.Count; i++) length += Vector2.Distance(points[i - 1], points[i]);
        var plan = new RoadSpatialGrid.PlannedPath(points, road.ConvertAll(p => p.Height), points.ConvertAll(_ => default(RoadPointDebugInfo)),
            RoadConstants.RoadWidth, length, false);
        var pieces = new List<RoadSpatialGrid.PlannedPath> { plan };
        float committed = RoadSpatialGrid.CommitRoad(pieces, ownChecked: true, committed: piece =>
        {
            RoadOwners.Record(label, "road", piece.Points);
            RoadNetworkGenerator.PieceCommitted?.Invoke(piece, label);
        });
        return RoadSpatialGrid.RecordLaid(pieces, label, committed: committed);
    }

    /// <summary>The [BEND] lines generation logs while <paramref name="run"/> runs.</summary>
    internal static List<string> BendLines(Action run)
    {
        var lines = new List<string>();
        BepInEx.Logging.ManualLogSource.Captured = lines;
        try { run(); }
        finally { BepInEx.Logging.ManualLogSource.Captured = null; }
        return lines.FindAll(l => l.Contains("[BEND]"));
    }

    private const string RoadA = "Mistlands_DvergrTownEntrance1 -> Mistlands_GuardTower1_new";

    [Fact]
    public void ARoadEndKeptOffALocationsLevelIsTrimmedBackToTheStitchJunction()
    {
        // As at a Mistlands guard tower on the test world: road A stops at the tower's ring 12.7 m over its landing; road L lands
        // on it at its level. Once the stitch links A to road B (here the link built by hand,
        // J), A's stretch from the junction to the tower's ring is a second way in, and goes.
        // What committing a piece recorded, as a reader of PieceCommitted keeps it (the offline maps' built-grade record): each
        // piece's points by its road, less what PieceTrimmed says went.
        var record = new List<(string label, List<Vector2> points)>();
        var trims = new List<(string? label, HashSet<Vector2> gone)>();
        bool owners = RoadOwners.Enabled;
        RoadOwners.Enabled = true;
        RoadNetworkGenerator.PieceCommitted = (plan, label) => record.Add((label!, new List<Vector2>(plan.Points)));
        RoadNetworkGenerator.PieceTrimmed = (label, gone) =>
        {
            trims.Add((label, new HashSet<Vector2>(gone)));
            foreach (var (l, points) in record) if (l == label) points.RemoveAll(gone.Contains);
        };
        try
        {
        WithWorld((_, _) => 40f, (world, finder, rules) =>
        {
            Dictionary<string, List<RoadTopology.SourcePoint>> roads = RoadTopologyTests.Island51Roads();
            Lay(roads["A"], RoadA);
            Lay(roads["B"], "Mistlands_Lighthouse1_new -> Mistlands_GuardTower1_new");
            Lay(roads["L"], "Mistlands_GuardTower1_new -> road");
            var yards = new[] { RoadTopologyTests.TowerYard() };
            // The stitch's map, before its link: A is its own network; B and road 112 were one in the run (not in the fixture).
            RoadTopology.ComponentMap map = RoadTopology.BuildComponents(RoadRide.Reach, RoadSpatialGrid.SnapshotVisibleRoadPoints(),
                Array.Empty<RoadTopology.SourceLink>(), yards);
            int a = map.ComponentOf(roads["A"][100].Position, 1f), b = map.ComponentOf(roads["B"][200].Position, 1f);
            int l = map.ComponentOf(roads["L"][0].Position, 1f);
            Assert.NotEqual(a, l);
            Lay(roads["J"], "stitch");
            int RootOf(int c) => c == a || c == b || c == l ? l : c;

            Vector2 ring = roads["A"][roads["A"].Count - 1].Position, start = roads["A"][0].Position;
            Vector2 junction = roads["J"][roads["J"].Count - 1].Position;
            Assert.True(RoadSpatialGrid.TryGetRoadWithin(ring, 0.5f, out _));
            float lengthBefore = RoadSpatialGrid.ReadLaidRoads().Find(r => r.Label == RoadA).Length;
            // The finished ground (the terrain writer's, over every stored point) along A, before.
            Func<Vector2, float> builtBefore = StructureGround.At(world, rules);
            Dictionary<Vector2, float> groundBefore = roads["A"].ToDictionary(p => p.Position, p => builtBefore(p.Position));

            Assert.Equal(1, RoadNetworkGenerator.TrimSecondWaysIn(map, yards, RootOf, new HashSet<(int, bool)>(), 51, rules));

            // The trim leaves nothing of the stretch behind, and says so once, for A: no stored record of any kind (road, cut,
            // fill or mound) at its points, no terrain work there (the finished ground is the natural ground away from what is
            // kept), no owner's record and nothing a reader of PieceCommitted kept. The kept part of A keeps all of its own.
            var (trimmedLabel, gone) = Assert.Single(trims);
            Assert.Equal(RoadA, trimmedLabel);
            Assert.True(gone.Count > 100, $"{gone.Count} point(s) trimmed");
            RoadSpatialGrid.LaidRoadRead laidKept = RoadSpatialGrid.ReadLaidRoads().Find(r => r.Label == RoadA);
            var keptA = new HashSet<Vector2>(laidKept.Pieces.SelectMany(p => p).Select(q => new Vector2(q.x, q.z)));
            Assert.Equal(roads["A"].Count, keptA.Count + gone.Count);
            Assert.DoesNotContain(keptA, gone.Contains);
            var zones = new HashSet<Vector2s>(roads["A"].Select(p => ZoneSystem.GetZone(new Vector3(p.Position.x, 0f, p.Position.y))));
            List<RoadSpatialGrid.RoadPoint> stored = zones.SelectMany(RoadSpatialGrid.GetRoadPointsInZone).ToList();
            Assert.DoesNotContain(stored, rp => gone.Contains(rp.p));
            Assert.All(keptA, q => Assert.Contains(stored, rp => rp.p == q && !rp.cutOnly));
            Func<Vector2, float> builtAfter = StructureGround.At(world, rules);
            var keptPoints = stored.ConvertAll(rp => rp.p);
            int natural = 0, worked = 0;
            foreach (RoadTopology.SourcePoint p in roads["A"])
            {
                bool away = !keptPoints.Exists(q => Vector2.Distance(q, p.Position) < 20f);
                if (gone.Contains(p.Position) && away)
                {
                    Assert.True(Mathf.Abs(groundBefore[p.Position] - 40f) > 0.5f, $"({p.Position.x:F1}, {p.Position.y:F1}) was not worked");
                    Assert.Equal(40f, builtAfter(p.Position), 3);
                    natural++;
                }
                else if (keptA.Contains(p.Position) && Mathf.Abs(groundBefore[p.Position] - 40f) > 0.5f
                    && !gone.Any(q => Vector2.Distance(q, p.Position) < 20f))
                {
                    Assert.Equal(groundBefore[p.Position], builtAfter(p.Position), 3);
                    worked++;
                }
            }
            Assert.True(natural > 50 && worked > 50, $"{natural} trimmed point(s) back on natural ground, {worked} kept point(s) still worked");
            Assert.DoesNotContain(record.Where(r => r.label == RoadA).SelectMany(r => r.points), gone.Contains);
            Assert.Equal(keptA, new HashSet<Vector2>(record.Where(r => r.label == RoadA).SelectMany(r => r.points)));
            Assert.DoesNotContain(RoadOwners.Near(ring.x, ring.y, 1f), line => line.StartsWith(RoadA));
            Assert.Contains(RoadOwners.Near(start.x, start.y, 1f), line => line.StartsWith(RoadA));

            // The road keeps its start and now ends at the junction, where the link joins it: A's point nearest the link (the link's
            // end on A, 0.8 m off A's point there), not where the link first comes within a road's reach of A (that
            // would keep a stub of four metres past the join). Nothing of A past the join is kept, stored points and laid record alike.
            int join = Enumerable.Range(0, roads["A"].Count)
                .OrderBy(k => roads["J"].Min(p => Vector2.Distance(p.Position, roads["A"][k].Position))).First();
            Assert.True(Vector2.Distance(roads["A"][join].Position, junction) < 1f, $"A's point nearest the link is {join}");
            Assert.True(RoadSpatialGrid.TryGetRoadWithin(start, 0.5f, out _));
            RoadSpatialGrid.LaidRoadRead laidA = RoadSpatialGrid.ReadLaidRoads().Find(r => r.Label == RoadA);
            Vector3 newEnd = laidA.Pieces[laidA.Pieces.Count - 1][laidA.Pieces[laidA.Pieces.Count - 1].Length - 1];
            Assert.True(new Vector2(newEnd.x, newEnd.z) == roads["A"][join].Position,
                $"ends at ({newEnd.x:F2}, {newEnd.z:F2}), the join is at ({roads["A"][join].Position.x:F2}, {roads["A"][join].Position.y:F2})");
            Assert.Equal(join + 1, keptA.Count);
            for (int k = join + 1; k < roads["A"].Count; k++)
            {
                Vector2 p = roads["A"][k].Position;
                Assert.True(gone.Contains(p), $"A's point {k} ({p.x:F1}, {p.y:F1}) past the join kept");
                Assert.False(RoadSpatialGrid.TryGetRoadWithin(p, 0.5f, out _), $"A's point {k} ({p.x:F1}, {p.y:F1}) past the join still stored");
            }
            Assert.All(laidA.Pieces.SelectMany(p => p), q => Assert.False(float.IsNaN(q.y)));
            Assert.True(laidA.Length < lengthBefore - 100f, $"{laidA.Length:F0} m of {lengthBefore:F0} m");
            // Road 112, the way in on the tower's level, is untouched; a second pass trims nothing more.
            Assert.All(roads["L"], p => Assert.True(RoadSpatialGrid.TryGetRoadWithin(p.Position, 0.5f, out _)));
            Assert.Equal(0, RoadNetworkGenerator.TrimSecondWaysIn(map, yards, RootOf, new HashSet<(int, bool)>(), 51, rules));
            Assert.Single(trims);
        });
        }
        finally
        {
            RoadNetworkGenerator.PieceCommitted = null;
            RoadNetworkGenerator.PieceTrimmed = null;
            RoadOwners.Enabled = owners;
        }
    }

    [Fact]
    public void ATrimmedJoinEndToEndIsLaidAsOneBendOnTheFillsArc()
    {
        // The same guard tower: the link (J) is laid with its junction fill where it ends
        // on road A, a corner rounded each way along A. Once A's stretch past the join is trimmed away, the corner rounded onto that
        // stretch is a spur of paved road outside the bend A now makes into J: it goes with the stretch. A and J then meet end to
        // end, one road turning there (a single road, not two roads running into each other). Ground at the junction's height,
        // so the fill is laid (it moves no more than RoadJunctionFillet.MostEarth of ground); A climbs to the join and J on from
        // it, so the road's own bend between their legs, its heights read from one kept point to the other, would stand more
        // than that off the ground: the join is laid on the fill's arc instead. The inside corner's arc, tangent to both
        // centrelines, is kept as the bend's line; the rest of the fill and both roads' points between the arc's ends and the
        // join go, so nothing is laid outside the arc (no corner where the two roads' ends met).
        WithWorld((_, _) => 71.3f, (world, _, rules) =>
        {
            Dictionary<string, List<RoadTopology.SourcePoint>> roads = RoadTopologyTests.Island51Roads();
            Lay(roads["A"], RoadA);
            Lay(roads["B"], "Mistlands_Lighthouse1_new -> Mistlands_GuardTower1_new");
            Lay(roads["L"], "Mistlands_GuardTower1_new -> road");
            var yards = new[] { RoadTopologyTests.TowerYard() };
            RoadTopology.ComponentMap map = RoadTopology.BuildComponents(RoadRide.Reach, RoadSpatialGrid.SnapshotVisibleRoadPoints(),
                Array.Empty<RoadTopology.SourceLink>(), yards);
            int a = map.ComponentOf(roads["A"][100].Position, 1f), b = map.ComponentOf(roads["B"][200].Position, 1f);
            int l = map.ComponentOf(roads["L"][0].Position, 1f);
            int RootOf(int c) => c == a || c == b || c == l ? l : c;

            // The link's fill, read on the network before the link is stored, as its commit reads it, then stored with it.
            List<RoadTopology.SourcePoint> j = roads["J"];
            var jPoints = j.ConvertAll(p => p.Position);
            float jLength = 0f;
            for (int i = 1; i < jPoints.Count; i++) jLength += Vector2.Distance(jPoints[i - 1], jPoints[i]);
            var jPlan = new RoadSpatialGrid.PlannedPath(jPoints, j.ConvertAll(p => p.Height), jPoints.ConvertAll(_ => default(RoadPointDebugInfo)),
                RoadConstants.RoadWidth, jLength, false);
            List<RoadSpatialGrid.PlannedPath> fills = RoadJunctionFillet.For(new[] { jPlan }, world, rules);
            Lay(j, "stitch");
            RoadJunctionFillet.Commit(fills, "stitch");
            RoadSpatialGrid.PlannedPath atA = Assert.Single(fills, f => f.Fillet!.End == jPoints[jPoints.Count - 1]);
            Assert.Equal(2, atA.Fillet!.Corners.Count);
            Vector2 ring = roads["A"][roads["A"].Count - 1].Position, junction = atA.Fillet.Junction;
            RoadJunctionFillet.Corner outside = atA.Fillet.Corners.OrderBy(c => Vector2.Distance(c.OnOther, ring)).First();
            RoadJunctionFillet.Corner inside = atA.Fillet.Corners.First(c => c != outside);
            Assert.True(outside.Count > 0 && inside.Arc >= 2, $"{outside.Count} outside, {inside.Arc} of {inside.Count} inside on its arc");
            List<Vector2> arc = atA.Points.GetRange(inside.From, inside.Arc);
            List<Vector2> lanes = atA.Points.GetRange(inside.From + inside.Arc, inside.Count - inside.Arc);
            List<RoadSpatialGrid.RoadPoint> Stored() => atA.Points.Concat(roads["A"].Select(p => p.Position)).Concat(jPoints)
                .Select(q => ZoneSystem.GetZone(new Vector3(q.x, 0f, q.y))).Distinct().SelectMany(RoadSpatialGrid.GetRoadPointsInZone).ToList();
            List<RoadSpatialGrid.RoadPoint> before = Stored();
            Assert.All(atA.Points, q => Assert.Contains(before, rp => rp.p == q));

            List<string> said = BendLines(() => Assert.Equal(1, RoadNetworkGenerator.TrimSecondWaysIn(map, yards, RootOf, new HashSet<(int, bool)>(), 51, rules)));
            string line = Assert.Single(said);
            Assert.Contains("on the junction fill's arc", line);
            Assert.Contains("its own bend: in a Location, in water or past the earthwork", line);

            // The outside corner, rounded onto the stretch past the join, is gone; of the inside corner, its arc alone is stored.
            List<RoadSpatialGrid.RoadPoint> after = Stored();
            Assert.All(atA.Points.GetRange(outside.From, outside.Count), q => Assert.DoesNotContain(after, rp => rp.p == q));
            Assert.All(lanes, q => Assert.DoesNotContain(after, rp => rp.p == q));
            Assert.All(arc, q => Assert.Contains(after, rp => rp.p == q && !rp.cutOnly));
            // A and J each end where the arc leaves its line, and the laid record reads A running on round the arc (one road, not
            // two dead ends): A's laid piece ends with the arc's points from A's line to J's, its point before them within a
            // point's spacing of the arc's last point; J's end at the join within a point's spacing of the arc's first.
            RoadSpatialGrid.LaidRoadRead laidA = RoadSpatialGrid.ReadLaidRoads().Find(r => r.Label == RoadA);
            List<Vector2> lineA = laidA.Pieces[laidA.Pieces.Count - 1].Select(q => new Vector2(q.x, q.z)).ToList();
            Assert.Equal(Enumerable.Reverse(arc), lineA.Skip(lineA.Count - arc.Count));
            Vector2 beforeArc = lineA[lineA.Count - arc.Count - 1];
            Assert.True(Vector2.Distance(beforeArc, arc[arc.Count - 1]) < 1.5f, $"A runs to ({beforeArc.x:F2}, {beforeArc.y:F2}) before the arc at ({arc[arc.Count - 1].x:F2}, {arc[arc.Count - 1].y:F2})");
            RoadSpatialGrid.LaidRoadRead laidJ = RoadSpatialGrid.ReadLaidRoads().Find(r => r.Label == "stitch");
            Vector3[] jPiece = jPoints[0] != junction ? laidJ.Pieces[laidJ.Pieces.Count - 1] : laidJ.Pieces[0];
            Vector3 jEnd = jPoints[0] != junction ? jPiece[jPiece.Length - 1] : jPiece[0];
            Vector2 endJ = new(jEnd.x, jEnd.z);
            Assert.True(Vector2.Distance(endJ, arc[0]) < 1.5f, $"J ends at ({endJ.x:F2}, {endJ.y:F2}), the arc at ({arc[0].x:F2}, {arc[0].y:F2})");
            // Nothing laid outside the bend: within the arc's reach of the join, every stored point lies on the arc's side of it
            // (no further from the arc's centre than the arc), the outer edge of the turn the arc's, not the two ends' corner.
            Vector2 mid = arc[arc.Count / 2], chord = (arc[arc.Count - 1] + arc[0]) * 0.5f;
            float half = Vector2.Distance(arc[0], arc[arc.Count - 1]) * 0.5f, sag = Vector2.Distance(mid, chord);
            float radius = (half * half + sag * sag) / (2f * sag);
            Vector2 centre = mid + (chord - mid).normalized * radius;
            float tangent = Vector2.Distance(arc[0], junction);
            List<RoadSpatialGrid.RoadPoint> nearJoin = after.FindAll(rp => Vector2.Distance(rp.p, junction) < tangent - 0.5f);
            Assert.NotEmpty(nearJoin);
            Assert.All(nearJoin, rp => Assert.True(Vector2.Distance(rp.p, centre) <= radius + 0.05f,
                $"({rp.p.x:F2}, {rp.p.y:F2}) laid {Vector2.Distance(rp.p, centre) - radius:F2} m outside the bend"));
            // A second trim pass lets go of nothing more.
            Assert.Equal(0, RoadNetworkGenerator.TrimSecondWaysIn(map, yards, RootOf, new HashSet<(int, bool)>(), 51, rules));
            Assert.Equal(after.Count, Stored().Count);
        }, RoadRules.Plain with { BendRadius = RoadRules.Default.BendRadius });
    }

    /// <summary>A bend site laid out square: road A along x from 0 to 60 at 40 m, ending in a location's yard (centre (45, 0),
    /// reach 20, level 30) 10 m off its level; road L reaching the yard at its level; road B along z = 30; the link J from A's
    /// point 30 (on it, as the stitch departs from a stored point) north to B's point 30, laid with its junction fills. J's start,
    /// at the join, lies in the yard's reach too. With <paramref name="thirdAt"/>, road X comes up from the south and ends on A's
    /// point there, beside the stretch of A a bend would take. Returns J's points, its fill at A, how many ends the trim took, the
    /// ends marked trimmed and the [BEND] lines logged.</summary>
    private static (List<Vector2> j, RoadSpatialGrid.PlannedPath atA, int count, HashSet<(int, bool)> trimmed, List<string> said) TrimTheSquareSite(
        WorldGenerator world, RoadRules rules, float? thirdAt)
    {
        List<RoadTopology.SourcePoint> Line(Vector2 from, Vector2 to, float height)
        {
            int n = Mathf.RoundToInt(Vector2.Distance(from, to));
            var line = new List<RoadTopology.SourcePoint>();
            for (int i = 0; i <= n; i++)
                line.Add(new RoadTopology.SourcePoint(Vector2.Lerp(from, to, i / (float)n), height, RoadConstants.RoadWidth, walked: true));
            return line;
        }
        Lay(Line(new Vector2(0f, 0f), new Vector2(60f, 0f), 40f), "A");
        Lay(Line(new Vector2(45f, -40f), new Vector2(45f, -12f), 30f), "L");
        Lay(Line(new Vector2(0f, 30f), new Vector2(60f, 30f), 40f), "B");
        if (thirdAt is float x) Lay(Line(new Vector2(x, -20f), new Vector2(x, 0f), 40f), "X");
        var yard = new RoadTopology.SourceLocation(new Vector2(45f, 0f), 20f, offered: false, level: _ => 30f);
        RoadTopology.ComponentMap map = RoadTopology.BuildComponents(RoadRide.Reach, RoadSpatialGrid.SnapshotVisibleRoadPoints(),
            Array.Empty<RoadTopology.SourceLink>(), new[] { yard });
        int a = map.ComponentOf(new Vector2(10f, 0f), 1f), b = map.ComponentOf(new Vector2(10f, 30f), 1f);
        int l = map.ComponentOf(new Vector2(45f, -30f), 1f);
        Assert.NotEqual(a, l);
        List<RoadTopology.SourcePoint> j = Line(new Vector2(30f, 0f), new Vector2(30f, 30f), 40f);
        var jPoints = j.ConvertAll(p => p.Position);
        var jPlan = new RoadSpatialGrid.PlannedPath(jPoints, j.ConvertAll(p => p.Height), jPoints.ConvertAll(_ => default(RoadPointDebugInfo)),
            RoadConstants.RoadWidth, 30f, false);
        List<RoadSpatialGrid.PlannedPath> fills = RoadJunctionFillet.For(new[] { jPlan }, world, rules);
        Lay(j, "J");
        RoadJunctionFillet.Commit(fills, "J");
        RoadSpatialGrid.PlannedPath atA = Assert.Single(fills, f => f.Fillet!.End == jPoints[0]);
        var trimmed = new HashSet<(int, bool)>();
        int count = 0;
        List<string> said = BendLines(() =>
            count = RoadNetworkGenerator.TrimSecondWaysIn(map, new[] { yard }, c => c == a || c == b || c == l ? l : c, trimmed, 51, rules));
        return (jPoints, atA, count, trimmed, said);
    }

    private static Vector2[] LaidLine(string label) =>
        RoadSpatialGrid.ReadLaidRoads().Find(r => r.Label == label).Pieces.SelectMany(p => p).Select(q => new Vector2(q.x, q.z)).ToArray();

    private static List<RoadSpatialGrid.RoadPoint> StoredNear(IEnumerable<Vector2> points) => points
        .Select(q => ZoneSystem.GetZone(new Vector3(q.x, 0f, q.y))).Distinct().SelectMany(RoadSpatialGrid.GetRoadPointsInZone).ToList();

    [Fact]
    public void ATrimmedJoinEndToEndIsLaidOnTheRoadsOwnBend()
    {
        // A and J meet end to end at a right angle once A's stretch past the join is trimmed, each running on straight for 30 m.
        // They are laid as one road turning there on the bend a road's own line takes between those legs (the bend owner,
        // RoadSwitchbacks.Shape: the full bend radius, wider than the junction fill's least bend): A runs on round that curve to
        // J, whose start is now where the curve meets its line; J's whole fill goes, and nothing is stored at the old corner.
        WithWorld((_, _) => 40f, (world, _, rules) =>
        {
            var (j, atA, count, _, said) = TrimTheSquareSite(world, rules, thirdAt: null);
            Assert.Equal(1, count);
            string line = Assert.Single(said);
            Assert.Contains("on its own bend", line);
            var legs = new List<Vector2> { new(0f, 0f), new(30f, 0f), new(30f, 30f) };
            List<Vector2>? shaped = RoadSwitchbacks.JoinBend(legs, RoadConstants.RoadWidth, rules, _ => 40f, least: false, out List<bool>? curve, out EndTurn turn);
            Assert.NotNull(shaped);
            Assert.Equal(rules.BendRadius, turn.Radius, 2);
            List<Vector2> owners = shaped!.Where((_, i) => curve![i]).ToList();
            Vector2[] lineA = LaidLine("A"), lineJ = LaidLine("J");
            // A's laid line: its straight leg to where the curve leaves it, then the owner's curve point for point, to J's start.
            List<Vector2> round = lineA.Where(q => q.y > 0.01f || q.x > owners[0].x + 0.01f).ToList();
            Assert.Equal(owners.Where(q => q != owners[0] && q != owners[owners.Count - 1]), round);
            Assert.True(Vector2.Distance(owners[0], lineA[lineA.Length - round.Count - 1]) < RoadSwitchbacks.SamePoint);
            Assert.True(Vector2.Distance(owners[owners.Count - 1], lineJ[0]) < RoadSwitchbacks.SamePoint);
            Assert.InRange(CornerFilletTests.TightestRadius(lineA.Skip(lineA.Length - round.Count - 2).Concat(lineJ.Take(2)).ToList()),
                rules.BendRadius * 0.95f, rules.BendRadius * 1.05f);
            Assert.Equal(j.SkipWhile(q => q != lineJ[0]), lineJ);
            List<RoadSpatialGrid.RoadPoint> stored = StoredNear(lineA.Concat(j));
            Assert.All(atA.Points, q => Assert.DoesNotContain(stored, rp => rp.p == q));
            Assert.DoesNotContain(stored, rp => Vector2.Distance(rp.p, legs[1]) < 5f);
            Assert.All(round, q => Assert.Contains(stored, rp => rp.p == q && !rp.cutOnly));
        }, RoadRules.Plain with { BendRadius = RoadRules.Default.BendRadius });
    }

    [Fact]
    public void ABentJoinsLinkEndInTheYardIsNotTrimmedAgain()
    {
        // The trim pass reads the yard's road ends before it trims anything. J's start at the join lies in
        // the yard's reach, and the bend takes it back to where the curve meets its line. Both bent ends are marked trimmed, and an
        // end not at its piece's end is skipped, so J is never walked again from a stale end: it runs whole from the bend to B, and
        // A runs on round the bend to J.
        WithWorld((_, _) => 40f, (world, _, rules) =>
        {
            var (j, _, count, trimmed, _) = TrimTheSquareSite(world, rules, thirdAt: null);
            Assert.Equal(1, count);
            List<RoadSpatialGrid.LaidRoadRead> reads = RoadSpatialGrid.ReadLaidRoads();
            int a = reads.FindIndex(r => r.Label == "A"), jRoad = reads.FindIndex(r => r.Label == "J");
            Assert.Contains((a, false), trimmed);
            Assert.Contains((jRoad, true), trimmed);
            Vector2[] lineA = LaidLine("A"), lineJ = LaidLine("J");
            Assert.True(Vector2.Distance(lineA[lineA.Length - 1], lineJ[0]) < 1.5f,
                $"A ends at ({lineA[lineA.Length - 1].x:F2}, {lineA[lineA.Length - 1].y:F2}), J starts at ({lineJ[0].x:F2}, {lineJ[0].y:F2})");
            Assert.Equal(j.SkipWhile(q => q != lineJ[0]), lineJ);
            Assert.Equal(j[j.Count - 1], lineJ[lineJ.Length - 1]);
        }, RoadRules.Plain with { BendRadius = RoadRules.Default.BendRadius });
    }

    [Fact]
    public void AThirdRoadBesideTheOwnBendLaysTheJoinOnTheFillsArc()
    {
        // Road X ends on A 15 m from the join: beside the stretch of A the road's own bend would take (24 m), not beside the
        // fill's arc (it leaves A's line 6 m from the join). The join is laid on the fill's arc: A runs on round it to J, and X
        // keeps its end on A.
        WithWorld((_, _) => 40f, (world, _, rules) =>
        {
            var (_, atA, count, _, said) = TrimTheSquareSite(world, rules, thirdAt: 15f);
            Assert.Equal(1, count);
            string line = Assert.Single(said);
            Assert.Contains("on the junction fill's arc", line);
            Assert.Contains("its own bend: a structure's end or a third road beside", line);
            RoadJunctionFillet.Corner kept = Assert.Single(atA.Fillet!.Corners, c => c.OnOther.x < 30f);
            List<Vector2> arc = atA.Points.GetRange(kept.From, kept.Arc);
            Vector2[] lineA = LaidLine("A"), lineJ = LaidLine("J"), lineX = LaidLine("X");
            Assert.Equal(Enumerable.Reverse(arc), lineA.Skip(lineA.Length - arc.Count));
            Assert.True(Vector2.Distance(lineJ[0], arc[0]) < 1.5f, $"J starts at ({lineJ[0].x:F2}, {lineJ[0].y:F2}), the arc at ({arc[0].x:F2}, {arc[0].y:F2})");
            Assert.Equal(new Vector2(15f, 0f), lineX[lineX.Length - 1]);
            Assert.True(RoadSpatialGrid.TryGetRoadWithin(new Vector2(15f, 0f), 0.01f, out Vector2 onA));
        }, RoadRules.Plain with { BendRadius = RoadRules.Default.BendRadius });
    }

    [Fact]
    public void ATrimmedJoinWithAThirdRoadBesideTheBendStaysAsTrimmed()
    {
        // Road X ends on A 7 m from the join, beside the stretch of A either bend would take (the road's own 24 m, the fill's arc
        // 6 m). The join is not laid as a bend: A keeps its points to the join, J its start there, X its end on A, all stored.
        WithWorld((_, _) => 40f, (world, _, rules) =>
        {
            var (j, _, count, _, said) = TrimTheSquareSite(world, rules, thirdAt: 23f);
            Assert.Equal(1, count);
            Assert.Contains("left as they are", Assert.Single(said));
            Vector2[] lineA = LaidLine("A"), lineJ = LaidLine("J"), lineX = LaidLine("X");
            Assert.Equal(new Vector2(30f, 0f), lineA[lineA.Length - 1]);
            Assert.Equal(j[0], lineJ[0]);
            Assert.Equal(new Vector2(23f, 0f), lineX[lineX.Length - 1]);
            for (int x = 23; x <= 30; x++)
                Assert.True(RoadSpatialGrid.TryGetRoadWithin(new Vector2(x, 0f), 0.01f, out Vector2 onA), $"A's point ({x}, 0) not stored");
        }, RoadRules.Plain with { BendRadius = RoadRules.Default.BendRadius });
    }

    [Fact]
    public void TwoRoadsFirstLaidEndToEndAreLaidAsOneRoadsBend()
    {
        // A road laid with its end on another road's end (here J, its end 0.6 m off A's, the two lines 46 degrees apart): where the
        // road is stored, the two are laid as one road turning there on the bend a road's own line takes between their legs (the
        // bend owner), as a trimmed join is: A runs on round the curve to J, nothing is stored at the old sharp corner, and the
        // join hints at the old corner go, the bend's own line one in their place.
        WithWorld((_, _) => 40f, (world, _, rules) =>
        {
            var a = new List<RoadTopology.SourcePoint>();
            for (int i = 0; i <= 40; i++) a.Add(new RoadTopology.SourcePoint(new Vector2(i, 0f), 40f, RoadConstants.RoadWidth, walked: true));
            Lay(a, "A");
            Vector2 end = new(40.4f, 0.45f), outward = new(-Mathf.Cos(46f * Mathf.Deg2Rad), Mathf.Sin(46f * Mathf.Deg2Rad));
            var j = new List<RoadTopology.SourcePoint>();
            for (int i = 40; i >= 0; i--) j.Add(new RoadTopology.SourcePoint(end + outward * i, 40f, RoadConstants.RoadWidth, walked: true));
            int jRoad = Lay(j, "J");
            var hints = new List<Vector2> { new(0f, 0f), new(40f, 0f), end, end + outward * 40f };
            List<string> said = BendLines(() => RoadNetworkGenerator.BendJoinsAtEnds(jRoad, 0, rules, hints));
            Assert.Contains("on its own bend", Assert.Single(said));
            Vector2[] lineA = LaidLine("A"), lineJ = LaidLine("J");
            Assert.True(Vector2.Distance(lineA[lineA.Length - 1], lineJ[lineJ.Length - 1]) < 1.5f,
                $"A ends at ({lineA[lineA.Length - 1].x:F2}, {lineA[lineA.Length - 1].y:F2}), J at ({lineJ[lineJ.Length - 1].x:F2}, {lineJ[lineJ.Length - 1].y:F2})");
            // The curve is the bend owner's for those legs: its radius as Shape rounds the turn, wider than a junction fill's.
            var legs = new List<Vector2> { new(0f, 0f), new(40f, 0f), end + outward * 40f };
            Assert.NotNull(RoadSwitchbacks.JoinBend(legs, RoadConstants.RoadWidth, rules, _ => 40f, least: false, out List<bool>? curve, out EndTurn turn));
            float radius = CornerFilletTests.TightestRadius(lineA.Concat(lineJ.Reverse()).ToList());
            Assert.InRange(radius, turn.Radius * 0.9f, turn.Radius * 1.1f);
            Assert.True(radius > RoadSwitchbacks.JunctionRadius(rules) + RoadConstants.RoadWidth, $"radius {radius:F1} m");
            Assert.DoesNotContain(StoredNear(lineA.Concat(lineJ)), rp => Vector2.Distance(rp.p, new Vector2(40f, 0f)) < 3f);
            Assert.Equal(3, hints.Count);
            Assert.Contains(new Vector2(0f, 0f), hints);
            Assert.Contains(end + outward * 40f, hints);
            Assert.True(RoadSpatialGrid.TryGetRoadWithin(hints[2], 0.01f, out Vector2 onBend), "the bend's hint is on no stored road");
        }, RoadRules.Plain with { BendRadius = RoadRules.Default.BendRadius });
    }

    [Fact]
    public void AnObliqueJunctionsKeptCornerStaysWhenTheStubGoes()
    {
        // A link meeting road A at 140 degrees to the A kept (40 to the stub). Its kept corner's arc
        // meets the link's own line 2.2 m from the join, within half a road width of the stub's first points; the corner is rounded
        // onto the A kept, so it stays. The corner rounded onto the stub goes with it.
        WithWorld((_, _) => 40f, (world, finder, rules) =>
        {
            var a = new List<RoadTopology.SourcePoint>();
            for (int i = 0; i <= 60; i++) a.Add(new RoadTopology.SourcePoint(new Vector2(i, 0f), 40f, RoadConstants.RoadWidth, walked: true));
            Lay(a, "A");
            Vector2 join = new(30f, 0f), outward = new(Mathf.Cos(40f * Mathf.Deg2Rad), Mathf.Sin(40f * Mathf.Deg2Rad));
            var jPoints = new List<Vector2>();
            for (int i = 30; i >= 0; i--) jPoints.Add(join + outward * i);
            var jPlan = new RoadSpatialGrid.PlannedPath(jPoints, jPoints.ConvertAll(_ => 40f), jPoints.ConvertAll(_ => default(RoadPointDebugInfo)),
                RoadConstants.RoadWidth, 30f, false);
            List<RoadSpatialGrid.PlannedPath> fills = RoadJunctionFillet.For(new[] { jPlan }, world, rules);
            Lay(jPoints.ConvertAll(p => new RoadTopology.SourcePoint(p, 40f, RoadConstants.RoadWidth, walked: true)), "J");
            RoadJunctionFillet.Commit(fills, "J");
            RoadSpatialGrid.PlannedPath atA = Assert.Single(fills, f => f.Fillet!.End == join);
            Assert.Equal(2, atA.Fillet!.Corners.Count);
            RoadJunctionFillet.Corner stubSide = atA.Fillet.Corners.First(c => c.OnOther.x > join.x);
            RoadJunctionFillet.Corner kept = atA.Fillet.Corners.First(c => c.OnOther.x < join.x);

            // A trimmed from its end at x = 60 back to the join, as the stitch trims a second way in.
            RoadSpatialGrid.LaidEnd end = RoadSpatialGrid.LaidEndsNear(new Vector2(60f, 0f), 0.5f).Single();
            int keep = RoadSpatialGrid.JoinAlong(end, RoadRide.Reach, _ => float.PositiveInfinity, RoadPitches.StructureLanding(rules))!.Value;
            Assert.Equal(30, keep);
            List<Vector2> gone = RoadSpatialGrid.TrimLaidEnd(end, keep, out _, out List<Vector2> fill);
            Assert.Equal(30, gone.Count);
            Assert.Equal(stubSide.Count, fill.Count);
            List<RoadSpatialGrid.RoadPoint> stored = atA.Points.Select(q => ZoneSystem.GetZone(new Vector3(q.x, 0f, q.y))).Distinct()
                .SelectMany(RoadSpatialGrid.GetRoadPointsInZone).ToList();
            // Points compared exactly (Equals): the stub corner's arc starts on J's line, a few micrometres off J's own point there.
            Assert.All(atA.Points.GetRange(stubSide.From, stubSide.Count), q => Assert.DoesNotContain(stored, rp => rp.p.Equals(q)));
            Assert.All(atA.Points.GetRange(kept.From, kept.Count), q => Assert.Contains(stored, rp => rp.p.Equals(q)));
            Assert.All(jPoints, q => Assert.Contains(stored, rp => rp.p.Equals(q)));
        }, RoadRules.Plain with { BendRadius = RoadRules.Default.BendRadius });
    }

    [Fact]
    public void AHiddenIslandsJunctionFillsComeBackWithItsImage()
    {
        // Staged generation: an island built out of sight is captured (IslandImage) and may be restored before its stitch trims a
        // second way in. The fill record the trim reads (RoadJunctionFillet.LetGo) is part of that image: without it, a restored
        // island trims the stub and leaves the corner rounded onto it paved.
        const int tag = 7;
        WithWorld((_, _) => 40f, (world, finder, rules) =>
        {
            CrossIslandReads.Hide(tag);
            CrossIslandReads.Current = tag;
            try
            {
                var a = new List<RoadTopology.SourcePoint>();
                for (int i = 0; i <= 60; i++) a.Add(new RoadTopology.SourcePoint(new Vector2(i, 0f), 40f, RoadConstants.RoadWidth, walked: true));
                Lay(a, "A");
                Vector2 join = new(30f, 0f), outward = new(Mathf.Cos(40f * Mathf.Deg2Rad), Mathf.Sin(40f * Mathf.Deg2Rad));
                var jPoints = new List<Vector2>();
                for (int i = 30; i >= 0; i--) jPoints.Add(join + outward * i);
                var jPlan = new RoadSpatialGrid.PlannedPath(jPoints, jPoints.ConvertAll(_ => 40f), jPoints.ConvertAll(_ => default(RoadPointDebugInfo)),
                    RoadConstants.RoadWidth, 30f, false);
                List<RoadSpatialGrid.PlannedPath> fills = RoadJunctionFillet.For(new[] { jPlan }, world, rules);
                RoadJunctionFillet.Commit(fills, "J");
                RoadSpatialGrid.PlannedPath atA = Assert.Single(fills, f => f.Fillet!.End == join);
                RoadJunctionFillet.Corner stubSide = atA.Fillet!.Corners.First(c => c.OnOther.x > join.x);
                var stub = a.Skip(31).Select(p => p.Position).ToList();

                byte[] Image()
                {
                    using var stream = new System.IO.MemoryStream();
                    using (var w = new System.IO.BinaryWriter(stream)) RoadJunctionFillet.WriteIsland(w, tag);
                    return stream.ToArray();
                }
                byte[] image = Image();
                RoadJunctionFillet.ForgetOn(t => t == tag, _ => false, null);
                Assert.Empty(RoadJunctionFillet.LetGo(stub));

                using (var r = new System.IO.BinaryReader(new System.IO.MemoryStream(image))) RoadJunctionFillet.ReadIsland(r, tag);
                Assert.Equal(image, Image());
                // A bend through the junction (RoadSpatialGrid.BendJoin) reads the restored fill's junction and its first corner's arc.
                RoadJunctionFillet.AtJunction back = Assert.Single(RoadJunctionFillet.FillsAt(atA.Fillet!.Junction), f => f.End == join);
                RoadJunctionFillet.Corner first = atA.Fillet!.Corners[0];
                Assert.Equal(atA.Points.GetRange(first.From, first.Arc), back.Arc);
                List<Vector2> taken = RoadJunctionFillet.LetGo(stub);
                Assert.Equal(atA.Points.GetRange(stubSide.From, stubSide.Count), taken);
            }
            finally
            {
                CrossIslandReads.Current = 0;
                CrossIslandReads.Reset();
            }
        }, RoadRules.Plain with { BendRadius = RoadRules.Default.BendRadius });
    }

    [Fact]
    public void ATrimMeetingAStaircaseEndFirstKeepsAStructureLandingOffIt()
    {
        // Where the first junction walking back from a second way in's end is a
        // structure's end (here a staircase's top on road A, between the link's join and the tower's ring), the trim stops a
        // structure landing short of that end (RoadPitches.StructureLanding: the landing a structure's end is laid with), so the
        // staircase meets a landing of road, not one point of it.
        WithWorld((_, _) => 40f, (world, finder, rules) =>
        {
            Dictionary<string, List<RoadTopology.SourcePoint>> roads = RoadTopologyTests.Island51Roads();
            Lay(roads["A"], RoadA);
            Lay(roads["B"], "Mistlands_Lighthouse1_new -> Mistlands_GuardTower1_new");
            Lay(roads["L"], "Mistlands_GuardTower1_new -> road");
            var yards = new[] { RoadTopologyTests.TowerYard() };
            RoadTopology.ComponentMap map = RoadTopology.BuildComponents(RoadRide.Reach, RoadSpatialGrid.SnapshotVisibleRoadPoints(),
                Array.Empty<RoadTopology.SourceLink>(), yards);
            int a = map.ComponentOf(roads["A"][100].Position, 1f), b = map.ComponentOf(roads["B"][200].Position, 1f);
            int l = map.ComponentOf(roads["L"][0].Position, 1f);
            Lay(roads["J"], "stitch");
            int RootOf(int c) => c == a || c == b || c == l ? l : c;
            // A staircase climbing off A sideways, its top on A's point 150.
            const int top = 150;
            Vector2 at = roads["A"][top].Position, along = (roads["A"][top + 1].Position - at).normalized;
            StairStructures.Add(new StairRun { From = at + new Vector2(-along.y, along.x) * 10f, To = at, Width = RoadStairRuns.Width, Kit = StairKit.Stone });

            Assert.Equal(1, RoadNetworkGenerator.TrimSecondWaysIn(map, yards, RootOf, new HashSet<(int, bool)>(), 51, rules));

            RoadSpatialGrid.LaidRoadRead laidA = RoadSpatialGrid.ReadLaidRoads().Find(r => r.Label == RoadA);
            var kept = laidA.Pieces.SelectMany(p => p).Select(q => new Vector2(q.x, q.z)).ToList();
            int last = kept.Count - 1;
            Assert.True(last > top + 1, $"A kept to its point {last}: the staircase meets {last - top + 1} point(s) of it");
            float landing = 0f;
            for (int k = top; k < last; k++) landing += Vector2.Distance(kept[k], kept[k + 1]);
            float spacing = Vector2.Distance(kept[last - 1], kept[last]);
            float wanted = RoadPitches.StructureLanding(rules);
            Assert.True(landing >= wanted && landing < wanted + spacing, $"{landing:F2} m of A kept off the staircase's top, a landing is {wanted:F2} m");
        });
    }
}
