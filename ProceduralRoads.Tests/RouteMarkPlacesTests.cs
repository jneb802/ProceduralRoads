using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>Where a surveyed route's markers stand along its dots.</summary>
public class RouteMarkPlacesTests
{
    private static List<PreviewDot> Route(params Vector2[] corners)
    {
        var dots = new List<PreviewDot>();
        for (int c = 0; c + 1 < corners.Length; c++)
        {
            int steps = Mathf.RoundToInt(Vector2.Distance(corners[c], corners[c + 1]) / 3f);
            for (int k = c == 0 ? 0 : 1; k <= steps; k++)
            {
                Vector2 p = Vector2.Lerp(corners[c], corners[c + 1], k / (float)steps);
                dots.Add(new PreviewDot(new Vector3(p.x, 0f, p.y), PreviewDotKind.Standard));
            }
        }
        return dots;
    }

    /// <summary>A route of parts one after another, a letter for its kind and its metres: road, earthwork, bridge, stair; "|" where it does not run on.</summary>
    private static List<PreviewDot> OfKinds(string parts)
    {
        var dots = new List<PreviewDot>();
        float x = 0f;
        bool apart = false;
        foreach (string part in parts.Split(' '))
        {
            if (part == "|") { apart = true; x += 20f; continue; }
            float length = float.Parse(part.Substring(1));
            var (kind, stand) = part[0] switch
            {
                'e' => (PreviewDotKind.HeavyEarthwork, PreviewDotStand.Ground), 'b' => (PreviewDotKind.Bridge, PreviewDotStand.Deck),
                's' => (PreviewDotKind.Stair, PreviewDotStand.Stairs), _ => (PreviewDotKind.Standard, PreviewDotStand.Ground),
            };
            int steps = Math.Max(1, Mathf.RoundToInt(length));
            for (int k = 0; k <= steps; k++)
            {
                if (k == 0 && stand == PreviewDotStand.Ground && dots.Count > 0 && !apart) continue;
                dots.Add(new PreviewDot(new Vector3(x + length * k / steps, 0f, 0f), kind, Apart: apart,
                    Stand: stand == PreviewDotStand.Stairs && (k == 0 || k == steps) ? PreviewDotStand.StairCorner : stand));
                apart = false;
            }
            x += length;
        }
        return dots;
    }

    private static string Changes(List<PreviewDot> dots, IEnumerable<int> at)
    {
        List<RouteLine.Post> posts = at.Select(i => new RouteLine.Post(dots[i].Position, 0.1f, i, dots[i].Apart)).ToList();
        static char Letter(PreviewDotKind? kind) => kind is PreviewDotKind of ? "rebs"[(int)of] : '-';
        return string.Join(" ", RouteMarkPlaces.Changes(dots, posts, 6f).Select(c => $"{Letter(c.Before)}{Letter(c.After)}@{Mathf.RoundToInt(posts[c.Post].At.x)}"));
    }

