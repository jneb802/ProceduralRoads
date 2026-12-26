using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

public static partial class RoadNetworkGenerator
{
    /// <summary>Up to a count of replacements for destinations that ended unreached: given the destinations still standing and
    /// the locations already chosen or tried (by <see cref="LocationKey"/>).</summary>
    internal delegate List<(string name, Vector3 position, float radius)> Replacer(
        IReadOnlyList<(string name, Vector3 position, float radius)> kept, ISet<(float, float)> tried, int count);

    /// <summary>How many rounds of replacements an island takes: the first for its unreached destinations, one more for
    /// replacements that end unreached.</summary>
    internal const int ReplacementRounds = 2;

    internal static int m_replacementsTried, m_replacementsReached;

    /// <summary>One island's roads from its root <paramref name="start"/> (the spawn's Location on its island; null: none, the planner's
    /// tree starts from a destination, <see cref="RoadConnectionPlanner.Connect"/>). From <paramref name="resume"/> where given: the
    /// island's routing as a checkpoint left it (<see cref="IslandRoute"/>), on the network as it stood then; <paramref name="locations"/>
    /// takes the destinations it had then.</summary>
    internal static void GenerateRoutedRoads(Vector3? start, float radius,
        List<(string name,Vector3 position,float radius)> locations, RoadRules rules, Replacer? replace = null, int islandId = 0,
        IslandRoute? resume = null)
    {
        // This thread's own: build and join both run inside the parallel
        // island loop, and a pathfinder's AlreadyOnNetwork and LastPathCost are
        // read straight after the call that sets them.
        var finder = Finder;
        if (finder == null) return;
        // The island's searches remembered while it is planned (RoadPathfinder.RemembersSearches): one asked again on the
        // network as it stands is answered as it was made.
        finder.RemembersSearches = true;
        // And its pieces of road planned (RoadSpatialGrid.RemembersPlans), as its searches are.
        RoadSpatialGrid.RemembersPlans = true;
        t_restsRefusedEnds = new HashSet<(float, float)>();
        // Its start's ways in are recorded and judged as any Location's, the edge point's too (WayEnd).
        t_islandStart = start is Vector3 s ? new Vector2(s.x, s.z) : null;
        try { RouteIsland(finder, start, radius, locations, replace, islandId, rules, resume); }
        finally { finder.RemembersSearches = false; RoadSpatialGrid.RemembersPlans = false; t_restsRefusedEnds = null; t_islandStart = null; }
    }

