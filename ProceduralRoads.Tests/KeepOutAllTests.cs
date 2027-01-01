using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// One keep-out for every staircase's walk, whichever is laid first
/// (StairKeepOut.ForWalk, the one source of bodies). A road staircase searched up or down, keeps its walk out of every
/// structure body as a deck flight does (StairLayout.KeptOut, read by Route.LanesAllowed and WedgeAllowed); a staircase laid before
/// is a body by its supports, walk and railings (StairKeepOut.OfStaircase); a structure laid after a staircase may not stand in its
/// walk (StairKeepOut.StructureRefusal). Railings may still cross bodies.
/// </summary>
public sealed class KeepOutAllTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public KeepOutAllTests()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        StairLayout.KeptOut = null;
        StairKeepOut.RoadCrossings = null;
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    /// <summary>A slope rising 0.6 m a metre toward +z, too steep for road: a straight staircase climbs it.</summary>
    private static float Ramp(float x, float z) => 40f + 0.6f * Mathf.Clamp(z, 0f, 30f);

    private sealed class RampWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => Ramp(wx, wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override int GetSeed() => 93;
    }

    private static readonly Vector2 Foot = new(0f, 0f), Top = new(0f, 26f);

    private static StairPlan Up(float width, StairKeepOut? keepOut)
    {
        StairKeepOut? was = StairLayout.KeptOut;
        StairLayout.KeptOut = keepOut;
        try { return StairLayout.Build(Foot, Top, Ramp, width: width); }
        finally { StairLayout.KeptOut = was; }
    }

    private static StairPlan Down(float width, StairKeepOut? keepOut)
    {
        StairKeepOut? was = StairLayout.KeptOut;
        StairLayout.KeptOut = keepOut;
        try { return StairLayout.BuildDown(new StairContinuation(Top, 180f, Ramp(Top.x, Top.y), StairPieceKind.Landing, 1), Foot, Ramp, width: width); }
        finally { StairLayout.KeptOut = was; }
    }

    /// <summary>A piece of <paramref name="prefab"/> laid as <paramref name="kind"/>, its body's middle at the middle of <paramref name="walk"/>.</summary>
    private static StructurePiece InTheWalk(StructurePieceKind kind, string prefab, StairClearance walk, float yaw = 0f)
    {
        Assert.True(BuriedPieces.BoundsOf(prefab, out Vector3 min, out Vector3 max), prefab);
        Vector3 mid = (min + max) * 0.5f;
        Vector2 x = StairLayout.Right(yaw), z = StairLayout.Forward(yaw);
        Vector2 off = x * mid.x + z * mid.z;
        return new StructurePiece { Kind = kind, Prefab = prefab, Position = new Vector3(walk.Centre.x - off.x, walk.Centre.y - mid.y, walk.Centre.z - off.y), YawDegrees = yaw };
    }

    /// <summary>The walking box nearest the middle of the straight climb.</summary>
    private static StairClearance Middle(StairPlan plan) => plan.Clearances.OrderBy(c => Mathf.Abs(c.Centre.z - 13f) + Mathf.Abs(c.Centre.x)).First();

    private static List<string> Laid(StairPlan plan) =>
        plan.Pieces.Select(p => FormattableString.Invariant($"{p.Kind} {p.Prefab} {p.Position.x:R} {p.Position.y:R} {p.Position.z:R} {p.YawDegrees:R}")).ToList();

    /// <summary>(a) A road staircase beside a bridge's beam, climbed up and searched down: laid with no keep-out its walk
    /// runs through the beam; kept out, the search weaves round it, every walking box clear, or reaches nothing (refused): never through it.</summary>
    [Theory]
    [InlineData(4f, false)]
    [InlineData(4f, true)]
    public void ARoadStaircaseBesideABridgeBeamWeavesOrIsRefused(float width, bool down)
    {
        StairPlan before = down ? Down(width, null) : Up(width, null);
        Assert.True(before.Reached, before.Reason);
        StairClearance walk = Middle(before);
        // A beam across the climb, its middle in the walk.
        StairKeepOut? beam = StairKeepOut.OfPieces(new[] { InTheWalk(StructurePieceKind.Beam, "wood_beam", walk, walk.YawDegrees + 90f) });
        Assert.NotNull(beam);
        Assert.True(beam!.CountMet(before.Clearances) > 0, "the staircase laid with no keep-out must walk through the beam");
        Assert.StartsWith(StairKeepOut.Said(StructurePieceKind.Beam), RoadStairRuns.Blocked(before, new RampWorld(), out RoadStairRuns.Refusal why, TestRecord.Current, ground: Ramp, keepOut: beam));
        Assert.Equal(RoadStairRuns.Refusal.InAStructure, why);

        StairPlan woven = down ? Down(width, beam) : Up(width, beam);
        Assert.True(!woven.Reached || beam.CountMet(woven.Clearances) == 0, "a staircase kept out never walks through the beam");
        Assert.True(woven.Reached, "on an open ramp it weaves round: " + woven.Reason);
        Assert.NotEqual(Laid(before), Laid(woven));
    }

    /// <summary>(c) Two staircases never share walk space: a staircase laid before (in the network) is a body by its walk
    /// (StairKeepOut.OfStaircase, its stored walking boxes); a second laid over the same ground keeps out of it,
    /// and the road's check (RoadStairRuns.Blocked, which reads ForWalk itself) refuses the one that shares it.</summary>
    [Fact]
    public void TwoStaircasesNeverShareWalkSpace()
    {
        const float width = 4f;
        var world = new RampWorld();
        _scope.WithWorld(world);
        StairPlan first = Up(width, null);
        Assert.True(first.Reached, first.Reason);
        StairRun laid = StairRun.FromPlan(Foot, Top, width, first);
        StairStructures.Add(laid);
        StairKeepOut? bodies = StairKeepOut.ForWalk(world, null, null, out string parts, TestRecord.Current);
        Assert.NotNull(bodies);
        Assert.NotEqual("", parts);
        Assert.Contains(bodies!.Boxes, b => b.From == StairKeepOut.Source.Walk);
        // The same staircase again shares every walking box: refused, saying whose.
        string refused = RoadStairRuns.Blocked(first, world, out RoadStairRuns.Refusal why, TestRecord.Current, ground: Ramp);
        Assert.StartsWith(StairKeepOut.InAWalk, refused);
        Assert.Equal(RoadStairRuns.Refusal.InAStructure, why);
        // Laid beside it on the same ramp, kept out of it: clear of its walk, or not reached.
        StairPlan second = Up(width, bodies);
        Assert.True(!second.Reached || bodies.CountMet(second.Clearances) == 0);
        if (second.Reached) Assert.Equal("", RoadStairRuns.Blocked(second, world, out _, TestRecord.Current, ground: Ramp));
    }

    /// <summary>(b) A structure laid after a staircase avoids it or is refused: a bridge whose bodies stand in a laid staircase's
    /// walk is refused (StairKeepOut.StructureRefusal), saying where and whose; the same bridge with the staircase elsewhere is not.</summary>
    [Fact]
    public void AStructureLaidAfterAStaircaseIsRefusedThroughItsWalk()
    {
        var world = new RiverWorld();
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-280, -280), Max = new Vector2(280, 280) };
        for (int x = -35; x <= 35; x++) for (int z = -35; z <= 35; z++) island.Cells.Add(new Vector2Int(x, z));
        var across = ManualRoads.Prepare(RoadRules.Plain, new[] { new Vector2(-100f, 0f), new Vector2(100f, 0f) }, false, new[] { island });
        RoadCrossing bridge = Assert.Single(across.NewCrossings, c => c.Kind == CrossingKind.Bridge);
        StairKeepOut whole = StairKeepOut.Built(bridge, world, TestRecord.Current)!;
        StairKeepOut.Box deck = whole.Boxes.First(b => b.Kind == StructurePieceKind.Deck);
        // A staircase whose walk crosses the deck's middle, laid before the bridge.
        var run = new StairRun { From = deck.Centre + new Vector2(0f, -6f), To = deck.Centre + new Vector2(0f, 6f), Width = StairWidth.TwoStairsMetres };
        run.Clearances.Add(StairLayout.ClearanceOf(false, deck.Centre + new Vector2(0f, -1f), new Vector2(0f, 1f), 0f, deck.Low - 0.5f, StairWidth.TwoStairsMetres, 2f, 0));
        StairStructures.Add(run);
        string? refused = StairKeepOut.StructureRefusal(new[] { bridge }, world, out Vector2 at, TestRecord.Current);
        Assert.NotNull(refused);
        Assert.StartsWith(StairKeepOut.ThroughAWalk, refused);
        Assert.True(Vector2.Distance(at, deck.Centre) < 40f);
        // The staircase away from it: the bridge stands.
        RoadNetworkGenerator.Reset();
        var away = new StairRun { From = new Vector2(200f, 200f), To = new Vector2(200f, 212f), Width = StairWidth.TwoStairsMetres };
        away.Clearances.Add(StairLayout.ClearanceOf(false, new Vector2(200f, 205f), new Vector2(0f, 1f), 0f, 33f, StairWidth.TwoStairsMetres, 2f, 0));
        StairStructures.Add(away);
        Assert.Null(StairKeepOut.StructureRefusal(new[] { bridge }, world, out _, TestRecord.Current));
    }

    /// <summary>Only the walk is kept out: bodies where a road staircase's railing and supports stand, clear of its walking boxes,
    /// refuse nothing, and its search lays the same staircase as without them (its own railings may cross bodies).</summary>
    [Fact]
    public void RailingsMayStillCrossBodies()
    {
        const float width = 4f;
        var world = new RampWorld();
        StairPlan plan = Up(width, null);
        Assert.True(plan.Reached, plan.Reason);
        StairRun run = StairRun.FromPlan(Foot, Top, width, plan, StairKit.Stone);
        var walking = run.Pieces.Where(p => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller).ToList();
        List<StructurePiece> rails = StairRailing.Lay(StairKit.Stone, walking, run.Ends, (x, z) => Ramp(x, z), width: run.Width);
        var bodies = rails.Select(p => new StairKeepOut.Box(new Vector2(p.Position.x, p.Position.z), new Vector2(1f, 0f), 0.05f, 0.05f, p.Position.y - 0.05f, p.Position.y + 0.05f))
            .Where(b => new StairKeepOut(new[] { b }).CountMet(plan.Clearances) == 0)
            .ToList();
        Assert.True(bodies.Count >= 6, $"rails clear of the walk: {bodies.Count}");
        var keepOut = new StairKeepOut(bodies);
        Assert.Equal("", RoadStairRuns.Blocked(plan, world, out _, TestRecord.Current, ground: Ramp, keepOut: keepOut));
        StairPlan again = Up(width, keepOut);
        Assert.True(again.Reached, again.Reason);
        Assert.Equal(0, keepOut.CountMet(again.Clearances));
    }

    /// <summary>A staircase laid before is a body by its walk and by its railings as its kit lays them (StairKeepOut.StaircaseBodies,
    /// StairStructures.Dressing's posts and rails).</summary>
    [Fact]
    public void AStaircaseLaidBeforeIsABodyByItsWalkAndRailings()
    {
        var world = new RampWorld();
        _scope.WithWorld(world);
        StairPlan plan = Up(StairWidth.TwoStairsMetres, null);
        Assert.True(plan.Reached, plan.Reason);
        StairRun run = StairRun.FromPlan(Foot, Top, StairWidth.TwoStairsMetres, plan, StairKit.Stone);
        StairStructures.Add(run);
        StairKeepOut? bodies = StairKeepOut.OfStaircase(run, world, TestRecord.Current);
        Assert.NotNull(bodies);
        Assert.Equal(run.Clearances.Count, bodies!.Boxes.Count(b => b.From == StairKeepOut.Source.Walk));
        Assert.Contains(bodies.Boxes, b => b.From == StairKeepOut.Source.Railing);
        Assert.Same(bodies, StairKeepOut.OfStaircase(run, world, TestRecord.Current));
        // A walk in its railing alone is said so.
        StairKeepOut.Box rail = bodies.Boxes.First(b => b.From == StairKeepOut.Source.Railing);
        var railOnly = new StairKeepOut(new[] { rail });
        StairClearance through = StairLayout.ClearanceOf(false, rail.Centre - new Vector2(0f, 0.5f), new Vector2(0f, 1f), 0f, rail.Low - 0.3f, 1f, 1f, 0);
        Assert.StartsWith(StairKeepOut.InARailing, railOnly.FirstMet(new[] { through }));
    }

    /// <summary>A road's own structure is kept out of by its deck's bodies (StairKeepOut.OwnDeck: as a flight's own deck is read,
    /// none past its deck's edges), with no joint left out: a road staircase meets its structure's end on land, and a stringer's
    /// end standing past the deck's edge into its walk is a body (as a beam at (1161, 5912) on a test world). Read only with the road's
    /// crossings known (StairKeepOut.RoadCrossings).</summary>
    [Fact]
    public void ARoadsOwnStructureIsKeptOutByItsDeck()
    {
        var world = new RiverWorld();
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-280, -280), Max = new Vector2(280, 280) };
        for (int x = -35; x <= 35; x++) for (int z = -35; z <= 35; z++) island.Cells.Add(new Vector2Int(x, z));
        var across = ManualRoads.Prepare(RoadRules.Plain, new[] { new Vector2(-100f, 0f), new Vector2(100f, 0f) }, false, new[] { island });
        RoadCrossing bridge = Assert.Single(across.NewCrossings, c => c.Kind == CrossingKind.Bridge);
        StairKeepOut? own = StairKeepOut.OwnDeck(bridge, world, TestRecord.Current);
        Assert.NotNull(own);
        Assert.Same(StairKeepOut.OfStructure(bridge, world, whole: false, TestRecord.Current), own);
        Assert.Contains(own!.Boxes, b => b.Kind == StructurePieceKind.Post);
        Assert.Contains(own.Boxes, b => b.Kind == StructurePieceKind.Deck);
        // Nothing is left out at its ends: what a flight's joint would leave out there stays a body.
        var (near, _) = BridgeStructures.Ends(bridge, world, TestRecord.Current);
        Assert.True(StairKeepOut.Leaving(own, near) is not StairKeepOut left || left.Boxes.Count < own.Boxes.Count);
        Assert.Null(StairKeepOut.ForWalk(world, null, null, out _, TestRecord.Current));
        StairKeepOut.RoadCrossings = new[] { bridge };
        StairKeepOut? read = StairKeepOut.ForWalk(world, null, null, out _, TestRecord.Current);
        Assert.NotNull(read);
        Assert.Equal(own.Boxes.Count, read!.Boxes.Count);
    }

    /// <summary>A search held to a corridor reads only the parts reaching into its region (StairKeepOut.SearchRegion: the
    /// corridor's bounds and ends grown by its half width, the staircase's width and a piece's run), verdict-neutral: a staircase
    /// laid far off is left out of its parts (so a layout kept by them is not laid again), one beside it is in, and the
    /// layout searched with the parts left in is the one searched with every part.</summary>
    [Fact]
    public void ACorridorSearchReadsOnlyTheBodiesItCanMeet()
    {
        const float width = 4f;
        var world = new RampWorld();
        _scope.WithWorld(world);
        var corridor = new List<Vector2> { Foot, new Vector2(0f, 13f), Top };
        StairPlan before;
        StairKeepOut? was = StairLayout.KeptOut;
        try { before = StairLayout.Build(Foot, Top, Ramp, width: width, corridor: corridor); }
        finally { StairLayout.KeptOut = was; }
        Assert.True(before.Reached, before.Reason);
        // One staircase beside the climb (its walk on the climb's middle), one far off.
        StairClearance middle = Middle(before);
        var near = new StairRun { From = Foot, To = Top, Width = width };
        near.Clearances.Add(middle);
        var far = new StairRun { From = new Vector2(400f, 400f), To = new Vector2(400f, 420f), Width = width };
        far.Clearances.Add(StairLayout.ClearanceOf(false, new Vector2(400f, 405f), new Vector2(0f, 1f), 0f, 50f, width, 2f, 0));
        StairStructures.Add(near);
        StairStructures.Add(far);
        StairKeepOut? every = StairKeepOut.ForWalk(world, null, null, out string all, TestRecord.Current);
        StairKeepOut? held = StairKeepOut.ForRoadStairs(world, out string mine, corridor, width, Foot, Top, TestRecord.Current);
        Assert.NotNull(every);
        Assert.NotNull(held);
        Assert.NotEqual(all, mine);
        Assert.Equal(StairKeepOut.OfStaircase(near, world, TestRecord.Current)!.Boxes.Count, held!.Boxes.Count);
        // Without a corridor, every part.
        Assert.Equal(every!.Boxes.Count, StairKeepOut.ForRoadStairs(world, out _, Array.Empty<Vector2>(), width, Foot, Top, TestRecord.Current)!.Boxes.Count);
        StairPlan Held(StairKeepOut k)
        {
            StairLayout.KeptOut = k;
            try { return StairLayout.Build(Foot, Top, Ramp, width: width, corridor: corridor); }
            finally { StairLayout.KeptOut = null; }
        }
        Assert.Equal(Laid(Held(every!)), Laid(Held(held)));
    }

    /// <summary>A search with no corridor, kept by what it read (StairKeepOut.Reading, SameWhereRead; RoadStairRuns.AmongBodies):
    /// its read box covers every walking box it asked about. Among bodies that add a staircase far off (outside it), the sets
    /// reaching into it are the same, and searched again there the search lays the same layout, piece for piece; a staircase whose
    /// walk stands on its climb reaches into it, so it is searched again (and weaves round it or is refused). Up and
    /// searched down.</summary>
    [Theory]
    [InlineData(4f, false)]
    [InlineData(4f, true)]
    public void ALayoutIsKeptByTheBodiesItsSearchRead(float width, bool down)
    {
        var world = new RampWorld();
        _scope.WithWorld(world);
        StairPlan bare = down ? Down(width, null) : Up(width, null);
        Assert.True(bare.Reached, bare.Reason);
        StairClearance middle = Middle(bare);
        // A staircase off to the side (its walk 40 m east, beside the climb's region), one far off, one on the climb.
        StairKeepOut Run(Vector2 from, Vector2 at)
        {
            var run = new StairRun { From = from, To = from + new Vector2(0f, 20f), Width = width };
            run.Clearances.Add(StairLayout.ClearanceOf(false, at, new Vector2(0f, 1f), 0f, Ramp(at.x, at.y), width, 2f, 0));
            return StairKeepOut.OfStaircase(run, world, TestRecord.Current)!;
        }
        StairKeepOut side = Run(new Vector2(40f, 0f), new Vector2(40f, 10f));
        StairKeepOut far = Run(new Vector2(400f, 400f), new Vector2(400f, 405f));
        var onIt = new StairRun { From = Foot, To = Top, Width = width };
        onIt.Clearances.Add(middle);
        StairKeepOut on = StairKeepOut.OfStaircase(onIt, world, TestRecord.Current)!;
        StairKeepOut laidAmong = StairKeepOut.Union(new[] { side })!;
        StairPlan first = StairKeepOut.Reading(() => down ? Down(width, laidAmong) : Up(width, laidAmong), out StairKeepOut.ReadBox read);
        Assert.True(first.Reached, first.Reason);
        // Every walking box laid is inside what the search read.
        foreach (StairClearance c in first.Clearances)
            Assert.True(c.Centre.x >= read.X0 && c.Centre.x <= read.X1 && c.Centre.z >= read.Z0 && c.Centre.z <= read.Z1);
        Assert.False(read.Reaches(far));
        Assert.True(read.Reaches(on));
        // A staircase far off: the same where read, and searched again among it, the same layout.
        StairKeepOut withFar = StairKeepOut.Union(new[] { side, far })!;
        Assert.True(StairKeepOut.SameWhereRead(laidAmong, withFar, read));
        Assert.Equal(Laid(first), Laid(down ? Down(width, withFar) : Up(width, withFar)));
        // One on the climb: not the same where read.
        StairKeepOut withOn = StairKeepOut.Union(new[] { side, on })!;
        Assert.False(StairKeepOut.SameWhereRead(laidAmong, withOn, read));
        // Nor the same sets in another order where both reach in (a staircase at its foot too).
        var atFoot = new StairRun { From = Foot, To = Top, Width = width };
        atFoot.Clearances.Add(first.Clearances[0]);
        StairKeepOut foot = StairKeepOut.OfStaircase(atFoot, world, TestRecord.Current)!;
        Assert.True(read.Reaches(foot));
        Assert.False(StairKeepOut.SameWhereRead(StairKeepOut.Union(new[] { foot, on })!, StairKeepOut.Union(new[] { on, foot })!, read));
        // A search that asked about nothing (an empty read) is the same among any bodies.
        Assert.True(StairKeepOut.SameWhereRead(withOn, withFar, new StairKeepOut.ReadBox()));
    }

    /// <summary>One owner keeps every layout by the bodies its search read (RoadStairRuns.AmongBodies, one key comparison
    /// SameBodies): a flight searched down off a deck and one climbed up onto it. Asked again among its bodies
    /// and a staircase far off, each is handed the layout laid, piece for piece, with no search (the one count of layouts found
    /// again goes up by one); among bodies with one on its walk, it is searched again (the count stays).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUpAndADownSearchAreKeptByTheBodiesTheirSearchRead(bool up)
    {
        var world = new RampWorld();
        _scope.WithWorld(world);
        RoadStairRuns.ResetCache();
        StairPlan Lay(StairKeepOut? bodies) => up
            ? RoadStairRuns.DeckFlight(new StairContinuation(new Vector2(0f, -6f), 0f, Ramp(0f, -6f), StairPieceKind.Landing, 1), Top, true, StairKit.BlackMarble, world, RoadRules.Default, keepOut: bodies)
            : RoadStairRuns.DeckFlight(new StairContinuation(Top, 180f, Ramp(Top.x, Top.y), StairPieceKind.Landing, 1), Foot, false, StairKit.BlackMarble, world, RoadRules.Default, keepOut: bodies);
        StairKeepOut Run(Vector2 at, float y)
        {
            var run = new StairRun { From = at, To = at + new Vector2(0f, 20f), Width = StairWidth.TwoStairsMetres };
            run.Clearances.Add(StairLayout.ClearanceOf(false, at, new Vector2(0f, 1f), 0f, y, StairWidth.TwoStairsMetres, 2f, 0));
            return StairKeepOut.StaircaseBodies(run, world, TestRecord.Current)!;
        }
        StairKeepOut side = Run(new Vector2(40f, 10f), 40f), far = Run(new Vector2(400f, 405f), 40f);
        StairPlan first = Lay(side);
        Assert.True(first.Reached, first.Reason);
        int found = RoadStairRuns.FoundAmongBodies.rows;
        Assert.Equal(Laid(first), Laid(Lay(StairKeepOut.Union(new[] { side, far }))));
        Assert.Equal(found + 1, RoadStairRuns.FoundAmongBodies.rows);
        // One on its walk: searched again.
        var onIt = new StairRun { From = Foot, To = Top, Width = StairWidth.TwoStairsMetres };
        onIt.Clearances.Add(Middle(first));
        Lay(StairKeepOut.Union(new[] { side, StairKeepOut.StaircaseBodies(onIt, world, TestRecord.Current)! }));
        Assert.Equal(found + 1, RoadStairRuns.FoundAmongBodies.rows);
    }

    /// <summary>A river 40 m wide between 33 m banks over Meadows (PierWeaveTests' river).</summary>
    private sealed class RiverWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) =>
            Mathf.Abs(wx) > 300f || Mathf.Abs(wy) > 300f ? 0f : Mathf.Abs(wx) < 20f ? 22f : 33f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Abs(wx) < 40f ? Mathf.Clamp01(1f - Mathf.Abs(wx) / 40f) : 0f;
            width = weight > 0f ? 80f : 0f;
        }
        public override int GetSeed() => 78;
    }
}
