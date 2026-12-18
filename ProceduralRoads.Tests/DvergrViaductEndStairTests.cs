using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// End stairs of the Dvergr viaducts: stairs onto or off a viaduct cost much more
/// than ordinary stairs, so level banks win; a viaduct is cheaper the taller its piers, up to the ceiling; at most
/// StructureEnds.MostEndRise of end stairs priced at either end, a flight meeting the rest; and an end's stairs
/// follow the staircases' foot rule, their foot on the road (as at the far bank at -6598, 4551), with no stairs where a
/// bank is at the deck's height. A reload's viaducts are DvergrViaductReloadTests.
/// </summary>
public sealed class DvergrViaductEndStairTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly int _mostEndSteps = StructureEnds.MostEndSteps;

    /// <summary>A Mistlands valley along z: flats at <see cref="Top"/> (the +x flat <see cref="FarDrop"/> lower, from
    /// its rim on), a floor <see cref="Depth"/> under <see cref="Top"/> within <see cref="FloorHalf"/> of x = 0, faces
    /// of 1.2 between. Depth and drop may change with z. Sea past |x|, |z| = 200, so there is no way round.</summary>
    internal sealed class StepValley : WorldGenerator
    {
        public float Top = 60f, FloorHalf = 8f, Face = 1.2f;
        public Func<float, float> Depth = _ => 14f;
        public Func<float, float> FarDrop = _ => 0f;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            float top = wx > 0f ? Top - FarDrop(wy) : Top;
            float floor = Top - Depth(wy);
            return Mathf.Max(floor, top - Mathf.Clamp(top - floor - (Mathf.Abs(wx) - FloorHalf) * Face, 0f, top - floor));
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public int Seed = 77;
        public override int GetSeed() => Seed;
    }

    public DvergrViaductEndStairTests()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        RoadRules.AmbientForTests = RoadRules.Ambient with { MostEndSteps = _mostEndSteps };
        RoadRules.AmbientForTests = RoadRules.Ambient with { MinViaductPier = DvergrViaduct.DefaultMinViaductPier };
        RoadNetworkGenerator.PieceCommitted = null;
        SetPathfinder(null);
        RoadNetworkGenerator.Reset();
        RoadNetworkPersistence.Reset();
        RoadSpatialGrid.Clear();
        _scope.Dispose();
    }

    private static void SetPathfinder(RoadPathfinder? pathfinder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, pathfinder);

    private static RoadPathfinder Finder(WorldGenerator world, RoadRules? rules = null) =>
        new(world, rules ?? RoadRules.Plain) { Stairs = true, Viaducts = true, TerrainVarianceThreshold = 1000f, Meander = 0f };

    /// <summary>The search's own price of the viaduct <paramref name="c"/> (RoadPathfinder.ViaductPrice, the one owner, at the
    /// mod's default prices; over a river or water, the search's bridge price).</summary>
    private static float Price(RoadCrossing c, WorldGenerator world) =>
        new RoadPathfinder(world, RoadRules.Plain).ViaductPrice(new DvergrViaduct.GradeDeck(c, world, TestRecord.Current));

    /// <summary>The valley crossed straight along x at <paramref name="z"/>, rim to rim.</summary>
    private static RoadCrossing? Across(StepValley world, float z, float half = 24f) =>
        DvergrViaduct.ValleyCrossing(new Vector2(-half, z), new Vector2(half, z), world, out _, TestRecord.Current);

    // ------------------------------------------------- rule 1: level to level

    [Fact]
    public void ALevelToLevelViaductIsPricedUnderOneWithEndStairs()
    {
        var level = new StepValley();
        var stepped = new StepValley { FarDrop = _ => 2f };
        _scope.WithWorld(level);
        RoadCrossing a = Across(level, 0f)!;
        var (an, af) = DvergrViaduct.Ends(a, level, TestRecord.Current);
        Assert.Equal((0, 0), (an.Steps, af.Steps));
        _scope.WithWorld(stepped);
        RoadCrossing b = Across(stepped, 0f)!;
        var (bn, bf) = DvergrViaduct.Ends(b, stepped, TestRecord.Current);
        Assert.Equal((0, 2), (bn.Steps, bf.Steps));
        // Same span, same piers: the difference is the end stairs, at ten times an ordinary stair's metre.
        Assert.Equal(a.Width, b.Width, 2);
        Assert.Equal(DvergrViaduct.TallestPier(a, level, TestRecord.Current), DvergrViaduct.TallestPier(b, stepped, TestRecord.Current), 2);
        Assert.Equal(Price(a, level) + 2f * RoadConstants.DefaultViaductEndStairCostPerMeter, Price(b, stepped), 1);
        Assert.True(RoadConstants.DefaultViaductEndStairCostPerMeter >= 10f * RoadConstants.DefaultStairCostPerMeterClimbed);
    }

    /// <summary>A staircase's price is fixed in code, with no setting: 1000 to start one, 10 a metre
    /// climbed, in the Mountains.</summary>
    [Fact]
    public void AStaircasesPriceIsFixedInCode()
    {
        Assert.Equal((1000f, 10f), (RoadConstants.DefaultStairCostFixed, RoadConstants.DefaultStairCostPerMeterClimbed));
        Assert.DoesNotContain(typeof(ProceduralRoadsPlugin).GetFields(), f => f.Name.StartsWith("StairCost"));
        Assert.DoesNotContain(typeof(RoadPathfinder).GetFields(), f => f.IsStatic && f.Name.StartsWith("ConfiguredStairCost"));
    }

    [Fact]
    public void TheSearchGoesToALevelCrossingOverOneWithEndStairs()
    {
        // North of z = 0 the far flat is 2 m lower: a viaduct there has 2 m of stairs at its far end. South of it the
        // banks are level. The road runs along z = 12.
        var world = new StepValley { FarDrop = z => z >= 0f ? 2f : 0f };
        _scope.WithWorld(world);
        RoadPathfinder finder = Finder(world);
        Assert.NotNull(finder.FindPath(new Vector2(-100f, 12f), new Vector2(100f, 12f)));
        var (from, to) = Assert.Single(finder.LastViaductJumps);
        RoadCrossing chosen = DvergrViaduct.ValleyCrossing(from, to, world, out string why, TestRecord.Current)!;
        Assert.True(chosen != null, why);
        var (near, far) = DvergrViaduct.Ends(chosen!, world, TestRecord.Current);
        Assert.True(near.Steps == 0 && far.Steps == 0, $"the viaduct at z {chosen!.Center.y:F0} has end stairs {near.Steps} and {far.Steps}");

        // Control: with end stairs free, the straight crossing is cheaper, and taken.
        RoadPathfinder free = Finder(world);
        free.ViaductEndStairCostPerMeter = 0f;
        Assert.NotNull(free.FindPath(new Vector2(-100f, 12f), new Vector2(100f, 12f)));
        var (f1, f2) = Assert.Single(free.LastViaductJumps);
        var (fn, ff) = DvergrViaduct.Ends(DvergrViaduct.ValleyCrossing(f1, f2, world, out _, TestRecord.Current)!, world, TestRecord.Current);
        Assert.True(fn.Steps + ff.Steps > 0, "without the end stairs' price the road should cross where it is, stairs and all");
    }

    // ------------------------------------------------- rule 2: taller is better

    [Fact]
    public void ATallerViaductIsPricedUnderAShorterOne()
    {
        // Priced all the way down to the 6 m least, under the viaduct floor too (that floor is DvergrViaductHeightTests').
        RoadRules.AmbientForTests = RoadRules.Ambient with { MinViaductPier = DvergrViaduct.MinClearance };
        float last = float.MaxValue, lastBase = 0f;
        foreach (float depth in new[] { 7f, 10f, 14f, 18f })
        {
            var world = new StepValley { Depth = _ => depth };
            _scope.WithWorld(world);
            RoadCrossing c = Across(world, 0f, 8f + depth / 1.2f + 2f)!;
            Assert.True(c != null, $"no viaduct over a {depth} m valley");
            float price = Price(c!, world), ownBase = RoadConstants.DefaultViaductCostFixed + RoadConstants.DefaultViaductCostPerMeter * c!.Width;
            // A deeper valley is wider here, so its viaduct is longer and its price before the height dearer; the
            // height brings it under the shallower one's.
            Assert.True(ownBase > lastBase);
            Assert.True(price < last, $"{depth} m: {price:F0}, not under {last:F0}");
            Assert.Equal(ownBase * DvergrViaduct.HeightFactor(DvergrViaduct.TallestPier(c, world, TestRecord.Current)), price, 1);
            last = price;
            lastBase = ownBase;
        }
    }

    [Fact]
    public void TheSearchCrossesWhereTheValleyIsDeep()
    {
        // 18 m deep south of z = 0, 12 m north of it; the road runs along z = 12.
        var world = new StepValley { Depth = z => z < 0f ? 18f : 12f };
        _scope.WithWorld(world);
        RoadPathfinder finder = Finder(world);
        Assert.NotNull(finder.FindPath(new Vector2(-100f, 12f), new Vector2(100f, 12f)));
        var (from, to) = Assert.Single(finder.LastViaductJumps);
        RoadCrossing chosen = DvergrViaduct.ValleyCrossing(from, to, world, out _, TestRecord.Current)!;
        Assert.True(DvergrViaduct.TallestPier(chosen, world, TestRecord.Current) > 15f, $"crossed {DvergrViaduct.Describe(chosen, world, TestRecord.Current)}");
        Assert.Empty(finder.LastStairSteps);
    }

    // ------------------------------------------------- rule 3: the end-stair cap

    /// <summary>End stairs past the one cap (RoadConstants.EndStepsMost, StructureEnds.MostEndRise) do not refuse the
    /// viaduct: a flight meets the rest (StructureEnds.PastTheEndStairs; pinned in
    /// DeckFlightTests), and the search prices such an end as its most.
    /// The setting is the cap of what the price counts.</summary>
    [Fact]
    public void MoreEndStairsThanTheMostAllowedArePricedAsTheMostAndLeftToAFlight()
    {
        Assert.Equal(4, RoadConstants.EndStepsMost);
        // The far flat 5 m under the near one: 5 m of stairs at the far end, one past the cap. Made by hand (a bridge's banks
        // may differ 2.5 m at most, so the valley search never offers this one), asked the kit's own question.
        RoadCrossing Hand(StepValley w)
        {
            _scope.WithWorld(w);
            return RoadCrossing.Between(new Vector2(-24f, 0f), new Vector2(24f, 0f), 46f, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
        }
        var five = new StepValley { FarDrop = _ => 5f };
        RoadCrossing c = Hand(five);
        Assert.Equal(5, DvergrViaduct.Ends(c, five, TestRecord.Current).far.Steps);
        Assert.True(DvergrViaduct.EndStairsPastMost(DvergrViaduct.Ends(c, five, TestRecord.Current).far.Rise));
        Assert.Null(DvergrViaduct.Refusal(c, five, TestRecord.Current));
        Assert.True(DvergrViaduct.Applies(c, five, TestRecord.Current));
        // Priced as its most: the same as the 4 m drop (same span, same piers).
        var four = new StepValley { FarDrop = _ => 4f };
        RoadCrossing c4 = Hand(four);
        Assert.Equal(DvergrViaduct.TallestPier(c4, four, TestRecord.Current), DvergrViaduct.TallestPier(c, five, TestRecord.Current), 2);
        Assert.Equal(Price(c4, four), Price(c, five), 1);

        // The setting is the cap of the price: 2 m of stairs is a viaduct at 3, 2 and 1 m, priced up to the cap.
        var level = new StepValley { Depth = _ => 18f };
        var two = new StepValley { FarDrop = _ => 2f, Depth = _ => 18f };
        foreach (int most in new[] { 3, 2, 1 })
        {
            RoadRules.AmbientForTests = RoadRules.Ambient with { MostEndSteps = most };
            _scope.WithWorld(level);
            RoadCrossing flat = Across(level, 0f)!;
            _scope.WithWorld(two);
            RoadCrossing? v = Across(two, 0f);
            Assert.True(v != null, $"at {most} m: refused");
            Assert.Equal(Price(flat, level) + Mathf.Min(2f, most) * RoadConstants.DefaultViaductEndStairCostPerMeter, Price(v!, two), 1);
        }
    }

    // ------------------------------------------------- rule 4: the foot on the road

    /// <summary>A road coming at the valley from the side, its far flat 1 m lower: the far end, low over the road, has its
    /// one step (StructureEnds.Low), and the near end, at grade, a step up for looks too, the two ends chosen as a pair
    /// (StructureEnds.Pair: both stepped, not one stepped and one flush).
    /// The road has to arrive at their foot along their line, with every step over it. On plain roads, and with the
    /// mod's own shaping (the pull, which skipped the foot, and the sway's resampling, which cut past it, until the
    /// foot was held: RoadSpatialGrid.HeldPoints).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheEndStairsFootLandsOnTheRoadsArrival(bool modShaping)
    {
        FootLandsOnTheRoad(modShaping ? RoadRules.Default : RoadRules.Plain);
    }

    private void FootLandsOnTheRoad(RoadRules rules)
    {
        var world = new StepValley { FarDrop = _ => 1f, Depth = _ => 18f };
        _scope.WithWorld(world);
        SetPathfinder(Finder(world, rules));
        var roads = new List<RoadSpatialGrid.PlannedPath>();
        RoadNetworkGenerator.PieceCommitted = (plan, _) => roads.Add(plan);
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector3(-110f, 0f, -50f), 0f, new Vector3(110f, 0f, 50f), 0f, 4f, rules, "side on"));
        RoadCrossing viaduct = Assert.Single(RoadNetworkGenerator.GetRoadCrossings(), c => c.ValleyJump);
        var (near, far) = DvergrViaduct.Ends(viaduct, world, rules);
        Assert.Equal((1, 1), (near.WaySteps, far.WaySteps));
        foreach (StructureEnds.End stairs in new[] { near, far })
            FootOnTheRoad(stairs, roads);
        Assert.Null(MetEnds.Unmet(roads, new List<RoadCrossing> { viaduct }, world));
    }

    /// <summary>The road meets <paramref name="stairs"/>' foot (TheEndStairsFootLandsOnTheRoadsArrival).</summary>
    private static void FootOnTheRoad(StructureEnds.End stairs, List<RoadSpatialGrid.PlannedPath> roads)
    {
        // (StructureEnds) the road ends at the stairs' foot at its height, having come in along the flight's line
        // over its last ApronLength, levelled to the foot; it does not run on under the flight. Within a metre of the line
        // (a quarter of the road's width): the mod's bend shaping rounds the turn just past the apron.
        Vector2 back = -stairs.Up;
        float ToRoad(Vector2 at) => roads.Min(r => Enumerable.Range(1, r.Points.Count - 1).Select(i => ToSegment(at, r.Points[i - 1], r.Points[i])).DefaultIfEmpty(float.MaxValue).Min());
        Assert.True(ToRoad(stairs.Meet) <= 0.75f, $"the road is {ToRoad(stairs.Meet):F1} m from the stairs' foot {stairs.Meet}");
        for (float s = 0f; s <= StructureEnds.ApronLength; s += 0.5f)
        {
            Vector2 at = stairs.Meet + back * s;
            Assert.True(ToRoad(at) <= 1f, $"{s:F1} m out from the foot the road is {ToRoad(at):F1} m off the flight's line");
        }
        var (plan, k) = roads.SelectMany(r => new[] { (r, 0), (r, r.Points.Count - 1) }).OrderBy(x => Vector2.Distance(x.r.Points[x.Item2], stairs.Meet)).First();
        Assert.True(StairLayout.Walkable(plan.Heights[k], stairs.MeetHeight), $"the road at the foot stands {plan.Heights[k]:F2}, the foot {stairs.MeetHeight:F2}");
        float landingLen = RoadPitches.StructureLanding(RoadRules.Default);
        for (int i = 0; i < plan.Points.Count; i++)
        {
            float dist = Vector2.Distance(plan.Points[i], stairs.Meet);
            if (dist <= landingLen)
            {
                float allowed = RoadPitches.JunctionLandingGrade * dist + 0.05f;
                Assert.True(Mathf.Abs(plan.Heights[i] - stairs.MeetHeight) <= allowed, $"landing at {plan.Points[i]} ({dist:F1} m out) stands {plan.Heights[i]:F2}, foot {stairs.MeetHeight:F2} (allowed +-{allowed:F2})");
            }
        }
        // No road under the flight past its bottom step (the road runs on under the bottom step, the joining piece,
        // StructureEnds.JoinOverlap, levelled at the foot's height, and stops there).
        Vector2 across = new(-stairs.Up.y, stairs.Up.x);
        float flight = stairs.Steps * StairLayout.PieceRun;
        Assert.True(roads.All(r => r.Points.All(p => Vector2.Dot(p - stairs.Meet, stairs.Up) <= StructureEnds.JoinOverlap + 0.3f
            || Vector2.Dot(p - stairs.Meet, stairs.Up) > flight + 0.5f || Mathf.Abs(Vector2.Dot(p - stairs.Meet, across)) > 3f)), "road under the flight");
        Assert.True(roads.All(r => r.Points.Select((p, i) => (p, h: r.Heights[i])).All(x => !stairs.UnderTheJoint(x.p, 1.5f) || Mathf.Abs(x.h - stairs.MeetHeight) <= 0.05f)), "road under the bottom step not at the foot's height");
    }

    private static float ToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = ab.sqrMagnitude < 1e-6f ? 0f : Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
        return Vector2.Distance(p, a + ab * t);
    }

    /// <summary>The road brought to an end (StructureEnds.MeetEnds): a path come at a viaduct's stair end from the side
    /// runs to the stairs' foot down the flight's line over its apron, its point beside the flight dropped; one coming in
    /// line keeps its points past the apron; the crossing's path indices are then at the two feet. One ending under the
    /// flight cannot be brought to it: the crossing is returned, its end not met.</summary>
    [Fact]
    public void APathFromTheSideIsBroughtToTheStairsFoot()
    {
        var world = new StepValley { FarDrop = _ => 1f };
        _scope.WithWorld(world);
        RoadCrossing Fresh() { RoadCrossing c = Across(world, 0f)!; c.FromIndex = 1; c.ToIndex = 2; return c; }
        var probe = Fresh();
        var (natural, far) = DvergrViaduct.Ends(probe, world, TestRecord.Current);
        Assert.Equal(1, far.Steps);
        Assert.Equal(0, natural.Steps);
        // The near end, at grade, is met by a step up for looks, as the far end's (StructureEnds.Pair).
        var near = new StructureEnds.End(natural.Edge, natural.Up, natural.Height, 1);
        Assert.Equal(StructureEnds.ApronLength + 1f * StairLayout.PieceRun, Vector2.Distance(far.Apron, far.Edge), 3);
        Vector2 dir = probe.Direction;
        Vector2 Mid(StructureEnds.End e) => e.Meet - e.RoadUp * (StructureEnds.ApronLength * 0.5f);
        void Brought(List<Vector2> path, Vector2[] past, string what)
        {
            RoadCrossing c = Fresh();
            Assert.Null(StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, float.PositiveInfinity, RoadRules.Plain, null));
            var (n, f) = BridgeStructures.Ends(c, world, TestRecord.Current);
            // A flight's foot is laid on its snapped heading (StructureEnds.ShortFlight): equal to a float's noise.
            Assert.True(Vector2.Distance(near.Meet, n.Meet) < 1e-4f && Vector2.Distance(far.Meet, f.Meet) < 1e-4f, $"{what}: met at {n.Meet} {f.Meet}");
            Assert.Equal(n.Meet, path[c.FromIndex]);
            Assert.Equal(f.Meet, path[c.ToIndex]);
            Assert.True(new[] { f.Meet, Mid(f), f.Apron }.Concat(past).SequenceEqual(path.Skip(c.ToIndex), Near.Instance), $"{what}: the far end's road {string.Join(" ", path.Skip(c.ToIndex))}");
            Assert.Equal(new[] { n.Apron, Mid(n), n.Meet }, path.Skip(c.FromIndex - 2).Take(3));
        }
        // From the side: square to the deck, 10 m off the far bank. The point beside the flight goes; the road turns onto
        // the line half an apron past the apron's end.
        float turn = StructureEnds.ApronLength * 1.5f;
        Brought(new List<Vector2> { new(-60f, 0f), probe.FromBank, probe.ToBank, probe.ToBank + new Vector2(0f, 10f), new(80f, 30f) },
            new[] { far.Meet + dir * turn, new Vector2(80f, 30f) }, "from the side");
        // In line: nothing turned, the road's points past the apron kept.
        Brought(new List<Vector2> { new(-60f, 0f), probe.FromBank, probe.ToBank, probe.ToBank + dir * 24f, new(80f, 30f) },
            new[] { probe.ToBank + dir * 24f, new Vector2(80f, 30f) }, "in line");

        // Ending under the flight: the foot is past the road's end.
        RoadCrossing under = Fresh();
        var shortEnd = new List<Vector2> { new(-60f, 0f), probe.FromBank, probe.ToBank, probe.ToBank + dir };
        Assert.Same(under, StructureEnds.MeetEnds(shortEnd, new List<RoadCrossing> { under }, world, float.PositiveInfinity, RoadRules.Plain, null));
    }

    // ------------------------------------------------- a structure's two ends as a pair

    /// <summary>The road across <paramref name="world"/> along z = 0 to its viaduct, its two ends met by the one owner
    /// (StructureEnds.MeetEnds) within the earthwork cap: the crossing, its ends set.</summary>
    private static RoadCrossing MetAlongTheLine(StepValley world)
    {
        RoadCrossing c = Across(world, 0f)!;
        c.FromIndex = 1; c.ToIndex = 2;
        var path = new List<Vector2> { new(-90f, 0f), c.FromBank, c.ToBank, new(90f, 0f) };
        Assert.Null(StructureEnds.MeetEnds(path, new List<RoadCrossing> { c }, world, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null));
        return c;
    }

    /// <summary>A viaduct at grade whose far flat lies 1.2 m under the near one: its deck stands 1.2 m over the far road, a
    /// low end (StructureEnds.Low) met by its one step up, its foot on the road. The near end the bank takes at grade, no
    /// stairs; a structure looks best a bit symmetrical, so its two ends are chosen as a pair (StructureEnds.Pair) and the
    /// near end is met by a step up for looks too, the road cut a rise down to its foot (StructureEnds.Ways), not flush.</summary>
    [Fact]
    public void ALowStructureWhoseBanksBothTakeStepsIsSteppedAtBoth()
    {
        var world = new StepValley { FarDrop = _ => 1.2f };
        _scope.WithWorld(world);
        var (near, far) = DvergrViaduct.Ends(Across(world, 0f)!, world, TestRecord.Current);
        Assert.Equal((0, 1), (near.Steps, far.Steps));
        RoadCrossing c = MetAlongTheLine(world);
        StructureEnds.End n = c.FromEnd!.Value, f = c.ToEnd!.Value;
        Assert.Equal((1, 1), (n.WaySteps, f.WaySteps));
        Assert.Equal(world.Top - 1.2f, f.MeetHeight, 0.5f);
        Assert.Equal(near.Height - StairLayout.PieceRise, n.MeetHeight, 3);
        Assert.False(c.FromPad || c.ToPad);
    }

    /// <summary>The viaduct of <see cref="ALowStructureWhoseBanksBothTakeStepsIsSteppedAtBoth"/> with its far flat a
    /// metre lower and a location on the near bank's apron, where a step up for looks would cut the road down into it: the
    /// near end cannot take a step, so the far end is met flush too, the road filled a metre up to the deck, rather than
    /// one end stepped and the other flush (StructureEnds.OneSidedPrice).</summary>
    [Fact]
    public void ALowStructureWhoseOtherEndCannotTakeStepsIsFlushAtBoth()
    {
        var world = new StepValley { FarDrop = _ => 1f };
        _scope.WithWorld(world);
        var (near, far) = DvergrViaduct.Ends(Across(world, 0f)!, world, TestRecord.Current);
        Assert.Equal((0, 1), (near.Steps, far.Steps));
        try
        {
            RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(near.Edge - near.Up * 5f, 4f) });
            RoadCrossing c = MetAlongTheLine(world);
            Assert.Equal((0, 0), (c.FromEnd!.Value.Steps, c.ToEnd!.Value.Steps));
            Assert.Equal(far.Height, c.ToEnd!.Value.MeetHeight, 3);
        }
        finally { RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>()); }
    }

    [Fact]
    public void AtDeckHeightBanksThereAreNoStairsAndTheRoadRunsOntoTheDeck()
    {
        var world = new StepValley { Depth = _ => 18f };
        _scope.WithWorld(world);
        SetPathfinder(Finder(world));
        var roads = new List<RoadSpatialGrid.PlannedPath>();
        RoadNetworkGenerator.PieceCommitted = (plan, _) => roads.Add(plan);
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector3(-110f, 0f, -50f), 0f, new Vector3(110f, 0f, 50f), 0f, 4f, TestRecord.Current, "level"));
        RoadCrossing viaduct = Assert.Single(RoadNetworkGenerator.GetRoadCrossings(), c => c.ValleyJump);
        var (near, far) = DvergrViaduct.Ends(viaduct, world, TestRecord.Current);
        Assert.Equal((0, 0), (near.Steps, far.Steps));
        List<StructurePiece> pieces = BridgeStructures.Solve(viaduct, world, world.GetSeed(), TestRecord.Current);
        Assert.DoesNotContain(pieces, p => p.Kind == StructurePieceKind.Stair);
        // The road comes to each bank at the deck's height, so it runs onto the deck.
        float deck = DvergrViaduct.DeckHeight(viaduct, world, TestRecord.Current);
        foreach (Vector2 bank in new[] { viaduct.FromBank, viaduct.ToBank })
        {
            var (plan, i) = roads.SelectMany(r => r.Points.Select((p, k) => (r, k))).OrderBy(x => Vector2.Distance(x.r.Points[x.k], bank)).First();
            Assert.True(Vector2.Distance(plan.Points[i], bank) <= 2f, $"the road does not come to the bank at {bank}");
            Assert.True(Mathf.Abs(plan.Heights[i] - deck) <= StairLayout.PieceRise * 0.5f, $"road at {plan.Heights[i]:F2} against the deck at {deck:F2}");
        }
    }

    /// <summary>Points equal to a float's noise: a flight's foot is laid on its snapped heading (StructureEnds.ShortFlight).</summary>
    private sealed class Near : IEqualityComparer<Vector2>
    {
        public static readonly Near Instance = new();
        public bool Equals(Vector2 a, Vector2 b) => Vector2.Distance(a, b) < 1e-4f;
        public int GetHashCode(Vector2 v) => 0;
    }
}
