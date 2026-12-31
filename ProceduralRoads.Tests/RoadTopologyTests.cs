using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The road topology other mods read (RoadTravelApi): roads join where one ends on another at its height, bridges and
/// staircases join their two ends, a location's road end is the road within its reach, and a client's decoded copy answers
/// exactly as the server's does.
/// </summary>
public class RoadTopologyTests
{
    private const float Reach = 4f;
    private static readonly (Vector2, Vector2)[] NoLinks = Array.Empty<(Vector2, Vector2)>();
    private static readonly RoadTopology.SourceLocation[] NoLocations = Array.Empty<RoadTopology.SourceLocation>();

    /// <summary>Points a metre apart from <paramref name="from"/> to <paramref name="to"/>, as the planner stores them
    /// (width / 4 with the default 4 m road), at <paramref name="height"/>.</summary>
    private static List<RoadTopology.SourcePoint> Road(Vector2 from, Vector2 to, float height = 40f, float width = 4f, bool walked = true)
    {
        List<RoadTopology.SourcePoint> points = new();
        int steps = Mathf.CeilToInt(Vector2.Distance(from, to));
        for (int i = 0; i <= steps; i++)
            points.Add(new RoadTopology.SourcePoint(Vector2.Lerp(from, to, i / (float)steps), height, width, walked));
        return points;
    }

    private static RoadTopology Build(IEnumerable<RoadTopology.SourcePoint> points, IEnumerable<(Vector2, Vector2)>? links = null,
        IEnumerable<RoadTopology.SourceLocation>? locations = null) =>
        RoadTopology.Build(7, Reach, points, (links ?? NoLinks).Select(l => (RoadTopology.SourceLink)l), locations ?? NoLocations);

    private static string RouteAt(RoadTopology t, float x, float z)
    {
        Assert.True(t.TryFindRoad(new Vector3(x, 0f, z), 10f, out string route, out _, out _, out _));
        return route;
    }

    [Fact]
    public void OneRoadIsOneNetwork()
    {
        RoadTopology t = Build(Road(new Vector2(0, 0), new Vector2(200, 0)));
        Assert.Equal(1, t.Components);
        Assert.True(t.Connected(RouteAt(t, 5, 2), RouteAt(t, 195, -2)));
    }

    [Fact]
    public void TwoRoadsApartAreTwoNetworks()
    {
        RoadTopology t = Build(Road(new Vector2(0, 0), new Vector2(100, 0)).Concat(Road(new Vector2(0, 50), new Vector2(100, 50))));
        Assert.Equal(2, t.Components);
        Assert.False(t.Connected(RouteAt(t, 50, 0), RouteAt(t, 50, 50)));
    }

    [Fact]
    public void ARoadEndingOnAnotherJoinsIt()
    {
        // A branch whose last point stops beside the trunk's centreline, not on one of its points (a T junction).
        RoadTopology t = Build(Road(new Vector2(0, 0), new Vector2(100, 0))
            .Concat(Road(new Vector2(50.4f, 60), new Vector2(50.4f, 2.5f))));
        Assert.Equal(1, t.Components);
        Assert.True(t.Connected(RouteAt(t, 50.4f, 55), RouteAt(t, 95, 0)));
    }

    [Fact]
    public void ARoadPassingOverAnotherOutOfReachInHeightStaysApart()
    {
        // Past RoadBeside.Height (1.5 m) apart in height where they cross: an overpass, not a junction.
        RoadTopology t = Build(Road(new Vector2(0, 0), new Vector2(100, 0), 40f)
            .Concat(Road(new Vector2(50, -50), new Vector2(50, 50), 46f)));
        Assert.Equal(2, t.Components);
    }

    [Fact]
    public void ABridgeOrStaircaseJoinsItsTwoEnds()
    {
        List<RoadTopology.SourcePoint> banks = Road(new Vector2(0, 0), new Vector2(40, 0))
            .Concat(Road(new Vector2(80, 0), new Vector2(120, 0), 52f)).ToList();
        Assert.Equal(2, Build(banks).Components);
        RoadTopology linked = Build(banks, new[] { (new Vector2(41, 0), new Vector2(79, 0)) });
        Assert.Equal(1, linked.Components);
        Assert.Equal(1, linked.LinksJoined);
        // An end with no road in reach joins nothing.
        RoadTopology dangling = Build(banks, new[] { (new Vector2(41, 0), new Vector2(60, 30)) });
        Assert.Equal(2, dangling.Components);
        Assert.Equal(0, dangling.LinksJoined);
        Assert.Equal(1, dangling.LinksGiven);
    }