    /// <summary>The route's start, each change of kind and its end are marked at the post nearest to it, with the kind before it and the one after.</summary>
    [Theory]
    [InlineData("r30", "-r@0 r-@30")]
    [InlineData("r24 s8 r24", "-r@0 rs@24 sr@32 r-@56")]
    [InlineData("r24 e12 s8 b18 r12", "-r@0 re@24 es@36 sb@44 br@62 r-@74")]
    // Short of the way from peg to peg, road and earthwork are no kind of their own: between staircases, at the start, one after another.
    [InlineData("s8 e2 s8 r24", "-s@0 sr@18 r-@42")]
    [InlineData("s8 r2 b18", "-s@0 sb@10 b-@28")]
    [InlineData("e3 r24 s8", "-r@0 rs@27 s-@35")]
    [InlineData("r18 e3 r3 e3 r18", "-r@0 r-@45")]
    [InlineData("r3 e3", "-r@0 r-@6")]
    // A bridge and a staircase are, however short.
    [InlineData("r24 b3 r24", "-r@0 rb@24 br@27 r-@51")]
    // Where the route does not run on, one rope ends and another starts.
    [InlineData("r24 | s8 r24", "-r@0 r-@24 -s@44 sr@52 r-@76")]
    public void TheRopeIsMarkedWhereTheRouteChangesKind(string parts, string changes)
    {
        List<PreviewDot> dots = OfKinds(parts);
        // A post at every metre: each is marked where it is.
        Assert.Equal(changes, Changes(dots, Enumerable.Range(0, dots.Count).Where(i => i == 0 || dots[i].Apart || dots[i].Position != dots[i - 1].Position)));
        // The rope's own are marked as often, no post twice, and near by.
        List<RouteLine.Post> posts = RouteMarkPlaces.Every(dots, 6f, 4f).Select(i => new RouteLine.Post(dots[i].Position, 0.1f, i, dots[i].Apart)).ToList();
        List<RouteMarkPlaces.Change> marked = RouteMarkPlaces.Changes(dots, posts, 6f);
        string[] each = changes.Length == 0 ? Array.Empty<string>() : changes.Split(' ');
        Assert.Equal(marked.Count, marked.Select(c => c.Post).Distinct().Count());
        if (parts.Contains("b3")) return;
        Assert.Equal(each.Length, marked.Count);
        for (int i = 0; i < each.Length; i++) Assert.InRange(posts[marked[i].Post].At.x, float.Parse(each[i].Substring(3)) - 3.5f, float.Parse(each[i].Substring(3)) + 3.5f);
    }

    /// <summary>Across a bridge the rope runs from a post at the one end to one at the other, with none between, and hangs over the deck all the way.</summary>
    [Theory]
    [InlineData("r24 b18 r24", "24 42")]
    [InlineData("r24 b60 s8 r24", "24 84")]
    [InlineData("b30 r24", "0 30")]
    public void AcrossABridgeRunsOneRope(string parts, string ends)
    {
        List<PreviewDot> dots = OfKinds(parts);
        float[] at = ends.Split(' ').Select(float.Parse).ToArray();
        List<int> places = RouteMarkPlaces.Every(dots, 6f, 4f);
        Assert.Equal(at, places.Select(i => dots[i].Position.x).Where(x => x >= at[0] - 0.5f && x <= at[1] + 0.5f));
        Assert.InRange(RouteLine.SagOver(at[1] - at[0]), RouteLine.Sag, 0.9f);
    }

    /// <summary>Changes nearest to one post are one: what is before them all, and what is after.</summary>
    [Fact]
    public void ChangesAtOnePostAreOne()
    {
        List<PreviewDot> through = OfKinds("r24 b3 s8"), back = OfKinds("r24 b3 r24");
        int At(List<PreviewDot> dots, float x) => dots.FindIndex(d => d.Position.x >= x);
        Assert.Equal("-r@0 rs@25 s-@35", Changes(through, new[] { 0, At(through, 25f), through.Count - 1 }));
        Assert.Equal("-r@0 r-@51", Changes(back, new[] { 0, At(back, 25f), back.Count - 1 }));
        Assert.Equal("", Changes(through, Array.Empty<int>()));
    }

    /// <summary>Between its changes every second rope has a ribbon in its middle, of the kind there, none next to a change; a long one has them whatever its place.</summary>
    [Theory]
    [InlineData("r30", "r@9 r@21")]
    [InlineData("r24 e24", "r@9 e@33")]
    [InlineData("r12 b30 r12", "b@22 b@32")]
    [InlineData("r12 b60 r12", "b@22 b@32 b@42 b@52 b@62")]
    [InlineData("r12", "")]
    [InlineData("r18 | r18", "r@9 r@47")]
    public void EverySecondRopeHasARibbonInItsMiddle(string parts, string ribbons)
    {
        List<PreviewDot> dots = OfKinds(parts);
        List<RouteLine.Post> posts = RouteMarkPlaces.Every(dots, 6f, 4f).Select(i => new RouteLine.Post(dots[i].Position, 0.1f, i, dots[i].Apart)).ToList();
        Assert.Equal(ribbons, string.Join(" ", RouteMarkPlaces.Between(RouteMarkPlaces.Changes(dots, posts, 6f), posts, 12f)
            .Select(r => $"{"rebs"[(int)r.kind]}@{Mathf.RoundToInt(Mathf.Lerp(posts[r.post - 1].At.x, posts[r.post].At.x, r.share))}")));
    }

