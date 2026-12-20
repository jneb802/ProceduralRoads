using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A set of islands built again with the rest of the network kept (RoadNetworkGenerator.IslandSet, KeepNetworkOff): two
/// islands apart in the ocean, the east one built again.
/// </summary>
public sealed class IslandSetRegenerationTests : IDisposable
{
    private sealed class TwoIslands : WorldGenerator
    {
        private static bool Land(float x, float z) => Math.Abs(z) < 400 && (Math.Abs(x + 1800) < 400 || Math.Abs(x - 1800) < 400);
        public override float GetHeight(float x, float z) => Land(x, z) ? 45f : -50f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            Land(x, z) ? Heightmap.Biome.Meadows : Heightmap.Biome.Ocean;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = width = 0; }
    }

    private readonly ValheimWorldScope scope = new();
    private readonly TestConfig config = new();
    private readonly int oldWorkers = RoadParallel.Configured;

    public IslandSetRegenerationTests()
    {
        scope.WithWorld(new TwoIslands()).WithZdos().WithZoneSystem().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        RoadNetworkGenerator.GenerateOnLoad = true;
        ProceduralRoadsPlugin.IslandRoadPercentage.Value = 100;
        RoadParallel.Configured = 2;
        foreach (var (name, x, z) in new[] { ("StartTemple", -1800f, 0f), ("WoodVillage1", -1600f, 150f), ("Eikthyrnir", 1750f, 0f), ("WoodVillage1", 1950f, 150f) })
            TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
            {
                m_position = new Vector3(x, 45f, z),
                m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(name), m_exteriorRadius = 12 },
            });
        RoadLifecycleManager.OnZoneSystemStart(ZoneSystem.instance!);
    }

    public void Dispose()
    {
        if (ZoneSystem.instance != null) RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance);
        RoadNetworkGenerator.Reset();
        RoadParallel.Configured = oldWorkers;
        config.Dispose();
        scope.Dispose();
    }

    private static readonly System.Reflection.FieldInfo[] PointFields =
        typeof(RoadSpatialGrid.RoadPoint).GetFields().Where(f => f.Name != "island").OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();

    /// <summary>The stored points on one side (west: x below 0), as records: every saved field, not the worker's tag.</summary>
    private static string[] Points(bool east) => RoadSpatialGrid.SnapshotAllRoadPoints()
        .Where(p => p.p.x > 0 == east)
        .Select(p => string.Join("|", PointFields.Select(f => FormattableString.Invariant($"{f.GetValue(p)}"))))
        .OrderBy(s => s, StringComparer.Ordinal).ToArray();

    private static string[] Starts(bool east) => RoadNetworkGenerator.GetRoadStartPoints()
        .Where(s => s.position.x > 0 == east).Select(s => s.ToString()).OrderBy(s => s, StringComparer.Ordinal).ToArray();

    private static int Laid(bool east) => RoadSpatialGrid.ReadLaidRoads().Count(r => r.Pieces.Any(p => p.Length > 0 && p[0].x > 0 == east));

    private static RoadNetworkGenerator.IslandSet East => RoadNetworkGenerator.IslandSet.Picked(found => found.Where(i => i.ContainsPoint(1800f, 0f)).ToList());

    /// <summary>The east island built again in a two-island network: the west island's roads stay exactly as they were, and the
    /// east island's are those a generation of the east island alone builds (no share of the kept roads, no read of them).</summary>
    [Fact]
    public void AnIslandSetBuiltAgainKeepsTheRestAndIsBuiltAsAGenerationOfItAlone()
    {
        // The east island alone, on a world with no network.
        Assert.True(RoadNetworkGenerator.RegenerateIslandAt(RoadRules.FromConfig(), new Vector3(1800f, 0f, 0f), out string alone), alone);
        string[] eastAlone = Points(east: true), eastAloneStarts = Starts(east: true);
        Assert.NotEmpty(eastAlone);
        Assert.Empty(Points(east: false));

        RoadNetworkGenerator.Reset();
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false), westStarts = Starts(east: false);
        int westLaid = Laid(east: false);
        Assert.NotEmpty(west);

        var told = new List<string>();
        var log = scope.CaptureLog();
        Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, told.Add, islands: East));
        RoadLifecycleManager.RunToEndForTests();

        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(west, Points(east: false));
        Assert.Equal(westStarts, Starts(east: false));
        Assert.Equal(westLaid, Laid(east: false));
        Assert.Equal(eastAlone, Points(east: true));
        Assert.Equal(eastAloneStarts, Starts(east: true));
        Assert.True(RoadNetworkPersistence.AllowsNetworkChanges);
        string kept = Assert.Single(log, l => l.Contains("Kept the road network off the 1 island(s) built again"));
        Assert.DoesNotContain("dropped 0 stored", kept);
        Assert.Contains($"kept {westStarts.Length} road(s)", kept);
    }

    /// <summary>A kept network survives its save and load: the network the set's regeneration published reads back the same.</summary>
    [Fact]
    public void AnIslandSetBuiltAgainSavesAndReadsBackTheSame()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, _ => { }, islands: East));
        RoadLifecycleManager.RunToEndForTests();
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        string[] west = Points(east: false), east = Points(east: true);
        int version = RoadSpatialGrid.RoadNetworkVersion;
        RoadLifecycleManager.OnPrepareSave();
        RoadNetworkGenerator.ResetData();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        Assert.Equal(west, Points(east: false));
        Assert.Equal(east, Points(east: true));
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
    }

    /// <summary>The laid roads' committed lengths on one side, in the laid order, summed as the network sums them.</summary>
    private static float LaidLength(bool east) =>
        RoadSpatialGrid.ReadLaidRoads().Where(r => r.Pieces.Any(p => p.Length > 0 && p[0].x > 0 == east)).Aggregate(0f, (sum, r) => sum + r.Length);

    /// <summary>Two sums of the same lengths, added in another order: equal to float rounding.</summary>
    private static void SameLength(float expected, float actual) =>
        Assert.True(Math.Abs(expected - actual) <= 0.05f, FormattableString.Invariant($"expected {expected} m, got {actual} m"));

    /// <summary>
    /// The network's length after an island set is built again (RoadSpatialGrid.ForgetOn): the kept roads' committed lengths
    /// plus the roads built again, known (not "unknown (legacy save)"), and still known after the network's save and load,
    /// and after a second set built on the loaded network.
    /// </summary>
    [Fact]
    public void AnIslandSetBuiltAgainKeepsTheNetworksLengthKnown()
    {
        // The east island alone: the length its roads add.
        Assert.True(RoadNetworkGenerator.RegenerateIslandAt(RoadRules.FromConfig(), new Vector3(1800f, 0f, 0f), out string alone), alone);
        float eastAlone = RoadSpatialGrid.CommittedPathLengthMeters!.Value;
        Assert.True(eastAlone > 0f);
        SameLength(eastAlone, LaidLength(east: true));

        RoadNetworkGenerator.Reset();
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        float whole = RoadSpatialGrid.CommittedPathLengthMeters!.Value;
        float west = LaidLength(east: false);
        Assert.True(west > 0f);
        SameLength(whole, west + LaidLength(east: true));

        Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, _ => { }, islands: East));
        RoadLifecycleManager.RunToEndForTests();
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(west, LaidLength(east: false));
        float rebuilt = Assert.NotNull(RoadSpatialGrid.CommittedPathLengthMeters);
        SameLength(west + eastAlone, rebuilt);
        Assert.False(float.IsNaN(RoadSpatialGrid.TotalRoadLength));
        Assert.DoesNotContain("unknown", RoadSpatialGrid.Statistics.LengthText());

        // Saved and read back: the same length, and each road's.
        var roads = RoadSpatialGrid.ReadLaidRoads().Select(r => r.Length).ToArray();
        RoadLifecycleManager.OnPrepareSave();
        RoadNetworkGenerator.ResetData();
        // As a world load reads it (RoadLifecycleManager's load: the read, then the network marked loaded).
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        Assert.Equal(BitConverter.GetBytes(rebuilt), BitConverter.GetBytes(RoadSpatialGrid.CommittedPathLengthMeters!.Value));
        Assert.Equal(roads, RoadSpatialGrid.ReadLaidRoads().Select(r => r.Length).ToArray());

        // The east island built again on the loaded network: the west island's roads kept, the length still known.
        string[] westPoints = Points(east: false);
        Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, _ => { }, islands: East));
        RoadLifecycleManager.RunToEndForTests();
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(westPoints, Points(east: false));
        Assert.Equal(west, LaidLength(east: false));
        SameLength(west + LaidLength(east: true), Assert.NotNull(RoadSpatialGrid.CommittedPathLengthMeters));
    }

    private static readonly Vector2s WestZone = ZoneSystem.GetZone(new Vector3(-1800f, 0f, 0f));
    private static readonly Vector3 WestPoint = new(-1800f, 0f, 0f), EastPoint = new(1800f, 0f, 0f);
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>road_regen_islands as the console runs it (RoadLifecycleManager.RegenerateIslands).</summary>
    private static string? RegenIslands(bool force, DateTime now, Vector3? at = null) =>
        RoadLifecycleManager.RegenerateIslands(RoadRules.FromConfig(), _ => { }, "road_regen_islands", force, now, at);

    /// <summary>
    /// road_regen_islands with no island named: the first run previews what it builds again and
    /// keeps and changes nothing; the same command again within the window builds every unexplored island again, and an
    /// explored island (one zone generated) stays exactly as it was.
    /// </summary>
    [Fact]
    public void RoadRegenIslandsPreviewsThenBuildsOnlyTheUnexploredIslandsAgain()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false), westStarts = Starts(east: false);
        int westLaid = Laid(east: false);
        Assert.NotEmpty(west);
        Assert.NotEmpty(Points(east: true));
        ZoneSystem.instance!.m_generatedZones.Add(WestZone);

        string? preview = RegenIslands(force: false, Now);
        Assert.StartsWith("Not run yet: road_regen_islands would build the roads of 1 unexplored island(s) again: island ", preview);
        Assert.Contains("1 partly and 0 fully explored island(s)", preview);
        Assert.Contains("Run the same command again within", preview);
        Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.Equal(west, Points(east: false));

        var log = scope.CaptureLog();
        Assert.Null(RegenIslands(force: false, Now.AddSeconds(5)));
        RoadLifecycleManager.RunToEndForTests();
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Single(log, l => l.Contains("Kept the road network off the 1 island(s) built again"));
        Assert.Equal(west, Points(east: false));
        Assert.Equal(westStarts, Starts(east: false));
        Assert.Equal(westLaid, Laid(east: false));
        Assert.NotEmpty(Points(east: true));
        // Generated under the network it replaces, nobody built there: the new network carries it, so what is
        // still owed there finishes. The explored island's roads stay as they were all the same.
        Assert.False(NetworkCutoff.Excludes(WestZone), "a zone of the previous network's, nobody built in, was left as it is");
    }

    /// <summary>road_regen_islands x z: only the island there is built again, the other (unexplored too) kept as it is.</summary>
    [Fact]
    public void RoadRegenIslandsAtAPointBuildsOnlyThatIslandAgain()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false), westStarts = Starts(east: false);
        string? preview = RegenIslands(force: false, Now, EastPoint);
        Assert.StartsWith("Not run yet: road_regen_islands would build the roads of 1 unexplored island(s) again: island ", preview);
        Assert.False(RoadLifecycleManager.IsGenerating);

        var log = scope.CaptureLog();
        Assert.Null(RegenIslands(force: true, Now, EastPoint));
        RoadLifecycleManager.RunToEndForTests();
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Single(log, l => l.Contains("Kept the road network off the 1 island(s) built again"));
        Assert.Equal(west, Points(east: false));
        Assert.Equal(westStarts, Starts(east: false));
        Assert.NotEmpty(Points(east: true));
    }

    /// <summary>An explored island is always refused, named or not, with its reason, and nothing changes; with every island
    /// explored, the command has nothing to build again.</summary>
    [Fact]
    public void RoadRegenIslandsRefusesAnExploredIsland()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false), east = Points(east: true);
        ZoneSystem.instance!.m_generatedZones.Add(WestZone);
        foreach (bool force in new[] { false, true })
        {
            string? refused = RegenIslands(force, Now, WestPoint);
            Assert.StartsWith("Not built again: island ", refused);
            Assert.Contains("has 1 of its", refused);
            Assert.Contains("An explored island is never built again", refused);
        }
        ZoneSystem.instance.m_generatedZones.Add(ZoneSystem.GetZone(EastPoint));
        string? none = RegenIslands(force: true, Now);
        Assert.StartsWith("No island to build again: 0 unexplored island(s)", none);
        Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.Equal(west, Points(east: false));
        Assert.Equal(east, Points(east: true));
    }

    /// <summary>Replace-all is the developer's only: the word replaceall is read only with the
    /// developer commands on, anywhere among the words; without them it is an unknown word. road_generate over a network
    /// refuses and points to road_regen_islands; only its developer form replaces the network.</summary>
    [Fact]
    public void ReplaceAllIsTheDevelopersOnly()
    {
        foreach (string[] words in new[] { new[] { "100", "200", "replaceall" }, new[] { "replaceall", "100", "200" }, new[] { "100", "200", "replaceall", "force" } })
        {
            Assert.Equal("unknown word 'replaceall'", ExistingWorldFirstLoad.ReadCommand(words, developer: false, out _, out _, out bool none, out _));
            Assert.False(none);
            Assert.Null(ExistingWorldFirstLoad.ReadCommand(words, developer: true, out _, out _, out bool replaceAll, out List<string> rest));
            Assert.True(replaceAll);
            Assert.Equal(new[] { "100", "200" }, rest);
        }
        Assert.Null(ExistingWorldFirstLoad.ReadCommand(new[] { "100", "200", "force" }, developer: false, out _, out bool forced, out bool plain, out _));
        Assert.True(forced);
        Assert.False(plain);

        Assert.Null(RoadLifecycleManager.GenerateOverNetworkRefused(replaceAll: false));
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        Assert.Equal(RoadLifecycleManager.GenerateOverNetworkText, RoadLifecycleManager.GenerateOverNetworkRefused(replaceAll: false));
        Assert.Contains("road_regen_islands", RoadLifecycleManager.GenerateOverNetworkText);
        Assert.Null(RoadLifecycleManager.GenerateOverNetworkRefused(replaceAll: true));
    }

    /// <summary>The one check of which picked islands are built again (IslandSet.Chosen): a picked island the whole-world
    /// selection does not choose keeps its roads.</summary>
    [Fact]
    public void OnlyThePickedIslandsTheSelectionChoosesAreBuiltAgain()
    {
        var a = new Island { Id = 1 };
        var b = new Island { Id = 2 };
        var c = new Island { Id = 3 };
        var chosen = RoadNetworkGenerator.IslandSet.Chosen(new[] { a, b }, new[] { b, c }, out string? kept);
        Assert.Equal(new[] { b }, chosen);
        Assert.Contains("1 island(s)", kept);
        Assert.EndsWith(": 1", kept);
        Assert.Empty(RoadNetworkGenerator.IslandSet.Chosen(new[] { a }, new Island[0], out _));
        Assert.Equal(new[] { a }, RoadNetworkGenerator.IslandSet.Chosen(new[] { a }, new[] { a }, out string? none));
        Assert.Null(none);
    }

    /// <summary>A manual road on an unexplored island: road_regen_islands refuses the island (it is kept, the road a player
    /// asked for with it), and building the other island again keeps the manual road as it was, still manual.</summary>
    [Fact]
    public void AManualRoadOnAnUnexploredIslandSurvivesTheIslandsRegeneration()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        RoadNetworkGenerator.MarkLocationsReady();
        ManualRoads.Commit(ManualRoads.Prepare(RoadRules.FromConfig(), new[] { new Vector2(1700f, -250f), new Vector2(1900f, -250f) }, false), RoadRules.FromConfig());
        Assert.Contains(RoadSpatialGrid.ReadLaidRoads(), r => r.Manual);
        string[] east = Points(east: true);

        string? refused = RegenIslands(force: true, Now, EastPoint);
        Assert.Contains("1 manual road(s)", refused);
        Assert.Equal(east, Points(east: true));

        Assert.Null(RegenIslands(force: true, Now));
        RoadLifecycleManager.RunToEndForTests();
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(east, Points(east: true));
        var manual = Assert.Single(RoadSpatialGrid.ReadLaidRoads(), r => r.Manual);
        // Its length counts with the kept roads' in the network's (RoadSpatialGrid.ForgetOn).
        Assert.True(manual.Length > 0f);
        Assert.NotNull(RoadSpatialGrid.CommittedPathLengthMeters);
        SameLength(RoadSpatialGrid.ReadLaidRoads().Aggregate(0f, (sum, r) => sum + r.Length), RoadSpatialGrid.CommittedPathLengthMeters!.Value);
    }

    /// <summary>
    /// What stands over the water of a crossing on an island built again goes with the crossing (KeepNetworkOff, through
    /// ForgetNetworkOn): a kept network is untagged and forgotten by place, and a ford's or bridge's span, its road points and
    /// a staircase or pitch off it stand on no island's land. Here the east island's network has a ford from its shore out over
    /// the sea (one bank on its land), with a road point, a staircase and a pitch over the water; building the east island
    /// again leaves none of them behind, and the west island's roads stay as they were.
    /// </summary>
    [Fact]
    public void AnIslandBuiltAgainTakesItsCrossingsSpanWithIt()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false);
        const float marker = 777f;
        Vector2 bank = new(1450f, 0f), far = new(1100f, 0f), over = new(1150f, 0f);
        ((List<RoadCrossing>)RoadNetworkGenerator.GetRoadCrossings()).Add(new RoadCrossing
            { Kind = CrossingKind.Ford, FromBank = bank, ToBank = far, Center = (bank + far) * 0.5f, Width = Vector2.Distance(bank, far) });
        RoadSpatialGrid.CommitLevelled(new[] { over }, new[] { 0f }, RoadConstants.RoadWidth);
        StairStructures.Add(new StairRun { From = over, To = far, Width = RoadConstants.RoadWidth });
        RoadPitches.Record(new[] { new RoadPitches.Pitch(new List<Vector2> { far, over, new(1200f, 0f) }, marker, 0.5f) });
        Assert.Contains(RoadSpatialGrid.SnapshotAllRoadPoints(), p => Vector2.Distance(p.p, over) < 1f);

        Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, _ => { }, islands: East));
        RoadLifecycleManager.RunToEndForTests();

        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(west, Points(east: false));
        Assert.DoesNotContain(RoadNetworkGenerator.GetRoadCrossings(), c => c.FromBank == bank);
        Assert.DoesNotContain(RoadSpatialGrid.SnapshotAllRoadPoints(), p => p.p.x > 1000f && p.p.x < 1300f);
        Assert.DoesNotContain(StairStructures.Runs, run => run.From == over);
        Assert.NotEqual(marker, RoadPitches.Stored().longest);
    }

    /// <summary>
    /// A road of an island built again goes with every record it holds, wherever they stand (RoadSpatialGrid.GoesWithItsRoad):
    /// here an east road runs from its land out past the island's last land cell (its points at x under 1392, nearest a water
    /// cell, as a beach's band over the shallow line or a bank walked off its path cell can be) to a crossing whose banks both
    /// stand there. By place alone neither the points nor the crossing were the island's and both were kept, stubs and a
    /// second bridge beside the new roads; with their road they go.
    /// </summary>
    [Fact]
    public void AnIslandBuiltAgainTakesItsRoadsPointsAndCrossingsOffItsLandWithThem()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false);
        var line = new List<Vector2>();
        for (float x = 1500f; x >= 1388f; x -= 2f) line.Add(new Vector2(x, 0f));
        var plan = new RoadSpatialGrid.PlannedPath(line, line.Select(_ => 45f).ToList(), new List<RoadPointDebugInfo>(), 4, 112f, false);
        RoadSpatialGrid.RecordLaid(new[] { plan }, committed: RoadSpatialGrid.CommitRoad(new List<RoadSpatialGrid.PlannedPath> { plan }, ownChecked: true));
        Vector2 bank = new(1388f, 0f), far = new(1300f, 0f);
        ((List<RoadCrossing>)RoadNetworkGenerator.GetRoadCrossings()).Add(new RoadCrossing
            { Kind = CrossingKind.Ford, FromBank = bank, ToBank = far, Center = (bank + far) * 0.5f, Width = Vector2.Distance(bank, far) });
        static bool OffLand(RoadSpatialGrid.RoadPoint p) => p.p.x > 1350f && p.p.x < 1392f && Mathf.Abs(p.p.y) < 1f;
        Assert.Contains(RoadSpatialGrid.SnapshotAllRoadPoints(), OffLand);
        Island eastIsland = Assert.Single(RoadIslandDetector.Detect(WorldGenerator.instance!), i => i.ContainsPoint(1800f, 0f));
        Assert.False(eastIsland.ContainsPoint(bank.x, bank.y));
        Assert.False(eastIsland.ContainsPoint(1390f, 0f));

        Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, _ => { }, islands: East));
        RoadLifecycleManager.RunToEndForTests();

        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(west, Points(east: false));
        Assert.DoesNotContain(RoadNetworkGenerator.GetRoadCrossings(), c => c.FromBank == bank);
        Assert.DoesNotContain(RoadSpatialGrid.SnapshotAllRoadPoints(), OffLand);
    }
    /// <summary>
    /// A bridge from the island built again (east) lands on a kept island's bank (west), where the kept island's road starts:
    /// the bridge goes with its east bank, and what stands over its water a road wide goes with it, but the kept road at the
    /// bridge head is judged by its own land, not the span's corridor (RoadSpatialGrid.Going): it keeps every point, its laid
    /// record and length, and the staircase and pitch on it beside the bank.
    /// </summary>
    [Fact]
    public void AKeptIslandsRoadAtABridgeHeadKeepsEveryPointItsLengthAndItsStairs()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        const float marker = 555f;
        var line = new List<Vector2>();
        for (float x = -1600f; x <= -1402f; x += 2f) line.Add(new Vector2(x, 0f));
        var plan = new RoadSpatialGrid.PlannedPath(line, line.Select(_ => 45f).ToList(), new List<RoadPointDebugInfo>(), 4, 198f, false);
        RoadSpatialGrid.RecordLaid(new[] { plan }, committed: RoadSpatialGrid.CommitRoad(new List<RoadSpatialGrid.PlannedPath> { plan }, ownChecked: true));
        Vector2 eastBank = new(1402f, 0f), westBank = new(-1402f, 0f);
        ((List<RoadCrossing>)RoadNetworkGenerator.GetRoadCrossings()).Add(new RoadCrossing
            { Kind = CrossingKind.Bridge, FromBank = eastBank, ToBank = westBank, Center = (eastBank + westBank) * 0.5f, Width = Vector2.Distance(eastBank, westBank) });
        StairStructures.Add(new StairRun { From = new Vector2(-1404f, 0f), To = new Vector2(-1440f, 0f), Width = RoadConstants.RoadWidth });
        RoadPitches.Record(new[] { new RoadPitches.Pitch(new List<Vector2> { new(-1406f, 0f), new(-1404f, 0f), new(-1403f, 0f) }, marker, 0.5f) });
        string[] west = Points(east: false);
        int westLaid = Laid(east: false);
        float westLength = RoadSpatialGrid.ReadLaidRoads().Where(r => r.Pieces.Any(p => p.Length > 0 && p[0].x < 0)).Sum(r => r.Length);

        Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, _ => { }, islands: East));
        RoadLifecycleManager.RunToEndForTests();

        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.DoesNotContain(RoadNetworkGenerator.GetRoadCrossings(), c => c.FromBank == eastBank);
        Assert.Equal(west, Points(east: false));
        Assert.Equal(westLaid, Laid(east: false));
        Assert.Equal(westLength, RoadSpatialGrid.ReadLaidRoads().Where(r => r.Pieces.Any(p => p.Length > 0 && p[0].x < 0)).Sum(r => r.Length));
        Assert.Contains(StairStructures.Runs, run => run.From == new Vector2(-1404f, 0f));
        Assert.Equal(marker, RoadPitches.Stored().longest);
    }
}
