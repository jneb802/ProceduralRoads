using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// What is remembered of a staircase (RoadStairRuns.FlightUnderOf) is read again where something it stands on or among changed near
/// it (StructureGround.ChangesNear), and only there; what is remembered is always what a fresh reading gives.
/// </summary>
[Collection("RoadStatics")]
public sealed class StaircasesNearChangesTests : IDisposable
{
    private const float Apart = 400f;
    private const int Island = 5;

    /// <summary>A slope 20 m up along z, with a dip a flight crosses, the same at every x.</summary>
    private sealed class Slope : WorldGenerator
    {
        public override float GetHeight(float x, float z) => Height(z);
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 91;
        internal static float Height(float z) => 40f + Mathf.Clamp(0.5f * z, 0f, 20f) - (z > 10f && z < 16f ? 3f : 0f);
    }

    private readonly ValheimWorldScope _scope = new ValheimWorldScope().WithNetwork(server: true);
    private readonly Slope _world = new();
    private readonly List<StairRun> _runs = new();
    private readonly List<StairRun> _dressed = new();
    private readonly Func<StairRun, WorldGenerator, Func<int, int, float>, StairSupport.Shortfall, bool, List<StructurePiece>> _dressing = StairStructures.Dressing;

    public StaircasesNearChangesTests()
    {
        _scope.WithWorld(_world).WithZoneSystem();
        RoadNetworkGenerator.Reset();
        for (int i = 0; i < 4; i++) _runs.Add(Added(i * Apart));
        StairStructures.Dressing = (run, world, finished, shortfall, shared) =>
        {
            lock (_dressed) _dressed.Add(run);
            return _dressing(run, world, finished, shortfall, shared);
        };
        Read();
        _dressed.Clear();
    }

    public void Dispose()
    {
        StairStructures.Dressing = _dressing;
        CrossIslandReads.Current = 0;
        CrossIslandReads.EndStaging();
        RoadNetworkGenerator.Reset();
        StructureGround.Rebuild();
        _scope.Dispose();
    }

    private static StairRun Laid(float x)
    {
        StairPlan plan = StairLayout.Build(new Vector2(x, 0f), new Vector2(x, 40f), (_, z) => Slope.Height(z));
        Assert.True(plan.Reached, plan.Reason);
        return StairRun.FromPlan(new Vector2(x, 0f), new Vector2(x, 40f), 2f, plan);
    }

    private static StairRun Added(float x)
    {
        StairRun run = Laid(x);
        StairStructures.Add(run);
        StairStructures.Settle(run, (_, z) => Slope.Height(z));
        StairStructures.MarkStanding(run);
        return run;
    }

    /// <summary>Every staircase's supports as they are remembered.</summary>
    private List<string> Read() => _runs.Select(run => string.Join(";", (RoadStairRuns.FlightUnderOf(run, _world, RoadRules.OfNetwork).Supports?.Boxes ?? Array.Empty<StairKeepOut.Box>())
        .Select(b => FormattableString.Invariant($"{b.Kind} {b.Centre.x:R},{b.Centre.y:R} {b.U.x:R},{b.U.y:R} {b.HalfU:R} {b.HalfV:R} {b.Low:R} {b.High:R}")))).ToList();

    /// <summary>The cells the staircases stand over, each with how many do.</summary>
    private static List<string> Cells()
    {
        var said = new List<string>();
        for (int x = -10; x <= 170; x++)
            for (int z = -10; z <= 20; z++)
                if (StairStructures.FlightsOver(x, z) is { } over) said.Add($"{x},{z}: {over.Count} {StairStructures.Standing(x, z)}");
        return said;
    }

    /// <summary>Only <paramref name="near"/> were read again, and what is remembered of every one is what a fresh reading gives.</summary>
    private void OnlyReadAgain(params StairRun[] near)
    {
        List<string> remembered = Read();
        Assert.Equal(near.OrderBy(r => r.From.x), _dressed.Distinct().OrderBy(r => r.From.x));
        Assert.Equal(near.Length, _dressed.Count);
        RoadStairRuns.ForgetFlightBodies();
        Assert.Equal(remembered, Read());
        _dressed.Clear();
    }