    [Fact]
    public void StructuresMeetingEndToEndJoinWithNoRoadBetween()
    {
        // A staircase climbs from one road straight onto a bridge, which lands on the other road: no road where they meet.
        List<RoadTopology.SourcePoint> roads = Road(new Vector2(0, 0), new Vector2(40, 0))
            .Concat(Road(new Vector2(100, 0), new Vector2(140, 0), 60f)).ToList();
        (Vector2, Vector2)[] chain = { (new Vector2(41, 0), new Vector2(60, 0)), (new Vector2(61, 0), new Vector2(99, 0)) };
        RoadTopology t = Build(roads, chain);
        Assert.Equal(1, t.Components);
        Assert.Equal(2, t.LinksJoined);
        Assert.Empty(t.UnjoinedLinks);
        // A staircase up to a location's landing ends with no road and no structure at its top: reported, joining nothing.
        RoadTopology approach = Build(roads, new[] { (new Vector2(41, 0), new Vector2(41, 30)) });
        Assert.Equal(2, approach.Components);
        Assert.False(Assert.Single(approach.UnjoinedLinks).bFound);
    }

    [Fact]
    public void RoadsArrivingAtOneLocationFromTwoSidesJoinThere()
    {
        // Two roads stop at a fort's ring, 26 m apart across it: a player walks through the fort from one to the other.
        List<RoadTopology.SourcePoint> roads = Road(new Vector2(0, 0), new Vector2(87, 0))
            .Concat(Road(new Vector2(113, 0), new Vector2(200, 0))).ToList();
        Assert.Equal(2, Build(roads).Components);
        RoadTopology joined = Build(roads, locations: new[] { new RoadTopology.SourceLocation(new Vector2(100, 0), 20f, offered: false) });
        Assert.Equal(1, joined.Components);
        // Not offered: no way in for other mods to ask for.
        Assert.Equal(0, joined.AccessCount);
        Assert.False(joined.TryGetLocationAccess(new Vector3(100, 0, 0), out _, out _, out _, out _));
    }

    [Fact]
    public void ANearMissBetweenNetworksIsReported()
    {
        RoadTopology t = Build(Road(new Vector2(0, 0), new Vector2(40, 0)).Concat(Road(new Vector2(52, 0), new Vector2(90, 0))));
        (int component, int other, float distance, Vector2 at, float rise) miss = t.NearestOtherComponents(40f)[0];
        Assert.Equal(12f, miss.distance, 1);
        Assert.NotEqual(miss.component, miss.other);
    }

    [Fact]
    public void AWadedFordConnectsButIsNeverOffered()
    {
        List<RoadTopology.SourcePoint> points = Road(new Vector2(0, 0), new Vector2(40, 0))
            .Concat(Road(new Vector2(41, 0), new Vector2(59, 0), walked: false))
            .Concat(Road(new Vector2(60, 0), new Vector2(100, 0))).ToList();
        RoadTopology t = Build(points);
        Assert.Equal(1, t.Components);
        Assert.False(t.TryFindRoad(new Vector3(50, 0, 3), 5f, out _, out _, out _, out _));
        Assert.True(t.TryFindRoad(new Vector3(50, 0, 3), 12f, out _, out Vector3 point, out _, out _));
        // The road at the ford's bank, not on the ford: the projection stops where the walked road stops.
        Assert.Equal(40f, point.x, 1);
    }

    [Fact]
    public void TheNearestRoadIsProjectedOntoItsCentrelineWithItsHeadingAndWidth()
    {
        RoadTopology t = Build(Road(new Vector2(0, 0), new Vector2(100, 100), 40f, 5f));
        Assert.True(t.TryFindRoad(new Vector3(50, 0, 56), 10f, out _, out Vector3 point, out Vector3 direction, out float width));
        // Across from (50, 56) on the line x = z: (53, 53).
        Assert.Equal(53f, point.x, 1);
        Assert.Equal(53f, point.z, 1);
        Assert.Equal(40f, point.y, 2);
        Assert.Equal(5f, width, 2);
        // Along x = z, either way round.
        Assert.True(Mathf.Abs(Mathf.Abs(direction.x + direction.z) / Mathf.Sqrt(2f) - 1f) < 1e-3f);
        Assert.False(t.TryFindRoad(new Vector3(50, 0, 80), 10f, out _, out _, out _, out _));
    }

    [Fact]
    public void ALocationsRoadEndIsTheNearestRoadWithinItsReachKeyedByItsZone()
    {
        RoadTopology t = Build(Road(new Vector2(0, 0), new Vector2(200, 0)), locations: new[]
        {
            new RoadTopology.SourceLocation(new Vector2(100, 20), 30f),
            new RoadTopology.SourceLocation(new Vector2(100, 400), 30f),
        });
        Assert.Equal(1, t.AccessCount);
        Assert.True(t.TryGetLocationAccess(new Vector3(100, 0, 20), out string route, out Vector3 point, out _, out _));
        Assert.Equal(100f, point.x, 1);
        Assert.Equal(0f, point.z, 1);
        Assert.True(t.Connected(route, RouteAt(t, 10, 0)));
        Assert.False(t.TryGetLocationAccess(new Vector3(100, 0, 400), out _, out _, out _, out _));
    }