    private static void RouteIsland(RoadPathfinder finder, Vector3? start, float radius,
        List<(string name,Vector3 position,float radius)> locations, Replacer? replace, int islandId, RoadRules rules, IslandRoute? resume)
    {
        var world = GenerationWorld;
        // Index 0 is the start in every round (the plan, the replacement rounds) and among the off-level anchors; with no root
        // (start null) it is no location: the planner never prices or builds it, and no anchor is taken from it.
        bool rooted = start.HasValue;
        IslandRoute route;
        if (resume != null)
        {
            route = resume;
            // The destinations as the routing had them (its replacements appended), in the caller's list.
            locations.Clear(); locations.AddRange(route.Locations);
            t_restsRefusedEnds!.UnionWith(route.RestsRefused);
            ShowBuiltOn(route, rules);
        }
        else
        {
            route = new IslandRoute { Target = locations.Count };
            route.PlannerLocations.Add(new("Start",start ?? Vector3.zero,radius));
            // A location whose landing turns with it goes onto the roads only placed before them (PlacedLocations.NotPlaced):
            // one not placed is not planned for, and is counted a destination not reached (Reached). Planned locations keep
            // their index among the destinations for the loading panel.
            for (int i = 0; i < locations.Count; i++)
            {
                var location = locations[i];
                if (PlacedLocations.NotPlacedWhy(new Vector2(location.position.x, location.position.z)) is string why)
                {
                    if (CountsShown) System.Threading.Interlocked.Increment(ref m_destinationsNotPlaced);
                    if (Tally is IslandTally tally) System.Threading.Interlocked.Increment(ref tally.NotPlaced);
                    // By name and why, so a check in game can tell a location not placed before its roads from one no road could reach.
                    Log.LogInfo(System.FormattableString.Invariant($"  given no road, its landing not known ({why}): {location.name} at ({location.position.x:F0}, {location.position.z:F0})"));
                    IslandActivity?.Settled(i, false);
                    continue;
                }
                route.Planned.Add(i);
                route.PlannerLocations.Add(new(location.name,location.position,location.radius));
                NoteCustomLocation(location.name,location.position, rules);
            }
            route.Planning = new IslandRoute.Round(route.PlannerLocations, 1, replacement: false);
        }
        route.Locations = locations;
        route.RestsRefused = t_restsRefusedEnds!;
        var plannerLocations = route.PlannerLocations;
        var planned = route.Planned;
        // Generation-local samples, released after this island. No route-history
        // recorder or study instrumentation is shipped.
        var hints = route.Hints;
        Vector2 Ground(RoadConnectionPlanner.Location p) => RoadEndpoint.FindGround(world,
            new Vector2(p.Position.x,p.Position.z),p.Radius);
        // A location by its identity (its location's centre, RoadLocationProtection.Footprint.Is): the one footprint its road's search may leave or enter.
        Vector2? Location(RoadConnectionPlanner.Location p) => p.Radius>0f ? new Vector2(p.Position.x,p.Position.z) : null;
        // A pathfinder carries its own terrain cache and LastPathCost, so a
        // shared one cannot be priced on several threads. Each worker gets its
        // own, built exactly as the serial one is; the cost of a pair does not
        // depend on which finder asked.
        var activity=IslandActivity;
        IslandMemos memos = IslandMemos.For(world, finder.Rules);
        finder.Share(memos);
        // Only a round's pricing asks them (RoadConnectionPlanner.Begin): made as it begins and let go of as it ends, what they
        // found of the terrain kept in the island's memos. The roads are then built one after another on this thread's own.
        System.Threading.ThreadLocal<RoadPathfinder>? pricers = null;
        System.Threading.ThreadLocal<RoadPathfinder> NewPricers() => new(
            () => { var f = NewFinder(world, RoadLocationProtection.Clearance(RoadConstants.RoadWidth), finder.Rules); f.Activity = activity; f.Share(memos); return f; }, trackAllValues: true);
        // Every pair's price, kept for a location's second attempt (ReachOffLevel): its cheapest road from a location already
        // reached, without searching the pairs again.
        var prices = route.Prices;
        // The pricing workers run as this island's worker (CrossIslandReads), so what they read is what the island sees.
        int island=CrossIslandReads.Current;
        // A pair asked again by a replacement round is not searched again: the price does not depend on the network.
        var asked = route.Asked;
        int pricingVersion = IslandNetworkVersion;
        float? Price(RoadConnectionPlanner.Location a,RoadConnectionPlanner.Location b)
        {
            if (asked.TryGetValue((a.Position, b.Position), out float? known) || asked.TryGetValue((b.Position, a.Position), out known)) return known;
            bool searched = false;
            float? cost = WithIslandNetworkVersion(pricingVersion, () => CrossIslandReads.On(island,()=>PriceAs(a,b,out searched)));
            asked[(a.Position, b.Position)] = cost;
            // Kept as it goes (RouteCheckpoint): pricing an island can take many minutes. Only on the island's own thread, which
            // prices among the others; what they price meanwhile is kept with it, or with the next.
            if (searched) RouteCheckpoint?.Invoke(route);
            return cost;
        }
        float? PriceAs(RoadConnectionPlanner.Location a,RoadConnectionPlanner.Location b,out bool searched)
        {
            searched = false;
            RoadLifecycleManager.ThrowIfCancellationRequested();
            // A background island's pause point (low frame rate): nothing is held here.
            StagedIslands.WaitWhilePaused();
            Vector2 from=Ground(a),to=Ground(b);
            if (OpenSeaOnLine(world,from,to)) return null;
            var pricer = RoadParallel.PricingWorkers > 1 ? pricers!.Value! : finder;
            searched = true;
            var path=pricer.FindPath(from,to,pricer.PricingIterations,new RoadLocationProtection.Targets(Location(a),Location(b)));
            float? cost = path != null && path.Count>=2 ? pricer.LastPathCost : null;
            if (cost is float c && !float.IsNaN(c) && !float.IsInfinity(c)) prices[(a.Position, b.Position)] = c;
            return cost;
        }
        bool Build(RoadConnectionPlanner.Location a,RoadConnectionPlanner.Location b)
        {
            StagedIslands.WaitWhilePaused();
            activity?.Connecting(b.Name,Vector3.Distance(a.Position,b.Position));
            return GenerateRoad(a.Position,a.Radius,b.Position,b.Radius,RoadConstants.RoadWidth,$"{a.Name} -> {b.Name}",hints, rules);
        }
        bool Join(RoadConnectionPlanner.Location location) { StagedIslands.WaitWhilePaused(); return JoinLocation(finder,world,hints,location, rules); }
        // The planner asks a location's join again with each of its candidate edges; where it failed and nothing was
        // written to the island's network since, it fails again the same way (FailedJoins), so it is not run again.
        var joins = new FailedJoins(Join, route.FailedJoins);
        route.Joins = joins;
        // The routing's checkpoint (RouteCheckpoint): after a step that wrote a road or searched for one in vain (what failed is not
        // tried again), its bookkeeping done, or where forced (a round priced). Never inside a step: a join's refused tries and the
        // road it then builds are one step.
        int written = m_islandRoads;
        long searches = finder.SearchesAsked;
        void Stepped(bool priced = false)
        {
            if (!priced && m_islandRoads == written && finder.SearchesAsked == searches) return;
            written = m_islandRoads;
            searches = finder.SearchesAsked;
            RouteCheckpoint?.Invoke(route);
        }
        // One round of the planner over these locations (the start first), then the second attempt for each Location from
        // index `from` on; from where the round stands (a resumed routing's).
        void Plan(IslandRoute.Round round, System.Action<int> settled)
        {
            var list = round.Locations;
            if (!round.Connected && round.Connection == null)
            {
                pricingVersion = IslandNetworkVersion;
                using (pricers = NewPricers())
                {
                    try
                    {
                        round.Connection = RoadConnectionPlanner.Begin(list,Price,name => GetLocationPriority(name, rules),
                            (location,result)=>Log.LogDebug($"Road destination {location.Name} at {location.Position}: {result}"),
                            settled, total => activity?.Pricing(total), () => activity?.Priced(), () => activity?.Stage("Connecting"), rooted);
                    }
                    finally { foreach (var pricer in pricers.Values) pricer.LetGo(); }
                }
                pricers = null;
                round.Connected = round.Connection == null;
                if (!round.Connected) Stepped(priced: true);
            }
            if (round.Connection is RoadConnectionPlanner.Connection connection)
            {
                RoadConnectionPlanner.Run(list,connection,Build,joins.Join,name => GetLocationPriority(name, rules),
                    (location,result)=>Log.LogDebug($"Road destination {location.Name} at {location.Position}: {result}"),
                    settled, null, () => Stepped());
                round.Connection = null; round.Connected = true;
            }
            // The second attempt: a location outside the Mountains that no road reaches at height is tried once more
            // without it (ReachOffLevel), only once every location had its first: a road to another may yet pass it level. As the
            // planner tries a location, cheaply: the join to the network (its own retries), then its one cheapest priced road from a
            // location reached, or the start, never searched again.
            while (round.K < list.Count)
            {
                RoadLifecycleManager.ThrowIfCancellationRequested();
                int k = round.K;
                var location = list[k];
                ReachOffLevel(location.Name, location.Position, location.Radius, () =>
                {
                    if (Join(location)) return true;
                    int best_from = -1; float best = float.MaxValue;
                    for (int o = 0; o < list.Count; o++)
                    {
                        var other = list[o];
                        if (o == k || o == 0 && !rooted || !(prices.TryGetValue((other.Position, location.Position), out float c) || prices.TryGetValue((location.Position, other.Position), out c))
                            || c >= best || o > 0 && !Reached(other.Position, other.Radius, rules, other.Name)) continue;
                        best = c; best_from = o;
                    }
                    return best_from >= 0 && Build(list[best_from], location);
                }, rules);
                round.K = k + 1;
                Stepped();
            }
        }
        if (route.At == IslandRoute.Phase.Plan)
        {
            Plan(route.Planning!, index => { if (index > 0) SettleDestination(locations,planned[index-1], rules); RefreshDestinationsReached(locations, rules); });
            route.Planning = null;
            route.UnreachedFirst = CountUnreached(locations, 0, locations.Count, rules);
            route.At = IslandRoute.Phase.Replacements;
        }
        // Replacements (always on; none when a caller gives no replacer): as many as the destinations left unreached, drawn by the selection's rule, planned as
        // the island's own were; then once more for the replacements left unreached.
        if (route.At == IslandRoute.Phase.Replacements)
        {
            if (replace != null)
                ReplaceUnreachedRounds(locations, d => Reached(d.position, d.radius, rules, d.name), replace, (picks, kept, number) =>
                {
                    if (route.Planning == null)
                    {
                        foreach (var d in picks) NoteCustomLocation(d.name, d.position, rules);
                        var round = ReplacementRound(plannerLocations[0], kept, picks);
                        route.Planning = new IslandRoute.Round(round, round.Count - picks.Count, replacement: true);
                    }
                    Plan(route.Planning, _ => RefreshDestinationsReached(locations, rules));
                    route.Planning = null;
                }, route.Replacements);
            route.At = IslandRoute.Phase.Stitch;
        }
        // Component-stitching post-pass: join genuine same-island disconnected road components via budgeted MSMT-A*
        // before the last-resort pitch pass.
        if (route.At == IslandRoute.Phase.Stitch)
        {
            route.Stitch ??= new Stitching();
            StitchComponents(finder, world, start, radius, locations, hints, islandId, rules, route.Stitch, () => Stepped());
            route.Stitch = null;
            route.At = IslandRoute.Phase.LastResort;
        }
        // The last resort (RoadPitches.AsLastResort), once every other attempt had its turn: each destination still unreached
        // whose roads were refused with a climb too steep for its rests (t_restsRefusedEnds), in the island's order, tried once
        // more as the planner tries a location (its join, then its one cheapest priced road from a location reached or the
        // start), where such a climb may take one pitch within the island's budget and spacing (RoadRefusal).
        if (route.At == IslandRoute.Phase.LastResort)
        {
            var restless = t_restsRefusedEnds;
            void LastResort((string name, Vector3 position, float radius) d)
            {
                RoadLifecycleManager.ThrowIfCancellationRequested();
                var centre = new Vector2(d.position.x, d.position.z);
                if (!restless!.Contains(LocationKey(centre)) || Reached(d.position, d.radius, rules, d.name)) return;
                var location = new RoadConnectionPlanner.Location(d.name, d.position, d.radius);
                System.Threading.Interlocked.Increment(ref m_lastResortDestinations);
                bool reachedNow = RoadPitches.AsLastResort("the destination " + d.name + FormattableString.Invariant($" ({d.position.x:F0}, {d.position.z:F0})"), () =>
                {
                    if (JoinLocation(finder, world, hints, location, rules) && Reached(d.position, d.radius, rules, d.name)) return true;
                    RoadConnectionPlanner.Location? from = null; float best = float.MaxValue;
                    var anchors = new List<RoadConnectionPlanner.Location>();
                    if (rooted) anchors.Add(plannerLocations[0]);
                    foreach (var o in locations)
                        if (!o.position.Equals(d.position) && Reached(o.position, o.radius, rules, o.name)) anchors.Add(new(o.name, o.position, o.radius));
                    for (int o = 0; o < anchors.Count; o++)
                    {
                        var other = anchors[o];
                        if (!(prices.TryGetValue((other.Position, d.position), out float c) || prices.TryGetValue((d.position, other.Position), out c)) || c >= best) continue;
                        best = c; from = other;
                    }
                    return from is RoadConnectionPlanner.Location anchor && Build(anchor, location) && Reached(d.position, d.radius, rules, d.name);
                });
                if (reachedNow) System.Threading.Interlocked.Increment(ref m_lastResortReached);
            }
            if (restless != null && restless.Count > 0)
                while (route.LastResortAt < locations.Count)
                {
                    LastResort(locations[route.LastResortAt++]);
                    Stepped();
                }
            route.At = IslandRoute.Phase.Done;
        }
        int[] tried = route.Replacements.Tried, reached = route.Replacements.Reached;
        System.Threading.Interlocked.Add(ref m_replacementsTried, tried.Sum());
        System.Threading.Interlocked.Add(ref m_replacementsReached, reached.Sum());
        if (replace != null)
        {
            int target = route.Target, unreachedFirst = route.UnreachedFirst;
            int reachedNow = locations.Count - CountUnreached(locations, 0, locations.Count, rules);
            Log.LogDebug(FormattableString.Invariant(
                $"Replacements, island {islandId}: target {target}, reached first {target - unreachedFirst}, replacements {tried[0]}/{reached[0]} then {tried[1]}/{reached[1]} (tried/reached), chosen reached {reachedNow} of target {target} ({locations.Count} chosen)"));
        }
    }

