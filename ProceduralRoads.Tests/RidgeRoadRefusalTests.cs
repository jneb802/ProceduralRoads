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
/// A road along a ridge (RoadRidges.Find: the ground lower on both sides by more than RoadRidges.Depth over
/// RoadRidges.MinLength or more) is refused by the one list (RoadNetworkGenerator.AlongARidge, in RoadRefusal) where the
/// ridge re-route finds no way off it, on every path that asks the list: generation's final check, an approach's trial
/// (RoadNetworkGenerator.TrialBuilds), a staircase's end floor (BuiltRoadRefusal) and a marked manual road (rule 13). A
/// crest shorter than RoadRidges.MinLength is not a ridge and is built on every path.
/// </summary>
[Collection("RoadStatics")]
public sealed class RidgeRoadRefusalTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly IDisposable _grade = GradeCap.At(0.35f);
    private readonly int _retries = RoadNetworkGenerator.RidgeRetries;

    public RidgeRoadRefusalTests()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        NetworkCutoff.Forget();
    }

    private IDisposable? _earthwork;

    public void Dispose()
    {
        _earthwork?.Dispose();
        SetPathfinder(null);
        RoadRules.AmbientForTests = RoadRules.Ambient with { RidgeRetries = _retries };
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.Reset();
        NetworkCutoff.Forget();
        _grade.Dispose();
        _scope.Dispose();
    }

    private static void SetPathfinder(RoadPathfinder? pathfinder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, pathfinder);

    private static Island Everywhere()
    {
        var i = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-280, -280), Max = new Vector2(280, 280) };
        for (int x = -35; x <= 35; x++) for (int z = -35; z <= 35; z++) i.Cells.Add(new Vector2Int(x, z));
        return i;
    }

    /// <summary>
    /// Two plateaus in the sea joined by a crest along x = 0 from z = -<see cref="Half"/> to z = <see cref="Half"/>, climbing
    /// at 19% (the south plateau at 60 m, the north one as high as the crest's top): its flanks fall 1 in 1, so the ground
    /// 7 m out on each side stands 7 m under its top, and beyond 7.5 m out they drop into water 8 m deep. No way round it
    /// and no shelf on its flanks: the road from one plateau to the other rides it. A crest is natural ground: a road at its
    /// ground along it builds no ridge, and one on a natural draw's floor no trench
    /// (RoadRidges.Built). A <see cref="Drop"/> in its top (<see cref="Saddle"/>), its flanks falling from it as from the rest,
    /// is crossed by the road held to its grade on its own fill: that fill is the ridge the road builds. A negative drop is a
    /// bar across a draw, which the road cuts through: its cut is the trench. The search reads the ground at its cells' centres
    /// (RoadPathfinder.CellSize apart) and finds the crest whole there, so every path's road rides the drop as the planner lays it.
    /// </summary>
    private sealed class Crest : WorldGenerator
    {
        public readonly float Half;
        /// <summary>How far the crest's top stands lower at z (a saddle; negative: higher, a bar), but within half a metre of a
        /// search cell's centre (<see cref="AtACell"/>).</summary>
        public Func<float, float>? Drop;
        /// <summary>How far under the crest's top its flank stands this far out (the default: 1 in 1), and how far out it
        /// runs before the water.</summary>
        private readonly Func<float, float, float> _flank;
        private readonly float _out;
        private readonly Heightmap.Biome _biome;
        public Crest(float half, Func<float, float>? flank = null, float flankOut = 7.5f, Heightmap.Biome biome = Heightmap.Biome.Meadows)
            : this(half, flank == null ? null : (x, _) => flank(x), flankOut, biome) { }
        /// <summary>A crest whose flank this far out may change along it (<paramref name="flank"/> of how far out and z).</summary>
        public Crest(float half, Func<float, float, float>? flank, float flankOut, Heightmap.Biome biome)
        { Half = half; _flank = flank ?? ((x, _) => x); _out = flankOut; _biome = biome; }
        private float Top(float z) => 60f + 0.19f * Mathf.Clamp(z + Half, 0f, 2f * Half)
            - (Drop != null && Mathf.Abs(z) < Half && !AtACell(z) ? Drop(z) : 0f);
        /// <summary>Within half a metre of a search cell's centre along the road (RoadPathfinder.CellSize apart from z = 0).</summary>
        private static bool AtACell(float z) { float m = Mathf.Abs(z) % RoadPathfinder.CellSize; return m < 0.5f || m > RoadPathfinder.CellSize - 0.5f; }
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            bool plateau = Mathf.Abs(wy) >= Half && Mathf.Abs(wy) <= 120f && Mathf.Abs(wx) <= 60f;
            if (plateau) return Top(wy);
            if (Mathf.Abs(wy) < Half && Mathf.Abs(wx) <= _out) return Top(wy) - _flank(Mathf.Abs(wx), wy);
            return 22f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => _biome;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 79;
    }

    private static readonly Vector2 South = new(0f, -80f), North = new(0f, 80f);

    private WorldGenerator Begin(float half, Func<float, float>? flank = null, float flankOut = 7.5f) => Begin(new Crest(half, flank, flankOut));

    private WorldGenerator Begin(Crest world)
    {
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        _earthwork?.Dispose();
        _earthwork = StaticOverride.Set(() => RoadRules.AmbientForTests, RoadRules.Ambient with { EarthworkCap = RoadNetworkGenerator.DefaultEarthworkCap });
        RoadRules.AmbientForTests = RoadRules.Ambient with { RidgeRetries = 2 };
        return world;
    }

    private static float Ground(WorldGenerator world, Vector2 p) => BiomeBlendedHeight.GetBlendedHeight(p.x, p.y, world);

    /// <summary>The four paths' verdicts on the road from the south plateau to the north one: generation's (null where it
    /// built it, else its refusal), an approach trial's of the straight road along the crest (TrialBuilds: whether the road
    /// with it is built), a straight piece planned as a staircase's end floor plans its road and judged by the list
    /// with no more context (BuiltRoadRefusal), and a marked manual road's along the crest (null where it was planned, else its message);
    /// and the ridges of the end floor's piece.</summary>
    private (string? generation, bool trial, string? endFloor, string? manual, List<RoadRidges.Stretch> ridges) Verdicts(WorldGenerator world)
    {
        var finder = new RoadPathfinder(world, RoadRules.Ambient) { TerrainVarianceThreshold = 1000f, Meander = 0f, Fords = false, Bridges = false, Stairs = false };
        SetPathfinder(finder);
        bool generated = RoadNetworkGenerator.GenerateRoad(South, 0f, North, 0f, 4f, TestRecord.Current, "over the crest");
        string? generation = generated ? null : RoadSpatialGrid.LastRefusal ?? "refused";
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.MarkLocationsReady();
        var cells = new List<Vector2>();
        for (float z = South.y; z <= North.y + 1e-3f; z += RoadPathfinder.CellSize) cells.Add(new Vector2(0f, z));
        bool trial = RoadNetworkGenerator.TrialBuilds(finder, cells, South, 0f, North, 0f, false, false, false, false, RoadConstants.RoadWidth, 0f, 0f, TestRecord.Current);
        SetPathfinder(null);
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.MarkLocationsReady();

        var line = new List<Vector2>();
        for (float z = South.y; z <= North.y + 1e-3f; z += 2f) line.Add(new Vector2(0f, z));
        RoadSpatialGrid.PlannedPath? piece = RoadSpatialGrid.PlanRoadPath(line, RoadConstants.RoadWidth, world, RoadRules.Ambient);
        Assert.True(piece != null, "the straight piece along the crest was not planned: " + RoadSpatialGrid.LastRefusal);
        string? endFloor = RoadNetworkGenerator.BuiltRoadRefusal(new List<RoadSpatialGrid.PlannedPath> { piece! }, new List<RoadCrossing>(), out _, TestRecord.Current);
        var ridges = RoadNetworkGenerator.Ridges(new List<RoadSpatialGrid.PlannedPath> { piece! }, new List<RoadCrossing>(), TestRecord.Current).FindAll(st => st.Kind == RoadRidges.Kind.Ridge);

        // The marked road searched as generation's road was (RoadNetworkGenerator.NewFinder, every search's: no staircase,
        // ford or bridge bought), so it rides the crest and its refusal is the list's, not its search's.
        string? manual = null;
        RoadNetworkGenerator.ConfigureFinders(f => { f.TerrainVarianceThreshold = 1000f; f.Meander = 0f; f.Fords = false; f.Bridges = false; f.Stairs = false; });
        try { ManualRoads.Prepare(RoadRules.Ambient, new[] { South, new Vector2(0f, -40f), new Vector2(0f, 0f), new Vector2(0f, 40f), North }, false, new[] { Everywhere() }); }
        catch (Exception e) { manual = e.Message; }
        finally { RoadNetworkGenerator.ConfigureFinders(null); }
        return (generation, trial, endFloor, manual, ridges);
    }


    /// <summary>A crest (<see cref="Crest"/>, running on 15 m past the drop either way) whose top, over
    /// <paramref name="length"/> metres about z = 0, stands <paramref name="drop"/> metres lower, its ends a metre's fall: a
    /// saddle the road crosses on its own fill (negative: a bar the road cuts through), and <paramref name="notch"/> metres
    /// more within 1.5 m of z = 0 (a deeper notch of it).</summary>
    private static Crest Saddle(float length, float drop, Func<float, float>? flank = null, Heightmap.Biome biome = Heightmap.Biome.Meadows,
        float notch = 0f) =>
        new(length / 2f + 15f, flank, 7.5f, biome)
        { Drop = z => drop * Mathf.Clamp01(length / 2f + 1f - Mathf.Abs(z)) + (Mathf.Abs(z) <= 1.5f ? notch : 0f) };

    /// <summary>A draw's walls: the ground 3.5 m over the crest's top 7 m out on each side.</summary>
    private static float DrawWall(float x) => -x * 0.5f;

    private static string Said(RoadRidges.Stretch s) => FormattableString.Invariant($"a {s.Kind} of {s.Length:F1} m, {s.Worst:F2} m");

    /// <summary>
    /// A road held to its grade over a saddle 30 m long and 8 m deep in a crest climbing at 19%: it crosses on its own fill,
    /// over 4 m high, for more than 30 m, the ground lower on both sides. With no way off it every path refuses it for the
    /// ridge. (The 39.9 m ridge a road rode off a staircase's top in game, 7.14 m over the ground at 19%, was a natural
    /// crest's top at its ground, which is built: <see cref="ARoadAtItsGroundAlongANaturalCrestIsBuilt"/>.)
    /// </summary>
    [Fact]
    public void ARoadAlongALongRidgeIsRefusedOnEveryPath()
    {
        var (generation, trial, endFloor, manual, ridges) = Verdicts(Begin(Saddle(30f, 8f)));
        var ridge = Assert.Single(ridges);
        Assert.True(ridge.Length >= 30f && ridge.Worst > RoadRidges.Depth, Said(ridge));

        Assert.Equal(RoadNetworkGenerator.RidgeRoadRefusal, generation);
        Assert.False(trial, "the approach trial built the road along the ridge");
        Assert.True(endFloor != null && endFloor.StartsWith(RoadNetworkGenerator.RidgeRoadRefusal, StringComparison.Ordinal), endFloor ?? "the end floor's road passed");
        Assert.True(manual != null && manual.Contains(RoadNetworkGenerator.RidgeRoadRefusal), manual ?? "the marked road was planned");
    }

    /// <summary>
    /// A saddle 8 m long (<see cref="Low"/> deep): the road stands on its fill, the ground lower on both sides, over less than
    /// RoadRidges.MinLength of it, a blip, not a ridge. Every path builds it.
    /// </summary>
    [Fact]
    public void AShortCrestIsBuiltOnEveryPath()
    {
        var (generation, trial, endFloor, manual, ridges) = Verdicts(Begin(Saddle(8f, Low)));
        Assert.Empty(ridges);
        Assert.True(generation == null, generation);
        Assert.True(trial, "the approach trial refused the short crest");
        Assert.True(endFloor == null, endFloor);
        Assert.True(manual == null, manual);
    }

    /// <summary>
    /// A low ridge (the road in game rode one for more than 30 m with the ground 2.6 to 3.2 m under it on both sides, a
    /// causeway a player cannot step off): a saddle 20 m long and 5 m deep, the road on its own fill over RoadRidges.Depth
    /// and under 4 m. Every path refuses it for the ridge.
    /// </summary>
    [Fact]
    public void ARoadAlongTheLowLongRidgeOfTheWalkIsRefusedOnEveryPath()
    {
        var (generation, trial, endFloor, manual, ridges) = Verdicts(Begin(Saddle(20f, 5f)));
        var ridge = Assert.Single(ridges);
        Assert.True(ridge.Length >= RoadRidges.MinLength && ridge.Worst > RoadRidges.Depth && ridge.Worst < 4f, Said(ridge));
        Assert.Equal(RoadNetworkGenerator.RidgeRoadRefusal, generation);
        Assert.False(trial, "the approach trial built the road along the ridge");
        Assert.True(endFloor != null && endFloor.StartsWith(RoadNetworkGenerator.RidgeRoadRefusal, StringComparison.Ordinal), endFloor ?? "the end floor's road passed");
        Assert.True(manual != null && manual.Contains(RoadNetworkGenerator.RidgeRoadRefusal), manual ?? "the marked road was planned");
    }

    /// <summary>
    /// A road in a trench of its own: a bar 7 m high and 23 m long across a draw (its walls 3.5 m over the draw's floor 7 m out
    /// on each side), which the road held to its grade cuts through, under the ground on both sides by less than
    /// RoadRidges.TrenchMinDepth for more than RoadRidges.TrenchMinLength. A trench left after the re-route is refused like a
    /// ridge, on every path (it was searched round and then built anyway).
    /// </summary>
    [Fact]
    public void ARoadInALongTrenchIsRefusedOnEveryPath()
    {
        var world = Begin(Saddle(23f, -7f, DrawWall));
        var (generation, trial, endFloor, manual, _) = Verdicts(world);
        Assert.Equal(RoadNetworkGenerator.TrenchRoadRefusal, generation);
        Assert.False(trial, "the approach trial built the road in the trench");
        Assert.True(endFloor != null && endFloor.StartsWith(RoadNetworkGenerator.TrenchRoadRefusal, StringComparison.Ordinal), endFloor ?? "the end floor's road passed");
        Assert.True(manual != null && manual.Contains(RoadNetworkGenerator.TrenchRoadRefusal), manual ?? "the marked road was planned");
    }

    /// <summary>A ridge is judged with no earthwork cap set too: the verdict is the road's shape, not the cap's re-route.</summary>
    [Fact]
    public void ARoadAlongALongRidgeIsRefusedWithNoEarthworkCap()
    {
        var world = Begin(Saddle(30f, 8f));
        using var cap2 = StaticOverride.Set(() => RoadRules.AmbientForTests, RoadRules.Ambient with { EarthworkCap = 0f });
        var line = new List<Vector2>();
        for (float z = South.y; z <= North.y + 1e-3f; z += 2f) line.Add(new Vector2(0f, z));
        RoadSpatialGrid.PlannedPath? piece = RoadSpatialGrid.PlanRoadPath(line, RoadConstants.RoadWidth, world, RoadRules.Ambient);
        Assert.True(piece != null, "the straight piece along the crest was not planned: " + RoadSpatialGrid.LastRefusal);
        string? refused = RoadNetworkGenerator.BuiltRoadRefusal(new List<RoadSpatialGrid.PlannedPath> { piece! }, new List<RoadCrossing>(), out _, TestRecord.Current);
        Assert.True(refused != null && refused.StartsWith(RoadNetworkGenerator.RidgeRoadRefusal, StringComparison.Ordinal), refused ?? "built with no cap");
    }

    // In the Mistlands a ridge or trench that is not long is judged at 4 m
    // depth (RoadRules.Mistlands.Ridge, read through RoadRules.For), a long one at a player's height as everywhere.

    /// <summary>A length between RoadRidges.MinLength and RoadRidges.TrenchMinLength (15 m), metres: a fill or cut that long
    /// is a ridge or trench at a player's height, and not long in the Mistlands. A saddle a metre shorter is ridden for it.</summary>
    private static float ShortRidge => (RoadRidges.MinLength + RoadRidges.TrenchMinLength) / 2f;
    private static float ShortTrench => ShortRidge;
    /// <summary>A length just past RoadRidges.TrenchMinLength (24 m), metres: long in the Mistlands.</summary>
    private static float LongRidge => RoadRidges.TrenchMinLength + 4f;
    /// <summary>A low saddle's depth: the road crosses it on fill over a player's height and under 4 m.</summary>
    private const float Low = 5f;

    private static void Built((string? generation, bool trial, string? endFloor, string? manual, List<RoadRidges.Stretch> ridges) v)
    {
        Assert.True(v.generation == null, v.generation);
        Assert.True(v.trial, "the approach trial refused the road");
        Assert.True(v.endFloor == null, v.endFloor);
        Assert.True(v.manual == null, v.manual);
    }

    private static void Refused((string? generation, bool trial, string? endFloor, string? manual, List<RoadRidges.Stretch> ridges) v, string reason)
    {
        Assert.Equal(reason, v.generation);
        Assert.False(v.trial, "the approach trial built the road");
        Assert.True(v.endFloor != null && v.endFloor.StartsWith(reason, StringComparison.Ordinal), v.endFloor ?? "the end floor's road passed");
        Assert.True(v.manual != null && v.manual.Contains(reason), v.manual ?? "the marked road was planned");
    }

    /// <summary>A low ridge (the road on fill about 3 m over the ground on both sides) in the Mistlands, longer than
    /// RoadRidges.MinLength and shorter than RoadRidges.TrenchMinLength, on a road with no viaduct of its own: the
    /// Mistlands override holds only on a road with one (RoadRules.MistlandsRidgeViaductReach),
    /// so the global rule judges it and every path refuses it alike.</summary>
    [Fact]
    public void AShortLowRidgeInTheMistlandsWithoutAViaductIsRefusedOnEveryPath()
    {
        var v = Verdicts(Begin(Saddle(ShortRidge - 1f, Low, biome: Heightmap.Biome.Mistlands)));
        var ridge = Assert.Single(v.ridges);
        Assert.True(ridge.Worst < 4f, Said(ridge));
        Refused(v, RoadNetworkGenerator.RidgeRoadRefusal);
    }

    /// <summary>The same short low Mistlands ridge as a staircase's end floor judges its road (RoadStairRuns.RoadOnto: the
    /// piece judged apart from its road's crossings, BuiltRoadRefusal then SearchedRound): on a road with a viaduct of its
    /// own, the ridge is judged from that road's viaducts (RoadRidges.Judged) as the road's commit judges it, and so built;
    /// on a road with none it is judged as before.</summary>
    [Fact]
    public void AnEndFloorOnARoadWithAViaductOfItsOwnJudgesItsRidgeFromThatViaduct()
    {
        WorldGenerator world = Begin(Saddle(ShortRidge - 1f, Low, biome: Heightmap.Biome.Mistlands));
        var line = new List<Vector2>();
        for (float z = South.y; z <= North.y + 1e-3f; z += 2f) line.Add(new Vector2(0f, z));
        RoadSpatialGrid.PlannedPath? piece = RoadSpatialGrid.PlanRoadPath(line, RoadConstants.RoadWidth, world, RoadRules.Ambient);
        Assert.True(piece != null, "the straight piece along the crest was not planned: " + RoadSpatialGrid.LastRefusal);
        var plans = new List<RoadSpatialGrid.PlannedPath> { piece! };
        // The road's own viaduct, off this piece beside its south end, its kind stored as the network stores it.
        RoadCrossing viaduct = RoadCrossing.Between(new Vector2(-40f, -82f), new Vector2(-10f, -82f), 40f, new Vector2(-25f, -82f), 0f, CrossingKind.Bridge);
        viaduct.Kit = BridgeStructures.Kit.DvergrViaduct;
        viaduct.ValleyJump = true;
        var own = new List<RoadCrossing> { viaduct };

        string? alone = RoadNetworkGenerator.BuiltRoadRefusal(plans, new List<RoadCrossing>(), out _, TestRecord.Current) ?? RoadNetworkGenerator.SearchedRound(plans, out _, TestRecord.Current);
        string? withIts = RoadNetworkGenerator.BuiltRoadRefusal(plans, new List<RoadCrossing>(), out _, TestRecord.Current, ridgeCrossings: own)
            ?? RoadNetworkGenerator.SearchedRound(plans, out _, TestRecord.Current, own);
        Assert.True(withIts == null, withIts);
        if (RoadRules.Mistlands.Ridge!.Of(RoadRidges.Kind.Ridge).ViaductReach == null) Assert.True(alone == null, alone);
        else Assert.True(alone != null && alone.StartsWith(RoadNetworkGenerator.RidgeRoadRefusal, StringComparison.Ordinal), alone ?? "built without a viaduct");
    }

    /// <summary>The same low fill in the Mistlands at least RoadRidges.TrenchMinLength long: long, so judged at a player's
    /// height, and refused on every path.</summary>
    [Fact]
    public void ALongLowRidgeInTheMistlandsIsRefusedOnEveryPath()
    {
        var v = Verdicts(Begin(Saddle(LongRidge - 1f, Low, biome: Heightmap.Biome.Mistlands)));
        var ridge = Assert.Single(v.ridges);
        Assert.True(ridge.Length >= RoadRidges.TrenchMinLength && ridge.Worst < 4f, Said(ridge));
        Refused(v, RoadNetworkGenerator.RidgeRoadRefusal);
    }

    /// <summary>The short low ridge outside the Mistlands (Meadows): still a ridge at a player's height, refused on every
    /// path. The decision is the Mistlands' alone.</summary>
    [Fact]
    public void AShortLowRidgeOutsideTheMistlandsIsStillRefusedOnEveryPath()
    {
        var v = Verdicts(Begin(Saddle(ShortRidge - 1f, Low)));
        var ridge = Assert.Single(v.ridges);
        Assert.InRange(ridge.Length, RoadRidges.MinLength, RoadRidges.TrenchMinLength);
        Refused(v, RoadNetworkGenerator.RidgeRoadRefusal);
    }

    /// <summary>A short ridge in the Mistlands deeper than 4 m (a saddle 8 m deep, the road's fill over 4 m along it): a
    /// ridge at RoadRules.Mistlands.Ridge.Depth over RoadRidges.MinLength, as every ridge was at b72a57d6, refused on every
    /// path.</summary>
    [Fact]
    public void AShortDeepRidgeInTheMistlandsIsRefusedOnEveryPath()
    {
        var v = Verdicts(Begin(Saddle(ShortRidge - 1f, 8f, biome: Heightmap.Biome.Mistlands)));
        var ridge = Assert.Single(v.ridges);
        Assert.True(ridge.Worst > 4f, Said(ridge));
        Refused(v, RoadNetworkGenerator.RidgeRoadRefusal);
    }

    /// <summary>A trench of the road's own shorter than RoadRidges.TrenchMinLength, cut about 3 m through a bar across a draw,
    /// and over 4 m for 2 m of it (a deep notch): outside the Mistlands it is a trench (RoadRidges.TrenchMinDepth deep) and
    /// every path refuses it; in the Mistlands a trench is allowed to the earthwork cap (RoadRules.MistlandsTrenchDepth),
    /// on a road with no viaduct too, and every path builds it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AShortTrenchWithADeepNotchIsBuiltInTheMistlandsAndRefusedOutside(bool mistlands)
    {
        var v = Verdicts(Begin(Saddle(ShortTrench - 1f, -4.5f, DrawWall, mistlands ? Heightmap.Biome.Mistlands : Heightmap.Biome.Meadows, notch: -2.5f)));
        if (mistlands) Built(v);
        else Refused(v, RoadNetworkGenerator.TrenchRoadRefusal);
    }

    /// <summary>
    /// A trench of the road's own shorter than RoadRidges.TrenchMinLength, cut through a bar <paramref name="bar"/> metres high
    /// across a draw (about 4 m deep for 6 m, 5.3 m for 8 m), on a road with no viaduct: in
    /// the Mistlands every path builds one up to the earthwork cap (RoadRules.MistlandsTrenchDepth), and outside them every path
    /// refuses both. With a viaduct of the road's own (the stored-road check and the searched-round verdict) and as the offline
    /// gate and a bridge end's check of its steps ask it (no viaducts read), the verdict is the same. (A cut past the cap is the
    /// earthwork cap's refusal before it is a trench: the road's trench is no deeper than its own cut.)
    /// </summary>
    [Theory]
    [InlineData(true, 6f, true)]
    [InlineData(true, 8f, true)]
    [InlineData(false, 6f, false)]
    [InlineData(false, 8f, false)]
    public void AShortTrenchIsJudgedAlikeOnEveryPathWithAndWithoutAViaduct(bool mistlands, float bar, bool built)
    {
        WorldGenerator world = Begin(Saddle(ShortTrench - 1f, -bar, DrawWall, mistlands ? Heightmap.Biome.Mistlands : Heightmap.Biome.Meadows));
        var v = Verdicts(world);
        if (built) Built(v); else Refused(v, RoadNetworkGenerator.TrenchRoadRefusal);

        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.MarkLocationsReady();
        var line = new List<Vector2>();
        for (float z = South.y; z <= North.y + 1e-3f; z += 2f) line.Add(new Vector2(0f, z));
        RoadSpatialGrid.PlannedPath? piece = RoadSpatialGrid.PlanRoadPath(line, RoadConstants.RoadWidth, world, RoadRules.Ambient);
        Assert.True(piece != null, "the straight piece in the trench was not planned: " + RoadSpatialGrid.LastRefusal);
        var plans = new List<RoadSpatialGrid.PlannedPath> { piece! };
        RoadCrossing viaduct = RoadCrossing.Between(new Vector2(-40f, -82f), new Vector2(-10f, -82f), 40f, new Vector2(-25f, -82f), 0f, CrossingKind.Bridge);
        viaduct.Kit = BridgeStructures.Kit.DvergrViaduct;
        viaduct.ValleyJump = true;
        foreach (var own in new[] { new List<RoadCrossing>(), new List<RoadCrossing> { viaduct } })
        {
            string? stored = RoadNetworkGenerator.BuiltRoadRefusal(plans, new List<RoadCrossing>(), out _, TestRecord.Current, ridgeCrossings: own);
            string? searched = RoadNetworkGenerator.SearchedRound(plans, out _, TestRecord.Current, own);
            Assert.True(built == (stored == null), stored ?? "the stored road passed");
            Assert.True(built == (searched == null), searched ?? "the searched-round verdict passed");
        }
        Func<Vector2, float> ground = RoadNetworkGenerator.GroundBeforeRoads(world);
        Assert.Equal(built, RoadRidges.Find(plans, ground, TestRecord.Current, RoadNetworkGenerator.BiomeAt).Count == 0);
        Assert.Equal(built, RoadRidges.Find(plans, ground, RoadNetworkGenerator.BiomeAt, null, RoadSpatialGrid.JoinedAt(plans), TestRecord.Current).Count == 0);
    }

    /// <summary>A trench of the road's own in the Mistlands at least RoadRidges.TrenchMinLength long, under 4 m deep: long, so
    /// judged at a player's height, and refused on every path.</summary>
    [Fact]
    public void ALongTrenchInTheMistlandsIsRefusedOnEveryPath()
    {
        var v = Verdicts(Begin(Saddle(LongRidge - 1f, -7f, DrawWall, Heightmap.Biome.Mistlands)));
        Refused(v, RoadNetworkGenerator.TrenchRoadRefusal);
    }

    /// <summary>Natural ground: a draw 40 m long, its walls 3.5 m over its
    /// floor 7 m out, the road on its floor at its ground, the walls the ground's own: no trench, built on every path.</summary>
    [Fact]
    public void ARoadAtItsGroundOnANaturalDrawsFloorIsBuilt()
    {
        var v = Verdicts(Begin(half: 20f, DrawWall));
        Built(v);
    }

    /// <summary>Natural ground: a crest 50 m long climbing at 19%, its flanks 7 m under its top 7 m out (the shape of the 39.9 m
    /// ridge a road rode in game), the road on its top at its ground: no ridge, built on every path.</summary>
    [Fact]
    public void ARoadAtItsGroundAlongANaturalCrestIsBuilt()
    {
        var v = Verdicts(Begin(half: 25f));
        Built(v);
        Assert.Empty(v.ridges);
    }
}