    [Fact]
    public void TheSameInputInAnyOrderGivesTheSameBytes()
    {
        List<RoadTopology.SourcePoint> points = Road(new Vector2(0, 0), new Vector2(100, 0))
            .Concat(Road(new Vector2(0, 50), new Vector2(100, 50))).ToList();
        // The grid stores a point in every cell its width reaches: duplicates are dropped.
        List<RoadTopology.SourcePoint> shuffled = points.Concat(points.Take(20)).OrderBy(p => (p.Position.x * 7919f + p.Position.y) % 13f).ToList();
        RoadTopology a = Build(points), b = Build(shuffled);
        Assert.Equal(a.Hash, b.Hash);
        Assert.Equal(a.PointCount, b.PointCount);
        Assert.Equal(RouteAt(a, 50, 50), RouteAt(b, 50, 50));
    }

    [Fact]
    public void AClientCopyAnswersAsTheServerDoes()
    {
        RoadTopology server = Build(Road(new Vector2(0, 0), new Vector2(100, 37)).Concat(Road(new Vector2(0, 80), new Vector2(60, 80))),
            locations: new[] { new RoadTopology.SourceLocation(new Vector2(30, 90), 20f) });
        RoadTopology? client = RoadTopology.Deserialize(server.Bytes);
        Assert.NotNull(client);
        Assert.Equal(server.Hash, client!.Hash);
        Assert.Equal(server.NetworkVersion, client.NetworkVersion);
        Assert.Equal(server.Components, client.Components);
        Assert.Equal(server.AccessCount, client.AccessCount);
        foreach (Vector3 at in new[] { new Vector3(20, 0, 9), new Vector3(55, 0, 78), new Vector3(99, 0, 30) })
        {
            Assert.True(server.TryFindRoad(at, 10f, out string sr, out Vector3 sp, out Vector3 sd, out float sw));
            Assert.True(client.TryFindRoad(at, 10f, out string cr, out Vector3 cp, out Vector3 cd, out float cw));
            Assert.Equal(sr, cr); Assert.Equal(sp, cp); Assert.Equal(sd, cd); Assert.Equal(sw, cw);
        }
        Assert.True(server.TryGetLocationAccess(new Vector3(30, 0, 90), out string a, out _, out _, out _));
        Assert.True(client.TryGetLocationAccess(new Vector3(30, 0, 90), out string b, out _, out _, out _));
        Assert.Equal(a, b);
    }

    [Fact]
    public void ARouteFromAnotherCopyNeverConnects()
    {
        RoadTopology first = Build(Road(new Vector2(0, 0), new Vector2(100, 0)));
        RoadTopology second = Build(Road(new Vector2(0, 0), new Vector2(120, 0)));
        Assert.NotEqual(first.Hash, second.Hash);
        string route = RouteAt(first, 50, 0);
        Assert.True(first.Connected(route, route));
        Assert.False(second.Connected(route, RouteAt(second, 50, 0)));
        Assert.False(first.Connected(route, "garbage"));
        Assert.False(first.Connected(route, first.Hash.ToString("x16") + ":99"));
    }