    /// <summary>
    /// The replacement rounds (always on): as many replacements as <paramref name="locations"/> left
    /// unreached, drawn by <paramref name="replace"/> (never one chosen or tried before) and planned by <paramref name="plan"/>
    /// (the replacements, the destinations still standing, the round's number), appended to <paramref name="locations"/>; then,
    /// up to <see cref="ReplacementRounds"/>, as many again as that round's replacements left unreached. Returns, per round,
    /// the replacements tried and reached. From where <paramref name="state"/> stands, where given (an island's routing resumed,
    /// <see cref="IslandRoute"/>): a round in hand is planned again from its picks, never drawn again.
    /// </summary>
    internal static (int[] tried, int[] reached) ReplaceUnreachedRounds(List<(string name, Vector3 position, float radius)> locations,
        Func<(string name, Vector3 position, float radius), bool> isReached, Replacer replace,
        Action<List<(string name, Vector3 position, float radius)>, List<(string name, Vector3 position, float radius)>, int> plan,
        Replacing? state = null)
    {
        var s = state ?? new Replacing();
        int Unreached(int from) { int n = 0; for (int i = from; i < locations.Count; i++) if (!isReached(locations[i])) n++; return n; }
        if (s.Chosen == null)
        {
            s.Chosen = new HashSet<(float, float)>();
            foreach (var d in locations) s.Chosen.Add(LocationKey(new Vector2(d.position.x, d.position.z)));
            s.Need = Unreached(0);
        }
        var chosen = s.Chosen;
        for (; s.Number <= ReplacementRounds && (s.First >= 0 || s.Need > 0); s.Number++)
        {
            if (s.First < 0)
            {
                RoadLifecycleManager.ThrowIfCancellationRequested();
                var kept = locations.Where(isReached).ToList();
                int need = s.Need;
                var picks = replace(kept, chosen, need);
                // Never more than asked for, never one chosen or tried before.
                picks = picks.Where(d => chosen.Add(LocationKey(new Vector2(d.position.x, d.position.z)))).Take(need).ToList();
                if (picks.Count == 0) break;
                s.First = locations.Count;
                s.Picks = picks; s.Kept = kept;
                locations.AddRange(picks);
            }
            plan(s.Picks!, s.Kept!, s.Number);
            s.Need = Unreached(s.First);
            s.Tried[s.Number - 1] = s.Picks!.Count;
            s.Reached[s.Number - 1] = s.Picks.Count - s.Need;
            s.First = -1; s.Picks = null; s.Kept = null;
        }
        return (s.Tried, s.Reached);
    }

    /// <summary>A replacement round's locations (<see cref="ReplaceUnreachedRounds"/>): the start, every destination still reached, then
    /// the replacements. Which of them a replacement is paired with is the planner's one rule (<see cref="RoadConnectionPlanner.Connect"/>:
    /// each location with its nearest within reach, a pair made from either end), so no anchor is picked here: a reached destination
    /// farther off that has the replacement among its own nearest stays a candidate, as it would be among the island's own.
    /// Already reached, each of them joins at once (its join finds it served) and builds nothing.</summary>
    internal static List<RoadConnectionPlanner.Location> ReplacementRound(RoadConnectionPlanner.Location start,
        IReadOnlyList<(string name, Vector3 position, float radius)> kept, IReadOnlyList<(string name, Vector3 position, float radius)> picks)
    {
        var round = new List<RoadConnectionPlanner.Location>(1 + kept.Count + picks.Count) { start };
        foreach (var d in kept) round.Add(new(d.name, d.position, d.radius));
        foreach (var d in picks) round.Add(new(d.name, d.position, d.radius));
        return round;
    }

    private static int CountUnreached(List<(string name, Vector3 position, float radius)> locations, int from, int to, RoadRules rules)
    {
        int n = 0;
        for (int i = from; i < to; i++) if (!Reached(locations[i].position, locations[i].radius, rules, locations[i].name)) n++;
        return n;
    }

    /// <summary>The planner's join: the location already served (<see cref="Reached"/>, as the count of locations reached), else a road from it to the
    /// nearest junction its search finds; where that road is refused or not found, to the next junction the search finds
    /// away from it, up to <see cref="JoinRetries"/> more times. The search returns only its cheapest level junction: a road
    /// there that could not be built (its ends too steep once its turns were flattened, a ridge at the junction, the junction
    /// point itself out of a road search's reach) would cut the location off where another level junction would take it.</summary>
    internal static bool JoinLocation(RoadPathfinder finder, WorldGenerator world, List<Vector2> hints, RoadConnectionPlanner.Location location, RoadRules rules)
    {
        if (hints.Count==0) return false;
        Vector2 from=RoadEndpoint.FindGround(world,new Vector2(location.Position.x,location.Position.z),location.Radius);
        return JoinTo(finder,from,hints,location.Name,location.Position,location.Radius,null,
            () => Reached(location.Position, location.Radius, rules, location.Name),hints, rules);
    }

    /// <summary>The five tiers of a Location-to-network join (<see cref="JoinTo"/>), tried in strict order,
    /// each only if the earlier tier finds no way: (1) entrance/door, (2) landing near entrance, (3) anywhere on landing,
    /// (4) the Location's ring as <see cref="Reached"/> judges it, (5) forward fallback via <see cref="JoinOnce"/>.</summary>
    internal enum ReverseLegTier { None = 0, Entrance = 1, LandingNearEntrance = 2, AnywhereOnLanding = 3, Ring = 4, Forward = 5 }

    /// <summary>One start point of a reversed Location-to-network tier (<see cref="ReverseLegStarts"/>).</summary>
    internal readonly struct ReverseLegStart
    {
        public readonly Vector2 At;
        public readonly float Cost;
        public readonly PlacedLocationShape? Shape;
        public ReverseLegStart(Vector2 at, float cost, PlacedLocationShape? shape) { At = at; Cost = cost; Shape = shape; }
    }

    /// <summary>Active reversed Location-to-network join on this thread (<see cref="JoinTo"/>, read by <see cref="GenerateRoadCore"/>,
    /// <see cref="PlanSearchedPath"/>, <see cref="PlanCandidate"/>, <see cref="PlanLocationEnds"/> and <see cref="Replan"/>).</summary>
    private sealed class ReverseJoinContext
    {
        public readonly ReverseLegTier Tier;
        public readonly PlacedLocation? Placed;
        public readonly ReverseLegStart[] Starts;
        public readonly (Vector2 at, float cost)[] SearchStarts;
        public readonly IReadOnlyList<Vector2> Hints;
        public readonly System.Func<Vector2, bool>? TargetAllowed;
        public readonly System.Func<bool> IsServed;
        public readonly RoadPathfinder.InsideLocationDeparture? InsideDeparture;
        public readonly bool RingUsesDoors;
        public readonly bool RingRequiresLanding;
        public Vector2 ChosenStart;
        public PlacedLocationShape? ChosenShape;
        public Vector2 ChosenEnd;
        /// <summary>The choice the road this leg keeps was planned with (<see cref="ChooseReverse"/>).</summary>
        public ReverseChoice Chosen => new(ChosenStart, ChosenShape, ChosenEnd);
        public bool FoundRoute;
        public bool IsLandingTier => Tier is ReverseLegTier.Entrance or ReverseLegTier.LandingNearEntrance or ReverseLegTier.AnywhereOnLanding;

