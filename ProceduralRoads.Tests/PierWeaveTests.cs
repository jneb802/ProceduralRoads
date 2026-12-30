using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Pier weave: a flight off a viaduct's deck keeps its walk, every step, floor and
/// filler's walking box (StairClearance), out of the viaduct's piers (StairKeepOut): its search turns or shifts round a pier as it
/// expands (StairLayout's Route.LanesAllowed, Route.WedgeAllowed, up and down alike) and the road's check after it
/// (RoadStairRuns.Blocked, StructureEnds.FlightBlocked) refuses a walk in one. Its railings may pass through a pier. Without
/// bodies a flight is laid as before.
/// </summary>
public sealed class PierWeaveTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public PierWeaveTests()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    /// <summary>A Mistlands face falling half a metre a metre toward -z from a rim at z = 0 (59.5 m), to a dry flat at 32 m from z = -55
    /// (DeckFlightTests' face, its flat over the sea).</summary>
    private sealed class FaceWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => wy >= 0f ? 59.5f : Mathf.Max(32f, 59.5f + 0.5f * wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 91;
    }

    /// <summary>A Mistlands wall rising half a metre a metre toward -z from a rim at z = 0 (59.5 m) to a shelf at 91.5 m.</summary>
    private sealed class WallWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => wy >= 0f ? 59.5f : Mathf.Min(91.5f, 59.5f - 0.5f * wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 92;
    }

    private static readonly StructureEnds.End Deck = new(new Vector2(0f, 0f), new Vector2(0f, 1f), 60f, 0);
    private static StairContinuation Row => new(Deck.Edge, 180f, Deck.Height, StairPieceKind.Landing, 1);

    /// <summary>A pier standing from under the ground up past the deck: a viaduct's four shafts' cross, 6 m along x and 4 m
    /// across (DvergrViaduct's shafts at +-2 m along and +-1 m across, each 2 m square), at (<paramref name="x"/>, <paramref name="z"/>).</summary>
    private static StairKeepOut Pier(float x, float z) => new(new[]
    {
        new StairKeepOut.Box(new Vector2(x, z), new Vector2(1f, 0f), 3f, 1f, 0f, 100f),
        new StairKeepOut.Box(new Vector2(x, z), new Vector2(1f, 0f), 1f, 2f, 0f, 100f),
    });

    private static string Walks(StairPlan plan) =>
        string.Join("; ", plan.Clearances.Take(6).Select(c => FormattableString.Invariant($"({c.Centre.x:F1}, {c.Centre.y:F1}, {c.Centre.z:F1})")));

    /// <summary>Down off the deck: the flight laid as before runs straight down the face through a pier standing on its line; with
    /// the pier kept out, the search goes round it, every walking box clear of it, still flush on the deck, and the road's check
    /// passes it (and refuses the first, saying where).</summary>
    [Fact]
    public void ADeckFlightBesideAPierNeverWalksThroughIt()
    {
        var world = new FaceWorld();
        StairKeepOut pier = Pier(0f, -30f);
        StairPlan before = RoadStairRuns.DeckFlight(Row, new Vector2(0f, -64f), false, StairKit.BlackMarble, world, RoadRules.Default);
        Assert.True(before.Reached, before.Reason);
        Assert.True(pier.CountMet(before.Clearances) > 0, "the flight as before must walk through the pier: " + Walks(before));
        string refused = RoadStairRuns.Blocked(before, world, out RoadStairRuns.Refusal why, TestRecord.Current, ground: (x, z) => world.GetHeight(x, z), keepOut: pier);
        Assert.StartsWith(StairKeepOut.InAPier, refused);
        Assert.Equal(RoadStairRuns.Refusal.InAStructure, why);

        StairPlan woven = RoadStairRuns.DeckFlight(Row, new Vector2(0f, -64f), false, StairKit.BlackMarble, world, RoadRules.Default, keepOut: pier);
        Assert.True(woven.Reached, woven.Reason);
        Assert.Equal(0, pier.CountMet(woven.Clearances));
        Assert.True(StructureEnds.OnTheDeck(woven, Deck));
        Assert.Equal("", RoadStairRuns.Blocked(woven, world, out _, TestRecord.Current, ground: (x, z) => world.GetHeight(x, z), keepOut: pier));
    }

    /// <summary>Up from the deck (the search climbing on from the row): the same, the pier on the straight climb's line.</summary>
    [Fact]
    public void AFlightUpFromTheDeckWeavesRoundAPierToo()
    {
        var world = new WallWorld();
        StairKeepOut pier = Pier(0f, -30f);
        StairPlan before = RoadStairRuns.DeckFlight(Row, new Vector2(0f, -64f), true, StairKit.BlackMarble, world, RoadRules.Default);
        Assert.True(before.Reached, before.Reason);
        Assert.True(pier.CountMet(before.Clearances) > 0, "the flight as before must walk through the pier: " + Walks(before));

        StairPlan woven = RoadStairRuns.DeckFlight(Row, new Vector2(0f, -64f), true, StairKit.BlackMarble, world, RoadRules.Default, keepOut: pier);
        Assert.True(woven.Reached, woven.Reason);
        Assert.Equal(0, pier.CountMet(woven.Clearances));
        Assert.True(StructureEnds.OnTheDeck(woven, Deck));
    }

    /// <summary>Only the walk is kept out: bodies standing where the flight's railing and supports stand, clear of its walking boxes,
    /// refuse nothing, and its search lays the same flight as without them.</summary>
    [Fact]
    public void ARailingOrASupportMayPassThroughAPier()
    {
        var world = new FaceWorld();
        StairPlan plan = RoadStairRuns.DeckFlight(Row, new Vector2(0f, -64f), false, StairKit.BlackMarble, world, RoadRules.Default);
        Assert.True(plan.Reached, plan.Reason);
        Vector3 foot = plan.Foot!.Value;
        StairRun run = StairRun.FromPlan(new Vector2(foot.x, foot.z), Deck.Edge, plan.Width, plan, StairKit.BlackMarble);
        var walking = run.Pieces.Where(p => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller).ToList();
        List<StructurePiece> rails = StairRailing.Lay(StairKit.BlackMarble, walking, run.Ends, (x, z) => world.GetHeight(x, z), width: run.Width);
        // Every rail and support piece clear of the walk (by its origin): a small body there.
        var clear = new StairKeepOut(Array.Empty<StairKeepOut.Box>());
        var bodies = rails.Concat(plan.Pieces.Where(p => p.Kind == StairPieceKind.Support).Select(p => new StructurePiece { Position = p.Position }))
            .Select(p => new StairKeepOut.Box(new Vector2(p.Position.x, p.Position.z), new Vector2(1f, 0f), 0.05f, 0.05f, p.Position.y - 0.05f, p.Position.y + 0.05f))
            .Where(b => new StairKeepOut(new[] { b }).CountMet(plan.Clearances) == 0)
            .ToList();
        Assert.True(bodies.Count >= 10, $"rails and supports clear of the walk: {bodies.Count}");
        var keepOut = new StairKeepOut(bodies);
        Assert.Equal("", RoadStairRuns.Blocked(plan, world, out _, TestRecord.Current, ground: (x, z) => world.GetHeight(x, z), keepOut: keepOut));
        StairPlan again = RoadStairRuns.DeckFlight(Row, new Vector2(0f, -64f), false, StairKit.BlackMarble, world, RoadRules.Default, keepOut: keepOut);
        Assert.Equal(Laid(plan), Laid(again));
        Assert.Equal(0, clear.CountMet(plan.Clearances));
    }

    private static List<string> Laid(StairPlan plan) =>
        plan.Pieces.Select(p => FormattableString.Invariant($"{p.Kind} {p.Prefab} {p.Position.x:R} {p.Position.y:R} {p.Position.z:R} {p.YawDegrees:R}")).ToList();

    /// <summary>No bodies and an empty set lay the same flight, piece for piece,
    /// down and up, and the road's check says the same.</summary>
    [Fact]
    public void WithoutBodiesAFlightIsLaidAsBefore()
    {
        var empty = new StairKeepOut(Array.Empty<StairKeepOut.Box>());
        var face = new FaceWorld();
        StairPlan a = RoadStairRuns.DeckFlight(Row, new Vector2(0f, -64f), false, StairKit.BlackMarble, face, RoadRules.Default);
        StairPlan b = RoadStairRuns.DeckFlight(Row, new Vector2(0f, -64f), false, StairKit.BlackMarble, face, RoadRules.Default, keepOut: empty);
        Assert.Equal(Laid(a), Laid(b));
        Assert.Equal(RoadStairRuns.Blocked(a, face, TestRecord.Current), RoadStairRuns.Blocked(a, face, out _, TestRecord.Current, keepOut: empty));
        var wall = new WallWorld();
        Assert.Equal(Laid(RoadStairRuns.DeckFlight(Row, new Vector2(0f, -64f), true, StairKit.BlackMarble, wall, RoadRules.Default)),
            Laid(RoadStairRuns.DeckFlight(Row, new Vector2(0f, -64f), true, StairKit.BlackMarble, wall, RoadRules.Default, keepOut: empty)));
    }

    /// <summary>A valley along z: flats at 70 m, a floor 20 m under them within 16 m of x = 0 (ViaductRockFootTests' valley, shallower).</summary>
    private sealed class Valley : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            return Mathf.Max(50f, 70f - Mathf.Max(0f, 16f + 20f / 6f - Mathf.Abs(wx)) * 6f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 64;
    }

    /// <summary>A viaduct's bodies are its pieces as its own solve builds them (DvergrViaduct.Solve, whole): one box a pier, deck,
    /// parapet or arch piece (StairKeepOut.BodyOf), none of its flair; kept for the generation. Its deck's alone (a flight off its
    /// own deck) leaves out what stands past its deck's edges (its ends' looks).</summary>
    [Fact]
    public void AViaductsBodiesAreItsPiecesAsBuilt()
    {
        var world = new Valley();
        _scope.WithWorld(world);
        float bank = 16f + 20f / 6f + 2f;
        RoadCrossing? c = DvergrViaduct.ValleyCrossing(new Vector2(-bank, 0f), new Vector2(bank, 0f), world, out string why, TestRecord.Current);
        Assert.True(c != null, why);
        List<StructurePiece> built = DvergrViaduct.Solve(c!, world, world.GetSeed(), ruin: false, out _, TestRecord.Current, say: false);
        List<StructurePiece> bodies = built.Where(StairKeepOut.IsBody).ToList();
        Assert.Contains(bodies, p => p.Kind == StructurePieceKind.ViaductPier);
        Assert.Contains(bodies, p => p.Kind == StructurePieceKind.ViaductDeck);
        Assert.Contains(bodies, p => p.Kind == StructurePieceKind.ViaductParapet);
        Assert.DoesNotContain(bodies, p => p.Kind == StructurePieceKind.Flair);
        StairKeepOut? whole = StairKeepOut.OfStructure(c!, world, whole: true, TestRecord.Current);
        Assert.NotNull(whole);
        Assert.Equal(bodies.Select(p => (p.Prefab, p.Position, p.YawDegrees)).Distinct().Count(), whole!.Boxes.Count);
        Assert.Same(whole, StairKeepOut.OfStructure(c!, world, whole: true, TestRecord.Current));
        foreach (StructurePiece p in bodies)
            Assert.Contains(whole.Boxes, b => Vector2.Distance(b.Centre, StairKeepOut.BodyOf(p).Centre) < 1e-3f && b.Kind == p.Kind);
        StairKeepOut? deck = StairKeepOut.OfStructure(c!, world, whole: false, TestRecord.Current);
        Assert.NotNull(deck);
        var (near, far) = BridgeStructures.Ends(c!, world, TestRecord.Current);
        Assert.All(deck!.Boxes, b => Assert.True(Vector2.Dot(b.Centre - near.Edge, near.Up) >= 0f && Vector2.Dot(b.Centre - far.Edge, far.Up) >= 0f));
        Assert.Equal(whole.Boxes.Count(b => Vector2.Dot(b.Centre - near.Edge, near.Up) >= 0f && Vector2.Dot(b.Centre - far.Edge, far.Up) >= 0f), deck.Boxes.Count);
    }

    // ---------------------------------------------------------------- every kind of body (the bodies past the piers)

    /// <summary>A piece of <paramref name="prefab"/> laid as <paramref name="kind"/> whose body's middle stands at the middle of
    /// <paramref name="walk"/>: in it, whatever its size.</summary>
    private static StructurePiece InTheWalk(StructurePieceKind kind, string prefab, StairClearance walk)
    {
        Assert.True(BuriedPieces.BoundsOf(prefab, out Vector3 min, out Vector3 max), prefab);
        return new StructurePiece { Kind = kind, Prefab = prefab, Position = walk.Centre - (min + max) * 0.5f };
    }

    /// <summary>Every kind of body a structure lays that a walk could meet (a viaduct's pier, deck, arch; a bridge's post, beam,
    /// deck and end step; another staircase's support), standing in a flight's walk: the flight as before walks through it and the
    /// road's check refuses it, saying what; kept out, the search lays a flight round it, every walking box clear, still on the deck.</summary>
    [Theory]
    [InlineData(StructurePieceKind.ViaductPier, "blackmarble_column_3")]
    [InlineData(StructurePieceKind.ViaductDeck, "blackmarble_2x2x2")]
    [InlineData(StructurePieceKind.ViaductParapet, "blackmarble_arch")]
    [InlineData(StructurePieceKind.Post, "wood_pole2")]
    [InlineData(StructurePieceKind.Beam, "wood_beam")]
    [InlineData(StructurePieceKind.Deck, "wood_floor")]
    [InlineData(StructurePieceKind.Stair, "wood_stair")]
    [InlineData(StructurePieceKind.Post, "stone_pillar")]
    [InlineData(StructurePieceKind.Deck, "stone_floor_2x2")]
    [InlineData(StructurePieceKind.StairSupport, "blackmarble_column_1")]
    [InlineData(StructurePieceKind.StairSupport, "stone_wall_2x1")]
    public void AFlightBesideAnyBodyNeverWalksThroughIt(StructurePieceKind kind, string prefab)
    {
        var world = new FaceWorld();
        StairPlan before = RoadStairRuns.DeckFlight(Row, new Vector2(0f, -64f), false, StairKit.BlackMarble, world, RoadRules.Default);
        Assert.True(before.Reached, before.Reason);
        // The walking box nearest the middle of the face's straight run.
        StairClearance walk = before.Clearances.OrderBy(c => Mathf.Abs(c.Centre.z + 30f) + Mathf.Abs(c.Centre.x)).First();
        StairKeepOut? body = StairKeepOut.OfPieces(new[] { InTheWalk(kind, prefab, walk) });
        Assert.NotNull(body);
        Assert.True(body!.CountMet(before.Clearances) > 0, "the flight as before must walk through it: " + Walks(before));
        string refused = RoadStairRuns.Blocked(before, world, out RoadStairRuns.Refusal why, TestRecord.Current, ground: (x, z) => world.GetHeight(x, z), keepOut: body);
        Assert.StartsWith(StairKeepOut.Said(kind), refused);
        Assert.Equal(RoadStairRuns.Refusal.InAStructure, why);

        StairPlan woven = RoadStairRuns.DeckFlight(Row, new Vector2(0f, -64f), false, StairKit.BlackMarble, world, RoadRules.Default, keepOut: body);
        Assert.True(woven.Reached, woven.Reason);
        Assert.Equal(0, body.CountMet(woven.Clearances));
        Assert.True(StructureEnds.OnTheDeck(woven, Deck));
        Assert.Equal("", RoadStairRuns.Blocked(woven, world, out _, TestRecord.Current, ground: (x, z) => world.GetHeight(x, z), keepOut: body));
    }

    /// <summary>A flair (a vine, a light), a ruin's debris and a pier's rock are no box: a light hanging in the walk keeps nothing out.</summary>
    [Fact]
    public void AFlairOrDebrisIsNoBody()
    {
        Assert.False(StairKeepOut.IsBody(new StructurePiece { Kind = StructurePieceKind.Flair }));
        Assert.False(StairKeepOut.IsBody(new StructurePiece { Kind = StructurePieceKind.Debris }));
        Assert.False(StairKeepOut.IsBody(new StructurePiece { Kind = StructurePieceKind.ViaductRock }));
        var world = new FaceWorld();
        StairPlan plan = RoadStairRuns.DeckFlight(Row, new Vector2(0f, -64f), false, StairKit.BlackMarble, world, RoadRules.Default);
        Assert.Null(StairKeepOut.OfPieces(new[] { InTheWalk(StructurePieceKind.Flair, "dverger_demister", plan.Clearances[plan.Clearances.Count / 2]) }));
    }

    /// <summary>A body is its prefab's measured box turned as it is laid: about the vertical, the box itself along the piece's own x
    /// (its bounds' middle off its origin turned with it); pitched, the box round it on the world's axes (StructurePlans.BodyBounds,
    /// the zones' box's formula too).</summary>
    [Fact]
    public void ABodyIsItsMeasuredBoxTurnedAsLaid()
    {
        Assert.True(BuriedPieces.BoundsOf("wood_beam", out Vector3 min, out Vector3 max));
        var beam = new StructurePiece { Kind = StructurePieceKind.Beam, Prefab = "wood_beam", Position = new Vector3(10f, 5f, 3f), YawDegrees = 90f };
        StairKeepOut.Box b = StairKeepOut.BodyOf(beam);
        Vector2 x = StairLayout.Right(90f);
        Assert.Equal((max.x - min.x) / 2f, b.HalfU, 4);
        Assert.Equal((max.z - min.z) / 2f, b.HalfV, 4);
        Assert.Equal(10f + x.x * (min.x + max.x) / 2f, b.Centre.x, 4);
        Assert.Equal(3f + x.y * (min.x + max.x) / 2f, b.Centre.y, 4);
        Assert.Equal(5f + min.y, b.Low, 4);
        Assert.Equal(5f + max.y, b.High, 4);
        Assert.Equal(x.x, b.U.x, 4);
        Assert.Equal(x.y, b.U.y, 4);
        Assert.Equal(StructurePieceKind.Beam, b.Kind);
        var pitched = new StructurePiece { Kind = StructurePieceKind.Beam, Prefab = "wood_beam", Position = new Vector3(10f, 5f, 3f), PitchDegrees = 30f, YawDegrees = 20f };
        StairKeepOut.Box t = StairKeepOut.BodyOf(pitched);
        Assert.True(StructurePlans.BodyBounds(pitched, out Vector3 low, out Vector3 high));
        Assert.Equal(low.y, t.Low, 4);
        Assert.Equal(high.y, t.High, 4);
        Assert.Equal((high.x - low.x) / 2f, t.HalfU, 4);
        Assert.Equal((high.z - low.z) / 2f, t.HalfV, 4);
        Assert.True(StructurePlans.BodyBox(pitched, out Vector2 l2, out Vector2 h2));
        Assert.Equal(new Vector2(low.x, low.z), l2);
        Assert.Equal(new Vector2(high.x, high.z), h2);
    }

    /// <summary>The index over many bodies (an island's structures in one set) says what each body alone says, for walking boxes
    /// anywhere among them.</summary>
    [Fact]
    public void ManyBodiesMeetAWalkAsEachAloneDoes()
    {
        var rng = new System.Random(5);
        float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);
        var boxes = new List<StairKeepOut.Box>();
        for (int i = 0; i < 300; i++)
        {
            float yaw = R(0f, 360f), low = R(-2f, 6f);
            boxes.Add(new StairKeepOut.Box(new Vector2(R(-60f, 60f), R(-60f, 60f)), StairLayout.Right(yaw), R(0.1f, 6f), R(0.1f, 3f), low, low + R(0.1f, 9f)));
        }
        var all = new StairKeepOut(boxes);
        var alone = boxes.Select(b => new StairKeepOut(new[] { b })).ToList();
        int met = 0;
        for (int i = 0; i < 2000; i++)
        {
            float heading = R(0f, 360f);
            StairClearance walk = StairLayout.ClearanceOf(rng.Next(2) == 0, new Vector2(R(-70f, 70f), R(-70f, 70f)), StairLayout.Forward(heading), heading,
                R(-3f, 8f), R(2f, 4f), 2f, 0);
            bool any = alone.Any(k => k.Meets(walk));
            Assert.Equal(any, all.Meets(walk));
            if (any) met++;
        }
        Assert.True(met > 100, $"met {met}");
    }

    /// <summary>Direct-scan sets (&lt;= 16 boxes, e.g. a deck model), indexed sets (&gt; 16 boxes), and MeetsAny agree on the
    /// pass-under headroom slack boundary (BridgeStructures.PassUnderTop - 1e-3f).</summary>
    [Fact]
    public void DirectScanAndIndexedSetsAgreeAtThePassUnderBoundary()
    {
        var origin = new Vector2(0f, 0f);
        StairClearance walk = StairLayout.ClearanceOf(false, origin, StairLayout.Forward(0f), 0f, 10f, 4f, 2f, 0);
        float top = BridgeStructures.PassUnderTop(walk);
        var withinSlack = new StairKeepOut.Box(origin, StairLayout.Right(0f), 1f, 1f, top - 0.0005f, top + 1f);
        var intruding = new StairKeepOut.Box(origin, StairLayout.Right(0f), 1f, 1f, top - 0.002f, top + 1f);
        var fillers = Enumerable.Range(0, 20).Select(i => new StairKeepOut.Box(new Vector2(100f + i * 10f, 0f), StairLayout.Right(0f), 1f, 1f, 0f, 2f)).ToList();

        Assert.False(new StairKeepOut(new[] { withinSlack }).Meets(walk));
        Assert.False(new StairKeepOut(fillers.Append(withinSlack)).Meets(walk));
        Assert.False(StairKeepOut.MeetsAny(new[] { withinSlack }, walk));

        Assert.True(new StairKeepOut(new[] { intruding }).Meets(walk));
        Assert.True(new StairKeepOut(fillers.Append(intruding)).Meets(walk));
        Assert.True(StairKeepOut.MeetsAny(new[] { intruding }, walk));
    }

    /// <summary>A flight's bodies (StairKeepOut.ForFlight): a structure laid in the network before it, whole
    /// (RoadNetworkGenerator.LaidStructures); its own structure but its ends' looks; and every staircase's supports, not its walking
    /// pieces. The same parts give the same object.</summary>
    /// <summary>A body of the flight's own deck in its joint's reach (StairKeepOut.Leaving) reaching down under the joint's walk is
    /// left out from that walk up only: the joint meets nothing, but the flight's own landing turned back under the deck's end
    /// meets the part under it (as on the test world: a black marble switchback's landing at
    /// -6125.7,55.77,-2457.9 laid under its viaduct's end, the deck's edge blocks, 2x2x2 at 57.27, standing in its walk, the
    /// viaduct's parapet eating into the switchback's lower stair). A body wholly over the joint's walk is left out whole.</summary>
    [Fact]
    public void AJointsBodyUnderItsWalkStaysABody()
    {
        // A deck on +z from its end's edge at z = 0, its surface 10 m; beside the flight's joint (its row 4 m wide, x -2..2) a
        // 2 x 2 edge block from 8 m to 10 m, its face on the end's edge, x 1..3; over the deck a 1 m parapet block, 10 m to 11 m.
        var end = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(0f, 1f), 10f, 0);
        var block = new StairKeepOut.Box(new Vector2(2f, 1f), new Vector2(0f, 1f), 1f, 1f, 8f, 10f, StructurePieceKind.ViaductDeck);
        var over = new StairKeepOut.Box(new Vector2(-1.5f, 0.5f), new Vector2(0f, 1f), 0.5f, 0.5f, 10f, 11f, StructurePieceKind.ViaductDeck);
        var own = new StairKeepOut(new[] { block, over });
        StairKeepOut? left = StairKeepOut.Leaving(own, end);
        Assert.NotNull(left);
        // It holds the deck's own boxes, not a copy of them.
        var boxes = typeof(StairKeepOut).GetField("m_boxes", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Assert.Same(boxes.GetValue(own), boxes.GetValue(left!));
        Assert.DoesNotContain(StairKeepOut.JoinWalks(end), w => left!.Meets(w));
        StairKeepOut.Box kept = Assert.Single(left!.Boxes);
        Assert.Equal(block.Centre, kept.Centre);
        Assert.Equal(block.Low, kept.Low);
        Assert.True(kept.High < end.Height, $"the block kept up to {kept.High}");
        // The flight's landing under the deck's end, two rises down (its floor's top at 8 m), its back at z = -0.5, x 1..3: it
        // meets the block's part under the joint.
        Assert.True(StairLayout.PieceMeets(left, stair: false, new Vector2(2f, -0.5f), 0f, 8f, 2f, 2f));
        // Nowhere near it, it meets none.
        Assert.False(StairLayout.PieceMeets(left, stair: false, new Vector2(8f, -0.5f), 0f, 8f, 2f, 2f));
    }

    [Fact]
    public void AFlightKeepsOutOfLaidStructuresAndStaircasesSupports()
    {
        var world = new RiverWorld();
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-280, -280), Max = new Vector2(280, 280) };
        for (int x = -35; x <= 35; x++) for (int z = -35; z <= 35; z++) island.Cells.Add(new Vector2Int(x, z));
        var across = ManualRoads.Prepare(RoadRules.Plain, new[] { new Vector2(-100f, 0f), new Vector2(100f, 0f) }, false, new[] { island });
        RoadCrossing bridge = Assert.Single(across.NewCrossings, c => c.Kind == CrossingKind.Bridge);
        ManualRoads.Commit(across, TestRecord.Current);
        Assert.Contains(bridge, RoadNetworkGenerator.LaidStructures());

        StairKeepOut whole = StairKeepOut.Built(bridge, world, TestRecord.Current)!;
        Assert.NotNull(whole);
        Assert.Contains(whole.Boxes, b => b.Kind == StructurePieceKind.Deck);
        Assert.Contains(whole.Boxes, b => b.Kind == StructurePieceKind.Post);
        // Another crossing's flight (one with no deck of its own) keeps out of the bridge whole.
        var elsewhere = RoadCrossing.Between(new Vector2(150f, 150f), new Vector2(160f, 150f), 0f, new Vector2(155f, 150f), 0f, CrossingKind.Ford);
        var away = new StructureEnds.End(new Vector2(160f, 150f), new Vector2(-1f, 0f), 0f, 0);
        StairKeepOut? other = StairKeepOut.ForFlight(elsewhere, away, world, TestRecord.Current);
        Assert.NotNull(other);
        Assert.Equal(whole.Boxes.Count, other!.Boxes.Count);
        Assert.Same(other, StairKeepOut.ForFlight(elsewhere, away, world, TestRecord.Current));
        // Its own flight keeps out of its deck's bodies alone (none past its deck's edges), but what its joining piece meets
        // where it leaves the deck (StairKeepOut.Leaving): every one of those it keeps out of meets none of its join's walks.
        var (near, _) = BridgeStructures.Ends(bridge, world, TestRecord.Current);
        StairKeepOut deck = StairKeepOut.OfStructure(bridge, world, whole: false, TestRecord.Current)!;
        StairKeepOut? own = StairKeepOut.ForFlight(bridge, near, world, TestRecord.Current);
        Assert.NotNull(own);
        Assert.Same(StairKeepOut.Leaving(deck, near), own);
        List<StairClearance> join = StairKeepOut.JoinWalks(near);
        Assert.All(own!.Boxes, b => Assert.DoesNotContain(join, w => new StairKeepOut(new[] { b }).Meets(w)));
        Assert.All(own.Boxes, b => Assert.Contains(deck.Boxes, d => d.Centre == b.Centre && d.Low == b.Low && d.Kind == b.Kind));
        Assert.Contains(own.Boxes, b => b.Kind == StructurePieceKind.Post);

        // A staircase laid before it: its supports are kept out of too, its walking pieces not.
        var run = new StairRun { From = new Vector2(150f, 140f), To = new Vector2(150f, 130f), Width = 2f };
        run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "blackmarble_column_1", Position = new Vector3(150f, 30f, 135f) });
        run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = "blackmarble_stair", Position = new Vector3(150f, 31f, 135f) });
        StairStructures.Add(run);
        StairKeepOut? withRun = StairKeepOut.ForFlight(elsewhere, away, world, TestRecord.Current);
        Assert.NotSame(other, withRun);
        Assert.Equal(whole.Boxes.Count + 1, withRun!.Boxes.Count);
        Assert.Contains(withRun.Boxes, b => b.Kind == StructurePieceKind.StairSupport);
        Assert.DoesNotContain(withRun.Boxes, b => b.Kind == StructurePieceKind.StairStep);
    }

    /// <summary>The network's parts a walk keeps out of are read once per network change (StairKeepOut's NetworkParts), not on
    /// every walk: the bodies so kept are those read afresh, with every switch, region and end, after a staircase is added and
    /// after one's pieces change.</summary>
    [Fact]
    public void TheNetworksPartsKeptAreThoseReadAfresh()
    {
        var world = new RiverWorld();
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        try
        {
            var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-280, -280), Max = new Vector2(280, 280) };
            for (int x = -35; x <= 35; x++) for (int z = -35; z <= 35; z++) island.Cells.Add(new Vector2Int(x, z));
            var across = ManualRoads.Prepare(RoadRules.Plain, new[] { new Vector2(-100f, 0f), new Vector2(100f, 0f) }, false, new[] { island });
            RoadCrossing bridge = Assert.Single(across.NewCrossings, c => c.Kind == CrossingKind.Bridge);
            ManualRoads.Commit(across, TestRecord.Current);
            var (near, far) = BridgeStructures.Ends(bridge, world, TestRecord.Current);
            var elsewhere = RoadCrossing.Between(new Vector2(150f, 150f), new Vector2(160f, 150f), 0f, new Vector2(155f, 150f), 0f, CrossingKind.Ford);
            var away = new StructureEnds.End(new Vector2(160f, 150f), new Vector2(-1f, 0f), 0f, 0);
            var asks = new (RoadCrossing? own, StructureEnds.End? at)[] { (null, null), (bridge, near), (bridge, far), (elsewhere, away) };
            var regions = new (float, float, float, float)?[] { (500f, 500f, 510f, 510f), (140f, 120f, 165f, 160f), (-30f, -10f, 30f, 10f), null };

            static string Key(StairKeepOut.Box b) => FormattableString.Invariant($"{b.Centre} {b.U} {b.HalfU} {b.HalfV} {b.Low} {b.High} {b.Kind} {b.From}");
            void Agree(string when)
            {
                // The regions first, far to near, before the walk that asks everywhere: a structure is solved as one comes near it, afresh all are.
                foreach (var region in regions)
                    foreach (var (own, at) in asks)
                    {
                        StairKeepOut.ForUncachedParts = true;
                        StairKeepOut? fresh = StairKeepOut.ForWalk(world, own, at, region, out string freshParts, TestRecord.Current);
                        StairKeepOut.ForUncachedParts = false;
                        StairKeepOut? kept = StairKeepOut.ForWalk(world, own, at, region, out string keptParts, TestRecord.Current);
                        Assert.True(freshParts == keptParts, $"{when}: {own?.Kind} {region}: {keptParts} kept, {freshParts} afresh");
                        // A flight's walk held to a region is its parts' bodies there (StairKeepOut.InRegion), made for the walk: the same
                        // bodies in the same order; every other walk's the same set.
                        if (own != null && region != null) Assert.Equal(fresh?.Boxes.Select(Key), kept?.Boxes.Select(Key));
                        else Assert.Same(fresh, kept);
                    }
            }

            Agree("the bridge laid");
            var run = new StairRun { From = new Vector2(150f, 140f), To = new Vector2(150f, 130f), Width = 2f };
            run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "blackmarble_column_1", Position = new Vector3(150f, 30f, 135f) });
            StairStructures.Add(run);
            Agree("a staircase added");
            run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "blackmarble_column_1", Position = new Vector3(150f, 30f, 145f) });
            Agree("its pieces changed");
            // An island's thread sees its own staircases and none's; the main thread sees every island's.
            IslandMemos.Begin(2);
            IslandMemos.Begin(3);
            CrossIslandReads.Current = 2;
            Agree("on island 2's thread");
            var other = new StairRun { From = new Vector2(-150f, 140f), To = new Vector2(-150f, 130f), Width = 2f };
            other.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "blackmarble_column_1", Position = new Vector3(-150f, 30f, 135f) });
            StairStructures.Add(other);
            Agree("island 2's staircase added");
            CrossIslandReads.Current = 3;
            Agree("on island 3's thread");
            CrossIslandReads.Current = 0;
            Agree("back on the main thread");
            StairStructures.Reset();
            Agree("the staircases gone");
        }
        finally
        {
            CrossIslandReads.Current = 0;
            IslandMemos.End(2);
            IslandMemos.End(3);
            StairKeepOut.ForUncachedParts = false;
        }
    }

    /// <summary>The road search's model of a flight's own deck (StairKeepOut.DeckModel) is the deck as
    /// a road under it reads it (BridgeStructures.UnderDeck) in the kit it is drawn in (no solve): its walk between its ends' edges, from
    /// its floor to its surface, and each support its kit's owner keeps roads out of from the ground or its underside up to the floor;
    /// a short end's way priced in the search is refused where its flight meets it (StructureEnds.Priced), laid at commit on the
    /// solved structure.</summary>
    [Fact]
    public void AFlightsOwnDeckInTheSearchIsItsModel()
    {
        var near = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(1f, 0f), 30f, 0);
        var far = new StructureEnds.End(new Vector2(40f, 0f), new Vector2(-1f, 0f), 30f, 0);
        var supports = new[]
        {
            new BridgeStructures.KeptOut(new Vector2(8f, 0f), 1f, 2f, float.NegativeInfinity),
            new BridgeStructures.KeptOut(new Vector2(8f, 0f), 1.5f, 3f, -2.5f),
        };
        var deck = new BridgeStructures.UnderDeck(BridgeStructures.Kit.DvergrViaduct, near, far, 30f, 4f, new Vector2(1f, 0f), supports, false);
        StairKeepOut model = StairKeepOut.ModelOf(deck)!;
        float floor = 30f - BridgeStructures.DeckDepth(BridgeStructures.Kit.DvergrViaduct);
        Assert.Collection(model.Boxes,
            b => { Assert.Equal(new Vector2(20f, 0f), b.Centre); Assert.Equal(20f, b.HalfU, 3); Assert.Equal(4f, b.HalfV, 3); Assert.Equal(floor, b.Low, 3); Assert.Equal(30f, b.High, 3); },
            b => { Assert.Equal(new Vector2(8f, 0f), b.Centre); Assert.Equal(1f, b.HalfU, 3); Assert.Equal(2f, b.HalfV, 3); Assert.True(float.IsNegativeInfinity(b.Low)); Assert.Equal(floor, b.High, 3); },
            b => { Assert.Equal(1.5f, b.HalfU, 3); Assert.Equal(3f, b.HalfV, 3); Assert.Equal(27.5f, b.Low, 3); Assert.Equal(floor, b.High, 3); });
        Assert.Null(StairKeepOut.ModelOf(null));

        // A bridge laid: the search's walk reads the model, the commit's the solve.
        var world = new RiverWorld();
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        try
        {
            var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-280, -280), Max = new Vector2(280, 280) };
            for (int x = -35; x <= 35; x++) for (int z = -35; z <= 35; z++) island.Cells.Add(new Vector2Int(x, z));
            var across = ManualRoads.Prepare(RoadRules.Plain, new[] { new Vector2(-100f, 0f), new Vector2(100f, 0f) }, false, new[] { island });
            RoadCrossing bridge = Assert.Single(across.NewCrossings, c => c.Kind == CrossingKind.Bridge);
            var (end, _) = BridgeStructures.Ends(bridge, world, TestRecord.Current);
            StairKeepOut? deckModel = StairKeepOut.DeckModel(bridge, world, TestRecord.Current);
            Assert.NotNull(deckModel);
            Assert.Same(deckModel, StairKeepOut.DeckModel(bridge, world, TestRecord.Current));
            Assert.Equal(StairKeepOut.ModelOf(BridgeStructures.UnderDeckOf(bridge, world, BridgeStructures.Drawn(bridge, world, TestRecord.Current), TestRecord.Current))!.Boxes.Select(Key),
                deckModel!.Boxes.Select(Key));

            // A way priced in the search (StructureEnds.Priced) is refused where a piece of its straight flight meets its deck's
            // model as given (the body in the way of its flight down off this end; through the end's joint, StairKeepOut.Leaving, a body
            // off the deck is left out, as of the solved structure).
            var under = new BridgeStructures.UnderDeck(null, end, end, end.Height, 4f, end.Up,
                new[] { new BridgeStructures.KeptOut(end.Edge - end.Up * 3f, 1f, 2f, float.NegativeInfinity) }, false);
            StairKeepOut pier = StairKeepOut.ModelOf(under)!;
            Assert.Equal("blocked", StructureEnds.PriceOf(end, 2, world, StairKit.Of("blackmarble"), pier, 4, TestRecord.Current).Refusal);
        }
        finally { }

        static string Key(StairKeepOut.Box b) => FormattableString.Invariant($"{b.Centre} {b.U} {b.HalfU} {b.HalfV} {b.Low} {b.High} {b.Kind}");
    }

    /// <summary>Every body of <paramref name="c"/>'s structure stands in the box read from its crossing alone (BridgeStructures.BoxOf).</summary>
    internal static void StandsInItsBox(RoadCrossing c, WorldGenerator world)
    {
        var (low, high) = BridgeStructures.BoxOf(c);
        foreach (StairKeepOut.Box b in StairKeepOut.Built(c, world, RoadRules.OfNetwork)!.Boxes)
        {
            float r = Mathf.Sqrt(b.HalfU * b.HalfU + b.HalfV * b.HalfV);
            Assert.True(b.Centre.x - r >= low.x && b.Centre.x + r <= high.x && b.Centre.y - r >= low.y && b.Centre.y + r <= high.y,
                $"{b.Kind} at {b.Centre} stands outside {low} - {high}");
        }
    }

    /// <summary>A walk has the bodies solved only of the structures it comes near: three bridges laid, a walk by one solves that one, one
    /// far from all of them none, and one asked everywhere all; its bodies are those it has where all are solved beforehand.</summary>
    [Fact]
    public void AWalkSolvesOnlyTheStructuresItComesNear()
    {
        var world = new RiverWorld { Sea = true };
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-280, -280), Max = new Vector2(280, 280) };
        for (int x = -35; x <= 35; x++) for (int z = -35; z <= 35; z++) island.Cells.Add(new Vector2Int(x, z));
        foreach (float z in new[] { -160f, 0f, 160f })
            ManualRoads.Commit(ManualRoads.Prepare(RoadRules.Plain, new[] { new Vector2(-100f, z), new Vector2(100f, z) }, false, new[] { island }), RoadRules.OfNetwork);
        Assert.Equal(3, RoadNetworkGenerator.LaidStructures().Count);
        foreach (RoadCrossing bridge in RoadNetworkGenerator.LaidStructures()) StandsInItsBox(bridge, world);
        ManualRoads.ForgetSearch();
        int Solved((float, float, float, float)? region)
        {
            StairKeepOut.ForUncachedParts = true;
            StairKeepOut? all = StairKeepOut.ForWalk(world, null, null, region, out string allParts, RoadRules.OfNetwork);
            StairKeepOut.ForUncachedParts = false;
            StairKeepOut.Reset();
            int read = StairKeepOut.ReadForTests;
            StairKeepOut? near = StairKeepOut.ForWalk(world, null, null, region, out _, RoadRules.OfNetwork);
            Assert.Equal(all?.Boxes.Select(Key), near?.Boxes.Select(Key));
            return StairKeepOut.ReadForTests - read;
        }
        try
        {
            Assert.Equal(0, Solved((180f, -20f, 200f, 20f)));
            Assert.Equal(1, Solved((-10f, -5f, 10f, 5f)));
            Assert.Equal(3, Solved(null));
        }
        finally { StairKeepOut.ForUncachedParts = false; }

        static string Key(StairKeepOut.Box b) => FormattableString.Invariant($"{b.Centre} {b.U} {b.HalfU} {b.HalfV} {b.Low} {b.High} {b.Kind} {b.From}");
    }

    /// <summary>What is laid is read again by a walk under other rules on the same thread, not by one that only searches longer.</summary>
    [Fact]
    public void AWalkUnderOtherRulesReadsWhatIsLaidAgain()
    {
        var world = new RiverWorld { Sea = true };
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-280, -280), Max = new Vector2(280, 280) };
        for (int x = -35; x <= 35; x++) for (int z = -35; z <= 35; z++) island.Cells.Add(new Vector2Int(x, z));
        ManualRoads.Commit(ManualRoads.Prepare(RoadRules.Plain, new[] { new Vector2(-100f, 0f), new Vector2(100f, 0f) }, false, new[] { island }), RoadRules.OfNetwork);
        StairKeepOut.Reset();
        int Read(RoadRules rules)
        {
            int read = StairKeepOut.ReadForTests;
            Assert.NotNull(StairKeepOut.ForWalk(world, null, null, (-10f, -5f, 10f, 5f), out _, rules));
            return StairKeepOut.ReadForTests - read;
        }
        Assert.Equal(1, Read(RoadRules.Plain));
        Assert.Equal(0, Read(RoadRules.Plain with { StairStall = 1 }));
        Assert.Equal(1, Read(RoadRules.Plain with { Weathered = !RoadRules.Plain.Weathered }));
        Assert.Equal(1, Read(RoadRules.Plain));
    }

    /// <summary>What is laid is read again by a walk among other places that stand there, and is what it is among them; not by one whose line is only
    /// led round more, nor among places far from it.</summary>
    [Fact]
    public void AWalkAmongOtherPlacesReadsWhatIsLaidAgain()
    {
        var world = new RiverWorld { Sea = true };
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-280, -280), Max = new Vector2(280, 280) };
        for (int x = -35; x <= 35; x++) for (int z = -35; z <= 35; z++) island.Cells.Add(new Vector2Int(x, z));
        ManualRoads.Commit(ManualRoads.Prepare(RoadRules.Plain, new[] { new Vector2(-100f, 0f), new Vector2(100f, 0f) }, false, new[] { island }), RoadRules.OfNetwork);
        StairKeepOut.Reset();
        string Bodies() => string.Join(" ", StairKeepOut.ForWalk(world, null, null, (-10f, -5f, 10f, 5f), out _, RoadRules.Plain)?.Boxes.Select(b => $"{b.Centre} {b.Low} {b.High}") ?? Array.Empty<string>());
        (int, string) Read()
        {
            int read = StairKeepOut.ReadForTests;
            string bodies = Bodies();
            return (StairKeepOut.ReadForTests - read, bodies);
        }
        string Afresh()
        {
            StairKeepOut.ForUncachedParts = true;
            StairKeepOut.Reset();
            string bodies = Bodies();
            StairKeepOut.ForUncachedParts = false;
            StairKeepOut.Reset();
            return bodies;
        }
        RoadLocationProtection.Footprint At(float x) => new(new Vector2(x, 0f), 8f);
        IDisposable Among(params RoadLocationProtection.Footprint[] line) => RoadLocationProtection.UseKeepOutOverlay(line, new[] { At(0f) });
        IDisposable FarFrom() => RoadLocationProtection.UseKeepOutOverlay(new[] { At(2000f) });
        try
        {
            string alone = Afresh(), among;
            using (Among(At(0f))) among = Afresh();
            Assert.NotEqual(alone, among);
            Assert.Equal((1, alone), Read());
            using (Among(At(0f))) Assert.Equal((1, among), Read());
            using (Among(At(0f), At(40f))) Assert.Equal((0, among), Read());
            Assert.Equal((1, alone), Read());
            using (FarFrom()) Assert.Equal((0, alone), Read());
        }
        finally { StairKeepOut.ForUncachedParts = false; }
    }

    /// <summary>What a later manual road keeps out of is a bridge as it stands: its kit chosen, its ends met and cut, the ground its road
    /// left. Not the bodies the road's own search solved before any of that, asked here as the search and its checks ask them.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALaterManualRoadReadsABridgeAsItStands(bool budget)
    {
        var world = new RiverWorld();
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-280, -280), Max = new Vector2(280, 280) };
        for (int x = -35; x <= 35; x++) for (int z = -35; z <= 35; z++) island.Cells.Add(new Vector2Int(x, z));
        RoadRules rules = budget ? ManualRoads.SearchRules(RoadRules.Plain, 2 * RoadRules.Plain.ManualPathfindingMaxIterations) : RoadRules.Plain;
        var across = ManualRoads.Prepare(rules, new[] { new Vector2(-100f, 0f), new Vector2(100f, 0f) }, false, new[] { island });
        RoadCrossing bridge = Assert.Single(across.NewCrossings, c => c.Kind == CrossingKind.Bridge);
        string searched = Key(StairKeepOut.OfStructure(bridge, world, whole: true, rules));
        StairKeepOut.OfStructure(bridge, world, whole: false, rules);
        ManualRoads.Commit(across, RoadRules.OfNetwork);

        Assert.True(BridgeStructures.Chosen(bridge.Kit), "the bridge's kit is not chosen as it is built");
        string stands = Key(StairKeepOut.Built(bridge, world, RoadRules.OfNetwork));
        Assert.NotEqual(searched, stands);
        // The walks' reading of the network, whole, and the deck later roads pass under.
        Assert.Equal(stands, Key(StairKeepOut.OfStructure(bridge, world, whole: true, RoadRules.OfNetwork)));
        Assert.Equal(stands, Key(StairKeepOut.ForWalk(world, null, null, out _, RoadRules.OfNetwork)));
        Assert.Equal(Key(StairKeepOut.Built(bridge, world, RoadRules.OfNetwork, whole: false)), Key(Assert.Single(RoadNetworkGenerator.LaidUndersForTests())!.Bodies));

        static string Key(StairKeepOut? k) => string.Join(Environment.NewLine, k!.Boxes.Select(b => FormattableString.Invariant($"{b.Centre} {b.U} {b.HalfU} {b.HalfV} {b.Low} {b.High} {b.Kind}")).OrderBy(s => s, StringComparer.Ordinal));
    }

    private static StairRun Supported(int island)
    {
        var run = new StairRun { From = new Vector2(150f, 140f), To = new Vector2(150f, 130f), Width = 2f, Island = island };
        run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "blackmarble_column_1", Position = new Vector3(150f, 30f, 135f) });
        return run;
    }

    /// <summary>An island built lets go of the parts its worker's walks read, held till then by the worker's buffers, which the run
    /// keeps to its end, and of its own staircases' bodies, no other island's.</summary>
    [Fact]
    public void AnIslandsEndLetsGoOfItsWorkersWalks()
    {
        var world = new RiverWorld();
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        StairRun[] runs = { Supported(3), Supported(4) };
        var bodies = Array.ConvertAll(runs, run => StairKeepOut.OfSupports(run));
        var held = Walked(world);
        StairKeepOut.ForgetIsland(3);
        Assert.NotSame(bodies[0], StairKeepOut.OfSupports(runs[0]));
        Assert.Same(bodies[1], StairKeepOut.OfSupports(runs[1]));
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(held.IsAlive);
        RoadNetworkGenerator.ReleaseGenerationResources();
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference Walked(WorldGenerator world)
    {
        StairKeepOut.ForWalk(world, null, null, out _, TestRecord.Current);
        object scratch = typeof(StairKeepOut).GetField("t_network", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        return new WeakReference(scratch.GetType().GetField("Network")!.GetValue(scratch)!);
    }

    /// <summary>A structure's bodies are kept for the island that asked (StairKeepOut.OfStructure, DeckModel, Leaving: IslandMemos)
    /// and let go of when that island is built (IslandMemos.End, from RoadNetworkGenerator.LetGoOfIsland): the
    /// same bridge asked on island 1 and island 2 gets each island its own sets, the same boxes; island 1 built forgets its own and
    /// none of island 2's; asked again, they are made as they were.</summary>
    [Fact]
    public void AnIslandsBodiesAreKeptForItAndLetGoOfWhenItIsBuilt()
    {
        var world = new RiverWorld();
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        {
            var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-280, -280), Max = new Vector2(280, 280) };
            for (int x = -35; x <= 35; x++) for (int z = -35; z <= 35; z++) island.Cells.Add(new Vector2Int(x, z));
            var across = ManualRoads.Prepare(RoadRules.Plain, new[] { new Vector2(-100f, 0f), new Vector2(100f, 0f) }, false, new[] { island });
            RoadCrossing bridge = Assert.Single(across.NewCrossings, c => c.Kind == CrossingKind.Bridge);
            var (end, _) = BridgeStructures.Ends(bridge, world, TestRecord.Current);
            StairKeepOut.Reset();
            IslandMemos.Begin(1);
            IslandMemos.Begin(2);
            (StairKeepOut? model, StairKeepOut? deck, StairKeepOut? leaving) Ask(int on) => CrossIslandReads.On(on, () =>
            {
                StairKeepOut? m = StairKeepOut.DeckModel(bridge, world, TestRecord.Current);
                StairKeepOut? d = StairKeepOut.OfStructure(bridge, world, whole: false, TestRecord.Current);
                return (m, d, StairKeepOut.Leaving(d, end));
            });

            var one = Ask(1);
            Assert.NotNull(one.model);
            Assert.NotNull(one.deck);
            Assert.Same(one.model, Ask(1).model);
            int kept = IslandMemos.Held(1);
            Assert.Equal(3, kept);
            var two = Ask(2);
            Assert.NotSame(one.model, two.model);
            Assert.NotSame(one.deck, two.deck);
            Assert.Equal(one.model!.Boxes.Select(Key), two.model!.Boxes.Select(Key));
            Assert.Equal(one.deck!.Boxes.Select(Key), two.deck!.Boxes.Select(Key));
            Assert.Equal(kept, IslandMemos.Held(2));

            IslandMemos.End(1);
            Assert.Equal(0, IslandMemos.Held(1));
            Assert.Equal(kept, IslandMemos.Held(2));
            Assert.Same(two.model, Ask(2).model);
            IslandMemos.Begin(1);
            var again = Ask(1);
            Assert.NotSame(one.model, again.model);
            Assert.Equal(one.model.Boxes.Select(Key), again.model!.Boxes.Select(Key));
            Assert.Equal(one.deck.Boxes.Select(Key), again.deck!.Boxes.Select(Key));
            Assert.Equal(one.leaving?.Boxes.Select(Key), again.leaving?.Boxes.Select(Key));
            IslandMemos.End(1);
            IslandMemos.End(2);
        }

        static string Key(StairKeepOut.Box b) => FormattableString.Invariant($"{b.Centre} {b.U} {b.HalfU} {b.HalfV} {b.Low} {b.High} {b.Kind}");
    }

    /// <summary>A short end's way priced in the search (StructureEnds.Priced) is priced once for the network as it stands: asked again,
    /// the verdict kept is the one worked out afresh from every input it reads (StructureEnds.PriceOf: the flight laid for it), at each end, up and down,
    /// the way met where it is met, its foot and climb the flight's.</summary>
    [Fact]
    public void AWayPricedAgainIsTheWayPricedAfresh()
    {
        var world = new RiverWorld();
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        try
        {
            var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-280, -280), Max = new Vector2(280, 280) };
            for (int x = -35; x <= 35; x++) for (int z = -35; z <= 35; z++) island.Cells.Add(new Vector2Int(x, z));
            var across = ManualRoads.Prepare(RoadRules.Plain, new[] { new Vector2(-100f, 0f), new Vector2(100f, 0f) }, false, new[] { island });
            RoadCrossing bridge = Assert.Single(across.NewCrossings, c => c.Kind == CrossingKind.Bridge);
            var (near, far) = BridgeStructures.Ends(bridge, world, TestRecord.Current);
            StairKit kit = StairKit.Of("blackmarble");
            int met = 0;
            foreach (StructureEnds.End end in new[] { near, far })
                foreach (int steps in new[] { -4, -3, -2, -1, 1, 2, 3, 4 })
                {
                    StairKeepOut? model = StairKeepOut.Leaving(StairKeepOut.DeckModel(bridge, world, TestRecord.Current), end);
                    StructureEnds.PricedWay fresh = StructureEnds.PriceOf(end, steps, world, kit, model, 4, TestRecord.Current);
                    DeckFlight? first = StructureEnds.Priced(end, steps, bridge, world, kit, 4, TestRecord.Current);
                    DeckFlight? again = StructureEnds.Priced(end, steps, bridge, world, kit, 4, TestRecord.Current);
                    Assert.Equal(fresh.Refusal == null, first != null);
                    Assert.Equal(fresh.Refusal == null, again != null);
                    if (first == null) continue;
                    met++;
                    foreach (DeckFlight f in new[] { first, again! })
                    {
                        Assert.True(f.Priced);
                        Assert.Equal(steps < 0, f.Climbs);
                        Assert.Equal(fresh.Short, f.Short);
                        Assert.Equal(fresh.Foot, f.Foot);
                        Assert.Equal(fresh.FootUp, f.FootUp);
                        Assert.Equal(fresh.FootHeight, f.FootHeight);
                        Assert.Equal(fresh.LowEdge, f.LowEdge);
                    }
                }
            Assert.True(met > 0, "no way met");
        }
        finally { }
    }

    /// <summary>A crossing's gates and an end's ways are answered for what the search asking goes round, zones and places alike: never with what one that goes round
    /// something else remembered, and without asking again for one that goes round the same.</summary>
    [Fact]
    public void AGateIsAnsweredForWhatItsSearchGoesRound()
    {
        var world = new RiverWorld();
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-280, -280), Max = new Vector2(280, 280) };
        for (int x = -35; x <= 35; x++) for (int z = -35; z <= 35; z++) island.Cells.Add(new Vector2Int(x, z));
        var across = ManualRoads.Prepare(RoadRules.Plain, new[] { new Vector2(-100f, 0f), new Vector2(100f, 0f) }, false, new[] { island });
        RoadCrossing bridge = Assert.Single(across.NewCrossings, c => c.Kind == CrossingKind.Bridge);
        var (near, _) = BridgeStructures.Ends(bridge, world, RoadRules.Plain);
        StairKit kit = StairKit.Of("blackmarble");
        int[] steps = { -4, -3, -2, -1, 1, 2, 3, 4 };
        Vector2 foot = steps.Select(s => StructureEnds.Priced(near, s, bridge, world, kit, 4, RoadRules.Plain)).First(f => f != null)!.Foot;
        Vector2s zone = ZoneSystem.GetZone(new Vector3(foot.x, 0f, foot.y));
        IDisposable None() => new Undoing(() => { });
        IDisposable Place() => RoadLocationProtection.UseKeepOutOverlay(new[] { new RoadLocationProtection.Footprint(foot, 3f) });
        IDisposable Zone() => NetworkCutoff.AvoidWhilePlanning(new HashSet<Vector2s> { zone }, 0f);
        (string gates, string ways) Ask(Func<IDisposable> round)
        {
            using (round())
            {
                StructureEnds.CrossingGates gates = StructureEnds.Gates(bridge, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain);
                string Said(StructureEnds.EndGate[] end) => string.Join(" ", end.Select(g => $"{g.Heading}/{g.Ways.Best?.Steps}/{g.Ways.Down?.Steps}/{g.Ways.Up?.Steps}"));
                return ($"{Said(gates.Near)} | {Said(gates.Far)}", string.Join(" ", steps.Select(s => StructureEnds.Priced(near, s, bridge, world, kit, 4, RoadRules.Plain) != null)));
            }
        }
        var asked = new[] { None, Place, Zone };
        var afresh = asked.Select(round => { IslandMemos.End(0); return Ask(round); }).ToArray();
        Assert.NotEqual(afresh[0].ways, afresh[1].ways);
        Assert.NotEqual(afresh[0].gates, afresh[1].gates);
        foreach (int first in new[] { 0, 1, 2 })
        {
            IslandMemos.End(0);
            for (int i = 0; i < 3; i++) Assert.Equal(afresh[(first + i) % 3], Ask(asked[(first + i) % 3]));
            int held = IslandMemos.Held(0), priced = StructureEnds.PricedFresh;
            foreach (int i in new[] { 0, 1, 2 }) Assert.Equal(afresh[i], Ask(asked[i]));
            Assert.Equal((held, priced), (IslandMemos.Held(0), StructureEnds.PricedFresh));
        }

        // A spot only the road's line is led round, as an attempt learns one: asked afresh where it lies in the way, and nowhere else.
        IDisposable Learned(Vector2 at) => RoadLocationProtection.UseKeepOutOverlay(new[] { new RoadLocationProtection.Footprint(at, 3f) }, Array.Empty<RoadLocationProtection.Footprint>());
        IslandMemos.End(0);
        var round = Ask(() => Learned(foot));
        Assert.NotEqual(afresh[0].ways, round.ways);
        Assert.NotEqual(afresh[0].gates, round.gates);
        Assert.Equal(afresh[0], Ask(None));
        Assert.Equal(round, Ask(() => Learned(foot)));
        Assert.Equal(afresh[0], Ask(None));
        StructureEnds.CrossingGates Kept() => StructureEnds.Gates(bridge, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain);
        StructureEnds.CrossingGates kept = Kept();
        int fresh = StructureEnds.PricedFresh;
        Assert.Equal(afresh[0], Ask(() => Learned(foot + new Vector2(0f, 200f))));
        using (Learned(foot - new Vector2(0f, 200f))) Assert.Same(kept, Kept());
        Assert.Equal(fresh, StructureEnds.PricedFresh);

        // Another search, led round other spots, keeps its own price while this one works out the same way: each has its own.
        int way = steps.First(s => StructureEnds.Priced(near, s, bridge, world, kit, 4, RoadRules.Plain) != null);
        bool Open() => StructureEnds.Priced(near, way, bridge, world, kit, 4, RoadRules.Plain) != null;
        IslandMemos.End(0);
        bool meanwhile = true;
        StructureEnds.PricedForTests = () =>
        {
            StructureEnds.PricedForTests = null;
            using (Learned(foot)) meanwhile = Open();
        };
        try { Assert.True(Open()); }
        finally { StructureEnds.PricedForTests = null; }
        Assert.False(meanwhile);
        Assert.True(Open());
    }

    /// <summary>A flight's walk held to its region (StairKeepOut.InRegion, a short flight down's bodies): for every walking box
    /// within the region, the bodies there meet what the network's whole set meets, the same body first, said the same, with
    /// every switch, at each end of a bridge laid and at a ford's end with a staircase beside it.</summary>
    [Fact]
    public void AFlightsBodiesInItsRegionMeetWhatTheWholeSetMeets()
    {
        var world = new RiverWorld();
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        try
        {
            var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-280, -280), Max = new Vector2(280, 280) };
            for (int x = -35; x <= 35; x++) for (int z = -35; z <= 35; z++) island.Cells.Add(new Vector2Int(x, z));
            var across = ManualRoads.Prepare(RoadRules.Plain, new[] { new Vector2(-100f, 0f), new Vector2(100f, 0f) }, false, new[] { island });
            RoadCrossing bridge = Assert.Single(across.NewCrossings, c => c.Kind == CrossingKind.Bridge);
            ManualRoads.Commit(across, TestRecord.Current);
            var (near, far) = BridgeStructures.Ends(bridge, world, TestRecord.Current);
            var elsewhere = RoadCrossing.Between(new Vector2(150f, 150f), new Vector2(160f, 150f), 0f, new Vector2(155f, 150f), 0f, CrossingKind.Ford);
            var away = new StructureEnds.End(new Vector2(160f, 150f), new Vector2(-1f, 0f), 0f, 0);
            var run = new StairRun { From = new Vector2(150f, 140f), To = new Vector2(150f, 130f), Width = 2f };
            run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "blackmarble_column_1", Position = new Vector3(150f, 30f, 135f) });
            StairStructures.Add(run);
            int walks = 0, met = 0;
            foreach (var (own, at) in new[] { (bridge, near), (bridge, far), (elsewhere, away) })
            {
                StairKeepOut whole = StairKeepOut.ForWalk(world, own, at, null, out _, TestRecord.Current) ?? StairKeepOut.None;
                foreach (float reach in new[] { 4f, 9f, 16f })
                {
                    var region = (at.Edge.x - reach, at.Edge.y - reach, at.Edge.x + reach, at.Edge.y + reach);
                    StairKeepOut there = StairKeepOut.ForWalk(world, own, at, region, out _, TestRecord.Current) ?? StairKeepOut.None; // none there: nothing met
                    // Walking boxes 2 m by 2 m, turned 0 and 45 degrees, wholly within the region (their corners' circle in it).
                    float r = Mathf.Sqrt(2f);
                    for (float x = region.Item1 + r; x <= region.Item3 - r; x += 0.75f)
                        for (float z = region.Item2 + r; z <= region.Item4 - r; z += 0.75f)
                            for (float y = 20f; y <= 40f; y += 1.5f)
                                foreach (float yaw in new[] { 0f, 45f })
                                {
                                    var walk = new StairClearance(new Vector3(x, y, z), new Vector3(1f, 0.5f, 1f), yaw, y);
                                    Vector2? a = whole.MetAt(walk, out StructurePieceKind ka, out StairKeepOut.Source fa);
                                    Vector2? b = there.MetAt(walk, out StructurePieceKind kb, out StairKeepOut.Source fb);
                                    Assert.True(a == b && (a == null || ka == kb && fa == fb), $"{own.Kind} reach {reach} at ({x}, {y}, {z}) yaw {yaw}: {a} {ka} {fa} whole, {b} {kb} {fb} there");
                                    walks++;
                                    if (a != null) met++;
                                }
                }
            }
            Assert.True(met > 0 && met < walks, $"{met} of {walks} walks met a body: the case is not set");
        }
        finally { }
    }

    /// <summary>A river 40 m wide between 33 m banks over Meadows (ManualRoadPipelineTests' river).</summary>
    private sealed class RiverWorld : WorldGenerator
    {
        /// <summary>Deep sea between strips of land 120 m wide, one every 160 m of z: no road goes round over another's bridge.</summary>
        public bool Sea;
        public override float GetHeight(float wx, float wy) =>
            Mathf.Abs(wx) > 300f || Mathf.Abs(wy) > 300f || Sea && Mathf.Abs(wy - 160f * Mathf.Round(wy / 160f)) > 60f ? 0f : Mathf.Abs(wx) < 20f ? 22f : 33f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Abs(wx) < 40f ? Mathf.Clamp01(1f - Mathf.Abs(wx) / 40f) : 0f;
            width = weight > 0f ? 80f : 0f;
        }
        public override int GetSeed() => 78;
    }
}