    private static List<GroundPin> Ground(float x, float z, float lower) =>
        Enumerable.Range(-3, 7).Select(i => new GroundPin(Mathf.RoundToInt(x) + i, Mathf.RoundToInt(z), Slope.Height(z) - lower)).ToList();

    private RoadSpatialGrid.PlannedPath Road(float x, float z) =>
        RoadSpatialGrid.PlanRoadPath(new List<Vector2> { new(x - 20f, z), new(x, z), new(x + 20f, z) }, 4f, _world, RoadRules.Plain)!;

    /// <summary>What a search dresses among places of its own is not shared with the network's plans being made meanwhile, nor theirs with it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASearchAmongItsOwnPlacesSharesNoDressing(bool searchFirst)
    {
        StairRun run = _runs[0];
        string Dressed() => string.Join(";", StairStructures.Dressing(run, _world, StructureGround.Vertices(_world, RoadRules.OfNetwork), new StairSupport.Shortfall(), false)
            .Select(p => FormattableString.Invariant($"{p.Kind} {p.Position.x:R},{p.Position.y:R},{p.Position.z:R}")));
        string Among()
        {
            using (RoadLocationProtection.UseKeepOutOverlay(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 20f), 30f) })) return Dressed();
        }
        string alone = Dressed(), among = Among();
        Assert.NotEqual(alone, among);
        using (StairStructures.DressedOnce())
        {
            if (searchFirst) Assert.Equal(among, Among());
            Assert.Equal(alone, Dressed());
            Assert.Equal(among, Among());
        }
        using (StairStructures.DressedOnce()) Assert.Equal(alone, Dressed());
    }

    [Theory]
    [InlineData(200f, -1)]
    [InlineData(Apart + 6f, 1)]
    public void AStructuresGroundHeldReadsOnlyTheStaircasesNearItAgain(float x, int near)
    {
        StructureGround.Hold(Ground(x, 13f, 1f));
        OnlyReadAgain(near < 0 ? Array.Empty<StairRun>() : new[] { _runs[near] });
        // Held ground made again as it is changes nothing; the structure gone, its ground goes, and those near it are read again.
        StructureGround.Rebuild();
        OnlyReadAgain(near < 0 ? Array.Empty<StairRun>() : new[] { _runs[near] });
        StructureGround.Rebuild();
        OnlyReadAgain();
    }

    /// <summary>A road with no structure of its own changes the ground beside it as one with a bridge does; taken back, it does again.</summary>
    [Theory]
    [InlineData(200f, -1, false)]
    [InlineData(2f * Apart + 24f, 2, false)]
    [InlineData(200f, -1, true)]
    [InlineData(2f * Apart + 24f, 2, true)]
    public void ARoadAppendedOrTakenBackReadsOnlyTheStaircasesNearItAgain(float x, int near, bool takenBack)
    {
        List<string> before = Read();
        StairRun[] again = near < 0 ? Array.Empty<StairRun>() : new[] { _runs[near] };
        if (!takenBack) RoadSpatialGrid.CommitAppend(new[] { Road(x, -8f) }, RoadSpatialGrid.RoadNetworkVersion);
        else
            Assert.Throws<InvalidOperationException>(() => RoadSpatialGrid.CommitAppend(new[] { Road(x, -8f) }, RoadSpatialGrid.RoadNetworkVersion, built: _ =>
            {
                Read(); // among the road, remembered
                _dressed.Clear();
                throw new InvalidOperationException("its structures fail");
            }));
        OnlyReadAgain(again);
        if (takenBack) Assert.Equal(before, Read());
    }

    /// <summary>The structures planned beside a road are planned again as it is built, and again as it is undone, and no others: the first zone
    /// built would save them as they were shaped without it, or round it. The rest are the very plans they were, and all are what planning them all afresh gives.</summary>
    [Theory]
    [InlineData(200f, -1)]
    [InlineData(2f * Apart + 24f, 2)]
    public void ARoadBuiltOrUndonePlansOnlyTheStructuresNearItAgain(float x, int near)
    {
        RoadNetworkCommitLog.Reset();
        List<StructurePiece> Planned(StairRun run) =>
            Enumerable.Range(-2, 24).SelectMany(x => Enumerable.Range(-3, 6).Select(z => new Vector2s(x, z)))
            .SelectMany(zone => StructurePlans.PlanFor(zone) ?? new()).Where(p => ReferenceEquals(p.Staircase, run)).ToList();
        static List<string> Said(IEnumerable<StructurePiece> pieces) =>
            pieces.Select(p => FormattableString.Invariant($"{p.Prefab} {p.Position.x:R},{p.Position.y:R},{p.Position.z:R} {p.YawDegrees:R}")).ToList();
        List<List<StructurePiece>> before = _runs.Select(Planned).ToList();
        Assert.All(before, pieces => Assert.NotEmpty(pieces));

        void OnlyNear(string when)
        {
            int made = KeptPlans.MadeForTests;
            List<List<StructurePiece>> now = _runs.Select(Planned).ToList();
            Assert.Equal((when, near < 0 ? 0 : 1), (when, KeptPlans.MadeForTests - made));
            for (int i = 0; i < _runs.Count; i++) Assert.Equal(i != near, ReferenceEquals(before[i][0], now[i][0]));
            StructurePlans.ForgetKept();
            StructurePlans.InvalidatePlans();
            Assert.Equal(now.Select(Said), _runs.Select(run => Said(Planned(run))));
            before = _runs.Select(Planned).ToList();
        }

        RoadNetworkGenerator.AppendManualRoad(new[] { Road(x, -8f) }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(), new Vector2(x, -8f),
            RoadSpatialGrid.RoadNetworkVersion, RoadRules.Plain);
        OnlyNear("built");
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.LatestRevertibleManualCommit()!.CommitId, RoadRules.Plain, out _, out string refused), refused);
        OnlyNear("undone");
    }

    /// <summary>A player's search reads what the staircases keep it out of once, however many roads are searched for between, and again only by a road
    /// laid near; what it reads is what a fresh reading gives.</summary>
    [Theory]
    [InlineData(200f, -1)]
    [InlineData(2f * Apart + 24f, 2)]
    public void OffTheIslandsOnlyTheStaircasesNearARoadAreReadAgain(float x, int near)
    {
        static string Said(StairKeepOut? bodies) => string.Join(";", (bodies?.Boxes ?? Array.Empty<StairKeepOut.Box>())
            .Select(b => FormattableString.Invariant($"{b.Kind} {b.Centre.x:R},{b.Centre.y:R} {b.HalfU:R} {b.HalfV:R} {b.Low:R} {b.High:R}")));
        List<string> Kept() => _runs.Select(run => Said(StairKeepOut.OfStaircase(run, _world, RoadRules.OfNetwork))).ToList();
        List<string> before = Kept();
        Assert.All(before, said => Assert.NotEmpty(said));
        _dressed.Clear();
        ManualRoads.ForgetSearch();
        Assert.Equal(before, Kept());
        Assert.Empty(_dressed);
        RoadSpatialGrid.CommitAppend(new[] { Road(x, -8f) }, RoadSpatialGrid.RoadNetworkVersion);
        ManualRoads.ForgetSearch();
        List<string> after = Kept();
        Assert.Equal(near < 0 ? Array.Empty<StairRun>() : new[] { _runs[near] }, _dressed.Distinct());
        Assert.Equal(_runs.Select(run => Said(StairKeepOut.StaircaseBodies(run, _world, RoadRules.OfNetwork))), after);
    }

    /// <summary>A road undone after it stood (RoadSpatialGrid.CommitRevert), or added and undone as a player's game is sent it
    /// (RoadSpatialGrid.TryApplyDeltaChain), changes the ground beside it as its append did.</summary>
    [Theory]
    [InlineData(200f, -1)]
    [InlineData(2f * Apart + 24f, 2)]
    public void ARoadUndoneReadsOnlyTheStaircasesNearItAgain(float x, int near)
    {
        List<string> before = Read();
        StairRun[] again = near < 0 ? Array.Empty<StairRun>() : new[] { _runs[near] };
        RoadSpatialGrid.CommitAppend(new[] { Road(x, -8f) }, RoadSpatialGrid.RoadNetworkVersion);
        OnlyReadAgain(again);
        NetworkDeltaCommit added = RoadNetworkCommitLog.GetCommits().Last();
        Assert.True(RoadSpatialGrid.CommitRevert(added.AddedCellPoints, added.RaisedPoints, added.AdditionIndex, added.AddedLength, new HashSet<Vector2s>(),
            out _, out string error), error);
        OnlyReadAgain(again);
        Assert.Equal(before, Read());
    }

    [Theory]
    [InlineData(200f, -1)]
    [InlineData(2f * Apart + 24f, 2)]
    public void ARoadSentToAPlayerReadsOnlyTheStaircasesNearItAgain(float x, int near)
    {
        Read();
        StairRun[] again = near < 0 ? Array.Empty<StairRun>() : new[] { _runs[near] };
        RoadSpatialGrid.CommitAppend(new[] { Road(x, -8f) }, RoadSpatialGrid.RoadNetworkVersion);
        NetworkDeltaCommit added = RoadNetworkCommitLog.GetCommits().Last();
        // The player's game: the network before it, then the road as sent.
        RoadSpatialGrid.Clear();
        Read();
        _dressed.Clear();
        Assert.True(RoadSpatialGrid.TryApplyDeltaChain(new[] { added }, added.PostVersion, out string? error), error);
        OnlyReadAgain(again);
    }

    /// <summary>A manual road's staircases taken back (StairStructures.Forget): those near them are read again, no other is, and the
    /// cells the rest stand over are the ones they would have had with every one read again.</summary>
    [Theory]
    [InlineData(200f, -1)]
    [InlineData(Apart + 12f, 1)]
    public void StaircasesTakenBackLeaveTheRestAsTheyWere(float x, int near)
    {
        List<string> before = Read(), cells = Cells();
        StairRun more = Added(x);
        Read();
        _dressed.Clear();
        StairStructures.Forget(new[] { more });
        Assert.Empty(_dressed);
        Assert.Equal(cells, Cells());
        Assert.Equal(before, Read());
        Assert.Equal(near < 0 ? Array.Empty<StairRun>() : new[] { _runs[near] }, _dressed);
        StairStructures.Replace(StairStructures.Runs.ToList());
        Assert.Equal(before, Read());
        Assert.Equal(cells, Cells());
        Assert.Equal(_runs, _dressed.Distinct().OrderBy(r => r.From.x));
    }

    /// <summary>An island built out of sight joins the network (near a staircase or far from every one), or is forgotten before it
    /// does, and is built again: only what stands near it is read again.</summary>
    [Theory]
    [InlineData(200f, -1)]
    [InlineData(Apart + 12f, 1)]
    public void AnIslandPublishedReadsOnlyTheStaircasesNearItAgain(float x, int near)
    {
        List<string> before = Read(), cells = Cells();
        for (int built = 0; built < 2; built++)
        {
            CrossIslandReads.Hide(Island);
            CrossIslandReads.On(Island, () => { StairRun run = Added(x); return run; });
            _dressed.Clear();
            Assert.Equal(before, Read());
            Assert.Empty(_dressed);
            if (built == 0)
            {
                StairStructures.ForgetOn(t => t == Island, _ => false, null, neverShown: true);
                CrossIslandReads.Discard(Island);
                Assert.Equal(before, Read());
                Assert.Equal(cells, Cells());
                Assert.Empty(_dressed);
            }
        }
        StairStructures.FoldStaged(Island);
        CrossIslandReads.Show(Island);
        OnlyReadAgain(near < 0 ? Array.Empty<StairRun>() : new[] { _runs[near] });
    }

    /// <summary>Islands stopped together are forgotten together, their roads and staircases with them: the network stands as it did
    /// before any was built, none of its staircases dressed again.</summary>
    [Fact]
    public void IslandsForgottenTogetherLeaveTheNetworkAsItWas()
    {
        RoadSpatialGrid.CommitAppend(new[] { Road(200f, -8f) }, RoadSpatialGrid.RoadNetworkVersion);
        List<string> before = Read(), cells = Cells();
        byte[] roads = RoadSpatialGrid.SerializeAllRoadPoints()!, stairs = StairStructures.Serialize();
        int version = RoadSpatialGrid.RoadNetworkVersion;
        var islands = new List<(int tag, Func<Vector2, bool> onLand, bool folded)>();
        foreach (var (tag, x) in new[] { (Island, 600f), (Island + 1, 1000f) })
        {
            CrossIslandReads.Hide(tag);
            CrossIslandReads.On(tag, () => { RoadSpatialGrid.CommitLevelled(new[] { new Vector2(x, -8f) }, new[] { 40f }, 4f); return Added(x); });
            islands.Add((tag, p => Mathf.Abs(p.x - x) < 50f, false));
        }
        _dressed.Clear();
        RoadNetworkGenerator.ForgetStagedIslands(islands);
        foreach (var (tag, _, _) in islands) CrossIslandReads.Discard(tag);
        Assert.Empty(_dressed);
        Assert.Equal(before, Read());
        Assert.Equal(cells, Cells());
        Assert.Equal(roads, RoadSpatialGrid.SerializeAllRoadPoints());
        Assert.Equal(stairs, StairStructures.Serialize());
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(4, CrossIslandReads.On(Island, () => StairStructures.Runs.Count));
    }

    /// <summary>The plans made again after a change dress only the staircases near it, and are the plans made with every one dressed.</summary>
    [Theory]
    [InlineData(200f, 0)]
    [InlineData(2f * Apart + 24f, 1)]
    public void ThePlansMadeAgainDressOnlyTheStaircasesNearAChange(float x, int near)
    {
        StairStructures.Dressing = _dressing;
        string[] first = Planned();
        RoadSpatialGrid.CommitAppend(new[] { Road(x, -8f) }, RoadSpatialGrid.RoadNetworkVersion);
        foreach (int dressed in new[] { near, 0 })
        {
            StructurePlans.InvalidatePlans();
            int before = StairStructures.Dressings;
            string[] again = Planned();
            Assert.Equal(dressed, StairStructures.Dressings - before);
            StructurePlans.ForgetKept();
            StructurePlans.InvalidatePlans();
            Assert.Equal(again, Planned());
            Assert.Equal(before + dressed + _runs.Count, StairStructures.Dressings);
            if (near == 0) Assert.Equal(first, again);
        }
    }

    /// <summary>A bridge is solved again for the plans where something near it changed, or the crossing itself did (its kit chosen, its site
    /// saved or let go of), and not for a change elsewhere or for whose island it is tagged; the plans are those made with every one solved.</summary>
    [Fact]
    public void ThePlansMadeAgainSolveOnlyTheBridgesAChangeTouches()
    {
        StairStructures.Dressing = _dressing;
        RoadNetworkGenerator.Reset();
        _scope.WithWorld(new River());
        RoadNetworkGenerator.MarkLocationsReady();
        var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-216, -300), Max = new Vector2(216, 300) };
        for (int x = -27; x <= 27; x++) for (int z = -37; z <= 37; z++) island.Cells.Add(new Vector2Int(x, z));
        ManualRoads.Commit(ManualRoads.Prepare(RoadRules.Plain, new[] { new Vector2(-100f, 0f), new Vector2(100f, 0f) }, false, new[] { island }), TestRecord.Current);
        RoadCrossing bridge = Assert.Single(RoadNetworkGenerator.GetRoadCrossings(), c => c.Kind == CrossingKind.Bridge);
        Planned();
        int Again()
        {
            StructurePlans.InvalidatePlans();
            int before = BridgeStructures.Solves;
            string[] planned = Planned();
            int solved = BridgeStructures.Solves - before;
            StructurePlans.ForgetKept();
            StructurePlans.InvalidatePlans();
            Assert.Equal(planned, Planned());
            return solved;
        }
        void Add(float z) => RoadSpatialGrid.CommitAppend(new[]
        {
            RoadSpatialGrid.PlanRoadPath(new List<Vector2> { new(60f, z), new(80f, z), new(100f, z) }, 4f, WorldGenerator.instance!, RoadRules.Plain)!,
        }, RoadSpatialGrid.RoadNetworkVersion);

        // The road's own pieces are saved: let go of, so each plan solves them.
        Assert.Equal(0, Again());
        BuiltBridges.Forget(BuiltBridges.Sites.ToList());
        Assert.InRange(Again(), 1, int.MaxValue);
        Assert.Equal(0, Again());
        Add(250f);
        Assert.Equal(0, Again());
        bridge.Island = 3;
        Assert.Equal(0, Again());
        bridge.Island = 0;
        Add(30f);
        Assert.InRange(Again(), 1, int.MaxValue);
        Assert.Equal(0, Again());
        // How roads are searched changes no structure; how they are laid does.
        RoadRules rules = RoadRules.Ambient;
        try
        {
            RoadRules.AmbientForTests = rules with { GenerateAllRoadsFirst = !rules.GenerateAllRoadsFirst, StairStall = rules.StairStall + 1 };
            Assert.Equal(0, Again());
            RoadRules.AmbientForTests = rules with { Weathered = !rules.Weathered };
            Assert.InRange(Again(), 1, int.MaxValue);
        }
        finally { RoadRules.AmbientForTests = rules; }
        Again();
        bridge.Width += 1f;
        Assert.InRange(Again(), 1, int.MaxValue);
    }

    /// <summary>Meadows at 33 m with a river 40 m wide and 11 m deep across x = 0.</summary>
    private sealed class River : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => Mathf.Abs(wx) > 300f || Mathf.Abs(wy) > 300f ? 0f : Mathf.Abs(wx) < 20f ? 22f : 33f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Abs(wx) < 40f ? Mathf.Clamp01(1f - Mathf.Abs(wx) / 40f) : 0f;
            width = weight > 0f ? 80f : 0f;
        }
        public override int GetSeed() => 78;
    }

    private static string[] Said(IEnumerable<StructurePiece> pieces) => pieces.Select(p =>
        FormattableString.Invariant($"{p.Kind} {p.Prefab} {p.Position.x:R},{p.Position.y:R},{p.Position.z:R} {p.YawDegrees:R}")).OrderBy(s => s, StringComparer.Ordinal).ToArray();

    private static string[] Planned() => Said(StructurePlans.PlannedZones.SelectMany(zone => StructurePlans.PlanFor(zone)!));

    /// <summary>The plans made: each staircase is dressed once for itself and for the posts of the one it meets, its pieces those it
    /// has dressed alone.</summary>
    [Fact]
    public void ThePlansDressEachStaircaseOnce()
    {
        // One more, carrying on from the first where it ends.
        StairPlan on = StairLayout.Build(new Vector2(0f, 40f), new Vector2(0f, 80f), (_, z) => 60f + 0.5f * (z - 40f));
        Assert.True(on.Reached, on.Reason);
        StairRun next = StairRun.FromPlan(new Vector2(0f, 40f), new Vector2(0f, 80f), 2f, on);
        StairStructures.Add(next);
        StairStructures.Dressing = _dressing;
        string[] alone = Said(StairStructures.Runs.SelectMany(run => StairStructures.PlanRun(run, _world)));
        StructurePlans.InvalidatePlans();
        int before = StairStructures.Dressings;
        string[] planned = Planned();
        Assert.Equal(StairStructures.Runs.Count, StairStructures.Dressings - before);
        Assert.NotEmpty(planned);
        Assert.Equal(alone, planned);
    }
}
