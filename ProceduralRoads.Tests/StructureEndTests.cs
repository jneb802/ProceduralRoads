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
/// The one owner of how a structure's end meets the road (StructureEnds): one owner for how blocks/stairs and roads meet
/// each other, so they are consistent. Four viaduct ends a
/// player could not walk onto, reproduced as valleys whose far bank point stands off the road that comes to it; a
/// good end stays as it was; and a bank seam.
/// <para>Written against what any version has (DvergrViaduct.Ends: the deck's end edge and
/// the stairs' foot; the road as stored).</para>
/// </summary>
public sealed class StructureEndTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    /// <summary>A step is one height everywhere, read by one owner (StairLayout.Walkable): a road meeting an end stands within a
    /// staircase step of it (StairLayout.StepUp, 0.2 m), either way, never 0.5 m; a player
    /// can't walk up 0.45 m. NaN is never walkable.</summary>
    [Fact]
    public void AStepIsTheStaircaseStepWhereTheRoadMeetsAnEnd()
    {
        var end = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(1f, 0f), 10f, 0);
        Assert.True(StairLayout.Walkable(10f - StairLayout.StepUp * 0.9f, end.MeetHeight));
        Assert.True(StairLayout.Walkable(end.MeetHeight, 10f + StairLayout.StepUp));
        Assert.True(StairLayout.Walkable(40.6f, 40.8f), "0.2 m apart in float (0.2000003) is a step");
        Assert.False(StairLayout.Walkable(10f - 0.3f, end.MeetHeight));
        Assert.False(StairLayout.Walkable(10.45f, end.MeetHeight));
        Assert.False(StairLayout.Walkable(float.NaN, end.MeetHeight));
    }

    /// <summary>A Mistlands valley along z: the near (west) flat at <see cref="Top"/>, a floor <see cref="Depth"/> under
    /// it, faces of 1.2; past the far (east) rim the ground is <see cref="Far"/> of the metres beyond the rim. Sea past
    /// |x|, |z| = 200.</summary>
    internal sealed class RimValley : WorldGenerator
    {
        public float Top = 60f, Depth = 18f, FloorHalf = 8f, Face = 1.2f;
        public Func<float, float> Far = _ => 0f;
        /// <summary>How far north and south the land runs (the sea beyond it).</summary>
        public float HalfWidth = 200f;
        public float Rim => FloorHalf + Depth / Face;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > HalfWidth) return 0f;
            float floor = Top - Depth;
            float valley = Mathf.Min(Top, floor + Mathf.Max(0f, Mathf.Abs(wx) - FloorHalf) * Face);
            if (wx <= Rim) return valley;
            return Top + Far(wx - Rim);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 78;
    }

    public StructureEndTests()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        RoadNetworkGenerator.PieceCommitted = null;
        SetPathfinder(null);
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        _scope.Dispose();
    }

    private static void SetPathfinder(RoadPathfinder? pathfinder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, pathfinder);

    /// <summary>The road across <paramref name="world"/> from west to east (z from <paramref name="z0"/> to
    /// <paramref name="z1"/>), and its one viaduct.</summary>
    private RoadCrossing Build(WorldGenerator world, List<RoadSpatialGrid.PlannedPath> roads, float z0 = 0f, float z1 = 0f)
    {
        _scope.WithWorld(world);
        SetPathfinder(new RoadPathfinder(world, RoadRules.Plain) { Stairs = true, Viaducts = true, TerrainVarianceThreshold = 1000f, Meander = 0f });
        RoadNetworkGenerator.PieceCommitted = (plan, _) => roads.Add(plan);
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector3(-110f, 0f, z0), 0f, new Vector3(110f, 0f, z1), 0f, 4f, TestRecord.Current, "across"), "no road: " + RoadSpatialGrid.LastRefusal);
        return Assert.Single(RoadNetworkGenerator.GetRoadCrossings(), c => c.ValleyJump);
    }

    /// <summary>The road's own height where it meets each end of <paramref name="viaduct"/> (the stairs' foot, or the deck's
    /// edge), against the end's walking height there: a player walks on within a step.</summary>
    private static void AssertEveryEndReachable(RoadCrossing viaduct, WorldGenerator world, List<RoadSpatialGrid.PlannedPath> roads, string site)
    {
        float deck = DvergrViaduct.DeckHeight(viaduct, world, TestRecord.Current);
        var (near, far) = DvergrViaduct.Ends(viaduct, world, TestRecord.Current);
        foreach (var (end, which) in new[] { (near, "near"), (far, "far") })
        {
            float walk = deck - end.WaySteps * StairLayout.PieceRise;
            // The stored road nearest the end's meeting point.
            var points = roads.SelectMany(r => r.Points.Select((p, i) => (p, h: r.Heights[i]))).OrderBy(x => Vector2.Distance(x.p, end.Meet)).ToList();
            Assert.True(points.Count > 0 && Vector2.Distance(points[0].p, end.Meet) <= 1f, $"{site}, {which} end: no road at its foot {end.Meet}");
            float road = points[0].h;
            Assert.True(Mathf.Abs(road - walk) <= 0.5f,
                $"{site}, {which} end: the road meets it at {road:F2} m, its {(end.WaySteps == 0 ? "deck" : $"{end.WaySteps} stairs' foot")} at {walk:F2} m: a player cannot walk on");
        }
    }

    /// <summary>The 80 m span's east end at (6986.4, 50.8, -883.6) on a test world: a player can't walk up from the road to the top of
    /// the deck. The rim is a lip: 45.0 m at the span's recorded bank point but 51.4 m eight metres on, where the road comes.
    /// Here the far bank point stands 2 m under the near flat and the ground climbs 0.9 a metre past it to 4.6 m over it.</summary>
    [Fact]
    public void AStepRimRisingPastTheBankPoint()
    {
        // The land 30 m either side of the road's line: 200 m either side, the search's knight's headings took the road 190 m
        // south to a viaduct whose approach ran on fill by the sea there (refused along a ridge). The case is the lip at the
        // east end, whichever heading the viaduct crosses on.
        var world = new RimValley { Far = d => -2f + Mathf.Min(d, 7.3f) * 0.9f, HalfWidth = 30f };
        var roads = new List<RoadSpatialGrid.PlannedPath>();
        AssertEveryEndReachable(Build(world, roads), world, roads, "east");
    }

    /// <summary>A 64 m N-S span's end that can't even be reached: a deck end block about 2 m
    /// over the road, no stairs. The far bank holds the deck's height for 3 m past the rim, then the road's ground lies 2 m
    /// lower.</summary>
    [Fact]
    public void ADeckEndTwoMetresOverTheRoad()
    {
        var world = new RimValley { Far = d => d < 3f ? 0f : -2f };
        var roads = new List<RoadSpatialGrid.PlannedPath>();
        AssertEveryEndReachable(Build(world, roads), world, roads, "N-S");
    }

    /// <summary>A 57 m span's north-west end, with another large step up that can't be walked over: the bank point at the deck's height, the ground falling away past it, 0.25 a metre to 1.5 m under it,
    /// where the road comes.</summary>
    [Fact]
    public void TheBankFallingAwayPastItsPoint()
    {
        var world = new RimValley { Far = d => -0.25f * Mathf.Min(d, 6f) };
        var roads = new List<RoadSpatialGrid.PlannedPath>();
        AssertEveryEndReachable(Build(world, roads), world, roads, "far");
    }

    /// <summary>A 56 m span at (-5476.7, 82.1, 5717.3) with a similar deck height problem: the road climbs between
    /// rocks to a deck end about one marble block and the course, 2-2.5 m, over it. A 1.5 m lip at the deck's height at the
    /// rim, the road's ground 2.5 m under it.</summary>
    [Fact]
    public void ALipAtTheDecksHeightTheRoadTwoAndAHalfMetresUnder()
    {
        var world = new RimValley { Far = d => d < 1.5f ? 0f : -2.5f };
        var roads = new List<RoadSpatialGrid.PlannedPath>();
        AssertEveryEndReachable(Build(world, roads), world, roads, "lip");
    }

    /// <summary>A 57 m span's south-east end, which was fine: level banks at the deck's height. It stays as it was: the deck at the
    /// flats' height, no stairs, the road onto it level.</summary>
    [Fact]
    public void AGoodEndStaysAsItWas()
    {
        var world = new RimValley();
        var roads = new List<RoadSpatialGrid.PlannedPath>();
        RoadCrossing viaduct = Build(world, roads);
        Assert.Equal(world.Top, DvergrViaduct.DeckHeight(viaduct, world, TestRecord.Current), 3);
        var (near, far) = DvergrViaduct.Ends(viaduct, world, TestRecord.Current);
        Assert.Equal((0, 0), (near.WaySteps, far.WaySteps));
        Assert.DoesNotContain(BridgeStructures.Solve(viaduct, world, 1, TestRecord.Current), p => p.Kind == StructurePieceKind.Stair);
        AssertEveryEndReachable(viaduct, world, roads, "good end");
    }

    /// <summary>A 66 m river viaduct's north-west bank (2187, -6265), where the road/bridge boundary needed a
    /// smoother transition, such as extending the earthwork slightly: the road came in high and to one side of the deck
    /// end. Its last 6-8 m is levelled to the deck and centred on its line. Here the road comes at the valley on a slant
    /// (z -40 to 40) over a gently rising near flat.</summary>
    [Fact]
    public void TheRoadsLastMetresAreLevelWithTheDeckAndOnItsLine()
    {
        var world = new RimValley { Far = _ => 0f };
        var roads = new List<RoadSpatialGrid.PlannedPath>();
        RoadCrossing viaduct = Build(world, roads, -40f, 40f);
        float deck = DvergrViaduct.DeckHeight(viaduct, world, TestRecord.Current);
        var (near, far) = DvergrViaduct.Ends(viaduct, world, TestRecord.Current);
        foreach (var end in new[] { near, far })
        {
            float walk = deck - end.WaySteps * StairLayout.PieceRise;
            Vector2 line = -end.Up, across = new(-line.y, line.x);
            int seen = 0;
            foreach (var r in roads)
                for (int i = 0; i < r.Points.Count; i++)
                {
                    float along = Vector2.Dot(r.Points[i] - end.Meet, line);
                    if (along < -0.25f || along > 6f || Vector2.Distance(r.Points[i], end.Meet) > 8f) continue;
                    seen++;
                    Assert.True(Mathf.Abs(r.Heights[i] - walk) <= 0.1f, $"{along:F1} m out from the end at {end.Meet} the road stands {r.Heights[i]:F2}, the end {walk:F2}");
                    Assert.True(Mathf.Abs(Vector2.Dot(r.Points[i] - end.Meet, across)) <= 0.5f, $"{along:F1} m out from the end the road is {Vector2.Dot(r.Points[i] - end.Meet, across):F2} m off its line");
                }
            Assert.True(seen >= 6, $"only {seen} road point(s) in the last 6 m before the end at {end.Meet}");
        }
    }

    // ------------------------------------------------- an end met level, the road from the side

    /// <summary>A Mistlands river along z (channel |x| under 30, its bed at 28) whose east bank stands at 38 m, walled but for
    /// a gap at z within 3 of 0, and whose west bank point stands 2 m under it, at 36: the ground falls away west of the bank
    /// along the crossing's line (0.6 a metre past 33 m out, to 5.4 m down) and rises to the south (0.32 a metre, to 5.1 m
    /// up), the fall fading out 8 m south of the line.</summary>
    internal sealed class BankRisingBeside : WorldGenerator
    {
        /// <summary>How far the ground south of the west bank rises over it: 5.1 m, past the deck's height.</summary>
        public float SouthRise = 0.32f * 16f;
        public override float GetHeight(float x, float z)
        {
            if (Mathf.Abs(x) > 240f || Mathf.Abs(z) > 200f) return 20f;
            if (x > -30f && x < 30f) return 28f;
            if (x >= 30f) return x < 36f ? 38f + Mathf.Min(Mathf.Max(0f, Mathf.Abs(z) - 3f) * 4f, 12f) : 38f;
            float rise = Mathf.Min(0.32f * Mathf.Clamp(-z, 0f, 16f), SouthRise);
            float fade = z >= 0f ? 1f : Mathf.Clamp01(1f + z / 8f);
            return 36f + rise - 0.6f * Mathf.Clamp(-33f - x, 0f, 9f) * fade;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            weight = GetHeight(x, z) < 29f && Mathf.Abs(x) < 240f ? 1f : 0f;
            width = 60f;
        }
        public override int GetSeed() => 61;
    }

    /// <summary>
    /// The check for every kit: at each end of <paramref name="c"/>'s structure as solved (its pieces, not the owner's
    /// account of them), stairs lead to the road: road within a metre of their foot at its height, and none leaving from
    /// their top at the deck's height: a bridge's end stairs never go down to rough ground while the road comes from the side
    /// to the deck's end at its height.
    /// </summary>
    internal static void AssertNoStairsLeadingNowhere(RoadCrossing c, WorldGenerator world, IEnumerable<RoadSpatialGrid.PlannedPath> roads, string site)
    {
        var road = roads.SelectMany(r => r.Points.Select((p, i) => (p, h: r.Heights[i]))).ToList();
        var stairs = BridgeStructures.Solve(c, world, 1, TestRecord.Current).FindAll(p => p.Kind == StructurePieceKind.Stair);
        foreach (bool near in new[] { true, false })
        {
            Vector2 bank = near ? c.FromBank : c.ToBank, outward = near ? -c.Direction : c.Direction;
            Vector2 other = near ? c.ToBank : c.FromBank;
            var flight = stairs.FindAll(p => Vector2.Distance(new Vector2(p.Position.x, p.Position.z), bank) < Vector2.Distance(new Vector2(p.Position.x, p.Position.z), other));
            if (flight.Count == 0) continue;
            float lowest = flight.Min(p => p.Position.y), highest = flight.Max(p => p.Position.y), deck = highest + StairLayout.PieceRise;
            Vector2 Mean(float y)
            {
                var at = flight.FindAll(p => Mathf.Abs(p.Position.y - y) < 0.01f);
                return new Vector2(at.Average(p => p.Position.x), at.Average(p => p.Position.z));
            }
            Vector2 foot = Mean(lowest) + outward * BridgeLayout.StairHalfRun, top = Mean(highest) - outward * BridgeLayout.StairHalfRun;
            string which = near ? "near" : "far";
            Assert.True(road.Exists(x => Vector2.Distance(x.p, foot) <= 1f && StairLayout.Walkable(x.h, lowest)),
                $"{site}, {which} end: its {flight.Count / 2} stairs go down to {foot} at {lowest:F1} m, and no road meets their foot");
            Assert.False(road.Exists(x => Vector2.Distance(x.p, top) <= 1f && StairLayout.Walkable(x.h, deck)),
                $"{site}, {which} end: the road leaves from the top of its stairs at {top}, at the deck's height {deck:F1} m");
        }
        // No kit lays an end's stairs: a short end's are its deck flight's (StructureEnds.ShortFlight), a staircase
        // off the deck's edge. Each such flight at this structure leads to the road: road within a metre of its foot.
        foreach (StairRun run in StairStructures.Runs)
        {
            if (run.DeckTop is not var (edge, _, _)) continue;
            if (Vector2.Distance(edge, c.FromBank) > c.Width && Vector2.Distance(edge, c.ToBank) > c.Width) continue;
            bool fromIsTop = Vector2.Distance(run.From, edge) <= Vector2.Distance(run.To, edge);
            Vector2 foot = fromIsTop ? run.ToMeet ?? run.To : run.FromMeet ?? run.From;
            Assert.True(road.Exists(x => Vector2.Distance(x.p, foot) <= 1f), $"{site}: the deck flight {run} goes down to {foot}, and no road meets its foot");
        }
    }

    /// <summary>
    /// A 114 m Dvergr wood bridge's west end on a test world (-6224.5, 4904): the road comes from the south, where the bank
    /// rises to the deck's height, and the bank down the crossing's line from the deck's end is rough ground with no road. The
    /// ends as the bank takes them: the east end, its bank level with the deck, flush and not low (a bridge end level with its
    /// bank meets the road flush, no buried step), the west end's whole run down the line, which no kit lays (only a met end's
    /// deck flight does). The flush way's ridge refusal is pinned by <see cref="AFlushWayOnFillTheRidgeOwnerRefusesIsNotOffered"/>, the end with no level bank beside it by
    /// <see cref="AnEndWithNoLevelBankBesideItIsNotAFlightTheRoadClimbsBackFrom"/>.
    /// </summary>
    [Fact]
    public void AnEndLevelWithItsBankIsFlushAndNoKitLaysTheOthersRunDownTheLine()
    {
        var world = new BankRisingBeside();
        _scope.WithWorld(world);
        // The ends as the bank takes them: the east end, its bank level with the deck, flush; the west end's run down the line.
        var asFound = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 28f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
        Assert.Equal(BridgeStructures.Kit.DvergrWood, BridgeStructures.KitFor(asFound, world, TestRecord.Current));
        var (west, east) = BridgeStructures.Ends(asFound, world, TestRecord.Current);
        Assert.Equal(0, east.Steps);
        Assert.False(StructureEnds.Low(east, east.Height, G), "the east end, level with its bank, is low");
        // The west end as the bank takes it: its stairs down the line (the bank's account), which no kit lays.
        Assert.True(west.Steps > 3, "the end as found has its stairs down the line");
        Assert.DoesNotContain(BridgeStructures.Solve(asFound, world, 1, TestRecord.Current), p => p.Kind == StructurePieceKind.Stair);
        float G(Vector2 p) => world.GetHeight(p.x, p.y);
    }

    /// <summary>
    /// The west end of <see cref="AnEndLevelWithItsBankIsFlushAndNoKitLaysTheOthersRunDownTheLine"/> where the ground
    /// south of the bank rises only half a metre: no level bank beside it (the bank is not at the deck's height), and the
    /// whole run (eight stairs, read past the one cap) lands 6 m under where the road arrives, the deck 1.5 m over it. Priced
    /// (StructureEnds.Price), the flight down to its pad and the road climbing back up from it cost far more than the end
    /// met at the deck's height or by its one step (a low end, StructureEnds.Low), filled to it within the cap. The one owner
    /// meets it so from the road come from the south (StructureEnds.MeetEnds), and the crossing saves and reads back so.
    /// </summary>
    [Fact]
    public void AnEndWithNoLevelBankBesideItIsNotAFlightTheRoadClimbsBackFrom()
    {
        var world = new BankRisingBeside { SouthRise = 0.5f };
        _scope.WithWorld(world);
        var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 28f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
        var path = new List<Vector2> { new(-45f, -40f), new(-38f, -12f), new(-30f, 0f), new(30f, 0f), new(70f, 0f) };

        // The end as the bank takes it: its run read to one step past the one cap (eight stairs before the cap, RoadConstants.EndStepsMost),
        // and no level end from the road's side.
        StructureEnds.End whole = BridgeStructures.Ends(c, world, TestRecord.Current).near;
        Assert.Equal(RoadConstants.EndStepsMost + 1, whole.Steps);

        // Met by one step at most: not the flight to its pad.
        Assert.Null(Meet(path, c, world, RoadConstants.TerrainDeltaMax));
        var (near, _) = BridgeStructures.Ends(c, world, TestRecord.Current);
        Assert.True(near.WaySteps <= 1, $"{near.WaySteps} of the whole run's {whole.Steps} stairs laid");
        Assert.Equal(2 * near.Steps, BridgeStructures.Solve(c, world, 1, TestRecord.Current).Count(p => p.Kind == StructurePieceKind.Stair && Vector2.Distance(new Vector2(p.Position.x, p.Position.z), c.FromBank) < 20f));

        // Saved and read back so.
        var loaded = new List<RoadCrossing>();
        Assert.True(RoadNetworkPersistence.DeserializeRoadCrossings(RoadNetworkPersistence.SerializeRoadCrossings(new[] { c }), loaded));
        RoadCrossing back = Assert.Single(loaded);
        Assert.Equal((MetEnds.Saved(c.FromEnd), MetEnds.Saved(c.ToEnd)), (back.FromEnd, back.ToEnd));
        Assert.Equal(near.Steps, BridgeStructures.Ends(back, world, TestRecord.Current).near.Steps);
    }

    /// <summary>The road on <paramref name="path"/> brought to <paramref name="c"/>'s ends as the one owner decides
    /// (StructureEnds.MeetEnds), from the path as given (its indices 2 and 3) and nothing decided yet; the crossing returned
    /// where an end is not met.</summary>
    private static RoadCrossing? Meet(List<Vector2> path, RoadCrossing c, WorldGenerator world, float cap)
    {
        c.FromEnd = c.ToEnd = null;
        c.FromIndex = 2; c.ToIndex = 3;
        return StructureEnds.MeetEnds(new List<Vector2>(path), new List<RoadCrossing> { c }, world, cap, RoadRules.Plain, null);
    }

    /// <summary>
    /// The choice on its own (StructureEnds.MeetEnds) at the west end where the ground south of the bank stays 2 m under
    /// the deck, the road come straight from the south: no level end at a high bank, and no row it can be brought to the foot
    /// of down the line, but the landing at the first row fits, the road filled a metre up to its one step's foot, met from
    /// its pad a road's width out on the line (the east end is met by its one step, and the two ends are chosen as a pair,
    /// StructureEnds.Pair: both stepped, not the road filled 2 m up to the deck's end). Under a 1 m cap, or with a location on the bank west and south of the end, no way fits: the end is not met, and the road is searched
    /// round the crossing.
    /// </summary>
    [Fact]
    public void AnEndIsLandedOnWhereItsFillFitsAndElseTheRoadIsRefused()
    {
        var world = new BankRisingBeside { SouthRise = 0f };
        _scope.WithWorld(world);
        var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 28f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
        var path = new List<Vector2> { new(-31f, -40f), new(-30.5f, -20f), new(-30f, 0f), new(30f, 0f), new(70f, 0f) };
        var (whole, wholeFar) = BridgeStructures.Ends(c, world, TestRecord.Current);
        Assert.True(whole.Steps > 3, "the end as the kit lays it has its stairs down the line");

        Assert.Null(Meet(path, c, world, RoadConstants.TerrainDeltaMax));
        Assert.Equal((whole.Edge, whole.Up, whole.Height, 1, false), MetEnds.Way(c.FromEnd) is { } w ? (w.edge, w.up, w.height, w.steps, w.road) : default);
        Assert.True(c.FromPad, "the road from the south meets the first row's foot from its pad");
        Assert.Equal(1, BridgeStructures.Ends(c, world, TestRecord.Current).near.WaySteps);
        // The east end, its bank at the deck's height, takes no stairs as the bank takes it (StructureEnds.Decide), and is met by its one
        // step as the pair's other end (both stepped).
        Assert.Equal(0, wholeFar.Steps);
        Assert.Equal((wholeFar.Edge, wholeFar.Up, wholeFar.Height, 1, false), MetEnds.Way(c.ToEnd) is { } wf ? (wf.edge, wf.up, wf.height, wf.steps, wf.road) : default);

        Assert.Same(c, Meet(path, c, world, 1f));
        try
        {
            RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(-38f, -4f), 9f) });
            Assert.Same(c, Meet(path, c, world, RoadConstants.TerrainDeltaMax));
        }
        finally { RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>()); }
    }

    /// <summary>
    /// The west end of <see cref="AnEndIsLandedOnWhereItsFillFitsAndElseTheRoadIsRefused"/> with an older road along the
    /// crossing's line from the west, at the ground's height, where the end's stairs would stand: the landing raises it as
    /// the staircase landing raises the road at an old foot (RoadStairRuns.Land, RaiseOthers), level with the landing (the
    /// first row's foot, a rise under the deck) on the landing's ground and eased down west at the road grade, within the cap. Laid as the generator lays it, both roads
    /// stand level on the landing, and the network and the crossing save and read back so.
    /// </summary>
    [Fact]
    public void AnEndsLandingRaisesTheRoadOnItsGroundToo()
    {
        var world = new BankRisingBeside { SouthRise = 0f };
        _scope.WithWorld(world);
        var older = new List<Vector2>();
        for (float x = -80f; x <= -34f + 0.01f; x += 2f) older.Add(new Vector2(x, 0f));
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(older, older.Select(p => world.GetHeight(p.x, p.y)).ToList(),
            older.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 46f, false));
        var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 28f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
        var path = new List<Vector2> { new(-31f, -40f), new(-30.5f, -20f), new(-30f, 0f), new(30f, 0f), new(70f, 0f) };
        float deck = BridgeStructures.DeckHeight(c, world, TestRecord.Current);
        StructureEnds.End whole = BridgeStructures.Ends(c, world, TestRecord.Current).near;
        Assert.Null(Meet(path, c, world, RoadConstants.TerrainDeltaMax));
        Assert.Equal((whole.Edge, whole.Up, whole.Height, 1, false), MetEnds.Way(c.FromEnd) is { } w ? (w.edge, w.up, w.height, w.steps, w.road) : default);
        float landing = deck - StairLayout.PieceRise;
        Assert.NotNull(c.FromRaised);
        foreach (var (at, to) in c.FromRaised!)
        {
            Assert.True(to > at.h && to <= landing + 1e-3f, FormattableString.Invariant($"the older road at {at.p} goes from {at.h:F2} to {to:F2}"));
            Assert.True(to - world.GetHeight(at.p.x, at.p.y) <= RoadConstants.TerrainDeltaMax + 1e-3f);
        }

        // Laid: the road from the south levelled on its apron at the landing, the older road raised with it.
        StructureEnds.End near = BridgeStructures.Ends(c, world, TestRecord.Current).near;
        RoadSpatialGrid.Commit(Piece(near.Apron, near.Joint, landing));
        RoadSpatialGrid.SetRoadHeights(c.FromRaised);
        void AssertLevel(string when)
        {
            var onLanding = new[] { near.Apron, near.Joint, new Vector2(-34f, 0f), new Vector2(-36f, 0f) }
                .SelectMany(q => RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(q.x, 0f, q.y), 0.1f)).Where(rp => rp.IsRoad).ToList();
            Assert.True(onLanding.Count >= 4, $"{when}: only {onLanding.Count} road point(s) on the landing");
            Assert.All(onLanding, rp => Assert.True(Mathf.Abs(rp.h - landing) < 0.01f, FormattableString.Invariant($"{when}: road at {rp.p} stands {rp.h:F2}, the landing {landing:F2}")));
            var west = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(-50f, 0f, 0f), 0.1f).Where(rp => rp.IsRoad).ToList();
            Assert.NotEmpty(west);
            Assert.All(west, rp => Assert.True(rp.h > world.GetHeight(-50f, 0f) + 0.5f && rp.h < landing, FormattableString.Invariant($"{when}: the older road at {rp.p} stands {rp.h:F2}")));
        }
        AssertLevel("laid");
        byte[]? roads = RoadSpatialGrid.SerializeAllRoadPoints();
        var loaded = new List<RoadCrossing>();
        Assert.True(RoadNetworkPersistence.DeserializeRoadCrossings(RoadNetworkPersistence.SerializeRoadCrossings(new[] { c }), loaded));
        RoadSpatialGrid.Clear();
        Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(roads!));
        AssertLevel("read back");
        Assert.Equal(MetEnds.Saved(c.FromEnd), Assert.Single(loaded).FromEnd);
        Assert.Equal(MetEnds.Saved(c.FromEnd), BridgeStructures.Ends(loaded[0], world, TestRecord.Current).near);
    }

    /// <summary>
    /// The west end of <see cref="AnEndWithNoLevelBankBesideItIsFilledLevelRatherThanAFlightTheRoadClimbsBackFrom"/> with
    /// the ground south of the bank a quarter metre over it, or level with it: of every way the road reaches (the grade is
    /// part of each way, StructureEnds.MeetEnds) the cheapest is taken, at the deck's edge or the row under it with its
    /// fill, not the whole run's eight stairs. With a location on the ground west and south-west of the bank, where
    /// every landing and the stairs' foot would be, no way there is: the road crosses elsewhere, on a bridge whose ends it
    /// meets.
    /// </summary>
    [Fact]
    public void TheCheapestWayTheRoadReachesIsTakenAndWithNoneLeftTheRoadCrossesElsewhere()
    {
        foreach (float rise in new[] { 0.25f, 0f })
        {
            RoadNetworkGenerator.Reset();
            RoadSpatialGrid.Clear();
            var world = new BankRisingBeside { SouthRise = rise };
            _scope.WithWorld(world);
            // The ways the one owner offers from the road come from the south (StructureEnds.MeetEnds); the whole road is refused
            // along the bank's top as a ridge since the east end is met flush (AnEndLevelWithItsBankIsFlushAndNoKitLaysTheOthersRunDownTheLine).
            var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 28f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
            var path = new List<Vector2> { new(-45f, -40f), new(-38f, -12f), new(-30f, 0f), new(30f, 0f), new(70f, 0f) };
            Assert.Null(Meet(path, c, world, RoadConstants.TerrainDeltaMax));
            // At the deck's edge or the row under it, filled to the road's height: not the whole run.
            Assert.True(c.FromEnd!.Value.WaySteps <= 1, $"rise {rise}: {c.FromEnd!.Value.WaySteps} of the whole run's 8 stairs laid");
            Assert.Equal(c.FromEnd!.Value.WaySteps, BridgeStructures.Ends(c, world, TestRecord.Current).near.WaySteps);
        }

        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        var blocked = new BankRisingBeside { SouthRise = 0f };
        _scope.WithWorld(blocked);
        try
        {
            RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(-36f, -1f), 4f) });
            SetPathfinder(new RoadPathfinder(blocked, RoadRules.Plain) { Stairs = true, Viaducts = true, Bridges = true, TerrainVarianceThreshold = 1000f, Meander = 0f });
            var roads = new List<RoadSpatialGrid.PlannedPath>();
            RoadNetworkGenerator.PieceCommitted = (plan, _) => roads.Add(plan);
            bool built = RoadNetworkGenerator.GenerateRoad(new Vector3(-45f, 0f, -40f), 0f, new Vector3(70f, 0f, 0f), 0f, 4f, TestRecord.Current, "from the side");
            Assert.True(built, RoadSpatialGrid.LastRefusal);
            RoadCrossing c = Assert.Single(RoadNetworkGenerator.GetRoadCrossings(), x => x.Kind == CrossingKind.Bridge);
            Assert.True(Vector2.Distance(c.FromBank, new Vector2(-30f, 0f)) > 8f, $"the bridge {c} still springs from the blocked bank");
            Assert.Null(MetEnds.Unmet(roads, new List<RoadCrossing> { c }, blocked));
            AssertNoStairsLeadingNowhere(c, blocked, roads, "round the location");
        }
        finally { RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>()); }
    }

    /// <summary>A swamp channel across x from -30 to 30, its bed at 26 m; beyond either bank the ground stands at
    /// <see cref="Shore"/>, under the floor a road on land is built up to (RoadConstants.DryRoadFloor) by default.</summary>
    internal sealed class SwampBanks : WorldGenerator
    {
        public float Shore = 29.6f, Half = 30f;
        public override float GetHeight(float x, float z) => Mathf.Abs(x) < Half ? 26f : Shore;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Swamp;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            weight = Mathf.Abs(x) < Half ? 1f : 0f;
            width = 60f;
        }
        public override int GetSeed() => 62;
    }

    /// <summary>A structure's foot under the road's floor (30.5) is met where it stands while under it by less than half a rise
    /// (StairLayout.StairFitsFrom): the road stays on its floor and the bottom stair clips into it, its slope coming up out of
    /// the road. 0.3 m under is met, two steps kept, not a row up on a landing of fill;
    /// 0.6 m under is not.</summary>
    [Theory]
    [InlineData(30.4f, true)]
    [InlineData(30.2f, true)]
    [InlineData(30.0f, true)]
    [InlineData(29.9f, false)]
    public void AFootUnderTheRoadsFloorByLessThanHalfARiseIsMetWhereItStands(float foot, bool met)
    {
        var end = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(1f, 0f), foot + 2f * StairLayout.PieceRise, 2);
        Assert.Equal(foot, end.MeetHeight, 3);
        Assert.Equal(met, StructureEnds.OverTheFloor(end));
    }

    /// <summary>
    /// The earthwork meet (StructureEnds.MeetEnds): a bridge over a swamp channel whose end stairs march down the bank to a
    /// foot under the floor every road on land is built up to. The road, standing on its floor there, never meets that foot,
    /// and the shore under the floor is wet for an ordinary landing; so the landing is filled over it to a row at or over the
    /// floor, as an ordinary road's floor is, and the end is met there (not refused): its stairs laid down to that row, a
    /// road at the floor reaching it. Where the ground stands further under the floor than the 8 m earthwork cap, no
    /// landing fits, nothing is recorded and the road is refused for an end it does not meet.
    /// </summary>
    [Fact]
    public void AnEndWhoseFootStandsUnderTheRoadsFloorIsMetByEarthworkWithinTheCap()
    {
        var world = new SwampBanks();
        _scope.WithWorld(world);
        var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 26f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
        var path = new List<Vector2> { new(-80f, 0f), new(-55f, 0f), new(-30f, 0f), new(30f, 0f), new(55f, 0f), new(80f, 0f) };
        var (wholeNear, wholeFar) = BridgeStructures.Ends(c, world, TestRecord.Current);
        Assert.True(wholeNear.Steps > 0 && !StructureEnds.OverTheFloor(wholeNear),
            FormattableString.Invariant($"the end as the kit lays it: {wholeNear.Steps} stairs to a foot at {wholeNear.MeetHeight:F2} m, the floor {RoadConstants.DryRoadFloor:F2} m"));
        float floor = RoadConstants.DryRoadFloor;
        // The road at its floor where it comes to the stairs' foot does not meet it.
        var atTheFoot = new List<RoadSpatialGrid.PlannedPath> { Piece(wholeNear.Apron, wholeNear.Joint, floor), Piece(wholeFar.Apron, wholeFar.Joint, floor) };
        Assert.Same(c, MetEnds.Unmet(atTheFoot, new List<RoadCrossing> { c }, world));

        Assert.Null(Meet(path, c, world, RoadConstants.TerrainDeltaMax));
        Assert.True(c.FromEarthwork && c.ToEarthwork, "both ends met by earthwork");
        var (near, far) = BridgeStructures.Ends(c, world, TestRecord.Current);
        foreach (var (end, whole) in new[] { (near, wholeNear), (far, wholeFar) })
        {
            Assert.True(StructureEnds.OverTheFloor(end), FormattableString.Invariant($"the landed end's foot at {end.MeetHeight:F2} m is under the floor"));
            Assert.True(end.WaySteps < whole.Steps, $"the end keeps {end.WaySteps} of its {whole.Steps} stairs");
        }
        // Laid: the road at its floor, or at the landed foot's height over it, meets both ends.
        var landed = new List<RoadSpatialGrid.PlannedPath>
        {
            Piece(near.Apron, near.Joint, Mathf.Max(near.MeetHeight, floor)), Piece(far.Apron, far.Joint, Mathf.Max(far.MeetHeight, floor)),
        };
        Assert.Null(MetEnds.Unmet(landed, new List<RoadCrossing> { c }, world));

        // The ground beyond the banks 9.5 m under the floor: past the cap, no landing fits; the end is not met.
        world.Shore = floor - RoadConstants.TerrainDeltaMax - 1.5f;
        RoadStairRuns.ForgetGround();
        Assert.Same(c, Meet(path, c, world, RoadConstants.TerrainDeltaMax));
        Assert.False(c.FromEarthwork || c.ToEarthwork);
        Assert.Null(c.FromEnd ?? c.ToEnd);
    }

    /// <summary>
    /// The deck's edge met from the road's side (StructureEnds.Approach from its landing pad, no stairs): the road comes
    /// square to the line, as where a bridge's end reaches into the road; it is brought onto the line a road's
    /// width out from the edge (StructureEnds.PadTurn), its centreline crossing the line there and its edge a half-width
    /// beyond the edge, so a landing lies between the end and the road. Along its line, the road runs straight to the edge.
    /// </summary>
    [Fact]
    public void TheDecksEdgeMetFromTheSideLeavesALandingBeforeTheRoad()
    {
        var edge = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(1f, 0f), 38f, 0);   // the deck runs east
        // The road along the bank square to the line, five metres west of the edge, on south.
        var path = new List<Vector2> { new(0f, 0f), new(-5f, -5f), new(-5f, -12f), new(-5f, -20f) };
        var (way, k, stair, clear) = StructureEnds.Approach(path, edge, 0, +1, path.Count - 1, false, true, null)!.Value;
        Assert.False(stair);
        Assert.True(clear);
        Assert.Equal(edge.Meet, way[0]);
        Assert.Equal(edge.Meet - edge.Up * StructureEnds.PadTurn, way[1]);
        Assert.True(StructureEnds.PadTurn >= RoadConstants.RoadWidth - 1e-3f, "the road turns nearer the edge than a road's width");
        // Every point of the road past the turn stands at least the turn's distance out from the edge, on its line.
        for (int i = 1; i < way.Count; i++)
            Assert.True(Vector2.Dot(way[i] - edge.Meet, -edge.Up) >= StructureEnds.PadTurn - 1e-3f, $"the road at {way[i]} is nearer the edge than the turn");
        Assert.Equal(path[k], way[way.Count - 1]);
        // The ways an end is met by: the deck's edge from its pad among them, never turned off its line.
        var whole = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(1f, 0f), 38f, 4);
        var ways = StructureEnds.Ways(whole, _ => 34f).ToList();
        Assert.Contains((edge, true), ways);
        Assert.All(ways, w => Assert.Equal(whole.Up, w.end.Up));
    }

    /// <summary>A crossing's ends are saved with it (RoadNetworkPersistence) and read back as they were: one met level,
    /// one landed on a row, one met by steps up off its deck (the most a kit lays), a road's end, none; the bridge respawned from
    /// the record lays the stairs they say.</summary>
    [Fact]
    public void ACrossingsEndsAreSavedWithIt()
    {
        var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 28f, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
        var near = new StructureEnds.End(c.FromBank, c.Direction, 34f, 4);
        c.FromEnd = new StructureEnds.End(near.Edge, near.Up, near.Height, 0);
        c.ToEnd = new StructureEnds.End(c.ToBank, -c.Direction, 34f, 3);
        var ford = RoadCrossing.Between(new Vector2(100f, 0f), new Vector2(110f, 0f), 28f, new Vector2(105f, 0f), 0f, CrossingKind.Ford, FordStyle.Wade);
        ford.FromEnd = new StructureEnds.End(ford.FromBank, ford.Direction, 30.5f, 0, road: true);
        var none = RoadCrossing.Between(new Vector2(200f, 0f), new Vector2(240f, 0f), 28f, new Vector2(220f, 0f), 0f, CrossingKind.Bridge);
        var loaded = new List<RoadCrossing>();
        var up = RoadCrossing.Between(new Vector2(300f, 0f), new Vector2(340f, 0f), 28f, new Vector2(320f, 0f), 0f, CrossingKind.Bridge);
        up.FromEnd = new StructureEnds.End(up.FromBank, up.Direction, 34f, -2);
        up.ToEnd = new StructureEnds.End(up.ToBank, -up.Direction, 34f, -RoadConstants.EndStepsMost);
        Assert.True(RoadNetworkPersistence.DeserializeRoadCrossings(RoadNetworkPersistence.SerializeRoadCrossings(new[] { c, ford, none, up }), loaded));
        Assert.Equal(4, loaded.Count);
        Assert.Equal((up.FromEnd, up.ToEnd), (loaded[3].FromEnd, loaded[3].ToEnd));
        Assert.Equal((36f, 34f + RoadConstants.EndStepsMost), (loaded[3].FromEnd!.Value.MeetHeight, loaded[3].ToEnd!.Value.MeetHeight));
        Assert.Equal((c.FromEnd, c.ToEnd), (loaded[0].FromEnd, loaded[0].ToEnd));
        Assert.Equal((ford.FromEnd, (StructureEnds.End?)null), (loaded[1].FromEnd, loaded[1].ToEnd));
        Assert.True(loaded[1].FromEnd!.Value.Road);
        Assert.Null(loaded[2].FromEnd ?? loaded[2].ToEnd);
    }

    // ------------------------------------------------- the price of a way

    /// <summary>The price (StructureEnds.Price): meeting level with no earthwork costs nothing; a metre of fill over an
    /// apron's length costs a quarter step, so a landing filled to a row is cheaper than the stair it takes away; the road
    /// climbing back what the stairs came down is paid for too; a way off the line costs a little more than the same on
    /// it; and at a low end (StructureEnds.Low) one step or two cost nothing and none more than a step with its
    /// earthwork.</summary>
    [Fact]
    public void LevelIsCheaperThanAnEarthworkLandingWhichIsCheaperThanStairs()
    {
        float level = StructureEnds.Price(0, 0f, 0f, false, 0f);
        float landing = StructureEnds.Price(0, StructureEnds.ApronLength * 1f, 0f, false, 0f);
        float stair = StructureEnds.Price(1, 0f, 0f, false, 0f);
        Assert.Equal(0f, level);
        Assert.True(level < landing && landing < stair, FormattableString.Invariant($"level {level:F2}, a 1 m landing {landing:F2}, a step {stair:F2}"));
        Assert.True(StructureEnds.Price(4, 0f, 3f, false, 0f) > StructureEnds.Price(4, 0f, 0f, false, 0f));
        Assert.True(StructureEnds.Price(4, 0f, 0f, true, 0f) > StructureEnds.Price(4, 0f, 0f, false, 0f));
        Assert.Equal(0f, StructureEnds.Price(1, 0f, 0f, false, 0f, low: true));
        Assert.True(StructureEnds.Price(0, 0f, 0f, false, 0f, low: true) > StructureEnds.Price(1, StructureEnds.ApronLength * 1.5f, 1f, false, 0f, low: true));
        Assert.Equal(0f, StructureEnds.Price(2, 0f, 0f, false, 0f, low: true));
        Assert.True(StructureEnds.Price(3, 0f, 0f, false, 0f, low: true) > StructureEnds.Price(2, 0f, 0f, false, 0f, low: true));
    }

    /// <summary>A channel across x from -30 to 30, its bed at 26 m; east of it the ground stands at 38 m (the deck's
    /// height), west of it at <see cref="West"/> of x.</summary>
    internal sealed class WestBank : WorldGenerator
    {
        public Func<float, float> West = _ => 34f;
        public override float GetHeight(float x, float z) => x <= -30f ? West(x) : x < 30f ? 26f : 38f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            weight = Mathf.Abs(x) < 30f ? 1f : 0f;
            width = 60f;
        }
        public override int GetSeed() => 64;
    }

    /// <summary>The west end of a bridge over <see cref="WestBank"/>, the road come along its line from the west, as the
    /// one owner meets it (StructureEnds.MeetEnds) within <paramref name="cap"/>; and the end as the bank takes it.</summary>
    private (StructureEnds.End met, StructureEnds.End whole, RoadCrossing c) WestEnd(WestBank world, float cap = RoadConstants.TerrainDeltaMax)
    {
        _scope.WithWorld(world);
        var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 26f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
        c.Kit = BridgeStructures.Kit.WoodRail;
        StructureEnds.End whole = StructureEnds.Natural(c, world, TestRecord.Current).near;
        // The road come along the line: the crossing's ends as its site alone meets them (StructureEnds.AtSite, the two ends
        // chosen as a pair) are the ones met.
        var site = StructureEnds.AtSite(c, world, cap, TestRecord.Current).near;
        var path = new List<Vector2> { new(-90f, 0f), new(-60f, 0f), new(-30f, 0f), new(30f, 0f), new(60f, 0f), new(90f, 0f) };
        Assert.Null(Meet(path, c, world, cap));
        Assert.True(site != null, "the site alone meets no way of the end the road met");
        Assert.Equal((c.FromEnd!.Value.WaySteps, c.FromEnd!.Value.Up, c.FromPad, c.FromEarthwork), (site!.Value.End.WaySteps, site.Value.End.Up, site.Value.Pad, site.Value.Earthwork));
        return (c.FromEnd!.Value, whole, c);
    }

    /// <summary>
    /// An end whose bank drops four steps (as at the Ford/Span (-2564.9, 2651.7) -> (-2553.0, 2680.3), far end, where a flush
    /// way would put the road on 4.2 m of fill along a ridge): the end's choice asks the ridge owner
    /// (RoadRidges) before offering a flush way, so a stepped end can win. A deck at 38 m over flat ground at 34 m: the road
    /// landed flush (filled up to the deck's height for 16 m, then eased down) rides a ridge, and that flush way is not offered
    /// (StructureEnds.FlushEarthFits); the same landing for a way of four steps down is not asked here (its steps are
    /// StructureEnds.StepsCutFits'); a level bank's flush landing, nothing raised, is offered. The mirror: a flush way cut down
    /// to a deck sunk 5 m in its bank lies in a trench, and is not offered either. One judge: the end rule's verdict on each
    /// landed line is the finished road's own (RoadNetworkGenerator.AlongARidge on the same line).
    /// </summary>
    [Fact]
    public void AFlushWayOnFillTheRidgeOwnerRefusesIsNotOffered()
    {
        var edge = new Vector2(0f, 0f);
        var up = new Vector2(1f, 0f);
        var points = new List<Vector2>();
        for (int d = 0; d <= 40; d++) points.Add(edge - up * d);
        // The road at the deck's height (38 m) for its first 16 m, then eased down to the ground at 1 in 2.
        float Landed(float deck, float ground, int d) => d <= 16 ? deck : deck + Mathf.Clamp(ground - deck, -(d - 16) * 0.5f, (d - 16) * 0.5f);
        List<float> Heights(float h) => points.Select(_ => h).ToList();
        var flush = new StructureEnds.End(edge, up, 38f, 0);
        string? Judged(float ground, List<float> road, StructureEnds.End end)
        {
            _scope.WithWorld(new FlatAt { Height = ground });
            string? rule = StructureEnds.FlushEarthFits(end, points, road, RoadConstants.RoadWidth, TestRecord.Current);
            var plan = new RoadSpatialGrid.PlannedPath(new List<Vector2>(points), road, new List<RoadPointDebugInfo>(), RoadConstants.RoadWidth, 40f, false);
            bool finished = RoadNetworkGenerator.AlongARidge(new List<RoadSpatialGrid.PlannedPath> { plan }, new List<RoadCrossing>(), out _, out _, TestRecord.Current) != null;
            if (end.WaySteps == 0) Assert.Equal(finished, rule != null);
            return rule;
        }

        var raised = points.Select((_, d) => Landed(38f, 34f, d)).ToList();
        Assert.Equal(StructureEnds.FlushOnARidge, Judged(34f, raised, flush));
        // A way of steps on the same landing: not this rule's.
        Assert.Null(Judged(34f, raised, new StructureEnds.End(edge, up, 38f, 4)));
        // A level bank: the road at the deck's height on its ground, nothing raised.
        Assert.Null(Judged(38f, Heights(38f), flush));
        // The mirror: the road cut down to a deck 5 m under its bank.
        Assert.Equal(StructureEnds.FlushInATrench, Judged(43f, points.Select((_, d) => Landed(38f, 43f, d)).ToList(), flush));
    }

    /// <summary>
    /// One trench check for every end kind. A deck sunk 5 m in its bank
    /// (deck 38 m, bank 43 m), met by its kit's one step up (no deck flight) and the road landed level in the cut, then climbing out:
    /// the steps' check (StructureEnds.StepsCutFits) refuses the way for the trench it walks, as it refuses a flight's and as
    /// FlushEarthFits refuses the flush way on the same landing. On a level bank at the steps' top, nothing is cut and it fits.
    /// </summary>
    [Fact]
    public void AKitEndsStepsIntoATrenchAreRefusedAsAFlightsAre()
    {
        var edge = new Vector2(0f, 0f);
        var up = new Vector2(1f, 0f);
        var points = new List<Vector2>();
        for (int d = 0; d <= 40; d++) points.Add(edge - up * d);
        float Landed(float deck, float ground, int d) => d <= 16 ? deck : deck + Mathf.Clamp(ground - deck, -(d - 16) * 0.5f, (d - 16) * 0.5f);
        var kitUp = new StructureEnds.End(edge, up, 38f, -1);
        Assert.Null(kitUp.Flight);
        float top = StructureEnds.JointHeight(38f, 1, climb: true);
        _scope.WithWorld(new FlatAt { Height = 43f });
        var cut = points.Select((_, d) => Landed(top, 43f, d)).ToList();
        Assert.Equal(StructureEnds.StepsCutTrench, StructureEnds.StepsCutFits(kitUp, points, cut, _ => 43f, TestRecord.Current));
        // The flush way on the same cut is refused by its own check, the one trench owner's other half.
        Assert.Equal(StructureEnds.FlushInATrench, StructureEnds.FlushEarthFits(new StructureEnds.End(edge, up, 38f, 0), points,
            points.Select((_, d) => Landed(38f, 43f, d)).ToList(), RoadConstants.RoadWidth, TestRecord.Current));
        // A level bank at the steps' top: nothing cut.
        _scope.WithWorld(new FlatAt { Height = top });
        Assert.Null(StructureEnds.StepsCutFits(kitUp, points, points.Select(_ => top).ToList(), _ => top, TestRecord.Current));
    }

    /// <summary>Meadows ground at <see cref="Height"/> everywhere.</summary>
    private sealed class FlatAt : WorldGenerator
    {
        public float Height = 34f;
        public override float GetHeight(float x, float z) => Height;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override int GetSeed() => 65;
    }

    /// <summary>A deck 4 m over the road arriving along its line (a higher bridge): the road approaches it flat, filled up
    /// within the caps, not by the whole run's four steps. Its other end, its bank at the deck's height, is low and met by
    /// its one step (StructureEnds.Low), so the two ends chosen as a pair (StructureEnds.Pair) are both stepped: the road is
    /// filled up to one step's foot, not flush with the deck.</summary>
    [Fact]
    public void AHigherDeckIsApproachedFlat()
    {
        var (met, whole, c) = WestEnd(new WestBank());
        Assert.True(whole.Steps >= 3, $"the end as the bank takes it has {whole.Steps} stairs");
        Assert.Equal((1, 1), (met.WaySteps, c.ToEnd!.Value.WaySteps));
        Assert.Equal(whole.Up, met.Up);
        Assert.False(c.FromPad || c.FromStands);
    }

    /// <summary>A deck a metre over the road arriving along its line (a low bridge, as a ford's span is): met by one step
    /// up onto it (StructureEnds.Low), not the road filled flush with it.</summary>
    [Fact]
    public void ALowDeckIsMetByOneStep()
    {
        var world = new WestBank { West = _ => 37f };
        var (met, whole, c) = WestEnd(world);
        Assert.True(StructureEnds.Low(whole, 37f, p => world.GetHeight(p.x, p.y)));
        Assert.Equal(1, met.WaySteps);
        Assert.Equal(whole.Up, met.Up);
        Assert.True(StairLayout.Walkable(37f, met.MeetHeight), FormattableString.Invariant($"the step's foot at {met.MeetHeight:F1} m, the road at 37 m"));
        Assert.False(c.FromPad || c.FromStands);
    }

    /// <summary>A deck two metres over the road arriving along its line (a low bridge): met by two steps up onto it, their
    /// foot at the road's height, not one step and a metre of fill, nor the road filled flush.</summary>
    [Fact]
    public void ALowDeckTwoMetresOverTheRoadIsMetByTwoSteps()
    {
        var world = new WestBank { West = _ => 36f };
        var (met, whole, c) = WestEnd(world);
        Assert.True(StructureEnds.Low(whole, 36f, p => world.GetHeight(p.x, p.y)));
        Assert.Equal(2, met.WaySteps);
        Assert.Equal(whole.Up, met.Up);
        Assert.Equal(36f, met.MeetHeight, 3);
        Assert.False(c.FromPad || c.FromStands);
    }

    /// <summary>Two one-sided bands of the end rule read half a rise (StairLayout.StairFitsFrom), not a walker's step (they
    /// are not walks between two heights): a deck 0.4 m under the road arriving is still low (StructureEnds.Low), and a foot
    /// sunk 0.4 m in its ground still stands on it, so the rows past the whole run (the road cut down to their foot) are
    /// ways of meeting it (StructureEnds.Ways). Past half a rise neither holds.</summary>
    [Fact]
    public void TheLowBandAndAFootOnTheGroundReadHalfARise()
    {
        var whole = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(1f, 0f), 38f, 1);
        Assert.True(StructureEnds.Low(whole, 38.4f, _ => 37f), "a deck 0.4 m under the road arriving is not low");
        Assert.False(StructureEnds.Low(whole, 38.6f, _ => 37f), "a deck 0.6 m under the road arriving is low");
        // The foot at 37 m, its ground 0.4 m over it: the row past the run (two steps) is a way; at 0.6 m it is not.
        Assert.Contains(StructureEnds.Ways(whole, _ => 37.4f, low: true), w => w.end.Steps == 2);
        Assert.DoesNotContain(StructureEnds.Ways(whole, _ => 37.6f, low: true), w => w.end.Steps == 2);
    }

    /// <summary>The end owner's half-rise tie (StructureEnds.Decide): a bank a whole number
    /// of rises and a half under the deck takes the stair more, its foot half a rise into the ground, never hanging half a
    /// rise over it; a deck half a rise over its bank takes one stair, not a flush end. Under half a rise a deck stays flush,
    /// and past a flush end the nearer count stands, its foot 0.4 m or 0.15 m over its ground standing on it
    /// (StructureEnds.StandsOnItsGround: within half a rise).</summary>
    [Fact]
    public void AHalfRiseTieTakesTheStairMore()
    {
        Vector2 edge = new(0f, 0f), up = new(1f, 0f);
        for (int n = 0; n <= 2; n++)
        {
            float tie = 38f - n * StairLayout.PieceRise - StairLayout.StairFitsFrom;
            Assert.Equal(n + 1, StructureEnds.Decide(edge, up, 38f, _ => tie).Steps);
            float under = 38f - n * StairLayout.PieceRise - 0.4f;
            Assert.Equal(n, StructureEnds.Decide(edge, up, 38f, _ => under).Steps);
            float withinAStep = 38f - n * StairLayout.PieceRise - 0.15f;
            Assert.Equal(n, StructureEnds.Decide(edge, up, 38f, _ => withinAStep).Steps);
        }
    }

    /// <summary>The stairs the bank takes at an end are those whose foot stands on the ground where the road meets it
    /// (StructureEnds.Decide with StructureEnds.StandsOnItsGround, read at the end's edge as the walk-onto owner reads it), as
    /// the bridge end march laid steps until their exit edge landed. A deck 3 m over an 8 m shelf before a channel: the mean over
    /// the apron runs into the channel, so the nearest count by it hangs over the shelf; only the third stair's foot stands on
    /// the shelf. A far deck edge 0.45 m short of its bank over the water (the bank at the deck's height): the mean takes one
    /// sample of the bed and is no count's; the deck's edge stands over the water, the one stair across into the bank on it.</summary>
    [Fact]
    public void AnEndsStairsAreThoseWhoseFootStandsOnTheGround()
    {
        Vector2 edge = new(0f, 0f), up = new(1f, 0f);
        float Shelf(Vector2 p) => p.x > 0f ? 0f : p.x > -8f ? 7f : 0f;
        Assert.Equal(3, StructureEnds.Decide(edge, up, 10f, Shelf).Steps);
        float ShortOfItsBank(Vector2 p) => p.x > -0.45f ? 4f : 10f;
        Assert.Equal(1, StructureEnds.Decide(edge, up, 10f, ShortOfItsBank).Steps);
        foreach (var (ground, steps) in new (Func<Vector2, float>, int)[] { (Shelf, 3), (ShortOfItsBank, 1) })
            Assert.True(StructureEnds.StandsOnItsGround(new StructureEnds.End(edge, up, 10f, steps), ground));
    }

    /// <summary>Up and down are judged alike (StructureEnds.Low, the one test of low both ways): an end whose
    /// bank lies the same height under its deck as another's lies over it, the road arriving on that bank, is low down exactly
    /// where the other is low up: the bank takes it by steps that way (half a rise or more, StairLayout.StairFitsFrom, a tie taking the steps; down
    /// the stairs StructureEnds.Decide gives it) and the deck within StructureEnds.LowDeckRise of the road.</summary>
    [Fact]
    public void AnEndIsJudgedLowDownAsUp()
    {
        Vector2 edge = new(0f, 0f), up = new(1f, 0f);
        foreach (float by in new[] { 0.3f, 0.4f, 0.5f, 0.6f, 1f, 1.5f, 2.5f, 2.7f, 4f })
        {
            float under = 38f - by, over = 38f + by;
            bool down = StructureEnds.Low(StructureEnds.Decide(edge, up, 38f, _ => under), under, _ => under);
            bool upway = StructureEnds.Low(StructureEnds.Decide(edge, up, 38f, _ => over), over, _ => over, climb: true);
            bool band = by >= StairLayout.StairFitsFrom && by <= StructureEnds.LowDeckRise;
            Assert.True(down == band && upway == band,
                FormattableString.Invariant($"the bank {by:F1} m off the deck: low down {down}, up {upway}, the band says {band}"));
        }
    }

    /// <summary>A deck lying a metre over its bank, the road coming down to it from ground 1.5 m over the deck (the road
    /// arriving higher than the deck it meets): the structure is low over the bank it stands on, so it is met by a step up
    /// onto it, the road cut down to the step's foot, not the road run onto the deck flush.</summary>
    [Fact]
    public void ARoadComingDownToALowDeckMeetsItByAStep()
    {
        var world = new WestBank { West = x => x > -40f ? 37f : 39.5f };
        var (met, whole, c) = WestEnd(world);
        Assert.True(whole.Steps >= 1, $"the end as the bank takes it has {whole.Steps} stairs");
        Assert.True(met.WaySteps >= 1, FormattableString.Invariant($"met flush, the deck at {met.Height:F1} m, the road arriving at 39.5 m"));
        Assert.Equal(whole.Up, met.Up);
        Assert.True(StructureEnds.OverTheFloor(met));
    }

    /// <summary>A sea-level river (the water at 30 m, its bed at 26 m) between banks 0.95 m over the water, at
    /// 30.95 m, the road arriving along the line at the banks' height.</summary>
    private sealed class LowSeaBanks : WorldGenerator
    {
        public override float GetHeight(float x, float z) => Mathf.Abs(x) < 30f ? 26f : 30.95f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            weight = Mathf.Abs(x) < 30f ? 1f : 0f;
            width = 60f;
        }
        public override int GetSeed() => 66;
    }

    /// <summary>
    /// A bridge or a ford's span over sea-level water between low banks (0.95 m over the water, the road's floor 0.45 m
    /// under them): its deck stands a step over the road's floor (BridgeLayout.MinDeck), not on the bank, so its foot
    /// stands at the floor and each end is met by its one step up onto the deck, in every kit. A deck on the bank's
    /// height would put a step's foot under the floor, where no road is laid, and the end was met flush.
    /// </summary>
    [Fact]
    public void ALowDeckOverSeaLevelWaterIsMetByAStepInEveryKit()
    {
        var world = new LowSeaBanks();
        _scope.WithWorld(world);
        float floor = RoadConstants.DryRoadFloor;
        Assert.Equal(floor + StairLayout.PieceRise, BridgeLayout.MinDeck(RoadConstants.SeaLevel), 3);
        var path = new List<Vector2> { new(-90f, 0f), new(-60f, 0f), new(-30f, 0f), new(30f, 0f), new(60f, 0f), new(90f, 0f) };
        foreach (var (kind, style) in new[] { (CrossingKind.Bridge, FordStyle.None), (CrossingKind.Ford, FordStyle.Span) })
            foreach (var kit in new[] { BridgeStructures.Kit.WoodRail, BridgeStructures.Kit.WoodBraced, BridgeStructures.Kit.Stone, BridgeStructures.Kit.DvergrWood })
            {
                string what = $"{kind} {style} {kit}";
                var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 26f, new Vector2(0f, 0f), 60f, kind, style);
                c.WaterLevel = RoadConstants.SeaLevel;
                c.Kit = kit;
                float deck = BridgeStructures.DeckHeight(c, world, TestRecord.Current);
                Assert.True(deck >= floor + StairLayout.PieceRise - 1e-3f, FormattableString.Invariant($"{what}: the deck at {deck:F2} m"));
                Assert.Null(Meet(path, c, world, RoadConstants.TerrainDeltaMax));
                var (near, far) = BridgeStructures.Ends(c, world, TestRecord.Current);
                foreach (var end in new[] { near, far })
                {
                    Assert.True(end.WaySteps >= 1, FormattableString.Invariant($"{what}: met flush, the deck at {end.Height:F2} m"));
                    Assert.True(end.WaySteps <= 2, $"{what}: {end.WaySteps} steps");
                    Assert.True(StructureEnds.OverTheFloor(end), FormattableString.Invariant($"{what}: the foot at {end.MeetHeight:F2} m"));
                }
                Assert.Equal(2 * (near.Steps + far.Steps), BridgeStructures.Solve(c, world, 1, TestRecord.Current).Count(p => p.Kind == StructurePieceKind.Stair));
            }
    }

    /// <summary>A road arriving at the height the whole run lands on, where no flat approach fits (here, under a 1 m
    /// earthwork cap), takes the stairs on their line down to the row nearest its own height: the whole run, or the row
    /// over it with a metre of fill.</summary>
    [Fact]
    public void WhereNoFlatApproachFitsTheRoadTakesTheStairsOnTheirLine()
    {
        // 1.05 m cap (well under 2 m so no flat approach or fewer-step row fits; leaves 5 cm for the terrain writer's
        // least-squares plane fit at the 5 % landing kink off the far bank's 1 m step).
        var (met, whole, c) = WestEnd(new WestBank(), cap: 1.05f);
        Assert.True(whole.Steps >= 3, $"the end as the bank takes it has {whole.Steps} stairs");
        Assert.True(met.WaySteps >= whole.Steps - 1, $"{met.WaySteps} of the whole run's {whole.Steps} stairs laid");
        Assert.Equal(whole.Up, met.Up);
        Assert.True(Mathf.Abs(met.MeetHeight - 34f) <= 1f + 1e-3f, FormattableString.Invariant($"the foot at {met.MeetHeight:F1} m, the road at 34 m"));
        Assert.False(c.FromPad || c.FromEarthwork || c.FromStands);
    }

    /// <summary>A road arriving high over a low shelf the whole run lands on (the shelf 4 m under the deck for 16 m past
    /// the bank, the road's ground beyond it 1 m under the deck) lands on the row nearest its own height, its landing
    /// filled over the shelf, on the line: not the whole run down onto the shelf with the road climbing back up.</summary>
    [Fact]
    public void ARoadArrivingHighLandsOnTheNearestRowWithEarthworkNotTheWholeRun()
    {
        var world = new WestBank { West = x => x > -46f ? 34f : 37f };
        var (met, whole, c) = WestEnd(world);
        Assert.True(whole.Steps >= 3, $"the end as the bank takes it has {whole.Steps} stairs");
        Assert.True(met.WaySteps < whole.Steps, $"the end lays all {whole.Steps} stairs");
        Assert.True(Mathf.Abs(met.MeetHeight - 37f) <= 1f + 1e-3f, FormattableString.Invariant($"the end lands at {met.MeetHeight:F1} m, the road arrives at 37 m"));
        Assert.Equal(whole.Up, met.Up);
        Assert.False(c.FromPad, "the end opens onto its pad");
    }

    /// <summary>Two channels a short stretch of land apart (x -20 to -12, at 32 m): the west at 35 m and the east at 33 m
    /// beyond, so the first bridge's deck stands 3 m over the land between and the second's 1 m.</summary>
    internal sealed class TwoChannels : WorldGenerator
    {
        /// <summary>How far the second channel and its banks (east of -12) stand over those of the world as seen.</summary>
        public float Offset;
        public override float GetHeight(float x, float z) =>
            x <= -60f ? 35f : x < -20f ? 26f : x <= -12f ? 32f : x < 28f ? 26f + Offset : 33f + Offset;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            weight = (x > -60f && x < -20f) || (x > -12f && x < 28f) ? 1f : 0f;
            width = 40f;
        }
        public override int GetSeed() => 65;
    }

    /// <summary>
    /// Two structures whose facing ends have between them too little ground for each end's own run-up or pad (a bridge
    /// then the next, 8 m of land apart) are one approach (StructureEnds.Share): both ends are met on one landing between
    /// their feet, at their common height (each within a step of it, StructureEnds.SharesLanding), each laying its stairs down
    /// to it; the road crosses the landing
    /// from one foot to the other.
    /// </summary>
    [Fact]
    public void TwoFacingEndsWithAShortGapShareOneLanding()
    {
        var world = new TwoChannels();
        _scope.WithWorld(world);
        var a = RoadCrossing.Between(new Vector2(-60f, 0f), new Vector2(-20f, 0f), 26f, new Vector2(-40f, 0f), 40f, CrossingKind.Bridge);
        var b = RoadCrossing.Between(new Vector2(-12f, 0f), new Vector2(28f, 0f), 26f, new Vector2(8f, 0f), 40f, CrossingKind.Bridge);
        a.Kit = b.Kit = BridgeStructures.Kit.WoodRail;
        StructureEnds.End aFar = StructureEnds.Natural(a, world, TestRecord.Current).far, bNear = StructureEnds.Natural(b, world, TestRecord.Current).near;
        Assert.True(aFar.Steps > 0, "the first bridge's far end has stairs");
        var path = new List<Vector2> { new(-100f, 0f), new(-60f, 0f), new(-20f, 0f), new(-16f, 0f), new(-12f, 0f), new(28f, 0f), new(80f, 0f) };
        (a.FromIndex, a.ToIndex, b.FromIndex, b.ToIndex) = (1, 2, 4, 5);
        Assert.Null(StructureEnds.MeetEnds(path, new List<RoadCrossing> { a, b }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null));

        Assert.True(a.ToShared && b.FromShared, "the two facing ends do not share a landing");
        StructureEnds.End left = a.ToEnd!.Value, right = b.FromEnd!.Value;
        Assert.True(StructureEnds.SharesLanding(left.MeetHeight, right.MeetHeight),
            FormattableString.Invariant($"the feet stand at {left.MeetHeight:F2} and {right.MeetHeight:F2} m"));
        Assert.True(Vector2.Distance(left.Meet, right.Meet) >= StructureEnds.SharedLandingLength - 1e-3f, "the feet leave no landing between them");
        Assert.True(left.WaySteps + right.WaySteps < aFar.Steps + bNear.Steps, "the shared landing takes away no stairs");
        // The road between them is the landing, from one foot to the other.
        Assert.Equal(left.Meet, path[a.ToIndex]);
        Assert.Equal(right.Meet, path[b.FromIndex]);
        Assert.Equal(a.ToIndex + 1, b.FromIndex);
        // Each structure lays its stairs down to the landing, and the road meets both.
        Assert.Equal(left.WaySteps, BridgeStructures.Ends(a, world, TestRecord.Current).far.WaySteps);
        Assert.Equal(right.WaySteps, BridgeStructures.Ends(b, world, TestRecord.Current).near.WaySteps);
        var landing = new List<RoadSpatialGrid.PlannedPath> { Piece(left.Meet, right.Meet, StructureEnds.LandingHeight(left.MeetHeight, right.MeetHeight)) };
        Assert.True(StairLayout.Walkable(landing[0].Heights[0], left.MeetHeight) && StairLayout.Walkable(landing[0].Heights[1], right.MeetHeight));
    }

    /// <summary>
    /// The same two bridges, the second's banks and deck raised by <paramref name="offset"/>, so its rows stand that far off
    /// the first's (each a whole rise). Two facing ends share one landing only where each is within a walker's step of their
    /// common height (StructureEnds.SharesLanding): 0.3 m apart, at the common height, each 0.15 m off it; 0.5 m apart
    /// neither row of either end shares one (each 0.25 m off), and the ground between is too short for each end alone, so
    /// the crossing is left unmet (the road is searched round it); 0.6 m apart, the second bridge's foot one row lower
    /// (one more stair) stands 0.4 m under the first's: shared, each 0.2 m off the common height.
    /// </summary>
    [Theory]
    [InlineData(0.3f, 0.3f)]
    [InlineData(0.5f, float.NaN)]
    [InlineData(0.6f, -0.4f)]
    public void TwoFacingEndsShareALandingOnlyWithinAStepOfIt(float offset, float apart)
    {
        var world = new TwoChannels { Offset = offset };
        _scope.WithWorld(world);
        var a = RoadCrossing.Between(new Vector2(-60f, 0f), new Vector2(-20f, 0f), 26f, new Vector2(-40f, 0f), 40f, CrossingKind.Bridge);
        var b = RoadCrossing.Between(new Vector2(-12f, 0f), new Vector2(28f, 0f), 26f + offset, new Vector2(8f, 0f), 40f, CrossingKind.Bridge);
        a.Kit = b.Kit = BridgeStructures.Kit.WoodRail;
        var path = new List<Vector2> { new(-100f, 0f), new(-60f, 0f), new(-20f, 0f), new(-16f, 0f), new(-12f, 0f), new(28f, 0f), new(80f, 0f) };
        (a.FromIndex, a.ToIndex, b.FromIndex, b.ToIndex) = (1, 2, 4, 5);
        RoadCrossing? unmet = StructureEnds.MeetEnds(path, new List<RoadCrossing> { a, b }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null);
        if (float.IsNaN(apart))
        {
            Assert.NotNull(unmet);
            Assert.False(a.ToShared || b.FromShared, "two ends 0.5 m apart share a landing");
            return;
        }
        Assert.Null(unmet);
        Assert.True(a.ToShared && b.FromShared, "the two facing ends do not share a landing");
        StructureEnds.End left = a.ToEnd!.Value, right = b.FromEnd!.Value;
        Assert.Equal(apart, right.MeetHeight - left.MeetHeight, 2);
        float landing = StructureEnds.LandingHeight(left.MeetHeight, right.MeetHeight);
        Assert.True(StairLayout.Walkable(left.MeetHeight, landing) && StairLayout.Walkable(right.MeetHeight, landing));
        // Both ends are landed at it, as the road's stretch between them is planned (RoadCrossing.ToLanding, FromLanding).
        Assert.Equal(landing, a.ToLanding!.Value, 4);
        Assert.Equal(landing, b.FromLanding!.Value, 4);
    }

    /// <summary>A structure end whose road reaches a held road end (a pinned Location's ground,
    /// StructureEnds.RoadFixed) within StructureLanding (5 m out) at 0.3 m off its MeetHeight is landed by MeetEnds itself
    /// at their common height (StructureEnds.LandingHeight, recorded on RoadCrossing.ToLanding), so the planner plans it
    /// cleanly without inventing a shared height of its own. At 0.5 m off (past two steps) MeetEnds keeps the end's own
    /// height and the planner refuses the piece with LevelledOverHeldEnd.</summary>
    [Theory]
    [InlineData(0.3f, true)]
    [InlineData(0.5f, false)]
    public void AnEndBesideAHeldLocationEndIsLandedAtTheirSharedHeight(float offset, bool shares)
    {
        var world = new RimValley();
        _scope.WithWorld(world);
        float bank = world.Rim + 1f;
        RoadCrossing c = DvergrViaduct.ValleyCrossing(new Vector2(-bank, 0f), new Vector2(bank, 0f), world, out string why, TestRecord.Current)!;
        Assert.True(c != null, why);
        var (_, naturalFar) = DvergrViaduct.Ends(c!, world, TestRecord.Current);
        Vector2 start = new(-100f, 0f);
        Vector2 locEnd = naturalFar.Meet - naturalFar.RoadUp * 5f;
        float heldHeight = naturalFar.MeetHeight + offset;
        var path = new List<Vector2> { start, new(-60f, 0f), new(-bank, 0f), new(bank, 0f), locEnd };
        (c!.FromIndex, c.ToIndex) = (2, 3);
        var pinnedWas = StructureEnds.RoadFixed;
        StructureEnds.RoadFixed = new StructureEnds.FixedEnds(start, null, locEnd, heldHeight, default);
        try
        {
            Assert.Null(StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null));
            StructureEnds.End far = c.ToEnd!.Value;
            float expected = shares ? StructureEnds.LandingHeight(far.MeetHeight, heldHeight) : far.MeetHeight;
            Assert.Equal(expected, c.ToLanding!.Value, 4);
            var plans = RoadNetworkGenerator.PlanRoadPathWithCrossings(path, new List<RoadCrossing> { c }, 4f, RoadRules.Plain, null, heldHeight);
            if (!shares)
            {
                Assert.Null(plans);
                Assert.Equal(RoadSpatialGrid.LevelledOverHeldEnd, RoadSpatialGrid.LastRefusal);
                return;
            }
            Assert.True(plans != null, RoadSpatialGrid.LastRefusal);
            var tail = plans![plans.Count - 1];
            Assert.True(StairLayout.Walkable(tail.Heights[0], far.MeetHeight));
            Assert.True(StairLayout.Walkable(tail.Heights[tail.Heights.Count - 1], heldHeight));
            Assert.Equal(expected, tail.Heights[0], 3);
            Assert.Equal(expected, tail.Heights[tail.Heights.Count - 1], 3);
        }
        finally
        {
            StructureEnds.RoadFixed = pinnedWas;
        }
    }

    /// <summary>A structure end whose road joins an existing road in RoadSpatialGrid 5 m past its
    /// meeting point at 0.3 m off its MeetHeight (with JunctionMatch on, even without RoadFixed) is landed by MeetEnds itself
    /// at their common height (RoadCrossing.ToLanding == LandingHeight), and PlanRoadPathWithCrossings plans cleanly.</summary>
    [Fact]
    public void AnEndBesideAJoinedRoadIsLandedAtTheirSharedHeight()
    {
        var world = new RimValley();
        _scope.WithWorld(world);
        RoadSpatialGrid.Clear();
        float bank = world.Rim + 1f;
        RoadCrossing c = DvergrViaduct.ValleyCrossing(new Vector2(-bank, 0f), new Vector2(bank, 0f), world, out string why, TestRecord.Current)!;
        Assert.True(c != null, why);
        var (_, naturalFar) = DvergrViaduct.Ends(c!, world, TestRecord.Current);
        float joinHeight = naturalFar.MeetHeight + 0.3f;
        Vector2 joinAt = naturalFar.Meet - naturalFar.RoadUp * 5f;
        // Commit a cross road at joinAt at joinHeight.
        var crossPts = new List<Vector2>();
        var crossHeights = new List<float>();
        for (float z = -20f; z <= 20f; z += 1f) { crossPts.Add(new Vector2(joinAt.x, z)); crossHeights.Add(joinHeight); }
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(crossPts, crossHeights, crossPts.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 40f, false));
        RoadSpatialGrid.FinalizeRoadNetwork();
        var rules = RoadRules.Plain with { JunctionMatch = true };
        var path = new List<Vector2> { new(-100f, 0f), new(-60f, 0f), new(-bank, 0f), new(bank, 0f), joinAt };
        (c!.FromIndex, c.ToIndex) = (2, 3);
        try
        {
            Assert.Null(StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, rules, null));
            StructureEnds.End far = c.ToEnd!.Value;
            float expected = StructureEnds.LandingHeight(far.MeetHeight, joinHeight);
            Assert.Equal(expected, c.ToLanding!.Value, 4);
            var plans = RoadNetworkGenerator.PlanRoadPathWithCrossings(path, new List<RoadCrossing> { c }, 4f, rules, null, null);
            Assert.True(plans != null, RoadSpatialGrid.LastRefusal);
            var tail = plans![plans.Count - 1];
            Assert.True(StairLayout.Walkable(tail.Heights[0], far.MeetHeight));
            Assert.True(StairLayout.Walkable(tail.Heights[tail.Heights.Count - 1], joinHeight));
            Assert.Equal(expected, tail.Heights[0], 3);
        }
        finally
        {
            RoadSpatialGrid.Clear();
        }
    }

    /// <summary>Flat swamp at the road's height (30.5 m) with shallow standing water (its bed at 29.5 m, the water at sea
    /// level) under each of <see cref="Spans"/>: a strip as wide as the span is long, from two metres inside one bank to
    /// two metres inside the other.</summary>
    private sealed class SwampSpans : WorldGenerator
    {
        public (Vector2 from, Vector2 to)[] Spans = Array.Empty<(Vector2, Vector2)>();
        private bool Wet(float x, float z) => Spans.Any(s =>
        {
            Vector2 d = s.to - s.from, p = new Vector2(x, z) - s.from;
            float along = Vector2.Dot(p, d.normalized), across = Mathf.Abs(Vector2.Dot(p, new Vector2(-d.normalized.y, d.normalized.x)));
            return along > 2f && along < d.magnitude - 2f && across < 0.5f * d.magnitude;
        });
        public override float GetHeight(float x, float z) => Wet(x, z) ? 29.5f : 30.5f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Swamp;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            weight = Wet(x, z) ? 1f : 0f;
            width = 10f;
        }
        public override int GetSeed() => 67;
    }

    /// <summary>
    /// Two spans of one road an 86 degree turn apart, their facing ends too close for each its own ground and not facing
    /// each other (so they share no landing, StructureEnds.Share), as a swamp road's two fords stood: the second span's
    /// near end is met from its pad, the road leaving it from its pad turn at the first span's bank. The first span's far
    /// end is then met only up to where that pad way joins the road, never over it: with no ground left between, it comes
    /// back unmet (the road is searched again without it), rather than its way running over the second span's pad turn and
    /// hooking onto its foot from the side, the road over its bottom step. Either way the second end keeps its landing: its
    /// pad turn on the road and no other road point within StructureEnds.PadLeave of its foot.
    /// </summary>
    [Fact]
    public void APreviousEndsWayNeverCutsTheNextEndsPad()
    {
        var bank12 = (from: new Vector2(-4675.06f, 2286.42f), to: new Vector2(-4667.28f, 2278.64f));
        var bank13 = (from: new Vector2(-4657.88f, 2270.71f), to: new Vector2(-4633.13f, 2295.46f));
        var world = new SwampSpans { Spans = new[] { bank12, bank13 } };
        _scope.WithWorld(world);
        RoadCrossing Span((Vector2 from, Vector2 to) b)
        {
            var c = RoadCrossing.Between(b.from, b.to, 29.5f, (b.from + b.to) * 0.5f, Vector2.Distance(b.from, b.to), CrossingKind.Ford, FordStyle.Span);
            c.WaterLevel = RoadConstants.SeaLevel;
            c.Kit = BridgeStructures.Kit.WoodRail;
            return c;
        }
        RoadCrossing first = Span(bank12), second = Span(bank13);
        var (nearA, farA) = StructureEnds.Natural(first, world, TestRecord.Current);
        var (nearB, farB) = StructureEnds.Natural(second, world, TestRecord.Current);
        Assert.True(farA.Steps == 1 && nearB.Steps == 1, FormattableString.Invariant(
            $"steps {nearA.Steps} {farA.Steps} {nearB.Steps} {farB.Steps}, decks {nearA.Height:F2} {nearB.Height:F2}, far edge ({farA.Edge.x:F2}, {farA.Edge.y:F2})"));
        // The road as searched: in along the first span's line, over both, and on along the second's.
        Vector2 back = (bank12.from - bank12.to).normalized, on = (bank13.to - bank13.from).normalized;
        var path = new List<Vector2>
        {
            bank12.from + back * 16f, bank12.from + back * 8f, bank12.from, bank12.to, bank13.from, bank13.to, bank13.to + on * 8f, bank13.to + on * 16f,
        };
        (first.FromIndex, first.ToIndex, second.FromIndex, second.ToIndex) = (2, 3, 4, 5);
        RoadCrossing? unmet = StructureEnds.MeetEnds(path, new List<RoadCrossing> { first, second }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null);
        if (unmet == first) return;
        Assert.Null(unmet);
        Assert.True(second.FromPad, "the second span's near end is not met from its pad");
        StructureEnds.End foot = second.FromEnd!.Value;
        Vector2 padTurn = foot.Meet - foot.Up * StructureEnds.PadTurn;
        int turn = path.FindIndex(p => Vector2.Distance(p, padTurn) <= 1e-3f);
        Assert.True(turn >= 0 && turn == second.FromIndex - 1,
            FormattableString.Invariant($"the pad turn ({padTurn.x:F2}, {padTurn.y:F2}) is not on the road before the foot: {string.Join(" ", path.Select(p => $"({p.x:F2}, {p.y:F2})"))}"));
        for (int i = 0; i < second.FromIndex - 1; i++)
            Assert.True(Vector2.Distance(path[i], foot.Meet) >= StructureEnds.PadLeave - 1e-3f,
                FormattableString.Invariant($"the road at ({path[i].x:F2}, {path[i].y:F2}) is {Vector2.Distance(path[i], foot.Meet):F2} m from the second span's foot"));
    }

    // ------------------------------------------------- the final check

    private static RoadSpatialGrid.PlannedPath Piece(Vector2 a, Vector2 b, float h) =>
        new(new List<Vector2> { a, b }, new List<float> { h, h }, new List<RoadPointDebugInfo>(), 4f, Vector2.Distance(a, b), false);

    /// <summary>A jump the road was refused with (a crossing whose end no way of meeting reaches, a valley viaduct the
    /// built road does not allow) is not bought again by its search: the road is searched again without it.</summary>
    [Fact]
    public void AViaductTheRoadWasRefusedWithIsNotBoughtAgain()
    {
        var world = new RimValley();
        _scope.WithWorld(world);
        var finder = new RoadPathfinder(world, RoadRules.Plain) { Stairs = true, Viaducts = true, TerrainVarianceThreshold = 1000f, Meander = 0f };
        Assert.NotNull(finder.FindPath(new Vector2(-110f, 0f), new Vector2(110f, 0f)));
        var (from, to) = Assert.Single(finder.LastViaductJumps);
        finder.BanJump(from, to);
        Assert.NotNull(finder.FindPath(new Vector2(-110f, 0f), new Vector2(110f, 0f)));
        Assert.DoesNotContain(finder.LastViaductJumps, j => (Vector2.Distance(j.from, from) < 1f && Vector2.Distance(j.to, to) < 1f) || (Vector2.Distance(j.from, to) < 1f && Vector2.Distance(j.to, from) < 1f));
        finder.ClearNoStairs();
        Assert.NotNull(finder.FindPath(new Vector2(-110f, 0f), new Vector2(110f, 0f)));
        Assert.Single(finder.LastViaductJumps);
    }

    /// <summary>Mistlands viaducts only: a valley viaduct the road was refused with is banned as the one jump it is
    /// (RoadNetworkGenerator.BanForTheNextSearch, RoadPathfinder.BanViaduct): the search again is offered its neighbour, a
    /// jump within a cell of each of its ends, which the one-cell ban of a water crossing closes too (RoadPathfinder.BanJump).</summary>
    [Fact]
    public void ABannedValleyViaductLeavesItsNeighboursOpen()
    {
        var world = new RimValley();
        _scope.WithWorld(world);
        Vector2 a = new(-110f, 0f), b = new(110f, 0f);
        var finder = new RoadPathfinder(world, RoadRules.Plain) { Stairs = true, Viaducts = true, TerrainVarianceThreshold = 1000f, Meander = 0f };
        Assert.NotNull(finder.FindPath(a, b));
        var (from, to) = Assert.Single(finder.LastViaductJumps);
        RoadCrossing refused = DvergrViaduct.ValleyCrossing(from, to, world, out _, TestRecord.Current)!;
        Assert.True(refused.ValleyJump);
        RoadNetworkGenerator.BanForTheNextSearch(finder, new List<RoadCrossing> { refused }, refused, fallbackLeft: true);
        Assert.NotNull(finder.FindPath(a, b));
        var (from2, to2) = Assert.Single(finder.LastViaductJumps);
        Assert.False(DvergrViaduct.SameJump(from2, to2, from, to), $"the banned jump {from} -> {to} was bought again");
        bool Near(Vector2 p, Vector2 q) => Vector2.Distance(p, q) <= RoadPathfinder.CellSize;
        Assert.True((Near(from2, from) && Near(to2, to)) || (Near(from2, to) && Near(to2, from)), $"{from2} -> {to2} is not a neighbour of {from} -> {to}");
        // The cell ban closes that neighbour.
        var cellBanned = new RoadPathfinder(world, RoadRules.Plain) { Stairs = true, Viaducts = true, TerrainVarianceThreshold = 1000f, Meander = 0f };
        cellBanned.BanJump(from, to);
        cellBanned.FindPath(a, b);
        Assert.DoesNotContain(cellBanned.LastViaductJumps, j => DvergrViaduct.SameJump(j.from, j.to, from2, to2));
    }

    /// <summary><see cref="BankRisingBeside"/> with a slot <paramref name="depth"/> deep along the older road's north edge
    /// (z = 2) a road point's spacing either side of <paramref name="at"/>.</summary>
    private sealed class SlotBeside : WorldGenerator
    {
        private readonly BankRisingBeside _bank = new() { SouthRise = 0f };
        private readonly float _at, _depth;
        public SlotBeside(float at, float depth) { _at = at; _depth = depth; }
        public override float GetHeight(float x, float z) =>
            _bank.GetHeight(x, z) - (Mathf.Abs(x - _at) <= 0.6f && z >= 1.6f && z <= 2.4f ? _depth : 0f);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => _bank.GetBiome(wx, wy, oceanLevel, waterAlwaysOcean);
        public override void GetRiverWeight(float x, float z, out float weight, out float width) => _bank.GetRiverWeight(x, z, out weight, out width);
        public override int GetSeed() => _bank.GetSeed();
    }

    /// <summary>The older road of <see cref="AnEndsLandingRaisesTheRoadOnItsGroundToo"/>, stored on <paramref name="world"/>
    /// at the ground's height, and the west end met over it: what the landing raises.</summary>
    private static (RoadCrossing? unmet, RoadCrossing c, List<RoadSpatialGrid.PlannedPath> older) MeetOverOlder(WorldGenerator world)
    {
        RoadSpatialGrid.Clear();
        var points = new List<Vector2>();
        for (float x = -80f; x <= -34f + 0.01f; x += 2f) points.Add(new Vector2(x, 0f));
        var older = new RoadSpatialGrid.PlannedPath(points, points.Select(p => world.GetHeight(p.x, p.y)).ToList(),
            points.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 46f, false);
        RoadSpatialGrid.Commit(older);
        var c = RoadCrossing.Between(new Vector2(-30f, 0f), new Vector2(30f, 0f), 28f, new Vector2(0f, 0f), 60f, CrossingKind.Bridge);
        var path = new List<Vector2> { new(-31f, -40f), new(-30.5f, -20f), new(-30f, 0f), new(30f, 0f), new(70f, 0f) };
        return (Meet(path, c, world, RoadConstants.TerrainDeltaMax), c, new List<RoadSpatialGrid.PlannedPath> { older });
    }

    /// <summary>The older road's points <paramref name="raised"/> moves, past the cap as every road's earthwork is measured
    /// (RoadNetworkGenerator.EarthworkAcross over the ground before roads), the road raised as the landing raises it.</summary>
    private static List<Vector2> RaisedPastTheCap(RoadSpatialGrid.PlannedPath older, List<(RoadSpatialGrid.RoadPoint at, float to)> raised, WorldGenerator world)
    {
        var heights = new List<float>(older.Heights);
        var moved = new HashSet<Vector2>();
        foreach (var (at, to) in raised)
        {
            int i = older.Points.IndexOf(at.p);
            if (i < 0) continue;
            heights[i] = to;
            moved.Add(at.p);
        }
        var plan = new RoadSpatialGrid.PlannedPath(older.Points, heights, new List<RoadPointDebugInfo>(), older.Width, older.TotalLength, false);
        var past = new List<Vector2>();
        RoadNetworkGenerator.EarthworkAcross(plan, RoadNetworkGenerator.GroundBeforeRoads(world), RoadConstants.TerrainDeltaMax, p => { if (moved.Contains(p)) past.Add(p); });
        return past;
    }

    private sealed class FlatLand : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 60f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
    }

    /// <summary>A landing raises the other road on its ground as every road meets a foot (RoadStairRuns.Land through
    /// RaiseOnTheGround, RoadPitches.ClimbToFoot): level over the foot's landing either side, then the cap. A road crossing
    /// the landing's ground 1.5 m under it is raised to it and, 3 m along, stands within the landing's grade of it, not
    /// 1.05 m down at the cap, as an ease from the landing's edge would leave it.</summary>
    [Fact]
    public void ALandingRaisesTheRoadOnItsGroundOnTheFootsLevelLandingAsItsOwnRoad()
    {
        _scope.WithWorld(new FlatLand());
        RoadSpatialGrid.Clear();
        try
        {
            var rules = RoadRules.Plain with { JunctionLanding = RoadRules.Default.JunctionLanding };
            using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
            var across = new List<Vector2>(); var acrossHeights = new List<float>();
            for (int x = -20; x <= 20; x++) { across.Add(new Vector2(x, 0f)); acrossHeights.Add(60f); }
            RoadSpatialGrid.CommitLevelled(across, acrossHeights, 4f);
            var points = new List<Vector2>(); var heights = new List<float>();
            for (int y = -20; y <= 0; y++) { points.Add(new Vector2(0f, y)); heights.Add(60f); }
            float height = 61.5f;
            float[]? landed = RoadStairRuns.Land(points, heights, new List<Vector2> { new(0f, 0f), new(0f, -1f) }, new Vector2(0f, 0f), height,
                (_, _) => 60f, _ => 60f, RoadConstants.TerrainDeltaMax, out var others, TestRecord.Current);
            Assert.NotNull(landed);
            Assert.NotNull(others);
            Assert.NotEmpty(others!);
            foreach (var (at, to) in others!)
                Assert.True(Mathf.Abs(to - height) <= RoadPitches.ClimbToFoot(rules, Mathf.Abs(at.p.x), RoadGrade.Configured) + 1e-3f,
                    $"at x = {at.p.x:F1}: raised to {to:F2}, the landing at {height:F2}");
        }
        finally { RoadSpatialGrid.Clear(); }
    }

    /// <summary>
    /// A structure's end landing raises the roads on its ground as the finished road is judged (RoadStairRuns.Land, through
    /// RoadNetworkGenerator.EarthworkAcross): the older road of <see cref="AnEndsLandingRaisesTheRoadOnItsGroundToo"/> with a
    /// slot beside its north edge west of the end's apron, under the point the landing raises furthest there, deep enough that
    /// the raised road's edge stands a metre past the cap over it while its centre is within it. Judged point by point (its
    /// centre), the raise would be laid; across its width it is not: no way that raises it there is taken.
    /// </summary>
    [Fact]
    public void AnEndsLandingDoesNotRaiseARoadPastTheCapAtItsEdge()
    {
        var plain = new BankRisingBeside { SouthRise = 0f };
        _scope.WithWorld(plain);
        var (unmet, c, older) = MeetOverOlder(plain);
        Assert.Null(unmet);
        Assert.NotNull(c.FromRaised);
        // The point raised furthest west of the end's apron, and its fill at its centre.
        var west = c.FromRaised!.Where(r => r.at.p.x <= -41f).ToList();
        Assert.NotEmpty(west);
        var (at, to) = west.OrderByDescending(r => r.to - plain.GetHeight(r.at.p.x, r.at.p.y)).First();
        float fill = to - plain.GetHeight(at.p.x, at.p.y);
        Assert.InRange(fill, 0.5f, RoadConstants.TerrainDeltaMax - 0.5f);

        var slot = new SlotBeside(at.p.x, RoadConstants.TerrainDeltaMax + 1f - fill);
        _scope.WithWorld(slot);
        // That raise, judged at each raised point's centre, is within the cap; across the road's width it is not.
        Assert.All(c.FromRaised!, r => Assert.True(r.to - slot.GetHeight(r.at.p.x, r.at.p.y) <= RoadConstants.TerrainDeltaMax));
        Assert.NotEmpty(RaisedPastTheCap(older[0], c.FromRaised!, slot));

        var (_, onSlot, olderOnSlot) = MeetOverOlder(slot);
        Assert.Empty(RaisedPastTheCap(olderOnSlot[0], onSlot.FromRaised ?? new List<(RoadSpatialGrid.RoadPoint at, float to)>(), slot));
    }

    /// <summary>A bridge over a channel (x -60 to -20, at 26 m) to land at 33 m, with a gully under RoadWater.LandingFloor
    /// just past the bridge's east end (a raised river ford, x -16 to 4) and a dry dip to the same depth 100 m on (x 80 to
    /// 140): one land stretch of 200 m from the bridge's end.</summary>
    internal sealed class FordPastAnEndAndADip : WorldGenerator
    {
        public const float Low = 30.8f;
        public override float GetHeight(float x, float z)
        {
            if (x <= -60f) return 33f;
            if (x < -20f) return 26f;
            float gully = Mathf.Lerp(Low, 33f, Mathf.Clamp01((Mathf.Abs(x + 6f) - 10f) / 6f));
            float dip = Mathf.Lerp(Low, 33f, Mathf.Clamp01((Mathf.Abs(x - 110f) - 30f) / 20f));
            return Mathf.Min(gully, dip);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            weight = x > -60f && x < -20f ? 1f : 0f;
            width = 40f;
        }
        public override int GetSeed() => 66;
    }

    /// <summary>
    /// A raised ford on a structure end's levelled stretch keeps its own floor (RoadNetworkGenerator.RaisedFordFloor, the
    /// landing floor for a river ford) over its banks and that stretch, and only there: the land stretch it is planned with
    /// runs 200 m on, and a dip 100 m from the ford, under the landing floor but dry, is laid on its ground at the land's
    /// floor (RoadConstants.DryRoadFloor), with no embankment: no causeway far from any ford.
    /// </summary>
    [Fact]
    public void ARaisedFordOnAnEndRaisesOnlyItsOwnStretch()
    {
        var world = new FordPastAnEndAndADip();
        _scope.WithWorld(world);
        var bridge = RoadCrossing.Between(new Vector2(-60f, 0f), new Vector2(-20f, 0f), 26f, new Vector2(-40f, 0f), 40f, CrossingKind.Bridge);
        bridge.Kit = BridgeStructures.Kit.WoodRail;
        var ford = RoadCrossing.Between(new Vector2(-16f, 0f), new Vector2(4f, 0f), FordPastAnEndAndADip.Low, new Vector2(-6f, 0f), 20f,
            CrossingKind.Ford, FordStyle.Raise);
        var path = new List<Vector2>();
        for (float x = -100f; x <= 200f + 1e-3f; x += 4f) path.Add(new Vector2(x, 0f));
        int At(float x) => path.FindIndex(p => Mathf.Abs(p.x - x) < 1e-3f);
        (bridge.FromIndex, bridge.ToIndex, ford.FromIndex, ford.ToIndex) = (At(-60f), At(-20f), At(-16f), At(4f));
        var crossings = new List<RoadCrossing> { bridge, ford };
        Assert.Null(StructureEnds.MeetEnds(path, crossings, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null));
        var (near, far) = BridgeStructures.Ends(bridge, world, TestRecord.Current);
        Assert.True(near.IsSet, "the bridge's ends are met");
        Assert.True(RoadNetworkGenerator.RaisedOnALevelledEnd(ford, new[] { (near, far) }), "the ford stands on the bridge end's levelled stretch");
        Assert.True(RoadNetworkGenerator.RaisedFordFloor(ford) > RoadConstants.DryRoadFloor, "a river ford's floor is over the land's");

        var plans = RoadNetworkGenerator.PlanRoadPathWithCrossings(path, crossings, 4f, RoadRules.Plain, null, null);
        Assert.True(plans != null, RoadSpatialGrid.LastRefusal);
        var road = plans!.SelectMany(p => p.Points.Select((at, i) => (at, h: p.Heights[i]))).ToList();
        // The dip, about 100 m on: on its ground, under the ford's floor.
        var dip = road.Where(x => Mathf.Abs(x.at.x - 110f) < 8f).ToList();
        Assert.NotEmpty(dip);
        Assert.All(dip, x => Assert.True(x.h < RoadNetworkGenerator.RaisedFordFloor(ford) - 0.1f && x.h <= world.GetHeight(x.at.x, 0f) + 0.1f,
            FormattableString.Invariant($"the road at ({x.at.x:F1}, {x.at.y:F1}) stands {x.h:F2} over ground at {world.GetHeight(x.at.x, 0f):F2}: an embankment far from the ford")));
        // The ford, between its banks: at its own floor.
        var onFord = road.Where(x => x.at.x > -16f && x.at.x < 4f).ToList();
        Assert.NotEmpty(onFord);
        Assert.All(onFord, x => Assert.True(x.h >= RoadNetworkGenerator.RaisedFordFloor(ford) - 1e-3f,
            FormattableString.Invariant($"the ford's road at ({x.at.x:F1}, {x.at.y:F1}) stands {x.h:F2}, under its floor {RoadNetworkGenerator.RaisedFordFloor(ford):F2}")));
    }
}

