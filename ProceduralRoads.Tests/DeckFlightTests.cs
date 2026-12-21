using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// A flight off a structure's deck (RoadStairRuns.DeckFlight, StructureEnds.ShortFlight) is laid from a foot on the road
/// up to the deck's end row and meets the deck head-on: its top stairs' high edge on the deck's edge, their tread the deck's
/// walking surface, the deck's width (StructureEnds.OnTheDeck); and the end reader walks off its top onto the deck
/// (StairStructures.MetAtEnds reads the deck's last module for a run whose top is a deck, StairRun.DeckTop).
/// </summary>
public class DeckFlightTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    /// <summary>A Mistlands face falling half a metre a metre (a flight's own slope) toward -z from a rim at z = 0 (59.5 m), to a
    /// flat at 28 m from z = -63.</summary>
    private sealed class FaceWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => wy >= 0f ? 59.5f : Mathf.Max(28f, 59.5f + 0.5f * wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 91;
    }

    public DeckFlightTests()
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

    [Fact]
    public void AFlightOffTheDeckMeetsItFlushAndTheEndReaderWalksOntoTheDeck()
    {
        var world = new FaceWorld();
        // The deck's end: its edge at the rim, the way onto it +z, its walking surface 60 m (half a metre over the rim).
        var deck = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(0f, 1f), 60f, 0);
        var row = new StairContinuation(deck.Edge, 180f, deck.Height, StairPieceKind.Landing, 1);
        StairPlan plan = RoadStairRuns.DeckFlight(row, new Vector2(0f, -64f), false, StairKit.BlackMarble, world, RoadRules.Default);
        Assert.True(plan.Reached, plan.Reason);
        Assert.True(plan.Reversed);
        Assert.True(StructureEnds.OnTheDeck(plan, deck), string.Join("; ", plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair).OrderByDescending(p => p.Position.y).Take(4).Select(p => $"{p.Prefab} {p.Position} yaw {p.YawDegrees}")));
        // The 0.2 m step: the same flight against a deck within StepUp is still met, past the step it is refused.
        Assert.True(StructureEnds.OnTheDeck(plan, new StructureEnds.End(deck.Edge, deck.Up, deck.Height + StairLayout.StepUp - 0.05f, 0)));
        Assert.False(StructureEnds.OnTheDeck(plan, new StructureEnds.End(deck.Edge, deck.Up, deck.Height + StairLayout.StepUp + 0.05f, 0)));
        Assert.Equal(BridgeLayout.EndStairsWidth, plan.Width);
        Assert.True(plan.Rise >= 30f - 0.01f);

        Vector3 foot = plan.Foot!.Value;
        StairRun run = StairRun.FromPlan(new Vector2(foot.x, foot.z), deck.Edge, plan.Width, plan, StairKit.BlackMarble);
        float Ground(float x, float z) => world.GetHeight(x, z);
        StairEnds.End top = StairEnds.Read(run, Ground, TestRecord.Current, StairStructures.MetAtEnds(run, Array.Empty<StairRun>())).Single(e => e.Top);
        Assert.False(top.Joined);
        run.DeckTop = (deck.Edge, deck.Up, deck.Height);
        top = StairEnds.Read(run, Ground, TestRecord.Current, StairStructures.MetAtEnds(run, Array.Empty<StairRun>())).Single(e => e.Top);
        Assert.True(top.Joined, top.Why);
    }

    /// <summary>
    /// A staircase end is joined onto the deck it meets only where a walker steps onto it (StairLayout.Walkable, the one walk rule),
    /// not within the 0.6 m band the rails read an edge walked across by (StairEnds.Walks): the same flight whose deck stands 0.1 m
    /// off its top is joined, one 0.5 m off is not.
    /// </summary>
    [Theory]
    [InlineData(0.1f, true)]
    [InlineData(0.5f, false)]
    public void AStaircaseEndIsJoinedOntoADeckOnlyWhereAWalkerStepsOntoIt(float deckOver, bool joined)
    {
        var world = new FaceWorld();
        var deck = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(0f, 1f), 60f, 0);
        var row = new StairContinuation(deck.Edge, 180f, deck.Height, StairPieceKind.Landing, 1);
        StairPlan plan = RoadStairRuns.DeckFlight(row, new Vector2(0f, -64f), false, StairKit.BlackMarble, world, RoadRules.Default);
        Assert.True(plan.Reached, plan.Reason);
        Vector3 foot = plan.Foot!.Value;
        StairRun run = StairRun.FromPlan(new Vector2(foot.x, foot.z), deck.Edge, plan.Width, plan, StairKit.BlackMarble);
        float Ground(float x, float z) => world.GetHeight(x, z);
        run.DeckTop = (deck.Edge, deck.Up, deck.Height + deckOver);
        StairEnds.End top = StairEnds.Read(run, Ground, TestRecord.Current, StairStructures.MetAtEnds(run, Array.Empty<StairRun>())).Single(e => e.Top);
        Assert.Equal(joined, top.Joined);
    }
    /// <summary>A fixture's ground (StairLayoutTests.FixtureGround on its 8 m grid), the Mistlands throughout.</summary>
    private sealed class FixtureWorld : WorldGenerator
    {
        private readonly Func<float, float, float> m_ground;
        public FixtureWorld(string fixture) => m_ground = StairLayoutTests.FixtureGround(fixture, 8);
        public override float GetHeight(float wx, float wy) => m_ground(wx, wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 94;
    }

    /// <summary>A deck flight pair the game laid: a viaduct 40 m across a Mistlands valley, its deck 61.56 m from (5720, -5344)
    /// to (5760, -5344), a flight off each end down to its road (the deck ends and feet as the game tried them). Both are laid
    /// searched down, flush on the deck, with no switchback node; the 180 laid only as the two moves or off a square whose state
    /// another run took (StairLayout.InA180).</summary>
    [Theory]
    [InlineData(5761f, -1f, 90f, 5752f, -5400f)]
    [InlineData(5719f, 1f, 270f, 5688f, -5344f)]
    public void AValleyViaductsFlightsOffBothDeckEndsAreLaidSearchedDown(float edgeX, float upX, float heading, float footX, float footZ)
    {
        var world = new FixtureWorld("deck-flights-off-a-valley-viaduct-8m.txt");
        var deck = new StructureEnds.End(new Vector2(edgeX, -5344f), new Vector2(upX, 0f), 61.5625f, 0);
        var row = new StairContinuation(deck.Edge, heading, deck.Height, StairPieceKind.Landing, 1);
        StairPlan plan = RoadStairRuns.DeckFlight(row, new Vector2(footX, footZ), false, StairKit.BlackMarble, world, RoadRules.Default);
        Assert.True(plan.Reached, plan.Reason);
        Assert.True(plan.Reversed);
        Assert.True(StructureEnds.OnTheDeck(plan, deck));
        Assert.Equal(0, plan.Switchbacks);
        Vector3 foot = plan.Foot!.Value;
        Assert.True(Vector2.Distance(new Vector2(foot.x, foot.z), new Vector2(footX, footZ)) < 8f, $"foot at {foot}, {plan.Expansions} expansions");
        Assert.True(plan.Rise > 10f, $"rise {plan.Rise}");
    }

    /// <summary>A Mistlands wall rising half a metre a metre toward -z from a rim at z = 0 (59.5 m) to a shelf at 91.5 m.</summary>
    private sealed class WallWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => wy >= 0f ? 59.5f : Mathf.Min(91.5f, 59.5f - 0.5f * wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 92;
    }

    /// <summary>The deck in a valley's wall, the road on the slope over it: the flight climbs on from the deck's row, its first
    /// stairs' low edge on the deck's edge at the deck's surface (StructureEnds.OnTheDeck).</summary>
    [Fact]
    public void AFlightUpFromTheDeckLeavesItFlush()
    {
        var world = new WallWorld();
        var deck = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(0f, 1f), 60f, 0);
        var row = new StairContinuation(deck.Edge, 180f, deck.Height, StairPieceKind.Landing, 1);
        StairPlan plan = RoadStairRuns.DeckFlight(row, new Vector2(0f, -64f), true, StairKit.BlackMarble, world, RoadRules.Default);
        Assert.True(plan.Reached, plan.Reason);
        Assert.False(plan.Reversed);
        Assert.True(StructureEnds.OnTheDeck(plan, deck), string.Join("; ", plan.Pieces.Where(p => p.Kind is StairPieceKind.Stair or StairPieceKind.Landing).OrderBy(p => Mathf.Abs(p.Position.y - 60f)).Take(4).Select(p => $"{p.Kind} {p.Position} yaw {p.YawDegrees}")));
        Assert.True(plan.End.y > 85f);
    }

    /// <summary>The face falling toward -z and across it toward -x a metre and a half a metre: a 4 m flight down it lies buried at its
    /// uphill edge.</summary>
    private sealed class CrossFaceWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => wy >= 0f ? 59.5f : Mathf.Max(28f, 59.5f + 0.5f * wy + Mathf.Clamp(wx, -6f, 6f) * 1.5f);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 93;
    }

    /// <summary>The rows the cross slope buries are laid in terraces with battered faces beside them, every cut within the
    /// terrain's cap (RoadConstants.TerrainDeltaMax), the flight still flush on the deck.</summary>
    [Fact]
    public void ACutFlightTerracesItsBuriedRowsWithinTheCap()
    {
        var world = new CrossFaceWorld();
        var deck = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(0f, 1f), 60f, 0);
        var row = new StairContinuation(deck.Edge, 180f, deck.Height, StairPieceKind.Landing, 1);
        StairPlan cut = RoadStairRuns.DeckFlight(row, new Vector2(0f, -64f), false, StairKit.BlackMarble, world, RoadRules.Default);
        Assert.True(cut.Reached, cut.Reason);
        Assert.True(cut.ShapedRows > 0);
        Assert.True(StructureEnds.OnTheDeck(cut, deck));
        Assert.True(cut.MaxCut <= RoadConstants.TerrainDeltaMax + 1e-3f, $"cut {cut.MaxCut}");
    }

    /// <summary>The face of <see cref="FaceWorld"/> down to a dry flat at 34 m, over the water line.</summary>
    private sealed class DryFaceWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => wy >= 0f ? 59.5f : Mathf.Max(34f, 59.5f + 0.5f * wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 94;
    }

    /// <summary>A flight off the deck is kept out of a Location as every road staircase is (StructureEnds.FlightBlocked, the
    /// road's own check RoadStairRuns.Blocked with the ground RoadStairRuns.Usable gives it): the deck's end and the flight's
    /// foot outside a Location's footprint (20 m, a Dvergr mine shaft's yard), its middle 13 m to 15 m from the Location's centre,
    /// as in game: refused for the location, and judged as the road judges any staircase it lays. Without the footprint the
    /// same flight stands.</summary>
    [Fact]
    public void AFlightThroughALocationIsRefusedAsAnyRoadStaircaseIs()
    {
        var world = new DryFaceWorld();
        _scope.WithWorld(world);
        var deck = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(0f, 1f), 60f, 0);
        var row = new StairContinuation(deck.Edge, 180f, deck.Height, StairPieceKind.Landing, 1);
        StairPlan plan = RoadStairRuns.DeckFlight(row, new Vector2(0f, -64f), false, StairKit.BlackMarble, world, RoadRules.Default);
        Assert.True(plan.Reached, plan.Reason);
        Assert.True(StructureEnds.OnTheDeck(plan, deck));

        RoadLocationProtection.Set(System.Array.Empty<RoadLocationProtection.Footprint>());
        Assert.Null(StructureEnds.FlightBlocked(plan, world, TestRecord.Current));

        var centre = new Vector2(13f, -20f);
        const float radius = 20f;
        Vector3 foot = plan.Foot!.Value;
        Assert.True(Vector2.Distance(deck.Edge, centre) > radius);
        Assert.True(Vector2.Distance(new Vector2(foot.x, foot.z), centre) > radius);
        Assert.Contains(plan.Pieces, p => p.Kind == StairPieceKind.Stair && Vector2.Distance(new Vector2(p.Position.x, p.Position.z), centre) < 15f);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(centre, radius) });
        try
        {
            string? blocked = StructureEnds.FlightBlocked(plan, world, TestRecord.Current);
            Assert.NotNull(blocked);
            Assert.StartsWith("another location", blocked);
            // Path parity: the verdict the road gives any staircase it lays (RoadStairRuns.Usable).
            Assert.Equal(RoadStairRuns.Blocked(plan, world, TestRecord.Current, ground: (x, z) => RoadStairRuns.GroundAt(x, z, world)), blocked);
        }
        finally { RoadLocationProtection.Reset(); }
    }
    /// <summary>A Mistlands valley along z: a flat at 60 m for x under -20, a floor at 46 m within 8 m of x = 0 (faces of 1.2),
    /// the far rim at 60 m from x = 20 to 24, then a face falling half a metre a metre to a flat at 34 m from x = 76.</summary>
    private sealed class FarFaceValley : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            float valley = Mathf.Min(60f, 46f + Mathf.Max(0f, Mathf.Abs(wx) - 8f) * 1.2f);
            return wx <= 24f ? valley : Mathf.Max(34f, 60f - 0.5f * (wx - 24f));
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 95;
    }

    /// <summary>A low Mistlands river along z: its water |x| under 30, the bed at 26 m; the east bank flat at 34 m; the west bank
    /// at 34 m at the water's edge, climbing 0.8 m a metre from x = -31 to a ridge at 50 m from x = -51 (a far bank the road
    /// arrives on high over the deck).</summary>
    private sealed class LowRidgeRiver : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => Mathf.Abs(wx) <= 30f ? 26f : wx > 0f ? 34f : Mathf.Min(50f, 34f + 0.8f * Mathf.Max(0f, -wx - 31f));
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Abs(wx) < 30f ? 1f : 0f;
            width = 60f;
        }
        public override int GetSeed() => 96;
    }

    /// <summary>The bridge-end solver's gates: the search buys a jump only where the end owner meets both
    /// its ends at their gates (StructureEnds.Gates). The low river bridge of <see cref="LowRidgeRiver"/> has a far end its line
    /// does not meet (the ridge past the earthwork cap). No guessed flight onto the ridge passes it: the real check decides, the same with
    /// flights off every crossing or only off viaducts, and the line has no far gate. A bridge between two flat banks is met at its gates.</summary>
    [Fact]
    public void GatesDecideAJumpOnTheRealCheckNotALikelyFlight()
    {
        var world = new LowRidgeRiver();
        _scope.WithWorld(world);
        RoadLocationProtection.Set(System.Array.Empty<RoadLocationProtection.Footprint>());
        try
        {
            var ridge = RoadCrossing.Between(new Vector2(31f, 0f), new Vector2(-31f, 0f), 26f, new Vector2(0f, 0f), 0f, CrossingKind.Bridge, FordStyle.None);
            bool? verdict = null;
            {
                StructureEnds.ForgetGates();
                var gates = StructureEnds.Gates(ridge, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain);
                verdict ??= gates.Meets;
                Assert.Equal(verdict, gates.Meets);
                Assert.NotEmpty(gates.Near);
                // The far end's line (west, heading 1) has no gate: the ridge past the cap.
                Assert.DoesNotContain(gates.Far, g => g.Heading == 1);
            }
            // A bridge between two flat banks (both on the east flat at 34 m): met at its gates, every heading out of each end.
            var flat = RoadCrossing.Between(new Vector2(60f, 0f), new Vector2(100f, 0f), 26f, new Vector2(80f, 0f), 0f, CrossingKind.Bridge, FordStyle.None);
            var met = StructureEnds.Gates(flat, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain);
            Assert.True(met.Meets);
            Assert.True(met.Near.Length > 1 && met.Far.Length > 1, $"near {met.Near.Length}, far {met.Far.Length}");
        }
        finally
        {
            RoadLocationProtection.Reset();
            StructureEnds.ForgetGates();
        }
    }

    /// <summary>A Mistlands face falling half a metre a metre (a flight's own slope) away from a deck's end whose way onto the deck is
    /// <see cref="Up45"/> (a viaduct at 45 degrees), from a rim through the origin (59.5 m) to a flat at 28 m; under the deck,
    /// past its end, a gorge 40 m under it (the deck high over the ground it spans).</summary>
    private sealed class Face45World : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            float u = Vector2.Dot(new Vector2(wx, wy), Up45);
            return u >= 0.5f ? 20f : Mathf.Max(28f, 59.5f + 0.5f * Mathf.Min(u, 0f));
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 94;
    }

    private static readonly Vector2 Up45 = new Vector2(1f, 1f).normalized;

    /// <summary>
    /// A flight off a deck end at 45 degrees (as at a viaduct's west end at -8598,69.7,3415, the world read back from its save) is
    /// never railed across the way onto the deck, its top boxed in on three sides. StairRun.DeckTop, which
    /// opens the flight's top onto the deck (StairStructures.MetAtEnds), is not saved; read back, the deck's end is found from the
    /// saved crossing's end (StairStructures.DeckTopOf). Dressed so, no rail or post stands across the deck's end between the
    /// flight's sides: the way onto the deck is open, as it is with the run's own DeckTop; with neither, it is railed across.
    /// </summary>
    [Fact]
    public void AFlightOffADeckEndAt45DegreesReadBackLeavesTheWayOntoTheDeckOpen()
    {
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var registry = (System.Collections.Generic.List<RoadCrossing>)typeof(RoadNetworkGenerator).GetField("m_roadCrossings", flags)!.GetValue(null)!;
        try
        {
            var world = new Face45World();
            var deck = new StructureEnds.End(new Vector2(0f, 0f), Up45, 60f, 0);
            float heading = StairLayout.SnapHeading(StairLayout.Bearing(deck.Edge, deck.Edge - deck.Up));
            var row = new StairContinuation(deck.Edge, heading, deck.Height, StairPieceKind.Landing, 1);
            Vector2 across = new(-Up45.y, Up45.x);
            float Finished(int x, int z) => world.GetHeight(x, z);
            StairPlan plan = RoadStairRuns.DeckFlight(row, -Up45 * 64f, false, StairKit.BlackMarble, world, RoadRules.Default);
            Assert.True(plan.Reached, plan.Reason);
            Assert.True(StructureEnds.OnTheDeck(plan, deck));
            Vector3 foot = plan.Foot!.Value;
            StairRun run = StairRun.FromPlan(new Vector2(foot.x, foot.z), deck.Edge, plan.Width, plan, StairKit.BlackMarble);
            // Its top as the end reader finishes flight B's at that site ("laid 2 floors" at the deck's height): the flight
            // set a module out, a row of two floors at the deck's surface between its top stair and the deck's edge.
            Vector3 off = new Vector3(-Up45.x, 0f, -Up45.y) * StairLayout.PieceRun;
            foreach (StructurePiece p in run.Pieces) p.Position += off;
            foreach (float lane in new[] { -0.5f, 0.5f })
            {
                Vector2 c = StructureEnds.StepCentre(deck.Edge, deck.Up, 0) + across * (lane * StairLayout.PieceRun);
                run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = StairKit.BlackMarble.Floor,
                    Position = new Vector3(c.x, deck.Height - StairKit.BlackMarble.FloorTop, c.y), YawDegrees = heading });
            }
            // The railing across the deck's end between the flight's sides: within 0.6 m of the edge, inside its outer rails.
            int Across()
            {
                var dressed = StairKit.BlackMarble.Dress(run, (x, z) => world.GetHeight(x, z), Finished, false, null,
                    StairStructures.MetAtEnds(run, Array.Empty<StairRun>()));
                Assert.NotEmpty(dressed);
                return dressed.Count(p => p.Kind is StructurePieceKind.Beam or StructurePieceKind.Post
                    && Mathf.Abs(Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - deck.Edge, Up45)) < 0.75f
                    && Mathf.Abs(Vector2.Dot(new Vector2(p.Position.x, p.Position.z) - deck.Edge, across)) < plan.Width / 2f - 0.4f
                    && p.Position.y > deck.Height - 0.5f);
            }
            // Read back with no crossing to find its deck by: railed across (the defect as laid in game).
            Assert.True(Across() > 0, "no rail across the deck's end even without its deck: the test reads nothing");
            // The run's own DeckTop (as generated) and, read back, the saved crossing's end: open.
            run.DeckTop = (deck.Edge, deck.Up, deck.Height);
            Assert.Equal(0, Across());
            run.DeckTop = null;
            registry.Add(new RoadCrossing { FromBank = deck.Edge + Up45 * 60f, ToBank = deck.Edge, ToEnd = deck,
                FromEnd = new StructureEnds.End(deck.Edge + Up45 * 60f, -Up45, 60f, 0) });
            Assert.Equal(StairStructures.DeckTopOf(run), (deck.Edge, deck.Up, deck.Height));
            Assert.Equal(0, Across());
        }
        finally
        {
            registry.Clear();
        }
    }

    /// <summary>
    /// A flight off a deck is laid in its crossing's own stair kit (StructureEnds.FlightKit: a stone bridge's in stone, a wooden
    /// kit's in its wood, a viaduct's in black marble), and read back from its save each finds its deck's end the same way
    /// (StairStructures.DeckTopOf, from the saved crossing's end), whatever its kit: a stone flight read back that found none would
    /// have its top railed across the way onto the deck.
    /// </summary>
    [Theory]
    [InlineData("blackmarble")]
    [InlineData("stone")]
    [InlineData("wooden")]
    [InlineData("dvergrwood")]
    public void AFlightOffADeckReadBackFindsItsDeckWhateverItsKit(string kitName)
    {
        StairKit kit = StairKit.Of(kitName);
        Assert.Equal(kitName, kit.Name);
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var registry = (System.Collections.Generic.List<RoadCrossing>)typeof(RoadNetworkGenerator).GetField("m_roadCrossings", flags)!.GetValue(null)!;
        try
        {
            var world = new Face45World();
            var deck = new StructureEnds.End(new Vector2(0f, 0f), Up45, 60f, 0);
            float heading = StairLayout.SnapHeading(StairLayout.Bearing(deck.Edge, deck.Edge - deck.Up));
            var row = new StairContinuation(deck.Edge, heading, deck.Height, StairPieceKind.Landing, 1);
            Vector2 across = new(-Up45.y, Up45.x);
            StairPlan plan = RoadStairRuns.DeckFlight(row, -Up45 * 64f, false, kit, world, RoadRules.Default);
            Assert.True(plan.Reached, plan.Reason);
            Vector3 foot = plan.Foot!.Value;
            StairRun run = StairRun.FromPlan(new Vector2(foot.x, foot.z), deck.Edge, plan.Width, plan, kit);
            // Its top a row of two floors at the deck's surface on the deck's first row off its edge, as laid off a deck.
            foreach (float lane in new[] { -0.5f, 0.5f })
            {
                Vector2 c = StructureEnds.StepCentre(deck.Edge, deck.Up, 0) + across * (lane * StairLayout.PieceRun);
                run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor,
                    Position = new Vector3(c.x, deck.Height - kit.FloorTop, c.y), YawDegrees = heading });
            }
            run.DeckTop = null;
            Assert.Null(StairStructures.DeckTopOf(run));
            registry.Add(new RoadCrossing { FromBank = deck.Edge + Up45 * 60f, ToBank = deck.Edge, ToEnd = deck,
                FromEnd = new StructureEnds.End(deck.Edge + Up45 * 60f, -Up45, 60f, 0) });
            Assert.Equal((deck.Edge, deck.Up, deck.Height), StairStructures.DeckTopOf(run));
        }
        finally
        {
            registry.Clear();
        }
    }

    /// <summary>A flight off the far end of <see cref="FarFaceValley"/>'s viaduct is laid with every body kept
    /// out (its own viaduct's deck, piers, arches and parapets, StairKeepOut.ForFlight): the flight leaves the deck's edge clear of
    /// the deck's own pieces, which it only touches, there and far out in the world (where a float's step is a millimetre).</summary>
    [Theory]
    [InlineData(0f, 0f, 0f)]
    [InlineData(-8904f, 2640f, 0f)]
    [InlineData(-7600f, -1080f, 45f)]
    public void AViaductsFlightIsMetWithItsOwnBodiesKeptOut(float ox, float oz, float turn)
    {
        var world = new Shifted(new FarFaceValley(), ox, oz, turn);
        Vector2 o = new(ox, oz);
        Vector2 P(float x, float z) => o + world.Turn(new Vector2(x, z));
        _scope.WithWorld(world);
        RoadLocationProtection.Set(System.Array.Empty<RoadLocationProtection.Footprint>());
        try
        {
            RoadCrossing plain = DvergrViaduct.ValleyCrossing(P(-24f, 0f), P(24f, 0f), world, out string why, TestRecord.Current)
                ?? throw new InvalidOperationException(why);
            StructureEnds.End far = StructureEnds.Natural(plain, world, TestRecord.Current).far;
            Vector2 bottom = P(24f + 64f, 0f);
            float heading = StairLayout.SnapHeading(StairLayout.Bearing(far.Edge, far.Edge - far.Up));
            var row = new StairContinuation(far.Edge, heading, far.Height, StairPieceKind.Landing, 1);

            StairKeepOut bodies = StairKeepOut.ForFlight(plain, far, world, TestRecord.Current)!;
            Assert.NotNull(bodies);
            StairPlan plan = RoadStairRuns.DeckFlight(row, bottom, false, StairKit.BlackMarble, world, RoadRules.Plain, bodies);
            Assert.True(plan.Reached, plan.Reason);
            Assert.True(StructureEnds.OnTheDeck(plan, far));
            var met = new System.Collections.Generic.List<string>();
            foreach (StairClearance w in plan.Clearances)
                foreach (StairKeepOut.Box b in bodies.Boxes)
                    if (new StairKeepOut(new[] { b }).Meets(w))
                        met.Add(FormattableString.Invariant($"walk ({w.Centre.x:R}, {w.Centre.y:R}, {w.Centre.z:R}) half ({w.Half.x:R}, {w.Half.y:R}, {w.Half.z:R}) yaw {w.YawDegrees:R} in {b.Kind} ({b.Centre.x:R}, {b.Centre.y:R}) u ({b.U.x:R}, {b.U.y:R}) {b.HalfU:R}x{b.HalfV:R} {b.Low:R}..{b.High:R}"));
            Assert.True(met.Count == 0, $"{met.Count} meets: " + string.Join(" | ", met.Take(8)));
            Assert.Equal(0, bodies.CountMet(plan.Clearances));
            // Its own deck's bodies are in the keep-out (its piers, deck and parapets past where it leaves the deck).
            Assert.Contains(bodies.Boxes, x => x.Kind == StructurePieceKind.ViaductDeck);
            Assert.Contains(bodies.Boxes, x => x.Kind == StructurePieceKind.ViaductPier);

            // Another structure's deck in the flight's walk (a span laid there before it): the flight as laid is refused through
            // it; without that span it stands.
            StairClearance mid = plan.Clearances[plan.Clearances.Count / 2];
            Assert.True(BuriedPieces.BoundsOf("wood_floor", out Vector3 fmin, out Vector3 fmax));
            StairKeepOut span = StairKeepOut.OfPieces(new[] { new StructurePiece { Kind = StructurePieceKind.Deck, Prefab = "wood_floor", Position = mid.Centre - (fmin + fmax) * 0.5f } })!;
            StairKeepOut both = StairKeepOut.Union(new[] { bodies, span })!;
            string refused = StructureEnds.FlightBlocked(plan, world, TestRecord.Current, both) ?? "";
            Assert.StartsWith(StairKeepOut.Said(StructurePieceKind.Deck), refused);
            Assert.Null(StructureEnds.FlightBlocked(plan, world, TestRecord.Current, bodies));
        }
        finally
        {
            RoadLocationProtection.Reset();
        }
    }

    /// <summary><paramref name="inner"/> turned <paramref name="degrees"/> about its origin (a heading's turn, StairLayout.Forward)
    /// and moved by (<paramref name="ox"/>, <paramref name="oz"/>).</summary>
    private sealed class Shifted : WorldGenerator
    {
        private readonly WorldGenerator m_inner; private readonly float m_x, m_z; private readonly Vector2 m_f, m_r;
        public Shifted(WorldGenerator inner, float ox, float oz, float degrees = 0f)
        {
            m_inner = inner; m_x = ox; m_z = oz;
            m_f = degrees == 0f ? new Vector2(0f, 1f) : StairLayout.Forward(degrees);
            m_r = degrees == 0f ? new Vector2(1f, 0f) : StairLayout.Right(degrees);
        }
        /// <summary>A point of the inner world's frame, turned (not moved).</summary>
        public Vector2 Turn(Vector2 p) => m_r * p.x + m_f * p.y;
        private Vector2 Back(float wx, float wy) { var d = new Vector2(wx - m_x, wy - m_z); return new Vector2(Vector2.Dot(d, m_r), Vector2.Dot(d, m_f)); }
        public override float GetHeight(float wx, float wy) { Vector2 p = Back(wx, wy); return m_inner.GetHeight(p.x, p.y); }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) { Vector2 p = Back(wx, wy); return m_inner.GetBiome(p.x, p.y); }
        public override int GetSeed() => m_inner.GetSeed();
    }

    /// <summary><see cref="FaceWorld"/> turned upside down about a 59.5 m rim (a face falling away is a wall rising): the geometry a
    /// flight up from a deck is the mirror of a flight down to one.</summary>
    private sealed class MirrorFaceWorld : WorldGenerator
    {
        private readonly FaceWorld m_face = new();
        public override float GetHeight(float wx, float wy) => 119f - m_face.GetHeight(wx, wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 91;
    }

    private static readonly float s_facingTolerance = StairLayout.FacingSteps * StairLayout.HeadingStep + 0.01f;

    /// <summary>How far off the road's heading a flight's road end heads: a flight down (searched from the deck) by the heading
    /// it climbs from its foot, a flight up by the heading it arrives at its top on.</summary>
    private static float OffTheRoad(StairPlan plan, bool climbs, float roadHeading) =>
        Mathf.Abs(StairLayout.Wrap((climbs ? plan.EndHeading : plan.StartHeading) - roadHeading + 180f) - 180f);

    private static StairPlan LayFlight(bool climbs, float? facing, out StructureEnds.End deck)
    {
        WorldGenerator world = climbs ? new MirrorFaceWorld() : new FaceWorld();
        float deckHeight = climbs ? 59f : 60f;
        deck = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(0f, 1f), deckHeight, 0);
        var row = new StairContinuation(deck.Edge, 180f, deck.Height, StairPieceKind.Landing, 1);
        Vector2 road = new(0f, -64f);
        return climbs ? RoadStairRuns.DeckFlight(row, road, true, StairKit.BlackMarble, world, RoadRules.Default, null, facing)
            : RoadStairRuns.DeckFlight(row, road, false, StairKit.BlackMarble, world, RoadRules.Default, null, facing);
    }

    /// <summary>A flight up from a deck is held at its top to the road's heading leaving it, as the flight
    /// down is held at its foot to the road's heading arriving (one facing rule, StructureEnds.RoadFacing / RoadStairRuns.RowLay,
    /// the direction a parameter): its top faces the road within StairLayout.FacingSteps, at 2 m and 4 m alike.</summary>
    [Fact]
    public void AFlightUpHasItsTopFacingTheRoad()
    {
        foreach (float road in new[] { 180f, 225f, 135f })
        {
            StairPlan up = LayFlight(true, road, out StructureEnds.End deck);
            Assert.True(up.Reached, up.Reason);
            Assert.False(up.Reversed);
            Assert.True(StructureEnds.OnTheDeck(up, deck));
            Assert.True(OffTheRoad(up, true, road) <= s_facingTolerance, $"road {road}: top heads {up.EndHeading}");
        }
    }

    // Retired (rule 18): a deck flight going round a wall 64 m wide on the relaxed search's stall, down as up. At 4 m both
    // directions spend the same search budget and stay unreached behind that wall with or without the vertical cut (the stall's
    // dominant refusal is the last row, not the direction); the relaxed stall itself is one factor for every stair search
    // (StairLayout.RetryStallFactor under StairLayout.Relaxing, no direction read). Deck flights stay pinned by
    // AFlightUpHasItsTopFacingTheRoad, UpAndDownGiveTheSameFacingVerdictOnMirroredGround and
    // AFlightUpIsHeldToTheRoadWhereItReachesElseLaidFree here, the deck flight end tests (StructureEnds.ShortFlight) and
    // ViaductBankMoveTests' flight meets.

    private static string PieceList(StairPlan plan) => string.Join("|", plan.Pieces.Select(p =>
        FormattableString.Invariant($"{p.Kind} {Math.Round(p.Position.x, 2)} {Math.Round(p.Position.y, 2)} {Math.Round(p.Position.z, 2)} {Mathf.RoundToInt(p.YawDegrees) % 360}")));

    /// <summary>Mirror parity: a flight down to a road and the flight up to a road over the mirrored ground (the face turned
    /// upside down, the road's heading turned about the deck) get the same verdict from the one facing owner: a road heading
    /// the flight can face is faced (within StairLayout.FacingSteps) both ways, at 2 m and 4 m.</summary>
    [Theory]
    [InlineData(0f)]
    [InlineData(45f)]
    [InlineData(-45f)]
    public void UpAndDownGiveTheSameFacingVerdictOnMirroredGround(float off)
    {
        // Down: the road arrives at the foot heading toward the deck (0 along the flight's climb); up: the road leaves the top
        // heading away from it (180, the flight's climb up from the deck): the same heading off the flight's own, both ways.
        float down = StairLayout.Wrap(0f + off), up = StairLayout.Wrap(180f + off);
        StairPlan d = LayFlight(false, down, out _), u = LayFlight(true, up, out _);
        Assert.Equal(d.Reached, u.Reached);
        Assert.True(d.Reached, d.Reason);
        bool downFaces = OffTheRoad(d, false, down) <= s_facingTolerance, upFaces = OffTheRoad(u, true, up) <= s_facingTolerance;
        Assert.Equal(downFaces, upFaces);
        Assert.True(downFaces, $"road off by {off}");
    }

    /// <summary>Whatever the road's heading leaving it, a flight up off a deck is reached and is either held to it at its top
    /// (within StairLayout.FacingSteps) or, where the held search does not reach a top facing it, the same flight as with no
    /// facing (RowLay's held-then-free retry, the one every flight shares, as the valley's second at its top): never refused for
    /// it. A road back the way the flight came is not one its top cannot face: with the vertical cut the held search reaches a
    /// top facing it there, and keeps it.</summary>
    [Fact]
    public void AFlightUpIsHeldToTheRoadWhereItReachesElseLaidFree()
    {
        StairPlan free = LayFlight(true, null, out _);
        foreach (float road in new[] { 0f, 45f, 90f, 135f, 180f, 225f, 270f, 315f })
        {
            StairPlan held = LayFlight(true, road, out _);
            Assert.True(held.Reached, $"road {road}: {held.Reason}");
            Assert.True(OffTheRoad(held, true, road) <= s_facingTolerance || PieceList(free) == PieceList(held), $"road {road}: top {held.EndHeading}, neither facing it nor free");
        }
    }

    /// <summary>The second flight over a ridge, searched down from the first's top (RowLay.DownFrom) or the valley's second climbed
    /// from the shared floor (RowLay.Up), laid over the same ground as a flight off a deck: row, road and kit as <see cref="LayFlight"/>.</summary>
    private static StairPlan LaySecond(bool climbs, float? facing)
    {
        WorldGenerator world = climbs ? new MirrorFaceWorld() : new FaceWorld();
        var row = new StairContinuation(new Vector2(0f, 0f), 180f, climbs ? 59f : 60f, StairPieceKind.Landing, 1);
        Vector2 road = new(0f, -64f);
        return (climbs ? RoadStairRuns.RowLay.Up(row, road, StairKit.BlackMarble, world, facing, null, TestRecord.Current)
            : RoadStairRuns.RowLay.DownFrom(row, road, StairKit.BlackMarble, world, null, TestRecord.Current, facing)).Lay();
    }

    /// <summary>The ridge's second flight, searched down, is held at its foot to the road's heading arriving
    /// (RowLay.DownFrom, as the valley's second is held to the road leaving its top, and a deck flight down at its foot): its foot
    /// climbs within StairLayout.FacingSteps of the road, at 2 m and 4 m alike.</summary>
    [Fact]
    public void TheRidgesSecondHasItsFootFacingTheRoad()
    {
        foreach (float road in new[] { 0f, 45f, 315f })
        {
            StairPlan down = LaySecond(false, road);
            Assert.True(down.Reached, down.Reason);
            Assert.True(down.Reversed);
            Assert.True(OffTheRoad(down, false, road) <= s_facingTolerance, $"road {road}: foot climbs {down.StartHeading}");
        }
    }

    /// <summary>Mirror parity: the valley's second (its top held to the road's heading leaving it) and the ridge's second (its foot
    /// held to the road's heading arriving) over mirrored ground (the face turned upside down) give the same facing verdict, at 2 m and 4 m.</summary>
    [Theory]
    [InlineData(0f)]
    [InlineData(45f)]
    [InlineData(-45f)]
    public void TheValleysSecondTopAndTheRidgesSecondFootGiveTheSameFacingVerdict(float off)
    {
        float arriving = StairLayout.Wrap(0f + off), leaving = StairLayout.Wrap(180f + off);
        StairPlan ridge = LaySecond(false, arriving), valley = LaySecond(true, leaving);
        Assert.Equal(ridge.Reached, valley.Reached);
        Assert.True(ridge.Reached, ridge.Reason);
        Assert.Equal(OffTheRoad(valley, true, leaving) <= s_facingTolerance, OffTheRoad(ridge, false, arriving) <= s_facingTolerance);
        Assert.True(OffTheRoad(ridge, false, arriving) <= s_facingTolerance, $"road off by {off}");
    }

    /// <summary>Whatever the road's heading, the ridge's second is reached and is either held to it at its foot or, where its foot cannot
    /// face it, the same flight as with no facing (RowLay's held-then-free retry, the one every flight shares: nothing refused or
    /// kept for it).</summary>
    [Fact]
    public void TheRidgesSecondIsHeldToTheRoadOrLaidFreeAndNeverRefusedForIt()
    {
        StairPlan free = LaySecond(false, null);
        foreach (float road in new[] { 0f, 45f, 90f, 135f, 180f, 225f, 270f, 315f })
        {
            StairPlan held = LaySecond(false, road);
            Assert.True(held.Reached, $"road {road}: {held.Reason}");
            Assert.True(OffTheRoad(held, false, road) <= s_facingTolerance || PieceList(free) == PieceList(held), $"road {road}: foot {held.StartHeading}, neither facing it nor free");
        }
    }

    /// <summary>The mirror (every flight's road end through one facing rule, both directions):
    /// whatever the road's heading leaving it, the valley's second is reached and is either held to it at its top (within
    /// StairLayout.FacingSteps) or, where its top cannot face it, the same flight as with no facing (RowLay's held-then-free
    /// retry), as the ridge's second at its foot.</summary>
    [Fact]
    public void TheValleysSecondIsHeldToTheRoadOrLaidFreeAndNeverRefusedForIt()
    {
        StairPlan free = LaySecond(true, null);
        foreach (float road in new[] { 0f, 45f, 90f, 135f, 180f, 225f, 270f, 315f })
        {
            StairPlan held = LaySecond(true, road);
            Assert.True(held.Reached, $"road {road}: {held.Reason}");
            Assert.True(OffTheRoad(held, true, road) <= s_facingTolerance || PieceList(free) == PieceList(held), $"road {road}: top {held.EndHeading}, neither facing it nor free");
        }
    }

    /// <summary>A deck's end at z = 0 (its surface 60 m, the way onto it +z) over a bank falling a stair's slope (half a metre a metre)
    /// to 58 m at z = -4, where a short end's way of two steps down puts its foot; past it (z under -4) the ground at
    /// <see cref="Past"/>.</summary>
    private sealed class FootWorld : WorldGenerator
    {
        public float Past = 58f;
        public override float GetHeight(float wx, float wy) => wy >= 0f ? 59f : wy >= -4f ? 58f + 0.5f * (wy + 4f) : Past;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override int GetSeed() => 97;
    }

    /// <summary>
    /// The mirror of the top: every staircase foot is left as laid where its road
    /// meets it, its finish table's case rows only where it does not. A short end's way of two steps down off a deck at 60 m
    /// (StructureEnds.ShortFlight, as the search prices it, StructureEnds.PriceOf) is the way the road lands on, its foot the way's
    /// own meeting point (End.Meet: the end's owner judges the road onto it): met as laid, a bare stair's low edge at z = -4, 58 m,
    /// whatever the ground past it (level, or a metre lower).
    /// </summary>
    [Theory]
    [InlineData(58f)]
    [InlineData(57f)]
    public void AShortWayDownsFootIsMetByItsWayAsLaid(float past)
    {
        var world = new FootWorld { Past = past };
        _scope.WithWorld(world);
        var deck = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(0f, 1f), 60f, 0);
        StructureEnds.PricedWay way = StructureEnds.PriceOf(deck, 2, world, StairKit.Stone, null, StructureEnds.MostEndSteps, TestRecord.Current);
        Assert.True(way.Refusal == null, way.Refusal);
        Assert.Equal(0f, way.Foot.x, 2);
        Assert.Equal(-4f, way.Foot.y, 2);
        Assert.Equal(58f, way.FootHeight, 2);
        Assert.True(way.LowEdge);
        Assert.Equal(2, way.Short);
    }

    /// <summary>A deck's end at z = 0 (its surface 58 m over ground at 57, the way onto it +z) under a bank rising a stair's slope
    /// (half a metre a metre) to 60 m at z = -4, where a short end's way of two steps up off the deck tops out; past it (z under -4)
    /// the ground at <see cref="Past"/>. The mirror of <see cref="FootWorld"/>.</summary>
    private sealed class TopWorld : WorldGenerator
    {
        public float Past = 60f;
        public override float GetHeight(float wx, float wy) => wy >= 0f ? 57f : wy >= -4f ? 58f - 0.5f * wy : Past;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override int GetSeed() => 97;
    }

    /// <summary>
    /// One owner up and down, the direction a parameter, no deck-specific end path:
    /// a short end's way of two steps up off a deck at 58 m (StructureEnds.ShortFlight, as the search prices it,
    /// StructureEnds.PriceOf) is met by its way as laid, the mirror of <see cref="AShortWayDownsFootIsMetByItsWayAsLaid"/>: its top
    /// the way's own meeting point, its landing row's exit edge at z = -6, 60 m, a walking edge, whatever the ground past it (level
    /// with it, or a metre over it). No top finish is laid past it (no top case rows or climb on of the deck flight's own); the end rule judges the road onto that top (StructureEnds.AtSite).
    /// </summary>
    [Theory]
    [InlineData(60f)]
    [InlineData(61f)]
    public void AShortWayUpsTopIsMetByItsWayAsLaid(float past)
    {
        var world = new TopWorld { Past = past };
        _scope.WithWorld(world);
        var deck = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(0f, 1f), 58f, 0);
        StructureEnds.PricedWay way = StructureEnds.PriceOf(deck, -2, world, StairKit.Stone, null, StructureEnds.MostEndSteps, TestRecord.Current);
        Assert.True(way.Refusal == null, way.Refusal);
        Assert.Equal(0f, way.Foot.x, 2);
        Assert.Equal(-4f - RoadStairRuns.TopLandings * StairLayout.PieceRun, way.Foot.y, 2);
        Assert.Equal(60f, way.FootHeight, 2);
        Assert.False(way.LowEdge);
        Assert.Equal(2, way.Short);
    }
}
