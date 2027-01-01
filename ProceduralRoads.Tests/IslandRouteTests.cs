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
/// Pins a hidden island's routing resumed from a checkpoint in a new process: stopped after any pair priced or any step that wrote a road
/// or searched for one in vain (between two of the planner's legs, between two pairs of the stitch), its routing (RoadNetworkGenerator.IslandRoute) and its share of
/// the stores (IslandImage) written; every store and search memo then emptied, as a restart leaves them, the image read back and
/// the routing read back resumed: it ends with the network the routing built without a stop, and every later checkpoint is the
/// one it made there, byte for byte.
/// </summary>
public class IslandRouteTests
{
    private const int Tag = 3;

    /// <summary>An island's ground, its biomes and rivers, its destinations, the rules it is routed by and whether its search
    /// lays staircases and bridges.</summary>
    private sealed record Island(Func<float, float, float> Height, Func<float, float, Heightmap.Biome> Biome, Func<float, float, float> River,
        Func<List<(string name, Vector3 position, float radius)>> Destinations, RoadRules Rules, bool Structures);

    private sealed class CliffWorld : WorldGenerator
    {
        private readonly Island m_island;
        public CliffWorld(Island island) => m_island = island;
        public override float GetHeight(float x, float z) => m_island.Height(x, z);
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => m_island.Biome(x, z);
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = m_island.River(wx, wy);
            width = weight > 0f ? 80f : 0f;
        }
    }

    private static readonly FieldInfo Finder = typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>Every store and search memo empty and the island hidden, as a new process starts its staged queue: the stores
    /// reset, a new search on <paramref name="world"/>.</summary>
    private static void NewProcess(WorldGenerator world, Island island)
    {
        CrossIslandReads.Current = 0;
        CrossIslandReads.EndStaging();
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        RoadLocationProtection.Reset();
        Finder.SetValue(null, new RoadPathfinder(world, island.Rules)
        {
            Stairs = island.Structures, Bridges = island.Structures, Fords = false, Viaducts = false,
            Meander = 0f, TerrainVarianceThreshold = 1000f,
        });
        CrossIslandReads.Hide(Tag);
    }

    /// <summary>The threads an island's pairs are priced on.</summary>
    [ThreadStatic] private static int t_pricers;
    private static int Pricers => Math.Max(1, t_pricers);

    private static T WithWorld<T>(Island island, Func<WorldGenerator, T> run)
    {
        using var scope = new ValheimWorldScope();
        var world = new CliffWorld(island);
        scope.WithWorld(world);
        NewProcess(world, island);
        // One pricing thread unless a test says: which pairs a checkpoint of the pricing holds is then the same each time.
        int workers = DevBuild.IslandWorkers;
        DevBuild.IslandWorkers = Pricers;
        try { return run(world); }
        finally
        {
            DevBuild.IslandWorkers = workers;
            RoadNetworkGenerator.RouteCheckpoint = null;
            CrossIslandReads.Current = 0;
            CrossIslandReads.EndStaging();
            Finder.SetValue(null, null);
            RoadLocationProtection.Reset();
            PlacedLocations.Reset();
            RoadNetworkGenerator.Reset();
        }
    }

    /// <summary>Three bands of land split by two cliff walls, each passable only at a saddle at x in [-12, 12]; a spur below each
    /// western and eastern destination beyond a wall traps a greedy join under the search budget, so the planner leaves the
    /// bands apart and the stitch joins them, one pair after another (ComponentStitchTests' two bands, once more).</summary>
    private static float Bands(float x, float z)
    {
        foreach (float wall in new[] { 0f, 120f })
        {
            if (Mathf.Abs(z - wall) <= 10f && Mathf.Abs(x) > 12f) return 140f;
            if (z > wall + 10f && z <= wall + 48f && (Mathf.Abs(x + 450f) <= 10f || Mathf.Abs(x - 450f) <= 10f)) return 140f;
        }
        return 40f;
    }

    private static List<(string name, Vector3 position, float radius)> Destinations() => new()
    {
        ("SouthW", new Vector3(-500f, 40f, -60f), 6f),
        ("SouthE", new Vector3(500f, 40f, -60f), 6f),
        ("MidW", new Vector3(-500f, 40f, 60f), 6f),
        ("MidE", new Vector3(500f, 40f, 60f), 6f),
        ("NorthW", new Vector3(-500f, 40f, 180f), 6f),
        ("NorthE", new Vector3(500f, 40f, 180f), 6f),
    };

    private static readonly RoadRules Rules = RoadRules.Plain with { PathfindingMaxIterations = 350 };

    /// <summary>Three bands split by two cliff walls, routed without staircases or bridges.</summary>
    private static readonly Island Plain = new(Bands, (_, _) => Heightmap.Biome.Meadows, (_, _) => 0f, Destinations, Rules, Structures: false);

    /// <summary>A river (no ford) across the west, a scarp too steep for road across the east (the Mountains), and two
    /// destinations in each of the three bands they leave: its roads cross the river on bridges and climb the scarp on
    /// staircases, as an island holding every store does.</summary>
    private static float Hills(float x, float z)
    {
        if (Mathf.Abs(x) > 600f || Mathf.Abs(z) > 400f) return 0f;
        float river = Mathf.Abs(x + 250f);
        if (river < 20f) return 22f;
        if (river < 24f) return 33f;
        return 34f + Mathf.Clamp(x * 1.2f, 0f, 28.8f);
    }

    private static List<(string name, Vector3 position, float radius)> HillsDestinations() => new()
    {
        ("WestS", new Vector3(-450f, Hills(-450f, -80f), -80f), 6f),
        ("WestN", new Vector3(-450f, Hills(-450f, 80f), 80f), 6f),
        ("MidS", new Vector3(-100f, Hills(-100f, -80f), -80f), 6f),
        ("MidN", new Vector3(-100f, Hills(-100f, 80f), 80f), 6f),
        ("TopS", new Vector3(200f, Hills(200f, -80f), -80f), 6f),
        ("TopN", new Vector3(200f, Hills(200f, 80f), 80f), 6f),
    };

    private static readonly Island WithStructures = new(Hills,
        (x, _) => x < -150f ? Heightmap.Biome.Meadows : Heightmap.Biome.Mountain,
        (x, _) => Mathf.Abs(x + 250f) < 40f ? 1f - Mathf.Abs(x + 250f) / 40f : 0f,
        HillsDestinations, RoadRules.Plain, Structures: true);

    /// <summary>A checkpoint: where the routing stood, its bytes and the island's image, and how many laid layouts the image does
    /// not keep (IslandImage.LaidLayoutsNotKept, the one open gap).</summary>
    private sealed record Checkpoint(RoadNetworkGenerator.IslandRoute.Phase Phase, bool MidRound, int StitchPair, byte[] Route, byte[] Image, int LayoutsNotKept);

    /// <summary>What the island's row says of what is built (RoadIslandActivity): how many of its destinations are done, of how many, the
    /// metres of road, the bridges and the staircases.</summary>
    private sealed record Row(int Processed, int Destinations, double Metres, int Bridges, int Staircases);

    private static RoadIslandProgress Progress(RoadIslandActivity activity) => Assert.Single(activity.Snapshot());
    private static Row Built(RoadIslandActivity activity) => Progress(activity) is var p
        ? new Row(p.Processed, p.Destinations, Math.Round(p.Kilometres * 1000, 1), p.Bridges, p.Staircases) : null!;

    /// <summary>What the island's routing ended with: its image, then, shown, the network's records as a save writes them.</summary>
    private sealed record Ended(byte[] Image, byte[] Points, byte[] Starts, byte[] Laid, string Reached, int Staircases, int Bridges);

    /// <summary>The hidden island's checkpoints in order and what it ended with: stopped at checkpoint <paramref name="stopAt"/>
    /// (0: never) and resumed in a new process (<see cref="NewProcess"/>) from that checkpoint's image and routing, read back.
    /// <paramref name="fresh"/> replaces the routing read back (a negative control).</summary>
    private static (List<Checkpoint> checkpoints, Ended ended) Route(int stopAt,
        Func<RoadNetworkGenerator.IslandRoute, RoadNetworkGenerator.IslandRoute>? fresh = null) => Route(Plain, stopAt, fresh);

    /// <summary>The searches the last <see cref="Route(Island, int, Func{RoadNetworkGenerator.IslandRoute, RoadNetworkGenerator.IslandRoute})"/>
    /// went on with from an earlier one, read before its world is let go of (which begins the count again).</summary>
    private static long s_resumed;

    private static (List<Checkpoint> checkpoints, Ended ended) Route(Island island, int stopAt,
        Func<RoadNetworkGenerator.IslandRoute, RoadNetworkGenerator.IslandRoute>? fresh = null)
    {
        RoadRules rules = island.Rules;
        return WithWorld(island, world =>
        {
            var checkpoints = new List<Checkpoint>();
            Checkpoint? kept = null;
            RoadNetworkGenerator.RouteCheckpoint = route =>
            {
                var c = new Checkpoint(route.At, route.Planning?.Connection != null, route.Stitch?.Pair ?? -1, route.Encode(), IslandImage.Capture(Tag),
                    IslandImage.LaidLayoutsNotKept(Tag));
                checkpoints.Add(c);
                if (checkpoints.Count == stopAt) { kept = c; throw new OperationCanceledException("stopped at a checkpoint"); }
            };
            CrossIslandReads.Current = Tag;
            try { RoadNetworkGenerator.GenerateRoutedRoads(null, 0f, island.Destinations(), rules, replace: null, islandId: 24); }
            catch (Exception e) when (kept != null && e is (OperationCanceledException or AggregateException))
            {
                NewProcess(world, island);
                IslandImage.Restore(Tag, kept.Image, rules);
                // Read back whole: the stores restored write the same image, the routing read the same bytes.
                Assert.Equal(kept.Image, IslandImage.Capture(Tag));
                var resumed = RoadNetworkGenerator.IslandRoute.Decode(kept.Route);
                Assert.Equal(kept.Route, resumed.Encode());
                if (fresh != null) resumed = fresh(resumed);
                CrossIslandReads.Current = Tag;
                RoadNetworkGenerator.GenerateRoutedRoads(null, 0f, new List<(string, Vector3, float)>(), rules, replace: null, islandId: 24, resume: resumed);
            }
            finally { CrossIslandReads.Current = 0; }
            s_resumed = RoadPathfinder.SearchesResumed;
            return (checkpoints, Shown());
        });
    }

    /// <summary>The hidden island's image as it ended, then the network's records once it is shown as its publish shows it
    /// (RoadNetworkGenerator.PublishStagedIsland's folds of what this island writes).</summary>
    private static Ended Shown()
    {
        byte[] image = IslandImage.Capture(Tag);
        RoadSpatialGrid.FoldStaged(Tag);
        RoadNetworkGenerator.FoldStagedStarts(Tag);
        PlacedLocations.FoldStaged(Tag);
        RoadNetworkGenerator.FoldStagedReached(Tag);
        RoadNetworkGenerator.FoldStagedCounts(Tag);
        CrossIslandReads.Show(Tag);
        return new Ended(image,
            RoadSpatialGrid.SerializeAllRoadPoints() ?? Array.Empty<byte>(),
            RoadNetworkPersistence.SerializeRoadStartPoints(RoadNetworkGenerator.GetRoadStartPoints()),
            RoadSpatialGrid.SerializeLaid(),
            string.Join(";", RoadNetworkGenerator.ReachedLocations()),
            StairStructures.Runs.Count, RoadNetworkGenerator.GetRoadCrossings().Count(x => x.Kind == CrossingKind.Bridge));
    }

    /// <summary>
    /// The island's row (RoadIslandActivity) at each of its checkpoints and at its end, stopped at checkpoint <paramref name="stopAt"/>
    /// (0: never) and resumed with a row of its own, as an attempt claims one; and that row as the resumed routing is about to store its
    /// first road (null: it stored none), with how many of its destinations the network it goes on from reaches.
    /// </summary>
    private static (List<Row> rows, (RoadIslandProgress row, int reached)? first, List<RoadNetworkGenerator.IslandRoute.Phase> phases) Rows(Island island, int stopAt) => WithWorld(island, world =>
    {
        var rows = new List<Row>();
        var phases = new List<RoadNetworkGenerator.IslandRoute.Phase>();
        (RoadIslandProgress row, int reached)? first = null;
        (byte[] route, byte[] image)? kept = null;
        RoadIslandActivity activity = null!;
        void Claimed()
        {
            activity = new RoadIslandActivity(1, 1);
            RoadNetworkGenerator.IslandActivity = activity.Claim(Tag, island.Destinations().Count);
        }
        RoadNetworkGenerator.RouteCheckpoint = route =>
        {
            rows.Add(Built(activity));
            phases.Add(route.At);
            if (rows.Count != stopAt) return;
            kept = (route.Encode(), IslandImage.Capture(Tag));
            throw new OperationCanceledException("stopped at a checkpoint");
        };
        CrossIslandReads.Current = Tag;
        try
        {
            Claimed();
            try { RoadNetworkGenerator.GenerateRoutedRoads(null, 0f, island.Destinations(), island.Rules, replace: null, islandId: 24); }
            catch (OperationCanceledException) when (kept is var (route, image))
            {
                NewProcess(world, island);
                IslandImage.Restore(Tag, image, island.Rules);
                CrossIslandReads.Current = Tag;
                Claimed();
                RoadNetworkGenerator.BeforeRoadStorage = () => first ??= (Progress(activity),
                    island.Destinations().Count(d => RoadNetworkGenerator.Reached(d.position, d.radius, island.Rules, d.name)));
                RoadNetworkGenerator.GenerateRoutedRoads(null, 0f, new List<(string, Vector3, float)>(), island.Rules, replace: null, islandId: 24,
                    resume: RoadNetworkGenerator.IslandRoute.Decode(route));
            }
        }
        finally { RoadNetworkGenerator.BeforeRoadStorage = null; RoadNetworkGenerator.IslandActivity = null; CrossIslandReads.Current = 0; }
        rows.Add(Built(activity));
        return (rows, first, phases);
    });

    /// <summary>An island that builds on from a checkpoint shows what that checkpoint holds before its next road is stored, and counts on
    /// from there: at every later checkpoint, and at its end, its row says what it says without a stop. The island without
    /// structures is stopped at every checkpoint; each stop builds the rest of the island again, so the island with staircases and
    /// bridges is stopped at the first and the last checkpoint of each kind of step.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnIslandBuiltOnFromACheckpointShowsWhatItHoldsAndCountsOnFromThere(bool structures)
    {
        Island island = structures ? WithStructures : Plain;
        var (whole, _, phases) = Rows(island, 0);
        Row end = whole[whole.Count - 1];
        Assert.Equal(end.Destinations, end.Processed);
        Assert.True(end.Metres > 0);
        if (structures) Assert.True(end.Bridges > 0 && end.Staircases > 0, $"{end}");
        IEnumerable<int> stops = Enumerable.Range(1, phases.Count);
        if (structures)
            stops = stops.GroupBy(n => phases[n - 1]).SelectMany(kind => new[] { kind.First(), kind.Last() }).Distinct().OrderBy(n => n);
        int went = 0;
        foreach (int stop in stops)
        {
            var (rows, first, _) = Rows(island, stop);
            Assert.Equal(whole.Skip(stop), rows.Skip(stop));
            if (first is not var (row, reached)) continue;
            went++;
            Row at = whole[stop - 1];
            Assert.Equal((at.Metres, at.Bridges, at.Staircases), (Math.Round(row.Kilometres * 1000, 1), row.Bridges, row.Staircases));
            Assert.InRange(row.Processed, at.Processed, (whole.Skip(stop).FirstOrDefault(r => r.Metres > at.Metres) ?? end).Processed);
            Assert.Equal(reached, row.Reached);
            Assert.True(row.Unreached <= row.Processed, $"{row.Unreached} unreached of {row.Processed}");
        }
        Assert.True(went > 0, "no resumed routing stored a road");
    }

    /// <summary>
    /// The island routed with its checkpoints written by the writer (CheckpointWriter.Island) to a store in
    /// <paramref name="directory"/>; killed as checkpoint <paramref name="killAt"/> (0: never) reaches <paramref name="step"/> of its
    /// write ("flushed": on the disk, not yet in place; "replaced": in place, not yet acknowledged), then built on in a new process
    /// from what the store reads back (none: from its start). What it ended with, the store's files as it ended, the checkpoint it was built on from and its last.
    /// </summary>
    private static (Ended ended, Dictionary<string, byte[]> files, int? resumedFrom, int last) Killed(Island island, string directory, int killAt, string step)
    {
        RoadRules rules = island.Rules;
        var run = new CheckpointStore.Stamp(7, 11, StagedQueueRecord.RulesHash(rules), CheckpointStore.ThisBuild);
        return WithWorld(island, world =>
        {
            int? resumedFrom = null;
            using var stop = new System.Threading.CancellationTokenSource();
            // One build and one save for every run compared: saved as the island begins, built on after the kill.
            var build = new Guid("0f0e0d0c-0b0a-0908-0706-050403020100");
            var save = new Guid("00010203-0405-0607-0809-0a0b0c0d0e0f");
            CheckpointWriter.NewBuildForTests = () => build;
            CheckpointWriter.Open(new CheckpointStore(directory, run), loaded: null);
            Assert.Null(CheckpointWriter.BuildsOn(Tag));
            CheckpointWriter.Saved(save, _ => true);
            CheckpointStore.StepForTests = (at, kept) =>
            {
                if (kept.Number != killAt || at != step) return;
                stop.Cancel();
                throw new System.IO.IOException("killed");
            };
            try
            {
                CrossIslandReads.Current = Tag;
                try
                {
                    using (CheckpointWriter.Island(Tag, attempt: 1, stop.Token))
                        RoadNetworkGenerator.GenerateRoutedRoads(null, 0f, island.Destinations(), rules, replace: null, islandId: 24);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    // The process gone: its writer with it, then a new one on the same directory.
                    CheckpointWriter.Close();
                    CheckpointStore.StepForTests = null;
                    NewProcess(world, island);
                    CheckpointWriter.Open(new CheckpointStore(directory, run), save);
                    CheckpointStore.Kept? kept = CheckpointWriter.BuildsOn(Tag);
                    resumedFrom = kept?.Number;
                    CrossIslandReads.Current = Tag;
                    using (CheckpointWriter.Island(Tag, attempt: 2, System.Threading.CancellationToken.None, after: kept?.Number ?? 0))
                    {
                        if (kept == null)
                            RoadNetworkGenerator.GenerateRoutedRoads(null, 0f, island.Destinations(), rules, replace: null, islandId: 24);
                        else
                        {
                            IslandImage.Restore(Tag, kept.Image, rules);
                            RoadNetworkGenerator.GenerateRoutedRoads(null, 0f, new List<(string, Vector3, float)>(), rules, replace: null, islandId: 24,
                                resume: RoadNetworkGenerator.IslandRoute.Decode(kept.Route));
                        }
                    }
                }
                finally { CrossIslandReads.Current = 0; }
                Assert.True(killAt == 0 || stop.IsCancellationRequested, $"no checkpoint {killAt} to kill at");
            }
            finally
            {
                CheckpointStore.StepForTests = null;
                CheckpointWriter.NewBuildForTests = null;
                CheckpointWriter.Close();
            }
            int last = new CheckpointStore(directory, run).Read(Tag, out _)?.Number ?? 0;
            var files = System.IO.Directory.GetFiles(directory).ToDictionary(f => System.IO.Path.GetFileName(f), System.IO.File.ReadAllBytes);
            return (Shown(), files, resumedFrom, last);
        });
    }

    /// <summary>
    /// An island killed while its checkpoint is written: before the new file is put in place, the store
    /// reads the one before it and the island repeats the one road since; after, it reads the new one, its write never
    /// acknowledged. Either way the island built on in a new process ends with the network built without a kill, and its store
    /// with the same files (the newest and the previous), at every checkpoint of an island with legs and a stitch.
    /// </summary>
    [Theory]
    [InlineData("flushed")]
    [InlineData("replaced")]
    public void AnIslandKilledWhileItsCheckpointIsWrittenBuildsOnFromWhatTheStoreReadsToTheSameNetworkAndFiles(string step)
    {
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "roads-ckpt-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (whole, wholeFiles, _, last) = Killed(Plain, System.IO.Path.Combine(root, "whole"), 0, step);
            Assert.Contains($"island-{Tag}.ckpt", wholeFiles.Keys);
            Assert.Contains($"island-{Tag}.ckpt.prev", wholeFiles.Keys);
            Assert.True(last >= 4, $"{last} checkpoints");
            for (int kill = 1; kill <= last; kill++)
            {
                string dir = System.IO.Path.Combine(root, $"{step}-{kill}");
                var (ended, files, resumedFrom, _) = Killed(Plain, dir, kill, step);
                string at = $"killed at checkpoint {kill} ({step}), resumed from {resumedFrom?.ToString() ?? "its start"}";
                Assert.Equal(step == "flushed" ? (kill == 1 ? (int?)null : kill - 1) : kill, resumedFrom);
                Assert.True(whole.Image.SequenceEqual(ended.Image), at + ": another image at its end");
                Assert.True(whole.Points.SequenceEqual(ended.Points), at + ": other road points");
                Assert.True(whole.Laid.SequenceEqual(ended.Laid), at + ": other laid roads");
                Assert.Equal(whole.Reached, ended.Reached);
                Assert.Equal(wholeFiles.Keys.OrderBy(k => k), files.Keys.OrderBy(k => k));
                foreach (var file in wholeFiles) Assert.True(file.Value.SequenceEqual(files[file.Key]), $"{at}: {file.Key} differs");
            }
        }
        finally { try { System.IO.Directory.Delete(root, recursive: true); } catch (System.IO.IOException) { } }
    }

    private static string Kinds(List<Checkpoint> checkpoints) => string.Join(", ", checkpoints.Select(c => $"{c.Phase}/{c.MidRound}/{c.StitchPair}"));

    [Fact]
    public void AHiddenIslandStoppedAtAnyCheckpointResumesInANewProcessToTheNetworkBuiltWithoutAStop()
    {
        var (checkpoints, whole) = Route(0);
        // The fixture reaches every kind of checkpoint: the planner's round being priced, a leg that wrote nothing, the round priced, between two of its legs, and the stitch
        // between two pairs with more to go.
        Assert.True(checkpoints.Count(c => c.Phase == RoadNetworkGenerator.IslandRoute.Phase.Plan && c.MidRound) >= 2, Kinds(checkpoints));
        Assert.Contains(checkpoints, c => c.Phase == RoadNetworkGenerator.IslandRoute.Phase.Stitch && c.StitchPair >= 1);
        int pricing = checkpoints.TakeWhile(c => !c.MidRound).Count();
        Assert.True(pricing >= 3, Kinds(checkpoints));
        int Hints(int i) => RoadNetworkGenerator.IslandRoute.Decode(checkpoints[i].Route).Hints.Count;
        Assert.Contains(Enumerable.Range(pricing + 1, checkpoints.Count - pricing - 1), i => Hints(i) == Hints(i - 1));
        Assert.NotEmpty(whole.Points);
        Assert.False(checkpoints[0].Image.SequenceEqual(whole.Image));

        for (int stop = 1; stop <= checkpoints.Count; stop++)
        {
            var (after, ended) = Route(stop);
            string at = $"stopped at checkpoint {stop} of {checkpoints.Count} ({checkpoints[stop - 1].Phase})";
            Assert.True(whole.Image.SequenceEqual(ended.Image), at + ": another image at its end");
            Assert.True(whole.Points.SequenceEqual(ended.Points), at + ": other road points");
            Assert.True(whole.Starts.SequenceEqual(ended.Starts), at + ": other start points");
            Assert.True(whole.Laid.SequenceEqual(ended.Laid), at + ": other laid roads");
            Assert.Equal(whole.Reached, ended.Reached);
            // The checkpoints after the stop are the ones the whole routing made there, byte for byte.
            Assert.Equal(checkpoints.Count, after.Count);
            for (int i = stop; i < after.Count; i++)
            {
                Assert.True(checkpoints[i].Route.SequenceEqual(after[i].Route), $"{at}: checkpoint {i + 1}'s routing differs");
                Assert.True(checkpoints[i].Image.SequenceEqual(after[i].Image), $"{at}: checkpoint {i + 1}'s image differs");
            }
        }
    }

    /// <summary>An island whose pairs several threads price at once, stopped while they do: every pair its checkpoint says was asked has
    /// its price in it, and the routing resumed from it ends with the network built without a stop.</summary>
    [Fact]
    public void AnIslandStoppedWhileSeveralThreadsPriceItResumesToTheNetworkBuiltWithoutAStop()
    {
        var (_, whole) = Route(0);
        t_pricers = 4;
        try
        {
            var (checkpoints, _) = Route(0);
            Assert.False(checkpoints[0].MidRound);
            foreach (Checkpoint c in checkpoints.TakeWhile(c => !c.MidRound))
            {
                var route = RoadNetworkGenerator.IslandRoute.Decode(c.Route);
                Assert.True(route.Pricing);
                Assert.All(route.Asked.Where(a => a.Value.HasValue), a => Assert.Equal(a.Value, route.Prices[a.Key]));
            }
            var (_, ended) = Route(1);
            Assert.True(whole.Image.SequenceEqual(ended.Image));
            Assert.True(whole.Points.SequenceEqual(ended.Points));
            Assert.True(whole.Laid.SequenceEqual(ended.Laid));
        }
        finally { t_pricers = 0; }
    }

    /// <summary>What differs between the routing stopped at <paramref name="stop"/> and resumed, and the one without a stop: its
    /// end and every later checkpoint; null for nothing.</summary>
    private static string? Differs(List<Checkpoint> checkpoints, Ended whole, int stop, List<Checkpoint> after, Ended ended)
    {
        var what = new List<string>();
        if (!whole.Image.SequenceEqual(ended.Image)) what.Add("another image at its end");
        if (!whole.Points.SequenceEqual(ended.Points)) what.Add("other road points");
        if (!whole.Starts.SequenceEqual(ended.Starts)) what.Add("other start points");
        if (!whole.Laid.SequenceEqual(ended.Laid)) what.Add("other laid roads");
        if (whole.Reached != ended.Reached) what.Add("other locations reached");
        if (after.Count != checkpoints.Count) what.Add($"{after.Count} checkpoints, not {checkpoints.Count}");
        for (int i = stop; i < Math.Min(after.Count, checkpoints.Count); i++)
        {
            if (!checkpoints[i].Route.SequenceEqual(after[i].Route)) { what.Add($"checkpoint {i + 1}'s routing differs"); break; }
            if (!checkpoints[i].Image.SequenceEqual(after[i].Image)) { what.Add($"checkpoint {i + 1}'s image differs"); break; }
        }
        return what.Count == 0 ? null : string.Join(", ", what);
    }

    /// <summary>
    /// The same on an island holding every store: its roads cross a river on bridges and climb a scarp on staircases, so its
    /// image holds crossings, staircases with the plans and kits they were laid from, the cells its roads climbed. Stopped at
    /// the first or the last checkpoint of any kind and resumed in a new process it ends as without a stop, every later checkpoint byte for byte. The one store
    /// the image does not keep (the laid layout a key gives, IslandImage.LaidLayoutsNotKept) is laid out again
    /// after a resume, so a resume may differ only where a later road of the island asks such a key again; here one is not
    /// kept at the last two stops and no later road asks it, so every stop is identical.
    /// </summary>
    [Fact]
    public void AnIslandWithStaircasesAndBridgesStoppedAtAnyKindOfCheckpointResumesInANewProcessToTheNetworkBuiltWithoutAStop()
    {
        var (checkpoints, whole) = Route(WithStructures, 0);
        Assert.True(whole.Staircases > 0, $"no staircase ({Kinds(checkpoints)})");
        Assert.True(whole.Bridges > 0, $"no bridge ({Kinds(checkpoints)})");
        Assert.True(checkpoints.Count >= 3, Kinds(checkpoints));

        // Each stop builds the rest of the island again: the first and the last of each kind of step, with and without a laid
        // layout that is not kept. A smaller island is stopped at every one of its steps.
        var stops = Enumerable.Range(1, checkpoints.Count).GroupBy(n => (checkpoints[n - 1].Phase, checkpoints[n - 1].LayoutsNotKept > 0))
            .SelectMany(kind => new[] { kind.First(), kind.Last() }).Distinct().OrderBy(n => n);
        var report = new List<string>();
        foreach (int stop in stops)
        {
            var (after, ended) = Route(WithStructures, stop);
            if (Differs(checkpoints, whole, stop, after, ended) is string d)
                report.Add($"stopped at checkpoint {stop} of {checkpoints.Count} ({checkpoints[stop - 1].Phase}, {checkpoints[stop - 1].LayoutsNotKept} laid layout(s) not kept): {d}");
        }
        Assert.True(report.Count == 0, string.Join("\n", report) + $"\nstaircases {whole.Staircases}, bridges {whole.Bridges}; " +
            string.Join(", ", checkpoints.Select(c => $"{c.Phase}/{c.LayoutsNotKept}")));
        // The store a checkpoint does not keep is reached here (a laid layout not kept at a stop) and no later road of this
        // island asks its key again, so its resumes are whole; an island whose later road does may differ from a build without a stop.
        Assert.Contains(checkpoints, c => c.LayoutsNotKept > 0);
    }

    /// <summary>The searches a later one goes on from (RoadPathfinder.Resumed.cs) are not in a checkpoint: a resumed island starts
    /// with none, and ends with the network it does with them, and without any.</summary>
    [Fact]
    public void AnIslandResumedWithoutTheSearchesItCouldGoOnFromEndsTheSame()
    {
        long resumed = 0;
        try
        {
            RoadPathfinder.t_leastResumed = int.MaxValue;
            var (checkpoints, whole) = Route(WithStructures, 0);
            Assert.Equal(0, s_resumed);
            RoadPathfinder.t_leastResumed = 1;
            // Without a stop, and stopped half way. The first and the last checkpoint of each kind of step are stopped at in
            // AnIslandWithStaircasesAndBridgesStoppedAtAnyKindOfCheckpointResumesInANewProcessToTheNetworkBuiltWithoutAStop.
            foreach (int stop in new[] { 0, (checkpoints.Count + 1) / 2 })
            {
                var (after, ended) = Route(WithStructures, stop);
                resumed += s_resumed;
                Assert.Null(Differs(checkpoints, whole, stop, after, ended));
            }
        }
        finally { RoadPathfinder.t_leastResumed = null; }
        Assert.True(resumed > 0, "no search went on from an earlier one");
    }

    /// <summary>Negative control: a resume that begins its stitch again (reading the network as it stands, not as the stitch
    /// read it when it began) is not the routing without a stop.</summary>
    [Fact]
    public void AResumeThatReadsTheStitchAgainIsCaught()
    {
        var (checkpoints, whole) = Route(0);
        int stop = checkpoints.FindIndex(c => c.Phase == RoadNetworkGenerator.IslandRoute.Phase.Stitch && c.StitchPair >= 1) + 1;
        Assert.True(stop > 0, Kinds(checkpoints));
        var (after, ended) = Route(stop, route => { route.Stitch = new RoadNetworkGenerator.Stitching(); return route; });
        bool same = whole.Points.SequenceEqual(ended.Points) && after.Count == checkpoints.Count &&
            Enumerable.Range(stop, after.Count - stop).All(i => checkpoints[i].Route.SequenceEqual(after[i].Route));
        Assert.False(same);
    }

    [Fact]
    public void ACheckpointOfAnotherCodecIslandOrCutShortIsRefused()
    {
        var (checkpoints, _) = Route(0);
        var c = checkpoints[checkpoints.Count - 1];
        var other = (byte[])c.Route.Clone(); other[0] ^= 1;
        Assert.Throws<System.IO.InvalidDataException>(() => RoadNetworkGenerator.IslandRoute.Decode(other));
        Assert.ThrowsAny<Exception>(() => RoadNetworkGenerator.IslandRoute.Decode(c.Route.Take(c.Route.Length - 1).ToArray()));
        Assert.Throws<System.IO.InvalidDataException>(() => RoadNetworkGenerator.IslandRoute.Decode(c.Route.Concat(new byte[] { 0 }).ToArray()));

        WithWorld(Plain, _ =>
        {
            var image = (byte[])c.Image.Clone(); image[0] ^= 1;
            Assert.Throws<System.IO.InvalidDataException>(() => IslandImage.Restore(Tag, image, Rules));
            Assert.Throws<System.IO.InvalidDataException>(() => IslandImage.Restore(Tag + 1, c.Image, Rules));
            Assert.Throws<System.IO.InvalidDataException>(() => IslandImage.Restore(Tag, c.Image.Concat(new byte[] { 0 }).ToArray(), Rules));
            // An image of records with other fields (another build's shape, CheckpointCodec.Shape) is not read field by field.
            var shape = (byte[])c.Image.Clone(); shape[8] ^= 1;
            Assert.Throws<System.IO.InvalidDataException>(() => IslandImage.Restore(Tag, shape, Rules));
            // What a refusal part way read goes with the island's forgetting by its tag.
            RoadNetworkGenerator.ForgetStagedIsland(Tag, _ => false);
            // Read into stores already holding the island: refused, never merged.
            IslandImage.Restore(Tag, c.Image, Rules);
            Assert.Throws<InvalidOperationException>(() => IslandImage.Restore(Tag, c.Image, Rules));
            return true;
        });
    }

    // ------------------------------------------- records kept field by field (CheckpointCodec.WriteFields)

    /// <summary>A value of <paramref name="t"/> no default has: every number counted up from one, every boolean true, every
    /// enum its last value, every list and array two such items, every nullable set, every record's kept fields filled so
    /// (CheckpointCodec.Kept: the fields made again stay unset), a staircase kit one of the build's.</summary>
    private static object? Filled(Type t, ref int n, int depth = 0)
    {
        Assert.True(depth < 12, $"{t} nests past the fill's depth");
        if (t == typeof(int)) return ++n;
        if (t == typeof(float)) return ++n + 0.25f;
        if (t == typeof(double)) return ++n + 0.5;
        if (t == typeof(long)) return (long)++n;
        if (t == typeof(short)) return (short)++n;
        if (t == typeof(byte)) return (byte)++n;
        if (t == typeof(bool)) return true;
        if (t == typeof(string)) return "s" + ++n;
        if (t == typeof(Vector2)) return new Vector2(++n, ++n);
        if (t == typeof(Vector3)) return new Vector3(++n, ++n, ++n);
        if (t == typeof(Vector2s)) return new Vector2s((short)++n, (short)++n);
        if (t == typeof(StairKit)) return StairKit.BlackMarble;
        if (t.IsEnum) { Array values = Enum.GetValues(t); return values.GetValue(values.Length - 1); }
        if (Nullable.GetUnderlyingType(t) is Type under) return Filled(under, ref n, depth + 1);
        if (t.IsArray)
        {
            Type item = t.GetElementType()!;
            var array = Array.CreateInstance(item, 2);
            for (int i = 0; i < 2; i++) array.SetValue(Filled(item, ref n, depth + 1), i);
            return array;
        }
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
        {
            var list = (System.Collections.IList)Activator.CreateInstance(t)!;
            for (int i = 0; i < 2; i++) list.Add(Filled(t.GetGenericArguments()[0], ref n, depth + 1));
            return list;
        }
        object o = CheckpointCodec.Uninitialized(t);
        foreach (FieldInfo f in CheckpointCodec.FieldsOf(t))
            if (CheckpointCodec.Kept(f)) f.SetValue(o, Filled(f.FieldType, ref n, depth + 1));
        return o;
    }

    /// <summary>Whether two values are the same field for field all the way down (floats bit for bit), naming the first that
    /// is not.</summary>
    private static string? Differs(Type t, object? a, object? b, string at)
    {
        if (a == null || b == null) return a == b ? null : at + ": one is unset";
        if (t == typeof(float)) return BitConverter.ToInt32(BitConverter.GetBytes((float)a), 0) == BitConverter.ToInt32(BitConverter.GetBytes((float)b), 0) ? null : at;
        if (t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(Vector2) || t == typeof(Vector3) || t == typeof(Vector2s))
            return a.Equals(b) ? null : $"{at}: {a} != {b}";
        if (t == typeof(StairKit)) return ReferenceEquals(a, b) ? null : at + ": another kit";
        if (Nullable.GetUnderlyingType(t) is Type under) return Differs(under, a, b, at);
        if (a is System.Collections.IList la && b is System.Collections.IList lb)
        {
            if (la.Count != lb.Count) return at + ": another count";
            Type item = t.IsArray ? t.GetElementType()! : t.GetGenericArguments()[0];
            for (int i = 0; i < la.Count; i++) if (Differs(item, la[i], lb[i], $"{at}[{i}]") is string d) return d;
            return null;
        }
        foreach (FieldInfo f in CheckpointCodec.FieldsOf(t))
        {
            if (!CheckpointCodec.Kept(f)) { if (f.GetValue(b) != null) return $"{at}.{f.Name}: made again, yet read back set"; continue; }
            if (Differs(f.FieldType, f.GetValue(a), f.GetValue(b), $"{at}.{f.Name}") is string d) return d;
        }
        return null;
    }

    private static byte[] Written<T>(T value)
    {
        using var stream = new System.IO.MemoryStream();
        using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) CheckpointCodec.WriteFields(w, value);
        return stream.ToArray();
    }

    private static T ReadBack<T>(byte[] bytes)
    {
        using var r = new System.IO.BinaryReader(new System.IO.MemoryStream(bytes), System.Text.Encoding.UTF8);
        T value = CheckpointCodec.ReadFields<T>(r);
        CheckpointCodec.End(r, "record");
        return value;
    }

    /// <summary>Every field of every record an island's image keeps field by field (a crossing with its ends, their deck flights,
    /// each flight's staircase plan with its pieces, clearances and cuts, the network points its ends raise), each set to a value
    /// no default has, reads back as written, and writes the same bytes again: a field added to any of them is kept too.</summary>
    [Theory]
    [InlineData(typeof(RoadCrossing))]
    [InlineData(typeof(StairRun))]
    [InlineData(typeof((RoadPitches.Pitch, string)))]
    [InlineData(typeof(WalkOn.Corridor))]
    [InlineData(typeof((Vector2, LocationWaysIn.Way)))]
    public void EveryFieldOfAKeptRecordReadsBackAsWritten(Type type)
    {
        int n = 0;
        object filled = Filled(type, ref n)!;
        MethodInfo write = typeof(IslandRouteTests).GetMethod(nameof(Written), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type);
        MethodInfo read = typeof(IslandRouteTests).GetMethod(nameof(ReadBack), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type);
        var bytes = (byte[])write.Invoke(null, new[] { filled })!;
        object back = read.Invoke(null, new object[] { bytes })!;
        Assert.Null(Differs(type, filled, back, type.Name));
        Assert.Equal(bytes, (byte[])write.Invoke(null, new[] { back })!);
        // The shape the image is stamped with reads every kind these hold (none it would refuse).
        CheckpointCodec.Shape(type);
    }

    private static readonly FieldInfo Crossings = typeof(RoadNetworkGenerator).GetField("m_roadCrossings", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly FieldInfo LaidDecks = typeof(RoadNetworkGenerator).GetField("m_laidDecks", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo KeepClear = typeof(RoadNetworkGenerator).GetMethod("KeepClearOfViaducts", BindingFlags.NonPublic | BindingFlags.Static)!;

    private static List<string> Decks() => ((System.Collections.IList)LaidDecks.GetValue(null)!).Cast<object>().Select(d => d.ToString()!).ToList();

    /// <summary>A hidden island's crossings come back whole from its image, and what later roads keep clear of them (its laid
    /// decks) is measured again by the one owner as it was when they were laid (RoadNetworkGenerator.KeepClearOfViaducts):
    /// a bridge met at both ends, one of them by a deck flight with its staircase plan and kit.</summary>
    [Fact]
    public void AHiddenIslandsCrossingsComeBackWithTheDecksLaterRoadsKeepClearOf()
    {
        WithWorld(Plain, world =>
        {
            RoadCrossing bridge = RoadCrossing.Between(new Vector2(200f, -8f), new Vector2(200f, 8f), 30f, new Vector2(200f, 0f), 4f, CrossingKind.Bridge);
            bridge.Kit = BridgeStructures.Kit.Undecided;
            bridge.Island = Tag;
            var plan = new StairPlan { Kit = StairKit.Stone.Name, Reached = true, Stairs = 3 };
            plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = StairKit.Stone.Stair, Position = new Vector3(200f, 41f, 12f) });
            var flight = new DeckFlight(new Vector2(200f, 14f), new Vector2(0f, -1f), 40f, plan, StairKit.Stone) { Short = 2 };
            bridge.FromEnd = new StructureEnds.End(new Vector2(200f, -8f), new Vector2(0f, 1f), 42f, 2);
            bridge.ToEnd = new StructureEnds.End(new Vector2(200f, 8f), new Vector2(0f, -1f), 42f, 0, flight: flight);
            bridge.FromRaised = new List<(RoadSpatialGrid.RoadPoint at, float to)> { (new RoadSpatialGrid.RoadPoint(new Vector2(200f, -12f), 4f, 41f), 42f) };
            var mine = new List<RoadCrossing> { bridge };
            ((List<RoadCrossing>)Crossings.GetValue(null)!).AddRange(mine);
            CrossIslandReads.On(Tag, () => KeepClear.Invoke(null, new object[] { mine, Rules }));
            List<string> decks = Decks();
            Assert.NotEmpty(decks);
            byte[] image = IslandImage.Capture(Tag);

            NewProcess(world, Plain);
            Assert.Empty(Decks());
            IslandImage.Restore(Tag, image, Rules);
            Assert.Equal(image, IslandImage.Capture(Tag));
            Assert.Equal(decks, Decks());
            RoadCrossing back = Assert.Single((List<RoadCrossing>)Crossings.GetValue(null)!);
            Assert.Null(Differs(typeof(RoadCrossing), bridge, back, "crossing"));
            Assert.Same(StairKit.Stone, back.ToEnd!.Value.Flight!.Kit);
            return true;
        });
    }

    /// <summary>The ledgers kept by island: each store, its entry's island field (by its place in the tuple).</summary>
    private static readonly (Type owner, string store, int island)[] Ledgers =
    {
        (typeof(RoadPitches), "s_stored", 0), (typeof(WalkOn), "s_corridors", 1),
        (typeof(LocationWaysIn), "s_roads", 2), (typeof(LocationWaysIn), "s_feet", 2),
    };

    private static System.Collections.IList Ledger((Type owner, string store, int island) l) =>
        (System.Collections.IList)l.owner.GetField(l.store, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

    /// <summary>A hidden island's pitches (in the order it spent them), walk-on corridors, ways in and feet come back from its
    /// image whole and in their order; another island's entries beside them are not its image's.</summary>
    [Fact]
    public void AHiddenIslandsPitchesCorridorsAndWaysInComeBackInTheirOrder()
    {
        WithWorld(Plain, world =>
        {
            int n = 0;
            var mine = new List<List<object>>();
            foreach (var l in Ledgers)
            {
                System.Collections.IList ledger = Ledger(l);
                Type entry = ledger.GetType().GetGenericArguments()[0];
                FieldInfo island = CheckpointCodec.FieldsOf(entry)[l.island];
                var kept = new List<object>();
                foreach (int tag in new[] { Tag, 0, Tag })
                {
                    object e = Filled(entry, ref n)!;
                    island.SetValue(e, tag);
                    ledger.Add(e);
                    if (tag == Tag) kept.Add(e);
                }
                mine.Add(kept);
            }
            byte[] image = IslandImage.Capture(Tag);

            NewProcess(world, Plain);
            foreach (var l in Ledgers) Ledger(l).Clear();
            IslandImage.Restore(Tag, image, Rules);
            Assert.Equal(image, IslandImage.Capture(Tag));
            for (int i = 0; i < Ledgers.Length; i++)
            {
                System.Collections.IList back = Ledger(Ledgers[i]);
                Type entry = back.GetType().GetGenericArguments()[0];
                Assert.Equal(mine[i].Count, back.Count);
                for (int k = 0; k < back.Count; k++) Assert.Null(Differs(entry, mine[i][k], back[k], $"{Ledgers[i].store}[{k}]"));
            }
            return true;
        });
    }
}