/// <summary>Crossings' ends as tests set and check them.</summary>
internal static class MetEnds
{
    /// <summary>Records <paramref name="c"/>'s ends as the bank takes them (StructureEnds.Natural), each landed on a row (its
    /// stairs laid that many steps down) or met level at the deck's edge (no stairs) where asked.</summary>
    public static void Set(RoadCrossing c, WorldGenerator world, int? fromRow = null, int? toRow = null, bool fromLevel = false, bool toLevel = false)
    {
        var (near, far) = StructureEnds.Natural(c, world, TestRecord.Current);
        static StructureEnds.End Way(StructureEnds.End e, int? row, bool level) =>
            level ? new StructureEnds.End(e.Edge, e.Up, e.Height, 0) : row is int r ? new StructureEnds.End(e.Edge, e.Up, e.Height, r) : e;
        c.FromEnd = Way(near, fromRow, fromLevel);
        c.ToEnd = Way(far, toRow, toLevel);
    }

    /// <summary>An end by what it lays: its edge, way and deck, its steps up or down (StructureEnds.End.WaySteps) and whether
    /// it is road, its foot where it is met by its flight. A short end's flight (StructureEnds.ShortFlight) is laid afresh each
    /// time its end is met, so ends met twice are compared so, not by their flight's reference.</summary>
    public static (Vector2 edge, Vector2 up, float height, int steps, bool road, Vector2? foot) Way(StructureEnds.End e) =>
        (e.Edge, e.Up, e.Height, e.WaySteps, e.Road, e.Flight?.Foot);