    [Fact]
    public void DamagedBytesAreRefused()
    {
        byte[] bytes = Build(Road(new Vector2(0, 0), new Vector2(100, 0))).Bytes;
        Assert.Null(RoadTopology.Deserialize(Array.Empty<byte>()));
        Assert.Null(RoadTopology.Deserialize(bytes.Take(bytes.Length / 2).ToArray()));
        Assert.Null(RoadTopology.Deserialize(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
    }

    [Fact]
    public void AnEmptyNetworkHasNoRoad()
    {
        RoadTopology t = Build(Array.Empty<RoadTopology.SourcePoint>());
        Assert.Equal(0, t.PointCount);
        Assert.Equal(0, t.Components);
        Assert.False(t.TryFindRoad(Vector3.zero, 100f, out _, out _, out _, out _));
        Assert.NotNull(RoadTopology.Deserialize(t.Bytes));
    }

    // Roads are joined by a way up or down, so a location needs no
    // second road. A road that stops 12.7 m over a location's landing is no way through the location, so it must not count
    // as joined there: then the island's stitch searches the road-to-road link. Fixtures/yard-offlevel.csv holds
    // the roads as built: A (road 109, kept at GuardTower1_new's ring 12.7 m over its landing), B (road 127, the stretch
    // nearest A), L (road 112 where it lands on the tower at its level) and J (the link built by hand with road_mark).
    internal static readonly Vector2 Tower = new(-4536.45f, -5255.09f);
    internal const float TowerLanding = 64.60f;
    /// <summary>The tower's yard as the stitch had it: road A's nearest point, 28.6 m out, stood inside it.</summary>
    internal const float TowerReach = 32f;

    internal static Dictionary<string, List<RoadTopology.SourcePoint>> Island51Roads()
    {
        Dictionary<string, List<RoadTopology.SourcePoint>> roads = new();
        foreach (string line in System.IO.File.ReadLines(System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "yard-offlevel.csv")))
        {
            if (line.StartsWith("#", StringComparison.Ordinal)) continue;
            string[] f = line.Split(',');
            float F(int i) => float.Parse(f[i], System.Globalization.CultureInfo.InvariantCulture);
            if (!roads.TryGetValue(f[0], out List<RoadTopology.SourcePoint>? list)) roads[f[0]] = list = new();
            list.Add(new RoadTopology.SourcePoint(new Vector2(F(1), F(2)), F(3), RoadConstants.RoadWidth, walked: true));
        }
        return roads;
    }

    private static int ComponentOfRoad(RoadTopology.ComponentMap map, List<RoadTopology.SourcePoint> road)
    {
        int c = map.ComponentOf(road[road.Count / 2].Position, 1f);
        Assert.True(c >= 0);
        return c;
    }

    internal static RoadTopology.SourceLocation TowerYard() =>
        new(Tower, TowerReach, offered: false, level: _ => TowerLanding);

    [Fact]
    public void ARoadStoppingOverALocationIsNotJoinedThroughIt()
    {
        Dictionary<string, List<RoadTopology.SourcePoint>> roads = Island51Roads();
        RoadTopology.ComponentMap map = RoadTopology.BuildComponents(RoadRide.Reach, roads["A"].Concat(roads["B"]).Concat(roads["L"]),
            Array.Empty<RoadTopology.SourceLink>(), new[] { TowerYard() });
        int a = ComponentOfRoad(map, roads["A"]), landed = ComponentOfRoad(map, roads["L"]), b = ComponentOfRoad(map, roads["B"]);
        // Road A stands 12.7 m over the landing at the ring: no way through the tower to road 112 (which, with road B, was one
        // network in the run), so A is a network of its own and the island's stitch is asked for A against B, 29 m apart.
        Assert.NotEqual(a, landed);
        Assert.NotEqual(a, b);
        Assert.Equal(3, map.Components);
        float gap = roads["A"].Min(p => roads["B"].Min(q => Vector2.Distance(p.Position, q.Position)));
        Assert.True(gap < 40f && gap < RoadNetworkGenerator.StitchMaxGap, $"gap {gap:F1} m");
    }

    [Fact]
    public void NetworkAtALocationsLevelStillJoinsThroughIt()
    {
        Dictionary<string, List<RoadTopology.SourcePoint>> roads = Island51Roads();
        // Road A laid 12.7 m lower, so it stops at the landing's level at the ring: it joins road 112 through the tower.
        List<RoadTopology.SourcePoint> level = roads["A"].Select(p =>
            new RoadTopology.SourcePoint(p.Position, p.Height - 12.7f, p.Width, p.Walked)).ToList();
        RoadTopology.ComponentMap atLevel = RoadTopology.BuildComponents(RoadRide.Reach, level.Concat(roads["L"]),
            Array.Empty<RoadTopology.SourceLink>(), new[] { TowerYard() });
        Assert.Equal(1, atLevel.Components);

        // The way down: road A stops outside the yard and a staircase takes it down onto the landing, its top on the landing
        // with no road laid on past it. The staircase's top joins road 112 through the tower.
        List<RoadTopology.SourcePoint> shortA = roads["A"].Where(p => (p.Position - Tower).magnitude > TowerReach).ToList();
        RoadTopology.SourcePoint foot = shortA.OrderBy(p => (p.Position - Tower).sqrMagnitude).First();
        Vector2 top = Tower + new Vector2(0f, 14f);
        var stairs = new[] { new RoadTopology.SourceLink(foot.Position, top, foot.Height, TowerLanding) };
        Assert.Equal(1, RoadTopology.BuildComponents(RoadRide.Reach, shortA.Concat(roads["L"]), stairs, new[] { TowerYard() }).Components);
        // A top standing off the landing's level does not.
        var offLevel = new[] { new RoadTopology.SourceLink(foot.Position, top, foot.Height, TowerLanding + 12.7f) };
        Assert.Equal(2, RoadTopology.BuildComponents(RoadRide.Reach, shortA.Concat(roads["L"]), offLevel, new[] { TowerYard() }).Components);
    }

    // ---- Toggleable links (bridge jobs): the overlay is a full build with the active ones as permanent links ----

    /// <summary>Seven toggleable links over four kinds of join, and two permanent links: T1 meets road at one end and, at the other,
    /// only the permanent link P1's end (P1's other end on road); T2 and T3 meet end to end with no road between; T4 and T5 stand in a
    /// yard at its level whose permanent link P2 reaches road; T6 and T7 stand in a yard with nothing else in it.</summary>
    private static (List<RoadTopology.SourcePoint> points, RoadTopology.SourceLink[] permanent, RoadTopology.ToggleableLink[] toggles,
        RoadTopology.SourceLocation[] yards) Toggled()
    {
        List<RoadTopology.SourcePoint> points = Road(new Vector2(0, 0), new Vector2(40, 0)).Concat(Road(new Vector2(100, 0), new Vector2(140, 0)))
            .Concat(Road(new Vector2(0, 60), new Vector2(40, 60))).Concat(Road(new Vector2(100, 60), new Vector2(140, 60)))
            .Concat(Road(new Vector2(0, 120), new Vector2(37, 120))).Concat(Road(new Vector2(83, 120), new Vector2(120, 120)))
            .Concat(Road(new Vector2(60, 153), new Vector2(60, 180)))
            .Concat(Road(new Vector2(0, 240), new Vector2(37, 240))).Concat(Road(new Vector2(83, 240), new Vector2(120, 240))).ToList();
        var permanent = new[]
        {
            new RoadTopology.SourceLink(new Vector2(62, 0), new Vector2(97, 0)),
            new RoadTopology.SourceLink(new Vector2(60, 127), new Vector2(60, 150), 40f, float.NaN),
        };
        RoadTopology.ToggleableLink Off(string key, RoadTopology.SourceLink link) => new(key, link, active: false);
        var toggles = new[]
        {
            Off("T1", new RoadTopology.SourceLink(new Vector2(43, 0), new Vector2(60, 0))),
            Off("T2", new RoadTopology.SourceLink(new Vector2(43, 60), new Vector2(60, 60))),
            Off("T3", new RoadTopology.SourceLink(new Vector2(62, 60), new Vector2(97, 60))),
            Off("T4", new RoadTopology.SourceLink(new Vector2(40, 120), new Vector2(55, 120), float.NaN, 40f)),
            Off("T5", new RoadTopology.SourceLink(new Vector2(65, 120), new Vector2(80, 120), 40f, float.NaN)),
            Off("T6", new RoadTopology.SourceLink(new Vector2(40, 240), new Vector2(55, 240), float.NaN, 40f)),
            Off("T7", new RoadTopology.SourceLink(new Vector2(65, 240), new Vector2(80, 240), 40f, float.NaN)),
        };
        var yards = new[]
        {
            new RoadTopology.SourceLocation(new Vector2(60, 120), 8f, offered: false, level: _ => 40f),
            new RoadTopology.SourceLocation(new Vector2(60, 240), 8f, offered: false, level: _ => 40f),
        };
        return (points, permanent, toggles, yards);
    }

    [Fact]
    public void EveryStateOfTheToggleableLinksGivesAFullBuildWithTheActiveOnesAsPermanentLinks()
    {
        var (points, permanent, toggles, yards) = Toggled();
        RoadTopology overlay = RoadTopology.Build(7, Reach, points, permanent, yards, toggles);
        RoadTopology client = RoadTopology.Deserialize(overlay.Bytes)!.WithOverlay(overlay.OverlayBytes!)!;
        Assert.Equal(overlay.Hash, client.Hash);
        Assert.True(client.HasOverlay);
        for (int mask = 0; mask < 1 << toggles.Length; mask++)
        {
            var states = new Dictionary<string, bool>(StringComparer.Ordinal);
            var active = new List<RoadTopology.SourceLink>(permanent);
            var built = new RoadTopology.ToggleableLink[toggles.Length];
            for (int t = 0; t < toggles.Length; t++)
            {
                bool on = (mask & (1 << t)) != 0;
                states[toggles[t].Key] = on;
                if (on) active.Add(toggles[t].Link);
                built[t] = new RoadTopology.ToggleableLink(toggles[t].Key, toggles[t].Link, on);
            }
            RoadTopology full = RoadTopology.Build(7, Reach, points, active, yards);
            foreach (RoadTopology t in new[] { overlay.WithLinkStates(states), RoadTopology.Build(7, Reach, points, permanent, yards, built) })
            {
                Assert.Equal(full.Hash, t.Hash);
                Assert.Equal(full.Components, t.Components);
                Assert.Equal(full.LinksGiven, t.LinksGiven);
                Assert.Equal(full.LinksJoined, t.LinksJoined);
                Assert.Equal(full.UnjoinedLinks, t.UnjoinedLinks);
                Assert.Equal(full.Bytes, t.Bytes);
            }
            Assert.Equal(full.Hash, client.WithLinkStates(states).Hash);
        }
        RoadTopology none = overlay, all = overlay.WithLinkStates(toggles.ToDictionary(t => t.Key, _ => true));
        Assert.Equal(9, none.Components);
        Assert.Equal(4, all.Components);
        // P1's end touches only T1's: joined while T1 is active, as a full build counts it.
        Assert.Equal(0, none.LinksJoined);
        Assert.Equal(4, all.LinksJoined);
        RoadTopology t1 = overlay.WithLinkStates(new Dictionary<string, bool> { ["T1"] = true });
        Assert.Equal(2, t1.LinksJoined);
        Assert.Equal(3, t1.LinksGiven);
    }

    [Fact]
    public void AClientCopyCarriesTheLinkStatesButNoLinkGeometry()
    {
        var (points, permanent, toggles, yards) = Toggled();
        RoadTopology server = RoadTopology.Build(7, Reach, points, permanent, yards, toggles);
        RoadTopology client = RoadTopology.Deserialize(server.Bytes)!.WithOverlay(server.OverlayBytes!)!;
        Assert.Equal(server.LinkStates, client.LinkStates);
        Assert.Equal(0, client.LinksGiven);
        Assert.Empty(client.UnjoinedLinks);
        // An overlay of another copy is refused.
        RoadTopology other = RoadTopology.Build(8, Reach, points, permanent, yards, toggles);
        Assert.Null(RoadTopology.Deserialize(server.Bytes)!.WithOverlay(other.OverlayBytes!));
        // A copy with no toggleable link has no overlay to send.
        Assert.Null(RoadTopology.Build(7, Reach, points, permanent, yards).OverlayBytes);
    }
}

/// <summary>
/// The road topology's toggleable links as the service keeps and sends them: a bridge job's link turning on or off updates the
/// copy's link states off the main thread (never a full build), peers that follow link deltas are sent a few bytes, older peers
/// and peers at another copy the whole copy, a peer already at the copy nothing, and a client following the messages ends on the
/// server's copy.
/// </summary>
[Collection("RoadStatics")]
public sealed class RoadTopologyLinkTests : IDisposable
{
    private static readonly BridgeJobConfig Jobs = BridgeJobConfig.Default with
    { Enabled = true, MinSpanMeters = 8f, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4, MinSpacingMeters = 10f };