    /// <summary>The road to the aim ends there; the staked road alone, and a yard's, where it was planned to, whatever the player aims at meanwhile.</summary>
    [Fact]
    public void OnlyTheSurveysOwnRoadEndsAtTheAim()
    {
        List<PreviewDot> staked = OfKinds("r24"), on = staked.ConvertAll(dot => dot with { IsLiveTail = dot.Position.x > 12f });
        Assert.True(RouteMarkPlaces.EndsAtTheAim(on, placing: true, yard: false));
        Assert.False(RouteMarkPlaces.EndsAtTheAim(staked, placing: true, yard: false));
        Assert.False(RouteMarkPlaces.EndsAtTheAim(on, placing: false, yard: false));
        Assert.False(RouteMarkPlaces.EndsAtTheAim(on, placing: true, yard: true));
    }

    /// <summary>The game takes a zone's objects as soon as the player is too far for them, the zone some seconds later: back before that, they are other objects, and are looked at again.</summary>
    [Theory]
    [InlineData(1, true, 0)]
    [InlineData(2, false, 1)]
    [InlineData(2, true, 1)]
    [InlineData(3, false, 2)]
    public void AZonesObjectsAreThereOnlyWhileTheGameKeepsThem(int near, bool classic, int reach)
    {
        var game = new ZoneSystem();
        var distance = new SimulationDistance(near, 2, classic);
        var zone = new Vector2s(5, -3);
        int asked = 0, was = ZoneObjects.None;
        int Player(int off, bool loaded = true, bool ready = true) =>
            was = ZoneObjects.There(was, loaded, ZoneObjects.Kept(new Vector2s(zone.x + off, zone.y), zone, distance, game), () => { asked++; return ready; });
        Assert.Equal(ZoneObjects.Terrain, Player(0, ready: false));
        Assert.Equal(ZoneObjects.All, Player(0));
        Assert.Equal(ZoneObjects.All, Player(reach));
        Assert.Equal(2, asked);
        Assert.Equal(ZoneObjects.Terrain, Player(reach + 1));
        Assert.Equal(2, asked);
        Assert.Equal(ZoneObjects.All, Player(reach));
        Assert.Equal(3, asked);
        Assert.Equal(ZoneObjects.None, Player(0, loaded: false));
    }

    /// <summary>The zone is kept only with the eight about it: of a circle of zones the corners are not.</summary>
    [Theory]
    [InlineData(2, true, true)]
    [InlineData(2, false, false)]
    public void AZoneAtACornerIsKeptByASquareOfZonesAlone(int near, bool classic, bool kept) =>
        Assert.Equal(kept, ZoneObjects.Kept(new Vector2s(0, 0), new Vector2s(1, 1), new SimulationDistance(near, 2, classic), new ZoneSystem()));