    /// <summary><see cref="Way(StructureEnds.End)"/> of an end that may be none.</summary>
    public static (Vector2 edge, Vector2 up, float height, int steps, bool road, Vector2? foot)? Way(StructureEnds.End? e) =>
        e is StructureEnds.End end ? Way(end) : null;

    /// <summary>An end as the crossing record saves it (RoadNetworkPersistence): one met by its flight at its deck's edge, its
    /// steps the staircase record's, as any staircase's.</summary>
    public static StructureEnds.End? Saved(StructureEnds.End? e) =>
        e is StructureEnds.End { Flight: not null } f ? new StructureEnds.End(f.Edge, f.Up, f.Height, 0, road: f.Road) : e;

    /// <summary>Whether each end of <paramref name="c"/> is met level at the deck's edge: no stairs, where the bank would
    /// take some.</summary>
    public static (bool near, bool far) Level(RoadCrossing c, WorldGenerator world)
    {
        var (near, far) = BridgeStructures.Ends(c, world, TestRecord.Current);
        var (wholeNear, wholeFar) = StructureEnds.Natural(c, world, TestRecord.Current);
        return (near.WaySteps == 0 && wholeNear.Steps > 0, far.WaySteps == 0 && wholeFar.Steps > 0);
    }

    /// <summary>The road on <paramref name="path"/> planned as the generator plans it: each crossing's ends met
    /// (StructureEnds.MeetEnds, no stair step of <paramref name="stairs"/> cut), the staircases found again on the path so
    /// changed, and its pieces planned (PlanRoadPathWithCrossings). Null where an end is not met or the road is refused.</summary>
    public static List<RoadSpatialGrid.PlannedPath>? Plan(List<Vector2> path, List<RoadCrossing> crossings, WorldGenerator world, List<RoadStairSpan>? stairs = null)
    {
        var steps = (stairs ?? new List<RoadStairSpan>()).Select(st => (from: path[st.FromIndex], to: path[st.ToIndex])).ToList();
        bool IsStep(Vector2 a, Vector2 b) => steps.Any(st => (a == st.from && b == st.to) || (a == st.to && b == st.from));
        if (StructureEnds.MeetEnds(path, crossings, world, float.PositiveInfinity, RoadRules.Plain, IsStep) != null) return null;
        if (stairs != null)
            for (int k = 0; k < stairs.Count; k++)
            {
                stairs[k].FromIndex = path.IndexOf(steps[k].from);
                stairs[k].ToIndex = path.IndexOf(steps[k].to);
            }
        return RoadNetworkGenerator.PlanRoadPathWithCrossings(path, crossings, 4f, RoadRules.Plain, null, null, stairs);
    }

    /// <summary>The first of <paramref name="crossings"/> with a structure's end no road of <paramref name="plans"/> (or the
    /// network laid) meets: no road point within 0.75 m of its foot within a step of its height. Null where a player walks
    /// onto every end from the road.</summary>
    public static RoadCrossing? Unmet(List<RoadSpatialGrid.PlannedPath> plans, List<RoadCrossing> crossings, WorldGenerator world)
    {
        foreach (RoadCrossing c in crossings)
        {
            var (near, far) = BridgeStructures.Ends(c, world, TestRecord.Current);
            if (!near.IsSet) continue;
            foreach (StructureEnds.End end in new[] { near, far })
                if (!StructureEnds.BuiltRoadNear(end.Meet, 0.75f, plans).Any(x => StairLayout.Walkable(x.h, end.MeetHeight))) return c;
        }
        return null;
    }
}