    public RoadTopologyLinkTests()
    {
        BridgeJobRegistry.Reset();
        RoadTopologyService.ResetForTests();
    }

    public void Dispose()
    {
        BridgeJobRegistry.Reset();
        RoadTopologyService.ResetForTests();
    }

    private static RoadCrossing RiverBridge(float cx, float cz, float span = 20f)
    {
        RoadCrossing c = RoadCrossing.Between(new Vector2(cx - span * 0.5f, cz), new Vector2(cx + span * 0.5f, cz), riverbedHeight: RoadWater.Surface - 3f,
            fairwayCenter: new Vector2(cx, cz), fairwayWidth: 12f, kind: CrossingKind.Bridge, style: FordStyle.None);
        c.Island = 1;
        c.Kit = BridgeStructures.Kit.WoodRail;
        return c;
    }

    private static List<RoadTopology.SourcePoint> RoadLine(float from, float to)
    {
        var pts = new List<RoadTopology.SourcePoint>();
        for (float x = from; x <= to; x += 1f) pts.Add(new RoadTopology.SourcePoint(new Vector2(x, 0), 34f, 4f, walked: true));
        return pts;
    }

    /// <summary>Four roads in a row: A and B joined by a permanent bridge, B to C and C to D by two bridge jobs, both open.</summary>
    private static (List<RoadTopology.SourcePoint> points, RoadCrossing[] crossings, string job1, string job2) FourRoads()
    {
        var pts = RoadLine(0, 40).Concat(RoadLine(60, 100)).Concat(RoadLine(120, 160)).Concat(RoadLine(180, 220)).ToList();
        RoadCrossing permanent = RiverBridge(50, 0), first = RiverBridge(110, 0), second = RiverBridge(170, 0);
        var selected = BridgeJobSelector.Select(new[] { first, second }, 707, Jobs, null, RoadRules.Default);
        Assert.Equal(2, selected.Count);
        BridgeJobRegistry.SetAll(selected, Jobs);
        return (pts, new[] { permanent, first, second }, BridgeJobRegistry.FindForCrossing(first)!.JobId, BridgeJobRegistry.FindForCrossing(second)!.JobId);
    }