    /// <summary>The stake the player aims with is one of those shown; the rope is laid again for it only where it is tied to it.</summary>
    [Fact]
    public void AStakeTheRopeIsNotTiedToLaysNothingAgain()
    {
        List<PreviewDot> dots = Route(new(0f, 0f), new(60f, 0f));
        int Key(Vector3 aimed, float yaw = 0f, float middle = 0f)
        {
            var stakes = new List<(Vector3 at, float yaw)> { (new(0f, 0f, 3f), 90f), (new(30f, 0f, 1f + middle), 90f), (aimed, yaw) };
            List<(int dot, int stake)> tied = RouteMarkPlaces.Tied(dots, RouteMarkPlaces.Every(dots, 6f, 4f), stakes.Select(s => s.at).ToList(), 0, 2, 6f);
            return RouteMarkPlaces.KeyOf(tied, stakes, 0, 2);
        }
        int away = Key(new(60f, 0f, 20f));
        Assert.Equal(away, Key(new(75f, 3f, -20f), 40f));
        Assert.NotEqual(away, Key(new(60f, 0f, 20f), middle: 0.5f));
        int tiedTo = Key(new(60f, 0f, 2f));
        Assert.NotEqual(away, tiedTo);
        Assert.NotEqual(tiedTo, Key(new(60f, 0f, 3f)));
        Assert.NotEqual(tiedTo, Key(new(60f, 0f, 2f), 30f));
        Assert.Equal(tiedTo, Key(new(60f, 0f, 2f)));
    }

    [Fact]
    public void MarkersStandAtBothEndsAndEvenlyBetween()
    {
        Assert.Equal(new[] { 0, 3, 6, 9, 12 }, RouteMarkPlaces.Every(Route(new(0f, 0f), new(36f, 0f)), 9f, 9f));
        Assert.Equal(new[] { 0, 1 }, RouteMarkPlaces.Every(Route(new(0f, 0f), new(3f, 0f)), 27f, 27f));
        Assert.Empty(RouteMarkPlaces.Every(new List<PreviewDot>(), 9f, 9f));
    }

    [Fact]
    public void ThePlacesAreMeasuredInMetresNotInDots()
    {
        // Dots two metres apart on a staircase, among a road's three.
        var dots = new List<PreviewDot>();
        for (int x = 0; x < 30; x += 3) dots.Add(new(new Vector3(x, 0f, 0f), PreviewDotKind.Standard));
        for (int x = 30; x <= 60; x += 2) dots.Add(new(new Vector3(x, 0f, 0f), PreviewDotKind.Stair));
        Assert.Equal(60f, RouteMarkPlaces.Length(dots), 3);
        Assert.Equal(new[] { 0f, 12f, 24f, 36f, 48f, 60f }, RouteMarkPlaces.Every(dots, 12f, 12f).Select(i => dots[i].Position.x));
    }

    [Fact]
    public void ARouteThatRunsOnAnotherRoadBetweenHasMarkersOnEachSideAndNoneAcross()
    {
        List<PreviewDot> dots = Route(new(0f, 0f), new(30f, 0f));
        int second = dots.Count;
        dots.AddRange(Route(new(90f, 0f), new(120f, 0f)));
        dots[second] = dots[second] with { Apart = true };
        Assert.Equal(60f, RouteMarkPlaces.Length(dots), 3);
        List<int> at = RouteMarkPlaces.Every(dots, 6f, 6f);
        Assert.Contains(second - 1, at);
        Assert.Contains(second, at);
        Assert.True(RouteMarkPlaces.Joined(dots, 0, second - 1));
        Assert.False(RouteMarkPlaces.Joined(dots, second - 1, second));
        Assert.True(RouteMarkPlaces.Joined(dots, second, dots.Count - 1));
        // The dots a walk leaves out part what is left of them.
        var some = dots.Select((d, i) => i is 4 or 5 ? d with { IsLiveTail = true } : d).ToList();
        List<PreviewDot> staked = PlayerRoadClientPlanner.StakedDots(some);
        Assert.Equal(new[] { 4, second - 2 }, Enumerable.Range(0, staked.Count).Where(i => staked[i].Apart));
    }