        public ReverseJoinContext(ReverseLegTier tier, PlacedLocation? placed, List<ReverseLegStart> starts, IReadOnlyList<Vector2> hints,
            System.Func<Vector2, bool>? targetAllowed, System.Func<bool> isServed, RoadPathfinder.InsideLocationDeparture? insideDeparture,
            bool ringUsesDoors, bool ringRequiresLanding)
        {
            Tier = tier;
            Placed = placed;
            Starts = starts.ToArray();
            SearchStarts = new (Vector2 at, float cost)[Starts.Length];
            for (int i = 0; i < Starts.Length; i++) SearchStarts[i] = (Starts[i].At, Starts[i].Cost);
            Hints = hints;
            TargetAllowed = targetAllowed;
            IsServed = isServed;
            InsideDeparture = insideDeparture;
            RingUsesDoors = ringUsesDoors;
            RingRequiresLanding = ringRequiresLanding;
        }
    }

    /// <summary>What a reversed join's search chose (<see cref="ReverseJoinContext"/>): the start it left from, that start's shape,
    /// and the network point it ends at (the junction it joins at, <see cref="t_joiningAt"/>). Carried by every plan of a reversed
    /// join (<see cref="RoadPlan.Reverse"/>): its first search's, and each re-route's (<see cref="Replan"/>).</summary>
    internal readonly record struct ReverseChoice(Vector2 Start, PlacedLocationShape? Shape, Vector2 End);

    /// <summary>The one writer of a reversed join's choice: the leg's chosen start, shape and end, and the junction this thread's
    /// road joins at (<see cref="t_joiningAt"/>), as the plans planned with it and the road that keeps one read them.</summary>
    private static void ChooseReverse(ReverseJoinContext rev, ReverseChoice choice)
    {
        rev.ChosenStart = choice.Start;
        rev.ChosenShape = choice.Shape;
        rev.ChosenEnd = choice.End;
        t_joiningAt = choice.End;
    }

    [System.ThreadStatic] private static ReverseJoinContext? t_reverseJoin;
    [System.ThreadStatic] private static Vector2? t_ringRequiresLanding;
    /// <summary>Which tier last built a Location-to-network join on this thread (<see cref="ReverseLegTier.None"/> where none did).</summary>
    [System.ThreadStatic] internal static ReverseLegTier LastReverseLegTier;
    private static readonly int[] m_reverseTierTried = new int[6];
    private static readonly int[] m_reverseTierBuilt = new int[6];
    private static int m_reverseTierFailed;

    private static void ResetReverseLeg()
    {
        for (int i = 0; i < m_reverseTierTried.Length; i++) { m_reverseTierTried[i] = 0; m_reverseTierBuilt[i] = 0; }
        m_reverseTierFailed = 0;
    }

    private static void LogReverseLeg()
    {
        if (!RoadsLog) return;
        int totalBuilt = m_reverseTierBuilt[1] + m_reverseTierBuilt[2] + m_reverseTierBuilt[3] + m_reverseTierBuilt[4] + m_reverseTierBuilt[5];
        Log.LogDebug(FormattableString.Invariant(
            $"  Reverse leg joins (entries: {totalBuilt + m_reverseTierFailed}): built {totalBuilt} [T1-door {m_reverseTierTried[1]}/{m_reverseTierBuilt[1]}, T2-near {m_reverseTierTried[2]}/{m_reverseTierBuilt[2]}, T3-landing {m_reverseTierTried[3]}/{m_reverseTierBuilt[3]}, T4-ring {m_reverseTierTried[4]}/{m_reverseTierBuilt[4]}, T5-forward {m_reverseTierTried[5]}/{m_reverseTierBuilt[5]}]; failed {m_reverseTierFailed}"));
    }

    /// <summary>The start points for one tier of a reversed Location-to-network join, reusing <see cref="Reached"/>,
    /// <see cref="LandingReached"/>, <see cref="PlacedLocationShape.DoorLandings"/>, <see cref="PlacedLocationShape.Ends"/>,
    /// <see cref="RingEnterable"/>, <see cref="OwnLandingOnly"/>, <see cref="OffLevelAt"/>, <see cref="BehindRidge"/> and
    /// <see cref="DoorsOf"/>. No new reach constant.</summary>
    internal static List<ReverseLegStart> ReverseLegStarts(ReverseLegTier tier, Vector2 point, float radius, string? name,
        IReadOnlyList<Vector2>? hints, RoadRules rules, IReadOnlyList<Vector2>? earlierStarts, out PlacedLocation? placed, out bool ringUsesDoors) =>
        ReverseLegStarts(tier, point, radius, name, hints, rules, earlierStarts, out placed, out ringUsesDoors, out _);