    private static RoadTopology BuildNow(List<RoadTopology.SourcePoint> points, RoadCrossing[] crossings, int version = 42)
    {
        var permanent = new List<RoadTopology.SourceLink>();
        var toggleable = new List<RoadTopology.ToggleableLink>();
        RoadTopologyService.CollectCrossingLinks(crossings, permanent, toggleable);
        return RoadTopology.Build(version, 4f, points, permanent, Array.Empty<RoadTopology.SourceLocation>(), toggleable);
    }

    [Fact]
    public void ABridgeJobsLinkFollowsTheOneOwnerOfACrossingsLink()
    {
        var (_, crossings, job1, job2) = FourRoads();
        var permanent = new List<RoadTopology.SourceLink>();
        var toggleable = new List<RoadTopology.ToggleableLink>();
        RoadTopologyService.CollectCrossingLinks(crossings, permanent, toggleable);
        Assert.Single(permanent);
        Assert.Equal(new[] { (job1, false), (job2, false) }, toggleable.Select(t => (t.Key, t.Active)));
        foreach (RoadCrossing c in crossings.Skip(1)) Assert.True(BridgeJobRegistry.BlocksTopologyLink(c));
        Assert.True(BridgeJobRegistry.TryComplete(job1, "quest.mod", "builder", out _, requireServer: false));
        toggleable.Clear();
        RoadTopologyService.CollectCrossingLinks(crossings, permanent, toggleable);
        Assert.Equal(!BridgeJobRegistry.BlocksTopologyLink(crossings[1]), toggleable.Single(t => t.Key == job1).Active);
        Assert.True(toggleable.Single(t => t.Key == job1).Active);
    }