    /// <summary>A yard keeps its road's dots as they were surveyed: the rope has the same posts and the same ribbons.</summary>
    [Fact]
    public void AYardKeepsItsRoadsDots()
    {
        List<PreviewDot> dots = OfKinds("r24 e12 s8 b18 r12 | r9");
        List<PreviewDot> kept = RouteDots.Read(RouteDots.Write(dots));
        Assert.Equal(dots, kept);
        List<int> all = Enumerable.Range(0, dots.Count).ToList();
        Assert.Equal("-r@0 re@24 es@36 sb@44 br@62 r-@74 -r@94 r-@103", Changes(kept, all.Where(i => i == 0 || kept[i].Apart || kept[i].Position != kept[i - 1].Position)));
        Assert.Equal(RouteMarkPlaces.Every(dots, 6f, 4f), RouteMarkPlaces.Every(kept, 6f, 4f));
        // The player is as near the road as its nearest part, whatever the height.
        Vector3 last = kept[kept.Count - 1].Position;
        Assert.Equal(5f, RouteDots.MetersTo(kept, last + new Vector3(3f, 90f, 4f)), 2);
        Assert.True(float.IsPositiveInfinity(RouteDots.MetersTo(Array.Empty<PreviewDot>(), last)));
    }

    /// <summary>Any client can write a yard's record: what is no road's shows none.</summary>
    [Fact]
    public void AYardsRecordThatIsNoRoadsShowsNone()
    {
        byte[] good = RouteDots.Write(OfKinds("r24 s8"));
        byte[] With(int at, params byte[] other) { var data = (byte[])good.Clone(); other.CopyTo(data, at); return data; }
        Assert.NotEmpty(RouteDots.Read(good));
        Assert.Empty(RouteDots.Read(null));
        Assert.Empty(RouteDots.Read(Array.Empty<byte>()));
        for (int cut = 1; cut < 13; cut++) Assert.Empty(RouteDots.Read(good.Take(good.Length - cut).ToArray()));
        Assert.Empty(RouteDots.Read(good.Take(13).ToArray()));
        Assert.Empty(RouteDots.Read(new byte[(RouteDots.Most + 1) * 13]));
        foreach (float no in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1e9f })
            for (int part = 0; part < 3; part++) Assert.Empty(RouteDots.Read(With(13 + part * 4, BitConverter.GetBytes(no))));
        // A refused part, a kind there is none of, and more than a dot has.
        foreach (byte what in new byte[] { 4, 7, 64, 255 }) Assert.Empty(RouteDots.Read(With(12, what)));
        // One dot far off: no rope runs to it.
        List<PreviewDot> far = RouteDots.Read(With(13, BitConverter.GetBytes(900f)));
        Assert.Equal(new[] { 1, 2 }, Enumerable.Range(0, far.Count).Where(i => far[i].Apart));
        var random = new System.Random(7);
        for (int k = 0; k < 200; k++)
        {
            var noise = new byte[13 * random.Next(0, 6) + (k % 3 == 0 ? 1 : 0)];
            random.NextBytes(noise);
            Assert.All(RouteDots.Read(noise), d => Assert.True(d.Kind < PreviewDotKind.Refused));
        }
    }

    private static List<float> Along(IReadOnlyList<PreviewDot> dots)
    {
        var along = new List<float> { 0f };
        for (int i = 1; i < dots.Count; i++) along.Add(along[i - 1] + Vector3.Distance(dots[i - 1].Position, dots[i].Position));
        return along;
    }

    /// <summary>A road that comes to a staircase over a switchback, as planned, and goes on from its top.</summary>
    private static (List<PreviewDot> dots, StairPlan plan) OverASwitchback(string ground)
    {
        const float width = StairWidth.TwoStairsMetres;
        StairPlan plan = ground == "shaft"
            ? StairLayout.Build(new Vector2(-width / 2f, 16f), new Vector2(width / 2f, 16f), StairOneDirectionTests.Shaft, width: width, kit: StairKit.BlackMarble, sunkFoot: false, topLandings: 0)
            : StairLayoutTests.Face.Value.plan;
        Assert.True(plan.Reached, plan.Reason);
        Assert.True(plan.Switchbacks + plan.Turns > 0);
        StairPiece first = plan.Pieces.First(p => p.Kind == StairPieceKind.Stair && !p.Sunk), last = plan.Pieces.Last(p => p.Kind == StairPieceKind.Stair);
        Vector2 In(StairPiece p) => StairLayout.Forward(StairLayout.Wrap(p.YawDegrees + 180f));
        Vector2 foot = new Vector2(first.Position.x, first.Position.z) - In(first), top = new Vector2(last.Position.x, last.Position.z) + In(last);
        var dots = new List<PreviewDot>();
        var span = new RoadStairSpan { FromPoint = foot, ToPoint = top, FromHeight = first.Position.y, ToHeight = last.Position.y + 1f, Plan = plan };
        dots.AddRange(PlayerRoadClientPlanner.BuildPreviewDots(new(), new(), new() { span }, WorldGenerator.instance, RoadRules.Plain));
        return (dots, plan);
    }

    /// <summary>On a staircase a post stands at each flight's foot and top and at each turn, on its steps, and none of the line between two
    /// posts leaves out a corner: it runs over the staircase's own pieces, never across the turn.</summary>
    [Theory]
    [InlineData("shaft")]
    [InlineData("face")]
    public void OnASwitchbackAPostStandsAtEveryTurn(string ground)
    {
        using var scope = new ValheimWorldScope().WithWorld(new PreviewDotOrderTests.Flat());
        var (dots, plan) = OverASwitchback(ground);
        PreviewDotOrderTests.RunsOn(dots, 3.1f);
        var walked = plan.Pieces.Where(p => p.Walked).ToList();
        List<int> pegs = RouteMarkPlaces.Every(dots, 6f, 4f);
        Assert.All(Enumerable.Range(0, dots.Count).Where(i => dots[i].Stand == PreviewDotStand.StairCorner), i => Assert.Contains(i, pegs));
        for (int k = 1; k < pegs.Count; k++)
            for (float t = 0f; t <= 1f; t += 0.125f)
            {
                Vector3 p = Vector3.Lerp(dots[pegs[k - 1]].Position, dots[pegs[k]].Position, t) - Vector3.up * PlayerRoadClientPlanner.PreviewDotHoverHeight;
                Assert.True(walked.Exists(w => Vector2.Distance(new(w.Position.x, w.Position.z), new(p.x, p.z)) < 1.6f && Mathf.Abs(RoadStairRuns.Surface(StairRun.LaidPiece(w)) - p.y) < 1.1f),
                    $"{p}, between posts {k - 1} and {k}, is over no piece at its height");
            }
        List<float> along = Along(dots);
        for (int k = 1; k < pegs.Count; k++) Assert.InRange(along[pegs[k]] - along[pegs[k - 1]], 0.9f, 6.1f);
        if (ground == "shaft") Assert.Equal(6, dots.Count(d => d.Stand == PreviewDotStand.StairCorner));
    }

    [Fact]
    public void OnTheRoadThePostsStandAsFarApartAsBeforeAStaircase()
    {
        using var scope = new ValheimWorldScope().WithWorld(new PreviewDotOrderTests.Flat());
        var (road, bridges, stairs) = PreviewDotOrderTests.Cut("rsrbr");
        List<PreviewDot> dots = PlayerRoadClientPlanner.BuildPreviewDots(road, bridges, stairs, WorldGenerator.instance, RoadRules.Plain);
        List<float> at = RouteMarkPlaces.Every(dots, 6f, 4f).ConvertAll(i => dots[i].Position.x);
        Assert.Equal(new[] { 0f, 6f, 12f, 18f, 24f, 30f, 33f }, at.Take(7));
        Assert.All(at.Where(x => x is > 33f and < 57f), x => Assert.InRange(at.Where(b => b < x).Max(), x - 4.1f, x));
    }

    private static List<(float x, int stake)> Tied(List<PreviewDot> dots, int start, int end, params Vector3[] stakes) =>
        RouteMarkPlaces.Tied(dots, RouteMarkPlaces.Every(dots, 6f, 4f), stakes, start, end, 6f).ConvertAll(p => (dots[p.dot].Position.x, p.stake));

    /// <summary>The rope starts at the start stake, off the road's shoulder, and ends at the end's; no post of its own stands before the
    /// first, past the last, or beside either.</summary>
    [Fact]
    public void TheRopeRunsFromTheStartStakeToTheEndStake()
    {
        List<PreviewDot> dots = Route(new(0f, 0f), new(60f, 0f));
        Assert.Equal(new[] { (3f, 0), (6f, -1), (12f, -1), (18f, -1), (24f, -1), (30f, -1), (36f, -1), (42f, -1), (48f, -1), (54f, -1), (60f, 1) },
            Tied(dots, 0, 1, new(3.8f, 0f, 3.35f), new(60f, 0f, 0f)));
        // A stake placed short of the end marks it.
        Assert.Equal(new[] { (48f, -1), (54f, 0) }, Tied(dots, -1, 0, new Vector3(54f, 0f, 5f)).AsEnumerable().Reverse().Take(2).Reverse());
        // None shown, or the aimed one still far from the route: a post of its own.
        Assert.Equal(new[] { (0f, -1), (60f, -1) }, new[] { Tied(dots, -1, -1)[0], Tied(dots, -1, -1).Last() });
        Assert.Equal((60f, -1), Tied(dots, -1, 0, new Vector3(75f, 0f, 0f)).Last());
        // One stake for both ends of a short road ends it.
        Assert.Equal(new[] { (0f, -1), (6f, 0) }, Tied(Route(new(0f, 0f), new(6f, 0f)), 0, 0, new Vector3(6f, 0f, 1f)));
    }

    [Fact]
    public void AStakeTheRoutePassesCloselyIsAPostAndOneAsideOrUnderADeckIsNot()
    {
        List<PreviewDot> dots = Route(new(0f, 0f), new(36f, 0f));
        Assert.Equal(new[] { (0f, -1), (6f, -1), (15f, 0), (24f, -1), (30f, -1), (36f, -1) }, Tied(dots, -1, -1, new Vector3(15f, 0f, 1.5f)).Where(p => p.x != 12f && p.x != 18f));
        Assert.DoesNotContain(Tied(dots, -1, -1, new Vector3(15f, 0f, 1.5f)), p => Mathf.Abs(p.x - 15f) is > 0f and < 3f);
        Assert.DoesNotContain(Tied(dots, -1, -1, new Vector3(15f, 0f, 4f)), p => p.stake >= 0);
        Assert.DoesNotContain(Tied(dots, -1, -1, new Vector3(15f, -9f, 0f)), p => p.stake >= 0);
    }

    [Fact]
    public void AStaircasesCornersKeepTheirPostsNearAStakeButNotBesideIt()
    {
        using var scope = new ValheimWorldScope().WithWorld(new PreviewDotOrderTests.Flat());
        var (road, bridges, stairs) = PreviewDotOrderTests.Cut("rsr");
        List<PreviewDot> dots = PlayerRoadClientPlanner.BuildPreviewDots(road, bridges, stairs, WorldGenerator.instance, RoadRules.Plain);
        for (int i = 0; i < dots.Count; i++) if (dots[i].Stand == PreviewDotStand.Ground) dots[i] = dots[i] with { Position = dots[i].Position with { y = dots[i].Position.x < 45f ? 35.6f : 47.6f } };
        List<(float x, int stake)> posts = Tied(dots, -1, -1, new Vector3(30f, 35f, 1f));
        Assert.Contains((33f, -1), posts);
        Assert.Single(posts, p => p.x is > 27.1f and < 32.9f);
        Assert.Contains(posts, p => p.stake == 0);
    }
}