    internal static List<ReverseLegStart> ReverseLegStarts(ReverseLegTier tier, Vector2 point, float radius, string? name,
        IReadOnlyList<Vector2>? hints, RoadRules rules, IReadOnlyList<Vector2>? earlierStarts, out PlacedLocation? placed,
        out bool ringUsesDoors, out bool ringRequiresLanding)
    {
        placed = radius > 0f && PlacedLocations.TryGetReady(point, out PlacedLocation ready) ? ready : null;
        ringUsesDoors = false;
        ringRequiresLanding = false;
        var starts = new List<ReverseLegStart>();
        if (radius <= 0f) return starts;
        var walker = PlacedLocationShape.Walker.Road(RoadConstants.RoadWidth);
        float clearance = walker.Margin + RoadLocationEntry.EndSlack;

        bool SeenNear(Vector2 p, float dist)
        {
            float d2 = dist * dist;
            if (earlierStarts != null)
                for (int i = 0; i < earlierStarts.Count; i++)
                    if ((earlierStarts[i] - p).sqrMagnitude <= d2) return true;
            for (int i = 0; i < starts.Count; i++)
                if ((starts[i].At - p).sqrMagnitude <= d2) return true;
            return false;
        }

        PlacedLocation? loc = placed;
        bool WalkableAt(Vector2 p) => GenerationWorld != null
            ? RoadWater.Walked(GenerationWorld, p)
            : RoadWater.BuiltDry(loc!.Ground(p.x, p.y));

        switch (tier)
        {
            case ReverseLegTier.Entrance:
                if (placed == null || placed.Entrances.Count == 0) return starts;
                foreach (PlacedLocationShape e in placed.Entrances)
                {
                    if (e.Door is not Vector2 door) continue;
                    if (!WalkableAt(door) || !e.OnEntranceSide(door)
                        || e.KeepsOff(door, walker) != "" || e.UnderItsRock(door, walker.Margin, placed.Ground))
                        continue;
                    if (!SeenNear(door, RoadLocationEntry.EndSlack))
                        starts.Add(new ReverseLegStart(door, 0f, e));
                }
                return starts;

            case ReverseLegTier.LandingNearEntrance:
                if (placed == null) return starts;
                if (placed.Entrances.Count > 0)
                {
                    foreach (PlacedLocationShape e in placed.Entrances)
                    {
                        if (e.Door is not Vector2 door) continue;
                        foreach (var (at, _) in e.Ends(placed.Ground, door, clearance, RoadLocationEntry.RoadLandingTries, walker.BodyMargin))
                            if (e.KeepsOff(at, walker) == "" && !SeenNear(at, RoadLocationEntry.EndSlack))
                                starts.Add(new ReverseLegStart(at, Vector2.Distance(at, door), e));
                    }
                    if (placed.Fallback is PlacedLocationShape fb && fb.Door is Vector2 fbDoor)
                    {
                        foreach (var (at, _) in fb.Ends(placed.Ground, fbDoor, clearance, RoadLocationEntry.RoadLandingTries, walker.BodyMargin))
                            if (fb.KeepsOff(at, walker) == "" && !SeenNear(at, RoadLocationEntry.EndSlack))
                                starts.Add(new ReverseLegStart(at, Vector2.Distance(at, fbDoor), fb));
                    }
                }
                else
                {
                    var ends = placed.Shape.Ends(placed.Ground, placed.Shape.Landing, clearance, RoadLocationEntry.RoadLandingTries, walker.BodyMargin);
                    if (ends.Count == 0)
                    {
                        Vector2 aim = placed.Shape.LandingFor(clearance);
                        if (WalkableAt(aim) && placed.Shape.KeepsOff(aim, walker) == ""
                            && !placed.Shape.UnderItsRock(aim, walker.Margin, placed.Ground) && !SeenNear(aim, RoadLocationEntry.EndSlack))
                            starts.Add(new ReverseLegStart(aim, 0f, placed.Shape));
                    }
                    else
                    {
                        foreach (var (at, _) in ends)
                            if (!SeenNear(at, RoadLocationEntry.EndSlack))
                                starts.Add(new ReverseLegStart(at, Vector2.Distance(at, placed.Shape.Landing), placed.Shape));
                    }
                }
                return starts;

            case ReverseLegTier.AnywhereOnLanding:
                if (placed == null) return starts;
                if (placed.Fallback is PlacedLocationShape area && area.LevelledArea)
                {
                    Vector2 refPoint = NearestHint(hints, placed.Centre) ?? placed.Centre;
                    foreach (var (at, _) in area.Ends(placed.Ground, refPoint, clearance, int.MaxValue, walker.BodyMargin))
                    {
                        if (placed.BesideAMouth(area, at) != null) continue;
                        if (!SeenNear(at, PlacedLocationShape.LevelGroundClearance))
                            starts.Add(new ReverseLegStart(at, 0f, area));
                    }
                }
                else if (placed.Entrances.Count == 0 && placed.Fallback == null)
                {
                    foreach (var (at, _) in placed.Shape.Landings(placed.Ground, clearance, int.MaxValue, walker.BodyMargin))
                        if (!SeenNear(at, PlacedLocationShape.LevelGroundClearance))
                            starts.Add(new ReverseLegStart(at, 0f, placed.Shape));
                }
                return starts;

            case ReverseLegTier.Ring:
                // Reuses Reached's exact ring eligibility: bosses and !RingEnterable placed locations (Mountain caves, door-only crypts)
                // may still search from their ring ONLY when PlanArrival lays a 4 m road/approach stair onto their landing
                // (ringRequiresLanding = true; NoWayOntoTheLanding refuses any road that would stand at their ring).
                bool ringAllowed;
                if (placed != null)
                {
                    ringAllowed = !OwnLandingOnly(placed.Record.Prefab) && RingEnterable(placed, rules);
                    ringRequiresLanding = !ringAllowed;
                }
                else
                {
                    if (PlacedLocations.NotPlaced(point) || (name != null && OwnLandingOnly(name))) return starts;
                    if (NoLevelDoor(point, radius, RoadConstants.RoadWidth, rules)) return starts;
                    ringAllowed = true;
                }
                IReadOnlyList<RoadDoor> doors = DoorsOf(point, radius, RoadConstants.RoadWidth, rules);
                if (ringRequiresLanding)
                {
                    foreach (RoadDoor d in doors)
                        starts.Add(new ReverseLegStart(d.At, d.Price, null));
                    if (starts.Count > 0)
                    {
                        ringUsesDoors = true;
                        return starts;
                    }
                    if (GenerationWorld != null)
                        starts.Add(new ReverseLegStart(RoadEndpoint.FindGround(GenerationWorld, point, radius), 0f, null));
                    return starts;
                }
                float? standOff = StandOffLevel(point, radius, rules, name);
                bool height = HeightNeeded(point);
                bool onlyLevel = placed == null && OnlyLevelDoors(point, radius, rules) && doors.Any(d => d.Level);
                foreach (RoadDoor d in doors)
                {
                    if (placed != null)
                    {
                        if (!placed.OnEntranceSide(d.At) || !OffLevelAt(point, radius, standOff, d.At, d.Height, rules)) continue;
                    }
                    else if (!height)
                    {
                        if (!OffLevelAt(point, radius, standOff, d.At, d.Height, rules)) continue;
                    }
                    else if (standOff is float own)
                    {
                        if (d.Height >= own ? !d.Level : !OffLevelAt(point, radius, standOff, d.At, d.Height, rules)) continue;
                    }
                    else
                    {
                        if (onlyLevel && !d.Level) continue;
                    }
                    starts.Add(new ReverseLegStart(d.At, d.Price, null));
                }
                if (starts.Count > 0)
                {
                    ringUsesDoors = true;
                    return starts;
                }
                if ((doors.Count == 0 || standOff != null) && GenerationWorld != null)
                    starts.Add(new ReverseLegStart(RoadEndpoint.FindGround(GenerationWorld, point, radius), 0f, null));
                return starts;

            default:
                return starts;
        }
    }

    private static Vector2? NearestHint(IReadOnlyList<Vector2>? hints, Vector2 to)
    {
        if (hints == null || hints.Count == 0) return null;
        Vector2 best = hints[0];
        float bestD2 = (best - to).sqrMagnitude;
        for (int i = 1; i < hints.Count; i++)
        {
            float d2 = (hints[i] - to).sqrMagnitude;
            if (d2 < bestD2) { bestD2 = d2; best = hints[i]; }
        }
        return best;
    }