    [Fact]
    public void ABridgeJobCompletedRestoredOrReopenedUpdatesTheLinkStatesOffTheMainThreadWithNoFullBuild()
    {
        var (points, crossings, job1, job2) = FourRoads();
        const int version = 42;
        RoadTopology initial = BuildNow(points, crossings, version);
        Assert.Equal(3, initial.Components); // {A+B}, {C}, {D}
        RoadTopologyService.PublishForTests(initial, BridgeJobRegistry.LinkRevision);

        Assert.True(BridgeJobRegistry.TryComplete(job1, "quest.mod", "builder", out _, requireServer: false));
        Assert.True(RoadTopologyService.NeedsRebuild(version, BridgeJobRegistry.LinkRevision));
        Assert.True(RoadTopologyService.TrySyncBridgeJobLinkStates(version, BridgeJobRegistry.LinkRevision, crossings));
        // Started, not done on this thread: the copy changes when the frame takes the finished work.
        Assert.Same(initial, RoadTopologyService.Current);
        RoadTopologyService.FinishBuildForTests();
        Assert.Equal(0, RoadTopologyService.FullBuildsStarted);
        Assert.Equal(1, RoadTopologyService.LinkDeltasApplied);
        Assert.False(RoadTopologyService.NeedsRebuild(version, BridgeJobRegistry.LinkRevision));
        Assert.Equal(BuildNow(points, crossings, version).Hash, RoadTopologyService.Current!.Hash);
        Assert.Equal(2, RoadTopologyService.Current.Components);
        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(10, 0, 0), 10f, out string a, out _, out _, out _));
        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(140, 0, 0), 10f, out string c, out _, out _, out _));
        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(200, 0, 0), 10f, out string d, out _, out _, out _));
        Assert.True(RoadTravelApi.Connected(a, c));
        Assert.False(RoadTravelApi.Connected(a, d));
        Assert.True(RoadBridgeJobsApi.TryGetBlockingJobs(a, d, out IList<string> blocking));
        Assert.Equal(new[] { job2 }, blocking);

        Assert.True(BridgeJobRegistry.TryMarkRestored(job2, "quest.mod", out _, requireServer: false));
        Assert.True(RoadTopologyService.TrySyncBridgeJobLinkStates(version, BridgeJobRegistry.LinkRevision, crossings));
        RoadTopologyService.FinishBuildForTests();
        Assert.Equal(1, RoadTopologyService.Current!.Components);

        Assert.True(BridgeJobRegistry.TryReopen(job1, "zones_reset", out _, requireServer: false));
        Assert.True(RoadTopologyService.TrySyncBridgeJobLinkStates(version, BridgeJobRegistry.LinkRevision, crossings));
        RoadTopologyService.FinishBuildForTests();
        Assert.Equal(0, RoadTopologyService.FullBuildsStarted);
        Assert.Equal(3, RoadTopologyService.LinkDeltasApplied);
        Assert.Equal(BuildNow(points, crossings, version).Hash, RoadTopologyService.Current!.Hash);
        Assert.Equal(2, RoadTopologyService.Current.Components);
    }

    [Fact]
    public void ALinkUpdateLeavesKeysOfNoBridgeJobAndSkipsJobsWithNoCrossingAndANewJobsCrossingNeedsAFullBuild()
    {
        var pts = RoadLine(0, 40).Concat(RoadLine(60, 100)).Concat(RoadLine(120, 160)).ToList();
        RoadCrossing crossing = RiverBridge(50, 0), stale = RiverBridge(900, 900), added = RiverBridge(110, 0);
        BridgeJobRegistry.SetAll(BridgeJobSelector.Select(new[] { crossing, stale }, 313, Jobs, null, RoadRules.Default), Jobs);
        string job = BridgeJobRegistry.FindForCrossing(crossing)!.JobId;
        var toggleable = new List<RoadTopology.ToggleableLink>
        {
            new(job, (crossing.FromBank, crossing.ToBank), active: false),
            new("sibling_gate_1", (new Vector2(100, 0), new Vector2(120, 0)), active: false),
        };
        const int version = 77;
        RoadTopology initial = RoadTopology.Build(version, 4f, pts, Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>(), toggleable);
        RoadTopologyService.PublishForTests(initial, BridgeJobRegistry.LinkRevision);
        Assert.Equal(3, initial.Components);

        Assert.True(BridgeJobRegistry.TryComplete(job, "test.mod", "p1", out _, requireServer: false));
        Assert.True(RoadTopologyService.TrySyncBridgeJobLinkStates(version, BridgeJobRegistry.LinkRevision, new[] { crossing }));
        RoadTopologyService.FinishBuildForTests();
        RoadTopology updated = RoadTopologyService.Current!;
        Assert.Equal(2, updated.Components);
        Assert.Contains((job, true), updated.LinkStates);
        Assert.Contains(("sibling_gate_1", false), updated.LinkStates);

        // Another network, or a crossing whose job the copy does not hold yet: a full build.
        Assert.False(RoadTopologyService.TrySyncBridgeJobLinkStates(version + 1, BridgeJobRegistry.LinkRevision, new[] { crossing }));
        BridgeJobRegistry.SetAll(BridgeJobSelector.Select(new[] { crossing, added }, 313, Jobs, null, RoadRules.Default), Jobs);
        Assert.False(RoadTopologyService.TrySyncBridgeJobLinkStates(version, BridgeJobRegistry.LinkRevision, new[] { crossing, added }));
    }

    [Fact]
    public void PeersAreSentALinkDeltaTheWholeCopyOrNothingAndAClientFollowsTheServer()
    {
        using var scope = new Valheim.Testing.Doubles.ValheimWorldScope().WithZdos().WithZoneSystem().WithNetwork(server: true);
        var (points, crossings, job1, _) = FourRoads();
        const long follows = 11, older = 12, current = 13;
        foreach (long uid in new[] { follows, older, current }) ZNet.instance!.Peers[uid] = new ZNetPeer { m_uid = uid };
        var sent = new List<(long peer, byte kind, ZPackage msg)>();
        RoadTopologyService.OnDataSentForTests = (peer, kind, msg) => sent.Add((peer, kind, msg));
        RoadTopologyService.FormatOfForTests = peer => peer == older ? new PeerFormat(2, "2.0.2") : PeerFormat.Ours;

        RoadTopology initial = BuildNow(points, crossings);
        RoadTopologyService.PublishForTests(initial, BridgeJobRegistry.LinkRevision);
        // A join: the whole copy, then its overlay to the peer that follows link deltas; to the older peer the copy alone.
        RoadTopologyService.SendWholeForTests(follows);
        RoadTopologyService.SendWholeForTests(older);
        Assert.Equal(new byte[] { 1, 4 }, sent.Where(s => s.peer == follows).Select(s => s.kind));
        Assert.Equal(new byte[] { 1 }, sent.Where(s => s.peer == older).Select(s => s.kind));
        RoadTopologyService.SubscribePeerForTests(current, 0);

        // The client: the copy and its overlay, decoded and attached off the main thread.
        List<ZPackage> join = sent.Where(s => s.peer == follows).Select(s => s.msg).ToList();
        sent.Clear();

        // A rebuild giving the copy a peer already holds sends it nothing; the peer at another copy gets the whole one.
        RoadTopologyService.TakeBuiltForTests(BuildNow(points, crossings), BridgeJobRegistry.LinkRevision);
        Assert.Equal(new[] { current }, sent.Select(s => s.peer).Distinct());
        sent.Clear();

        // A bridge completed: a few bytes to the peers that follow, the whole copy to the older one.
        Assert.True(BridgeJobRegistry.TryComplete(job1, "quest.mod", "builder", out _, requireServer: false));
        Assert.True(RoadTopologyService.TrySyncBridgeJobLinkStates(42, BridgeJobRegistry.LinkRevision, crossings));
        RoadTopologyService.FinishBuildForTests();
        Assert.Equal(new byte[] { 2 }, sent.Where(s => s.peer == follows).Select(s => s.kind));
        Assert.Equal(new byte[] { 2 }, sent.Where(s => s.peer == current).Select(s => s.kind));
        Assert.True(sent.First(s => s.peer == follows).msg.GetArray().Length < 128);
        Assert.Equal(new byte[] { 1 }, sent.Where(s => s.peer == older).Select(s => s.kind));
        RoadTopology server = RoadTopologyService.Current!;
        ZPackage delta = sent.First(s => s.peer == follows).msg;

        RoadTopologyService.ResetForTests();
        foreach (ZPackage msg in join.Append(delta)) RoadTopologyService.ReceiveForTests(new ZPackage(msg.GetArray()));
        RoadTopologyService.FinishClientWorkForTests();
        Assert.Equal(server.Hash, RoadTopologyService.Current!.Hash);
        Assert.Equal(2, RoadTopologyService.Current.Components);
    }
}