    /// <summary>
    /// The join (<see cref="JoinLocation"/>, and road_connect's: ManualRoads, planning it with <see cref="PlanningWith"/>): from
    /// <paramref name="from"/> (the ground of the location at <paramref name="position"/>, exterior <paramref name="radius"/>, or
    /// a point with radius 0) a road to the nearest junction the search finds among the network's points
    /// <paramref name="allowed"/> admits; where that road is refused or not found, to the next junction the search finds away
    /// from it, up to <see cref="JoinRetries"/> more times. True where one is built, or where the network already serves it:
    /// a location by <paramref name="served"/> (its <see cref="Reached"/>), a plain point (none given) by
    /// <see cref="Reached(Vector2, System.Func{Vector2, bool})"/>, a way onto the network it walks, never the search's own
    /// junction at its first cell.
    /// For a Location (<paramref name="radius"/> &gt; 0), searches FROM the Location TO anywhere on the existing road network in
    /// four strict start-point tiers (<see cref="ReverseLegTier"/>), each tried only if the earlier tier finds no way:
    /// (1) the entrance (door), (2) the landing near the entrance, (3) anywhere on the landing, (4) the Location's ring as
    /// <see cref="Reached"/> judges it; when Tiers 1-4 do not connect, falls back once to Tier 5 (<see cref="ReverseLegTier.Forward"/>,
    /// <see cref="JoinOnce"/>), preserving the landing requirement on !RingEnterable / OwnLandingOnly locations.
    /// The one owner of joining a network (docs/OWNERS.md).
    /// </summary>
    internal static bool JoinTo(RoadPathfinder finder, Vector2 from, IReadOnlyList<Vector2> hints, string name,
        Vector3 position, float radius, System.Func<Vector2, bool>? allowed, System.Func<bool>? served, List<Vector2>? networkHints, RoadRules rules)
    {
        var point = new Vector2(position.x, position.z);
        System.Func<bool> isServed = served ?? (() => Reached(point, allowed, rules));
        LastReverseLegTier = ReverseLegTier.None;
        if (isServed()) return true;
        if (radius <= 0f)
            return JoinOnce(finder, from, hints, name, point, radius, allowed, null, isServed, networkHints, out _, rules) == true;

        var earlierStarts = new List<Vector2>();
        var sharedFarTried = new List<Vector2>();
        bool farOnlyLandingFailure = false;
        PlacedLocation? lastPlaced = null;
        bool lastRingRequiresLanding = false;
        foreach (ReverseLegTier tier in new[] { ReverseLegTier.Entrance, ReverseLegTier.LandingNearEntrance, ReverseLegTier.AnywhereOnLanding, ReverseLegTier.Ring })
        {
            if (tier != ReverseLegTier.Ring && farOnlyLandingFailure) continue;
            List<ReverseLegStart> starts = ReverseLegStarts(tier, point, radius, name, hints, rules, earlierStarts, out PlacedLocation? placed, out bool ringUsesDoors, out bool ringRequiresLanding);
            lastPlaced = placed;
            if (tier == ReverseLegTier.Ring) lastRingRequiresLanding = ringRequiresLanding;
            if (starts.Count == 0) continue;
            if (tier != ReverseLegTier.Ring)
                for (int i = 0; i < starts.Count; i++) earlierStarts.Add(starts[i].At);

            System.Threading.Interlocked.Increment(ref m_reverseTierTried[(int)tier]);
            RoadPathfinder.InsideLocationDeparture? departure = null;
            if (tier != ReverseLegTier.Ring && placed != null)
            {
                var shapes = new List<PlacedLocationShape>();
                for (int i = 0; i < starts.Count; i++)
                    if (starts[i].Shape is PlacedLocationShape s && !shapes.Contains(s)) shapes.Add(s);
                if (shapes.Count > 0)
                    departure = new RoadPathfinder.InsideLocationDeparture(placed, shapes, PlacedLocationShape.Walker.Road(RoadConstants.RoadWidth));
            }
            int maxFar = tier == ReverseLegTier.Ring && farOnlyLandingFailure ? 1 : rules.JoinRetries + 1;
            List<Vector2>? priorFar = tier == ReverseLegTier.Ring && farOnlyLandingFailure ? sharedFarTried : null;
            if (TryReverseTier(finder, tier, placed, starts, hints, name, point, radius, allowed, isServed, networkHints, departure, ringUsesDoors, ringRequiresLanding, rules,
                    maxFar, priorFar, out bool tierFarOnly, out List<Vector2>? tierFarTried))
            {
                if (!finder.AlreadyOnNetwork)
                {
                    LastReverseLegTier = tier;
                    System.Threading.Interlocked.Increment(ref m_reverseTierBuilt[(int)tier]);
                }
                return true;
            }
            if (finder.AlreadyOnNetwork) return true;
            if (tier != ReverseLegTier.Ring && tierFarOnly)
            {
                farOnlyLandingFailure = true;
                if (tierFarTried != null) sharedFarTried.AddRange(tierFarTried);
            }
        }
        // Tier 5 (T5-forward): when Tiers 1-4 did not connect the Location (whether reverse search found no route or every
        // build trial was refused), fall back cleanly once to the single-owner JoinOnce (FindPathBetween + ImproveLocationApproach
        // + PlanArrival + joinedThrough), respecting NotPlaced / unplaced OwnLandingOnly / NoLevelDoor and keeping the
        // landing requirement on !RingEnterable / OwnLandingOnly locations (while still allowing approach stairs in PlanArrival).
        if (!isServed() && !PlacedLocations.NotPlaced(point)
            && (lastPlaced != null || (!OwnLandingOnly(name) && !NoLevelDoor(point, radius, RoadConstants.RoadWidth, rules))))
        {
            System.Threading.Interlocked.Increment(ref m_reverseTierTried[(int)ReverseLegTier.Forward]);
            Vector2? priorReq = t_ringRequiresLanding;
            t_ringRequiresLanding = lastRingRequiresLanding ? point : null;
            bool fallbackBuilt;
            try
            {
                int forwardRetries = farOnlyLandingFailure ? 0 : rules.JoinRetries;
                fallbackBuilt = JoinOnce(finder, from, hints, name, point, radius, allowed, null, isServed, networkHints, out int fallbackTry, rules, forwardRetries) == true;
                if (fallbackBuilt && !finder.AlreadyOnNetwork)
                {
                    LastReverseLegTier = ReverseLegTier.Forward;
                    System.Threading.Interlocked.Increment(ref m_reverseTierBuilt[(int)ReverseLegTier.Forward]);
                    if (RoadsLog)
                        Log.LogInfo(FormattableString.Invariant(
                            $"[REVERSELEG] built T5-forward: {name} at ({point.x:F1}, {point.y:F1}), try {fallbackTry + 1}"));
                }
            }
            finally { t_ringRequiresLanding = priorReq; }
            if (fallbackBuilt) return true;
            if (finder.AlreadyOnNetwork) return true;
        }
        System.Threading.Interlocked.Increment(ref m_reverseTierFailed);
        return false;
    }

    /// <summary>The radius around <paramref name="placed"/>'s centre within which a reversed landing-tier join checks
    /// <paramref name="target"/>'s shape and placed ground: the wider of its lead-round ring and its arrival disc
    /// (<see cref="PlacedLocationShape.LeadRoundRing"/>, <see cref="PlacedLocationShape.ArrivalDisc"/>).</summary>
    internal static float ReverseShapeRing(PlacedLocation placed, PlacedLocationShape target, PlacedLocationShape.Walker walker)
    {
        var (discCentre, discReach) = target.ArrivalDisc();
        return Mathf.Max(target.LeadRoundRing(walker), Vector2.Distance(placed.Centre, discCentre) + discReach);
    }

    /// <summary>Whether a refusal on a reversed landing-tier join originated at or near the Location's own start
    /// (moving ground under its own built piece, shape/landing refusal, or refused within its shape ring),
    /// so the next try should drop that start point rather than moving the far network junction.</summary>
    internal static bool IsReverseStartRefusal(PlacedLocation? placed, PlacedLocationShape? shape, string? reason, Vector2? refusedAt)
    {
        if (reason == GroundUnderALocationsPieces || reason == NoWayOntoLandingRefusal) return true;
        if (placed != null && refusedAt is Vector2 at)
        {
            float ring = ReverseShapeRing(placed, shape ?? placed.Shape, PlacedLocationShape.Walker.Road(RoadConstants.RoadWidth));
            if (Vector2.Distance(at, placed.Centre) <= ring) return true;
        }
        return false;
    }

    private static bool TryReverseTier(RoadPathfinder finder, ReverseLegTier tier, PlacedLocation? placed, List<ReverseLegStart> starts,
        IReadOnlyList<Vector2> hints, string name, Vector2 point, float radius, System.Func<Vector2, bool>? allowed, System.Func<bool> isServed,
        List<Vector2>? networkHints, RoadPathfinder.InsideLocationDeparture? departure, bool ringUsesDoors, bool ringRequiresLanding, RoadRules rules,
        int maxFarAttempts, List<Vector2>? priorFarTried, out bool farOnlyFailure, out List<Vector2>? farTried)
    {
        var tried = priorFarTried != null && priorFarTried.Count > 0 ? new List<Vector2>(priorFarTried) : new List<Vector2>();
        farOnlyFailure = false;
        farTried = null;
        var activeStarts = new List<ReverseLegStart>(starts);
        bool Untried(Vector2 p) { foreach (var t in tried) if ((p - t).sqrMagnitude < JoinRetryApart * JoinRetryApart) return false; return true; }
        bool Retry(Vector2 p) => (allowed == null || allowed(p)) && Untried(p);
        int farAttempts = 0, startDrops = 0;
        while (farAttempts < maxFarAttempts && startDrops < RoadLocationEntry.RoadLandingTries && activeStarts.Count > 0)
        {
            var ctx = new ReverseJoinContext(tier, placed, activeStarts, hints, tried.Count == 0 ? allowed : Retry, isServed, departure, ringUsesDoors, ringRequiresLanding);
            int noted = t_capture?.Refusals.Count ?? 0;
            ReverseJoinContext? prior = t_reverseJoin;
            Vector2? priorJoining = t_joiningAt;
            t_reverseJoin = ctx;
            bool joinedHere;
            try
            {
                joinedHere = GenerateRoad(point, radius, default, 0f, RoadConstants.RoadWidth, $"{name} -> road", networkHints, rules);
            }
            finally { t_reverseJoin = prior; t_joiningAt = priorJoining; }
            if (finder.AlreadyOnNetwork) return true;
            if (joinedHere)
            {
                if (RoadsLog)
                    Log.LogInfo(FormattableString.Invariant(
                        $"[REVERSELEG] built T{(int)tier} ({tier}): {name} at ({point.x:F1}, {point.y:F1}) from ({ctx.ChosenStart.x:F1}, {ctx.ChosenStart.y:F1}) -> ({ctx.ChosenEnd.x:F1}, {ctx.ChosenEnd.y:F1}), try {farAttempts + startDrops + 1}"));
                return true;
            }
            if (!ctx.FoundRoute)
            {
                if (tried.Count == 0 && startDrops == 0) t_capture?.Refused("no route to the network", activeStarts[0].At, finder.LastSearchRanOut);
                if (farAttempts > 0 && startDrops == 0) { farOnlyFailure = true; farTried = tried; }
                return false;
            }
            if (t_capture is RoadCapture capture)
                for (int i = noted; i < capture.Refusals.Count; i++)
                    if (capture.Refusals[i].at == null) capture.Refusals[i] = (capture.Refusals[i].why, ctx.ChosenEnd);

            Vector2? refAt = t_refusedAt is { Count: > 0 } ra ? ra[0] : RoadSpatialGrid.RefusedAt;
            if (tier != ReverseLegTier.Ring && IsReverseStartRefusal(placed, ctx.ChosenShape, RoadSpatialGrid.LastRefusal, refAt))
            {
                float slack2 = RoadLocationEntry.EndSlack * RoadLocationEntry.EndSlack;
                int before = activeStarts.Count;
                activeStarts.RemoveAll(s => (s.At - ctx.ChosenStart).sqrMagnitude <= slack2);
                if (activeStarts.Count == before) activeStarts.RemoveAll(s => s.At == ctx.ChosenStart);
                startDrops++;
                continue;
            }
            tried.Add(ctx.ChosenEnd);
            farAttempts++;
        }
        if (farAttempts > 0 && startDrops == 0) { farOnlyFailure = true; farTried = tried; }
        return false;
    }

    /// <summary>Whether any planned road point of a reversed landing-tier join violates <paramref name="target"/>'s shape
    /// within its lead-round ring (<see cref="PlacedLocationShape.KeepsOff"/>, <see cref="PlacedLocationShape.OnTheWayIn"/>).</summary>
    private static string? ReversePlansOffShape(IReadOnlyList<RoadSpatialGrid.PlannedPath> plans, PlacedLocation placed, PlacedLocationShape target, float width)
    {
        PlacedLocationShape.Walker walker = PlacedLocationShape.Walker.Road(width);
        float ring = ReverseShapeRing(placed, target, walker);
        for (int p = 0; p < plans.Count; p++)
        {
            List<Vector2> pts = plans[p].Points;
            for (int i = 0; i < pts.Count; i++)
            {
                Vector2 q = pts[i];
                if (Vector2.Distance(q, placed.Centre) > ring) continue;
                string off = target.KeepsOff(q, walker);
                if (off != "") return FormattableString.Invariant($"{off} at ({q.x:F1}, {q.y:F1})");
                if (!target.OnTheWayIn(q)) return FormattableString.Invariant($"off entrance way in at ({q.x:F1}, {q.y:F1})");
            }
        }
        return null;
    }

    /// <summary>Validates a reversed landing-tier road (Tiers 1-3) against <paramref name="placed"/>'s chosen <paramref name="target"/>:
    /// road points and staircase walked pieces clear of its shape within its lead-round ring, the actual built start (first planned road
    /// point or start staircase, never an unbuilt path start clipped by a crossing) arriving on the target (<see cref="PlacedLocationShape.Arrives"/>),
    /// and not beside an entrance mouth on a levelled-area fallback (<see cref="PlacedLocation.BesideAMouth"/>). Null when valid.</summary>
    internal static string? ReverseLandingRefusal(PlannedRoad road, PlacedLocation placed, PlacedLocationShape target, float width)
    {
        Vector2 end;
        float height;
        RoadStairSpan? onStairs = road.Stairs.Find(s => s.FromIndex == 0);
        if (onStairs != null)
        {
            end = onStairs.FromPoint;
            height = onStairs.FromHeight;
        }
        else if (road.Plans.Count > 0 && road.Plans[0].Points.Count > 0)
        {
            end = road.Plans[0].Points[0];
            height = road.Plans[0].Heights[0];
        }
        else
            return "no road at the end";
        if (ReversePlansOffShape(road.Plans, placed, target, width) is string offRoad)
            return offRoad;
        PlacedLocationShape.Walker stairWalker = PlacedLocationShape.Walker.Stairs(0f);
        float stairRing = ReverseShapeRing(placed, target, stairWalker);
        foreach (RoadStairSpan st in road.Stairs)
        {
            if (st.Existing) continue;
            foreach (StructurePiece piece in StairRun.FromPlan(st.FromPoint, st.ToPoint, RoadStairRuns.WidthOf(st.Plan), st.Plan).Pieces)
            {
                if (piece.Kind != StructurePieceKind.StairStep && piece.Kind != StructurePieceKind.StairFloor) continue;
                var q = new Vector2(piece.Position.x, piece.Position.z);
                if (Vector2.Distance(q, placed.Centre) > stairRing) continue;
                string off = target.KeepsOff(q, stairWalker);
                if (off != "") return FormattableString.Invariant($"stair {off} at ({q.x:F1}, {q.y:F1})");
                if (!target.OnTheWayIn(q)) return FormattableString.Invariant($"stair off entrance way in at ({q.x:F1}, {q.y:F1})");
            }
        }
        if (!target.Arrives(end, height))
            return FormattableString.Invariant($"does not arrive level on {EntranceArrivals.Name(target)} at ({end.x:F1}, {height:F1}, {end.y:F1})");
        if (placed.BesideAMouth(target, end) is string beside)
            return beside;
        return null;
    }

    /// <summary>
    /// One pass of <see cref="JoinTo"/>: a road to the junction the search finds first among the points <paramref name="allowed"/>
    /// admits; where it is refused, to the next one away from those tried (<see cref="JoinRetryApart"/>) that
    /// <paramref name="retryAt"/> admits too (null: any), up to <see cref="JoinRetries"/> more times. Every road is built and judged
    /// by <see cref="GenerateRoad"/>. True where one is built or the network already serves it (<paramref name="attempt"/>: the
    /// try that built it); false where the search finds no way to the network at all; null where every road found was refused or
    /// no further junction was found.
    /// </summary>
    private static bool? JoinOnce(RoadPathfinder finder, Vector2 from, IReadOnlyList<Vector2> hints, string name, Vector2 point, float radius,
        System.Func<Vector2, bool>? allowed, System.Func<Vector2, bool>? retryAt, System.Func<bool> isServed, List<Vector2>? networkHints, out int attempt, RoadRules rules,
        int? maxRetries = null)
    {
        int retries = maxRetries ?? rules.JoinRetries;
        var tried=new List<Vector2>();
        bool Untried(Vector2 p) { foreach (var t in tried) if ((p-t).sqrMagnitude<JoinRetryApart*JoinRetryApart) return false; return true; }
        bool Retry(Vector2 p) => (allowed==null || allowed(p)) && Untried(p) && (retryAt==null || retryAt(p));
        for (attempt=0; attempt<=retries; attempt++)
        {
            // Served already: the search says so at its start and goes no further.
            var path=finder.FindPathToNetwork(from,RoadPathfinder.CellSize,isServed,hints,tried.Count==0 ? allowed : Retry,
                location: radius>0f ? point : null);
            if (finder.AlreadyOnNetwork) return true;
            if (path==null || path.Count<2)
            {
                // A retry near an entrance not found: the join as before goes on (null), unrefused.
                if (tried.Count>0 && retryAt!=null) return null;
                t_capture?.Refused("no route to the network",from,finder.LastSearchRanOut);
                return tried.Count>0 ? null : false;
            }
            Vector2 end=path[path.Count-1];
            // The network cell the search arrived at the junction through: the road built there arrives as the search judged it.
            Vector2 through=path[path.Count-2];
            IslandActivity?.Connecting(name,Vector2.Distance(point,end));
            int noted=t_capture?.Refusals.Count ?? 0;
            // Join first: the road built to this junction ends where it first meets the network, or is refused
            // (PassesTheNetwork, asked at its final check), on this try as on every other.
            Vector2? joining=t_joiningAt;
            t_joiningAt=end;
            bool joinedHere;
            try { joinedHere=GenerateRoad(point,radius,end,0,RoadConstants.RoadWidth,$"{name} -> road",networkHints,rules, through); }
            finally { t_joiningAt=joining; }
            if (joinedHere) return true;
            // A refusal that does not say where: on the road to this junction.
            if (t_capture is RoadCapture capture)
                for (int i=noted; i<capture.Refusals.Count; i++)
                    if (capture.Refusals[i].at==null) capture.Refusals[i]=(capture.Refusals[i].why,end);
            tried.Add(end);
        }
        attempt=retries;
        return null;
    }

    /// <summary>The junction the road this thread builds for a join ends at (<see cref="JoinOnce"/>), or null
    /// where the road is no join's.</summary>
    [System.ThreadStatic] private static Vector2? t_joiningAt;

    /// <summary>When building a junction-to-junction road (<see cref="GenerateRoad"/> with <c>fromNetwork: true</c>), the
    /// departure junction on the existing network so <see cref="PassesTheNetwork"/> allows the symmetric departure margin.</summary>
    [System.ThreadStatic] private static Vector2? t_joiningFrom;

    /// <summary>Why a join's road is refused that meets the network before the junction it ends at (<see cref="PassesTheNetwork"/>).</summary>
    internal const string PassesTheNetworkRefusal = "passes the network to a junction beyond";

    /// <summary>
    /// A join ends where it first meets the network, or it is refused.
    /// Of the road this thread builds for a join (<see cref="t_joiningAt"/>, set by <see cref="JoinOnce"/> on every try), no
    /// planned point before its last <see cref="JunctionEnd"/> + <see cref="RoadBeside.MostRun"/> (the stretch BraidsNetwork
    /// judges a road's end by), read from the end nearer its junction, may meet the network: ride it or lie beside it at its
    /// height, as <see cref="BraidsNetwork"/> reads a road against it (<see cref="NetworkPlaces"/>: RoadRide and RoadBeside, the
    /// one owner of a road riding or lying beside another, at the road's width). For a junction-to-junction road
    /// (<see cref="t_joiningFrom"/>), the symmetric departure stretch at the start is allowed too. No new number, no second
    /// judge. Null where it passes, or where the road is no join's.
    /// </summary>
    internal static Refusal? PassesTheNetwork(List<RoadSpatialGrid.PlannedPath> plans)
    {
        if (t_joiningAt is not Vector2 junction || !RoadSpatialGrid.IsInitialized) return null;
        var (points, heights, along) = Flatten(plans);
        if (points.Count < 2) return null;
        float total = along[points.Count - 1], end = JunctionEnd + RoadBeside.MostRun;
        bool fromJunction = t_joiningFrom.HasValue;
        if (total <= (fromJunction ? 2f * end : end)) return null;
        RoadBeside.Place[] place = NetworkPlaces(points, heights);
        // Its junction's end last: planned from the location to the junction, else the other way round.
        bool junctionLast = (points[points.Count - 1] - junction).sqrMagnitude <= (points[0] - junction).sqrMagnitude;
        for (int k = 0; k < points.Count; k++)
        {
            int i = junctionLast ? k : points.Count - 1 - k;
            float fromStart = junctionLast ? along[i] : total - along[i];
            if (fromJunction && fromStart <= end) continue;
            if (total - fromStart <= end) break;
            if (place[i] == RoadBeside.Place.Off) continue;
            Vector2 last = junctionLast ? points[points.Count - 1] : points[0];
            return new Refusal(PassesTheNetworkRefusal, FormattableString.Invariant(
                $"{PassesTheNetworkRefusal}: {(place[i] == RoadBeside.Place.On ? "on" : "beside")} it at ({points[i].x:F1}, {points[i].y:F1}), {fromStart:F0} m along, and runs on {total - fromStart:F0} m to ({last.x:F1}, {last.y:F1})"),
                points[i]);
        }
        return null;
    }

    /// <summary>Whether the road this thread plans is a reversed landing-tier join into <paramref name="placedLocation"/>
    /// (must land on its chosen entrance/landing, never kept at the ring).</summary>
    internal static bool RoadOntoAnEntranceOnly(PlacedLocation placedLocation) =>
        t_reverseJoin is { IsLandingTier: true, Placed: PlacedLocation p } && LocationKey(p.Centre) == LocationKey(placedLocation.Centre);

    /// <summary>Whether the road this thread plans must enter <paramref name="placedLocation"/>'s landing (road or approach stairs)
    /// and never stand at its ring: Tier 5 forward fallback on a !RingEnterable / OwnLandingOnly location.</summary>
    private static bool RingRequiresLandingFor(PlacedLocation placedLocation) =>
        t_ringRequiresLanding is Vector2 req && LocationKey(req) == LocationKey(placedLocation.Centre);

    /// <summary>
    /// The planner's joins of one island (<see cref="GenerateRoutedRoads"/>), each failed one remembered while the island's
    /// network stays as it was (<see cref="IslandNetworkVersion"/>). <see cref="JoinLocation"/> reads only its location (name,
    /// position, radius, and whether a road must arrive level with it, <see cref="HeightNeeded"/>) and that network: asked
    /// again of a location with neither changed, it would search and build the same roads and fail the same way, so it is not
    /// run again. Any write to the network forgets them all. One per island, used on its own worker only.
    /// </summary>
    internal sealed class FailedJoins
    {
        private readonly System.Func<RoadConnectionPlanner.Location, bool> m_join;
        private readonly HashSet<(string name, Vector3 position, float radius, bool height)> m_failed = new();
        private int m_version;

        /// <summary>From <paramref name="failed"/>: the joins that failed on the network as it stands now (an island's routing resumed,
        /// <see cref="IslandRoute"/>).</summary>
        public FailedJoins(System.Func<RoadConnectionPlanner.Location, bool> join, IEnumerable<(string name, Vector3 position, float radius, bool height)>? failed = null)
        { m_join = join; m_version = IslandNetworkVersion; if (failed != null) m_failed.UnionWith(failed); }

        /// <summary>The joins remembered failed on the network as it stands now (none where it changed since).</summary>
        internal IReadOnlyCollection<(string name, Vector3 position, float radius, bool height)> Remembered =>
            IslandNetworkVersion == m_version ? m_failed : System.Array.Empty<(string, Vector3, float, bool)>();

        public bool Join(RoadConnectionPlanner.Location location)
        {
            int version = IslandNetworkVersion;
            if (version != m_version) { m_failed.Clear(); m_version = version; }
            var key = (location.Name, location.Position, location.Radius, HeightNeeded(new Vector2(location.Position.x, location.Position.z)));
            if (m_failed.Contains(key)) return false;
            object goingRound = NetworkCutoff.PlanningStamp;
            if (m_join(location)) return true;
            // A join that wrote to the network before it failed leaves a different network: nothing to remember. Nor of one that land
            // explored while it searched may have failed; one failed before fails still, with more to go round.
            if (IslandNetworkVersion == version && ReferenceEquals(goingRound, NetworkCutoff.PlanningStamp)) m_failed.Add(key);
            return false;
        }
    }

    /// <summary>How many more junctions a location's join tries once the road to its first is refused or not found. As set (RoadRules, the config's; tests vary it).</summary>
    internal static int JoinRetries => RoadRules.Ambient.JoinRetries;
    /// <summary>A junction tried again is at least this far from every junction already tried.</summary>
    internal const float JoinRetryApart = 24f;

    // A cheap pricing heuristic, not proof that a land detour cannot exist.
    // Used only for probes; it never forbids a build/reverse search.
    private static bool OpenSeaOnLine(WorldGenerator world,Vector2 from,Vector2 to)
    {
        float span=Vector2.Distance(from,to);
        int samples=Mathf.Max(1,Mathf.CeilToInt(span/RoadPathfinder.CellSize));
        float run=0; bool river=false;
        float reach=RoadConstants.MaxBridgeSpan;
        bool Blocked() => run>reach && !river;
        for (int i=0;i<=samples;i++)
        {
            Vector2 p=Vector2.Lerp(from,to,i/(float)samples);
            if (RoadWater.OnLand(world, p))
            {
                if (Blocked()) return true;
                run=0; river=false;
            }
            else
            {
                river|=RoadWater.IsRiver(world, p);
                run+=span/samples;
            }
        }
        return Blocked();
    }
}
